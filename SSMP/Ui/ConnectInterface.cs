// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-18: Refused joins and hosts reset the connect state and show why; difficulty profile can be edited
// 2026-12-19 to 2026-12-20: Added messages for a username already in use and for a version mismatch
// 2026-12-21: Unreachable address message; unused hosted lobbies are closed; failed Steam lobby creation handled
// 2026-12-24: Removed the tabbed panel UI and its layout code; this class now serves the new MultiplayerMenu
// 2026-12-24: Public list fetches Steam and matchmaking lobbies together; nothing starts once the menu is closed
// 2026-12-24: Matchmaking state, connect timeout and name handling are now plain properties; messages reworded
// 2026-12-25: Removed the export button; a character is imported on the save selection instead
// 2026-12-25: The difficulty belongs to the character now and is not offered here
// 2026-12-27: Holds the setting for how solid others are shown in boss fights
// 2026-12-27: Chat news
// 2026-12-27: Tells that joining over Steam can take a while
// 2026-12-29: The texts that players read come from texts.json
// 2026-12-29: Without a matchmaking server of this fork there are no lobby codes and no public lobbies

using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using SSMP.Game;
using SSMP.Game.Server;
using SSMP.Game.Settings;
using SSMP.Networking.Client;
using SSMP.Networking.Matchmaking;
using SSMP.Networking.Matchmaking.Protocol;
using SSMP.Networking.Transport.Common;
using SSMP.Networking.Transport.HolePunch;
using SSMP.Util;
using Steamworks;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Ui;

/// <summary>
/// Hosting and joining from the multiplayer menu, over Steam, a lobby code or an address. The pages themselves are in
/// <see cref="MultiplayerMenu"/>.
/// </summary>
internal class ConnectInterface : IMultiplayerSource {
    #region Error & Status Messages

    /// <summary>
    /// Error message when joining a matchmaking lobby fails.
    /// </summary>
    private static string ErrorLobbyJoinFailed => Texts.Get("errors.connect.lobby_not_found");

    /// <summary>
    /// Error message when Steam is not available.
    /// </summary>
    private static string ErrorSteamUnavailable => Texts.Get("errors.connect.no_steam");

    /// <summary>
    /// Status message for successful connection.
    /// </summary>
    private static string MsgConnected => Texts.Get("connecting.connected");

    /// <summary>
    /// Error message for addon mismatch.
    /// </summary>
    private static string ErrorInvalidAddons => Texts.Get("errors.connect.invalid_addons");

    /// <summary>
    /// Error message for internal exceptions (Socket/IO).
    /// </summary>
    private static string ErrorInternal => Texts.Get("errors.connect.internal");

    /// <summary>
    /// Error message for connection timeout.
    /// </summary>
    private static string ErrorTimeout => Texts.Get("errors.connect.timeout");

    /// <summary>
    /// Error message shown when the address cannot be resolved or reached.
    /// </summary>
    private static string ErrorUnreachable => Texts.Get("errors.connect.unreachable");

    /// <summary>
    /// Fallback error message for unknown failures.
    /// </summary>
    private static string ErrorUnknown => Texts.Get("errors.connect.unknown");

    /// <summary>
    /// Warning shown when matchmaking HTTP traffic and UDP discovery use different network paths.
    /// </summary>
    private static string ErrorSplitTunnelDetected => Texts.Get("errors.connect.split_tunneling");

    private static string ErrorCreateLobby => Texts.Get("errors.connect.lobby_create_failed");

    private static string ErrorFetchLobbies => Texts.Get("errors.connect.lobby_list_failed");

    private static string ErrorCreateSteamLobby => Texts.Get("errors.connect.steam_lobby_failed");

    private static string ErrorSteamLobby => Texts.Get("errors.connect.bad_lobby_id");

    private static string ErrorConnectionData => Texts.Get("errors.connect.bad_connection_data");

    private static string ErrorNoUsername => Texts.Get("errors.connect.no_username");

    private static string ErrorLongUsername => Texts.Get("errors.connect.long_username");

    private static string MsgSteamFriends => Texts.Get("connecting.steam_friends_opened");

    /// <summary>All of them, to check that they fit.</summary>
    internal static readonly string[] Messages = [
        ErrorLobbyJoinFailed, ErrorSteamUnavailable, MsgConnected, ErrorInvalidAddons, ErrorInternal, ErrorTimeout,
        ErrorUnreachable, ErrorUnknown, ErrorSplitTunnelDetected, ErrorCreateLobby, ErrorFetchLobbies,
        ErrorCreateSteamLobby, ErrorSteamLobby, ErrorConnectionData, ErrorNoUsername, ErrorLongUsername, MsgSteamFriends
    ];

    #endregion

    #region Fields

    /// <summary>Without an answer of any kind, "Connect" can be pressed again after this many seconds.</summary>
    private const float ConnectWait = 60f;

    private readonly ModSettings _modSettings;

    private readonly MultiplayerMenu _menu;

    /// <summary>The name in use. A field of its own, so that tools can play under another one than the saved.</summary>
    private readonly NameInput _usernameInput;

    /// <summary>The message of the menu, for tools.</summary>
    private readonly FeedbackText _feedbackText;

    /// <summary>
    /// The Steam lobby ID that was just created and still needs its public listing finalized.
    /// </summary>
    private string? _pendingHostedSteamLobbyId;

    private bool _pendingHostedSteamLobbyIsPublic;

    /// <summary>
    /// Matchmaking lobby that should receive one full reconnect retry after a hole-punch timeout.
    /// </summary>
    private string? _pendingHolePunchRetryLobbyId;

    private IReadOnlyList<PublicLobbyInfo>? _lobbies;

    /// <summary>The number of the last request for the public lobbies.</summary>
    private int _fetch;

    private float _connectingSince;

    private bool _connecting {
        get => field && Time.unscaledTime - _connectingSince < ConnectWait;
        set {
            field = value;
            _connectingSince = Time.unscaledTime;
        }
    }

    /// <summary>
    /// The MMS client used for matchmaking requests and hosted lobbies.
    /// </summary>
    public MmsClient MmsClient { get; }

    #endregion

    #region Events

    /// <summary>
    /// Parameters: address, port, username, transport type and an optional fallback address (IP:Port).
    /// </summary>
    public event Action<string, int, string, TransportType, string?>? ConnectButtonPressed;

    /// <summary>
    /// Parameters: address, port, username, transport type and an optional fallback address (IP:Port).
    /// </summary>
    public event Action<string, int, string, TransportType, string?>? StartHostButtonPressed;

    /// <summary>The player goes back to the title menu.</summary>
    public event Action? LeaveRequested;

    #endregion

    #region Menu

    public ConnectInterface(ModSettings modSettings, TitleNotice notice) {
        _modSettings = modSettings;
        // Older settings files still name the server of the original project; ".invalid" never leads anywhere
        MmsClient = new MmsClient(
            MmsSettings.ServiceAvailable ? modSettings.MmsSettings.MmsUrl : "https://none.invalid",
            modSettings.MmsSettings.UdpDiscoveryPort
        );
        _usernameInput = new NameInput(modSettings);
        _menu = new MultiplayerMenu(this, notice);
        _feedbackText = new FeedbackText(_menu);
        MultiplayerMenuDebug.Setup(_menu, this);

        SteamManager.LobbyListReceivedEvent += OnLobbyListReceived;
        SteamManager.LobbyJoinedEvent += OnLobbyJoined;
        ProbeMatchmaking();
    }

    /// <summary>Show or hide the menu. It comes back on the page where it was left.</summary>
    public void SetMenuActive(bool active) {
        if (!active) {
            _menu.Close();
            return;
        }

        ProbeMatchmaking();
        _menu.Open();
    }

    /// <summary>The menu starts with its first page the next time.</summary>
    public void ResetMenu() {
        // Example data does not outlive the menu it was shown in
        MultiplayerMenuDebug.Close();
        _menu.Reset();
    }

    private void ShowStatus(string message) => _menu.Say(message);

    private void ShowError(string message) => _menu.Say(message, true);

    /// <summary>The name for a connection that did not start on a page that asks for one, as a Steam invite.</summary>
    private bool ValidateUsername(out string username) {
        username = _usernameInput.GetInput();
        if (username.Length is > 0 and <= ServerManager.MaxUsernameLength) return true;

        ShowError(username.Length == 0 ? ErrorNoUsername : ErrorLongUsername);
        return false;
    }

    /// <summary>The name in use: the saved one, unless a tool set another.</summary>
    private class NameInput(ModSettings settings) {
        private string? _other;

        public string GetInput() => _other ?? settings.Username;

        public void SetInput(string name) => _other = name;

        public void Save(string name) {
            _other = null;
            settings.Username = name;
            settings.Save();
        }
    }

    private class FeedbackText(MultiplayerMenu menu) {
        // ReSharper disable once InconsistentNaming
        // ReSharper disable once UnusedMember.Local
        public string text => menu.Message;
    }

    #endregion

    #region What the pages show and do

    public string Name {
        get => _usernameInput.GetInput();
        set => _usernameInput.Save(value);
    }

    public int BossFightOpacity {
        get => _modSettings.BossFightOpacity;
        set {
            _modSettings.BossFightOpacity = value;
            _modSettings.Save();
            TestEventLog.Log("others_opacity_set", ("percent", value));
        }
    }

    public bool NewsInChat {
        get => _modSettings.NewsInChat;
        set {
            _modSettings.NewsInChat = value;
            _modSettings.Save();
            TestEventLog.Log("news_setting_set", ("on", value));
        }
    }

    public string Address {
        get => _modSettings.ConnectAddress;
        set {
            _modSettings.ConnectAddress = value;
            _modSettings.Save();
        }
    }

    public int Port {
        get => _modSettings.ConnectPort;
        set {
            _modSettings.ConnectPort = value;
            _modSettings.Save();
        }
    }

    public bool Steam => SteamManager.IsInitialized;

    public bool LobbyService => MmsSettings.ServiceAvailable;

    public MatchmakingState Matchmaking { get; private set; } = MatchmakingState.Unavailable;

    public bool Connecting => _connecting;

    public IReadOnlyList<PublicLobbyInfo>? Lobbies => _lobbies;

    public void CheckMatchmaking() {
        if (Matchmaking == MatchmakingState.Unavailable) ProbeMatchmaking();
    }

    private void ProbeMatchmaking() {
        if (!LobbyService || Matchmaking is MatchmakingState.Checking or MatchmakingState.Outdated) return;

        Matchmaking = MatchmakingState.Checking;
        MonoBehaviourUtil.Instance.StartCoroutine(ProbeMatchmakingCoroutine());
    }

    /// <summary>Whether the matchmaking server is there and can be used with this version.</summary>
    private IEnumerator ProbeMatchmakingCoroutine() {
        var task = MmsClient.ProbeMatchmakingCompatibilityAsync();
        yield return new WaitUntil(() => task.IsCompleted);

        Matchmaking = MmsClient.LastMatchmakingError == MatchmakingError.UpdateRequired ? MatchmakingState.Outdated
            : task.IsCompletedSuccessfully && task.Result == true ? MatchmakingState.Ready
            : MatchmakingState.Unavailable;
    }

    public void HostSteam(LobbyVisibility visibility) {
        if (Steam) CreateSteamLobbyWithConfig(visibility);
        else ShowError(ErrorSteamUnavailable);
    }

    public void HostLobby(LobbyVisibility visibility) {
        if (!LobbyService || Matchmaking == MatchmakingState.Outdated || !ValidateUsername(out var username)) return;

        ShowStatus(Texts.Get("connecting.creating_lobby"));
        Logger.Info($"Host lobby requested: ({visibility}) - HolePunch transport");
        MonoBehaviourUtil.Instance.StartCoroutine(
            CreateLobbyWithConfigCoroutine(visibility, PublicLobbyType.Matchmaking, username)
        );
    }

    public void HostAddress(int port) {
        if (!ValidateUsername(out var username)) return;

        Port = port;
        StartHostButtonPressed?.Invoke("", port, username, TransportType.Udp, null);
    }

    public void OpenSteamFriends() {
        if (!Steam) {
            ShowError(ErrorSteamUnavailable);
            return;
        }

        SteamFriends.ActivateGameOverlay("Friends");
        ShowStatus(MsgSteamFriends);
    }

    public void JoinLobby(string code) {
        if (!LobbyService || Matchmaking == MatchmakingState.Outdated || _connecting) return;
        if (!ValidateUsername(out var username)) return;

        // Arm the one-time retry for a hole-punch failure
        _pendingHolePunchRetryLobbyId = code;
        _connecting = true;
        MonoBehaviourUtil.Instance.StartCoroutine(JoinLobbyCoroutine(code, username));
    }

    public void JoinPublic(PublicLobbyInfo lobby) {
        if (lobby.LobbyType == PublicLobbyType.Steam) ConnectToSteamLobby(lobby.ConnectionData);
        else JoinLobby(lobby.LobbyCode);
    }

    public void JoinAddress(string address, int port) {
        if (_connecting || !ValidateUsername(out var username)) return;

        Port = port;
        _connecting = true;
        ShowStatus(Texts.Get("connecting.connecting"));
        Logger.Debug($"Connecting to {address}:{port} as {username}");
        ConnectButtonPressed?.Invoke(address, port, username, TransportType.Udp, null);
    }

    public void FetchLobbies() {
        if (!LobbyService) return;

        ShowStatus(Texts.Get("connecting.loading_lobbies"));
        MonoBehaviourUtil.Instance.StartCoroutine(FetchLobbiesCoroutine());
    }

    public void Leave() => LeaveRequested?.Invoke();

    #endregion

    #region Lobby Code

    /// <summary>
    /// Coroutine to join a lobby, handling both Matchmaking and Steam types.
    /// </summary>
    private IEnumerator JoinLobbyCoroutine(string lobbyId, string username) {
        ShowStatus(Texts.Get("connecting.joining_lobby"));

        // Create hole-punch socket for non-Steam lobbies
        var holePunchSocket = CreateHolePunchSocket(_modSettings.MmsSettings.LocalBindIp);
        var clientPort = GetSocketPort(holePunchSocket);

        // Join lobby and get connection info
        var task = MmsClient.JoinLobbyAsync(lobbyId, clientPort);
        yield return new WaitUntil(() => task.IsCompleted);

        if (!task.IsCompletedSuccessfully) {
            CleanupHolePunchSocket(holePunchSocket);
            _connecting = false;
            Logger.Error(
                $"ConnectInterface: JoinLobbyAsync failed: {task.Exception?.GetBaseException().Message ?? "cancelled"}"
            );
            ShowError(ErrorLobbyJoinFailed);
            yield break;
        }

        if (!_menu.IsOpen) {
            CleanupHolePunchSocket(holePunchSocket);
            _connecting = false;
            yield break;
        }

        var lobbyInfo = task.Result;
        if (lobbyInfo == null) {
            CleanupHolePunchSocket(holePunchSocket);
            _connecting = false;

            if (MmsClient.LastMatchmakingError == MatchmakingError.UpdateRequired) {
                Matchmaking = MatchmakingState.Outdated;
                yield break;
            }

            ShowError(ErrorLobbyJoinFailed);
            yield break;
        }

        var connectionData = lobbyInfo.ConnectionData;
        var lobbyType = lobbyInfo.LobbyType;
        var lanConnectionData = lobbyInfo.LanConnectionData;
        var joinId = lobbyInfo.JoinId;

        // Handle connection based on lobby type
        if (lobbyType == PublicLobbyType.Steam) {
            CleanupHolePunchSocket(holePunchSocket);
            ConnectToSteamLobby(connectionData);
        } else {
            if (string.IsNullOrEmpty(joinId)) {
                CleanupHolePunchSocket(holePunchSocket);
                _connecting = false;
                ShowError(ErrorLobbyJoinFailed);
                yield break;
            }

            var joinTask = MmsClient.CoordinateMatchmakingJoinAsync(
                joinId,
                (data, endpoint) => { holePunchSocket.SendTo(data, endpoint); }
            );

            yield return new WaitUntil(() => joinTask.IsCompleted);

            if (!joinTask.IsCompletedSuccessfully) {
                CleanupHolePunchSocket(holePunchSocket);
                _connecting = false;
                Logger.Error(
                    $"ConnectInterface: CoordinateMatchmakingJoinAsync failed: {joinTask.Exception?.GetBaseException().Message ?? "cancelled"}"
                );
                ShowError(ErrorLobbyJoinFailed);
                yield break;
            }

            if (!_menu.IsOpen) {
                CleanupHolePunchSocket(holePunchSocket);
                _connecting = false;
                yield break;
            }

            var joinStart = joinTask.Result;
            if (joinStart == null) {
                CleanupHolePunchSocket(holePunchSocket);
                _connecting = false;

                if (MmsClient.LastMatchmakingError == MatchmakingError.UpdateRequired) {
                    Matchmaking = MatchmakingState.Outdated;
                    yield break;
                }

                if (MmsClient.LastJoinFailureReason == "client_path_mismatch") {
                    ShowError(ErrorSplitTunnelDetected);
                    yield break;
                }

                ShowError(ErrorLobbyJoinFailed);
                yield break;
            }

            ConnectToMatchmakingLobby(
                $"{joinStart.HostIp}:{joinStart.HostPort}",
                lanConnectionData,
                _modSettings.MmsSettings.PreferLanFastPath,
                username,
                holePunchSocket
            );
        }
    }

    /// <summary>
    /// Coroutine for async lobby creation with config.
    /// </summary>
    private IEnumerator CreateLobbyWithConfigCoroutine(
        LobbyVisibility visibility,
        PublicLobbyType lobbyType,
        string username
    ) {
        var isPublic = visibility == LobbyVisibility.Public;

        // Create socket first to get actual port
        var holePunchSocket = CreateHolePunchSocket(_modSettings.MmsSettings.LocalBindIp);
        var actualPort = GetSocketPort(holePunchSocket);

        var task = MmsClient.CreateLobbyAsync(
            hostPort: actualPort,
            isPublic: isPublic,
            gameVersion: Application.version,
            lobbyType: lobbyType,
            hostIpOverride: _modSettings.MmsSettings.HostIpOverride,
            hostLanIpOverride: _modSettings.MmsSettings.HostLanIpOverride
        );

        yield return new WaitUntil(() => task.IsCompleted);

        if (!task.IsCompletedSuccessfully) {
            CleanupHolePunchSocket(holePunchSocket);
            Logger.Error(
                $"ConnectInterface: CreateLobbyAsync failed: {task.Exception?.GetBaseException().Message ?? "cancelled"}"
            );
            ShowError(ErrorCreateLobby);
            yield break;
        }

        var (lobbyId, lobbyName, _) = task.Result;
        if (lobbyId == null || lobbyName == null) {
            if (MmsClient.LastMatchmakingError == MatchmakingError.UpdateRequired) {
                CleanupHolePunchSocket(holePunchSocket);
                Matchmaking = MatchmakingState.Outdated;
                yield break;
            }

            ShowError(ErrorCreateLobby);
            CleanupHolePunchSocket(holePunchSocket);
            yield break;
        }

        // For private lobbies, show invite code in ChatBox so it's easily shareable
        if (visibility == LobbyVisibility.Private) {
            UiManager.InternalChatBox.AddMessage(
                Texts.Get("connecting.private_lobby_chat", ("lobbyId", lobbyId))
            );
            ShowStatus(Texts.Get("connecting.private_lobby_created"));
        } else {
            UiManager.InternalChatBox.AddMessage(
                Texts.Get("connecting.public_lobby_chat", ("lobbyName", lobbyName), ("lobbyId", lobbyId))
            );
            ShowStatus(Texts.Get("connecting.lobby_id", ("lobbyId", lobbyId)));
        }

        // Back on the title meanwhile: nothing may start under it any more
        if (!_menu.IsOpen) {
            CleanupHolePunchSocket(holePunchSocket);
            MmsClient.CloseLobby();
            yield break;
        }

        // Pass the pre-bound socket to the transport layer before hosting
        HolePunchEncryptedTransportServer.PreBoundSocket = holePunchSocket;

        StartHostButtonPressed?.Invoke("0.0.0.0", actualPort, username, TransportType.HolePunch, null);
    }

    /// <summary>Fetch the lobbies of both kinds, those of Steam only with Steam.</summary>
    private IEnumerator FetchLobbiesCoroutine() {
        var number = ++_fetch;
        var types = new List<PublicLobbyType>();
        if (Steam) types.Add(PublicLobbyType.Steam);
        if (Matchmaking != MatchmakingState.Outdated) types.Add(PublicLobbyType.Matchmaking);

        var found = new List<PublicLobbyInfo>();
        var failed = false;
        foreach (var type in types) {
            var task = MmsClient.GetPublicLobbiesAsync(type);
            yield return new WaitUntil(() => task.IsCompleted);

            // A newer request answers instead
            if (number != _fetch) yield break;

            if (task.IsCompletedSuccessfully && task.Result is { } lobbies) {
                found.AddRange(lobbies);
            } else if (MmsClient.LastMatchmakingError == MatchmakingError.UpdateRequired) {
                Matchmaking = MatchmakingState.Outdated;
            } else {
                failed = true;
            }
        }

        Logger.Info($"ConnectInterface: Displaying {found.Count} public lobbies");
        if (failed && found.Count == 0) {
            ShowError(ErrorFetchLobbies);
            yield break;
        }

        _lobbies = found;
        if (found.Count > 0) ShowStatus(found.Count == 1
            ? Texts.Get("connecting.found_one_lobby", ("count", found.Count))
            : Texts.Get("connecting.found_lobbies", ("count", found.Count)));
        else _menu.Clear();
    }

    #endregion

    #region Steam

    /// <summary>
    /// Creates a Steam lobby with the specified configuration.
    /// Called from the Steam config panel's Create callback.
    /// </summary>
    private void CreateSteamLobbyWithConfig(LobbyVisibility visibility) {
        if (!ValidateUsername(out var username)) {
            return;
        }

        ShowStatus(Texts.Get("connecting.creating_steam_lobby"));
        Logger.Info($"Steam lobby requested: ({visibility})");

        // Convert visibility to Steam lobby type
        var steamLobbyType = visibility switch {
            LobbyVisibility.Public => ELobbyType.k_ELobbyTypePublic,
            LobbyVisibility.FriendsOnly => ELobbyType.k_ELobbyTypeFriendsOnly,
            LobbyVisibility.Private => ELobbyType.k_ELobbyTypePrivate,
            _ => ELobbyType.k_ELobbyTypeFriendsOnly
        };

        // Capture visibility for callback closure
        var isPublic = visibility == LobbyVisibility.Public;

        SteamManager.LobbyCreatedEvent += OnLobbyCreatedCallback;
        SteamManager.LobbyCreateFailedEvent += OnLobbyFailedCallback;

        // Create native Steam lobby (uses Steam's default max = 250)
        SteamManager.CreateLobby(username, lobbyType: steamLobbyType);
        return;

        // Subscribe to lobby created event (one-time)
        void OnLobbyCreatedCallback(CSteamID steamLobbyId, string _) {
            // Unsubscribe immediately
            SteamManager.LobbyCreatedEvent -= OnLobbyCreatedCallback;
            SteamManager.LobbyCreateFailedEvent -= OnLobbyFailedCallback;

            if (!_menu.IsOpen) {
                SteamManager.LeaveLobby();
                return;
            }

            _pendingHostedSteamLobbyId = steamLobbyId.m_SteamID.ToString();
            _pendingHostedSteamLobbyIsPublic = isPublic;

            ShowStatus(Texts.Get("connecting.steam_lobby_starting"));
            StartHostButtonPressed?.Invoke("0.0.0.0", 0, username, TransportType.Steam, null);
        }

        // Without this the next attempt would start to host twice
        void OnLobbyFailedCallback() {
            SteamManager.LobbyCreatedEvent -= OnLobbyCreatedCallback;
            SteamManager.LobbyCreateFailedEvent -= OnLobbyFailedCallback;
            ShowError(ErrorCreateSteamLobby);
        }
    }

    /// <summary>
    /// Finalizes a hosted Steam lobby after the local host has fully connected.
    /// Public lobbies are registered with MMS only after the Steam P2P server is actually live.
    /// </summary>
    private IEnumerator FinalizeHostedSteamLobbyCoroutine(string steamLobbyId, bool isPublic) {
        if (isPublic && LobbyService) {
            var task = MmsClient.RegisterSteamLobbyAsync(
                steamLobbyId,
                isPublic: true,
                gameVersion: Application.version
            );

            yield return new WaitUntil(() => task.IsCompleted);

            if (!task.IsCompletedSuccessfully || task.Result == null) {
                ShowStatus(Texts.Get("connecting.steam_lobby_no_listing"));
            } else {
                ShowStatus(Texts.Get("connecting.steam_lobby_created"));
            }
        } else {
            ShowStatus(Texts.Get("connecting.steam_lobby_created"));
        }

        SteamManager.SetLobbyReady(true);
    }

    /// <summary>
    /// Called when the list of available Steam lobbies is received.
    /// Auto-joins the first lobby if any are found.
    /// </summary>
    /// <param name="lobbyIds">Array of Steam lobby IDs found in the search.</param>
    private void OnLobbyListReceived(CSteamID[] lobbyIds) {
        if (lobbyIds.Length == 0) {
            ShowStatus(Texts.Get("connecting.no_lobbies_found"));
            return;
        }

        Logger.Info($"Found {lobbyIds.Length} lobbies. Auto-joining first one.");
        ShowStatus(Texts.Get("connecting.lobbies_found_joining", ("count", lobbyIds.Length)));

        SteamManager.JoinLobby(lobbyIds[0]);
    }

    /// <summary>
    /// Called when successfully joined a Steam lobby.
    /// Initiates connection to the lobby host via Steam P2P.
    /// </summary>
    /// <param name="lobbyId">The Steam ID of the joined lobby.</param>
    private void OnLobbyJoined(CSteamID lobbyId) {
        Logger.Info($"Joined lobby: {lobbyId}");
        ShowStatus(Texts.Get("connecting.joined_lobby"));

        var hostId = SteamManager.GetLobbyOwner(lobbyId);

        if (!ValidateUsername(out var username)) {
            return;
        }

        // Connect using Steam ID as address with Steam transport
        ConnectButtonPressed?.Invoke(hostId.ToString(), 0, username, TransportType.Steam, null);
    }

    /// <summary>
    /// Handles connection to a Steam lobby.
    /// </summary>
    private void ConnectToSteamLobby(string connectionData) {
        if (!SteamManager.IsInitialized) {
            _connecting = false;
            ShowError(ErrorSteamUnavailable);
            return;
        }

        if (!ulong.TryParse(connectionData, out var steamLobbyId)) {
            _connecting = false;
            ShowError(ErrorSteamLobby);
            Logger.Warn($"ConnectInterface: MMS returned invalid Steam lobby ID '{connectionData}'");
            return;
        }

        ShowStatus(Texts.Get("connecting.joining_steam_lobby"));
        SteamManager.JoinLobby(new CSteamID(steamLobbyId));
    }

    #endregion

    #region Connection Event Callbacks

    /// <summary>
    /// Called when the client successfully establishes a connection to the server.
    /// Resets UI state and displays success message.
    /// </summary>
    public void OnSuccessfulConnect() {
        if (SteamManager.IsHostingLobby && _pendingHostedSteamLobbyId != null) {
            var steamLobbyId = _pendingHostedSteamLobbyId;
            var isPublic = _pendingHostedSteamLobbyIsPublic;

            _pendingHostedSteamLobbyId = null;
            _pendingHostedSteamLobbyIsPublic = false;

            MonoBehaviourUtil.Instance.StartCoroutine(FinalizeHostedSteamLobbyCoroutine(steamLobbyId, isPublic));
        }

        ShowStatus(MsgConnected);
        _connecting = false;
    }

    /// <summary>
    /// Called when the client disconnects from the server.
    /// Resets the connection UI to allow reconnection.
    /// </summary>
    public void OnClientDisconnect() {
        _connecting = false;
    }

    /// <summary>
    /// Called when a connect or host attempt was refused before connecting (e.g. because the multiplayer save
    /// folder could not be activated). Resets the connection buttons and shows the message.
    /// </summary>
    /// <param name="message">The message to show.</param>
    public void OnConnectRefused(string message) {
        _connecting = false;
        _pendingHolePunchRetryLobbyId = null;
        ShowError(message);
    }

    /// <summary>
    /// The lobby that was created for hosting is not going to be used.
    /// </summary>
    public void AbortHostedLobby() {
        _pendingHostedSteamLobbyId = null;
        _pendingHostedSteamLobbyIsPublic = false;

        CleanupHolePunchSocket(HolePunchEncryptedTransportServer.PreBoundSocket);
        HolePunchEncryptedTransportServer.PreBoundSocket = null;
        MmsClient.CloseLobby();
    }

    /// <summary>
    /// Called when a connection attempt fails.
    /// Displays an appropriate error message based on the failure reason.
    /// </summary>
    /// <param name="result">Details about why the connection failed.</param>
    /// <param name="fallbackAddress">Optional fallback address (IP:Port) to attempt on failure.</param>
    public void OnFailedConnect(ConnectionFailedResult result, string? fallbackAddress = null) {
        // If we have a fallback connection to try, we do so now
        if (!string.IsNullOrEmpty(fallbackAddress) &&
            TryParseConnectionData(fallbackAddress, out var address, out var port)) {
            ShowStatus(Texts.Get("connecting.retry_public"));
            Logger.Info($"ConnectInterface: LAN connection failed, retrying Public at {address}:{port}");

            // Trigger the fallback connection using the current username input
            var username = _usernameInput.GetInput();
            ConnectButtonPressed?.Invoke(address, port, username, TransportType.HolePunch, null);
            return;
        }

        // If this was a timeout and we have a pending retry, consume it and re-run the full connect flow.
        if (_pendingHolePunchRetryLobbyId != null && result.Reason == ConnectionFailedReason.TimedOut) {
            var lobbyIdToRetry = _pendingHolePunchRetryLobbyId;
            _pendingHolePunchRetryLobbyId = null;

            if (ValidateUsername(out var username)) {
                Logger.Info(
                    $"ConnectInterface: Connection timed out. Retrying full join flow for lobby {lobbyIdToRetry} once."
                );
                _connecting = true;
                ShowStatus(Texts.Get("connecting.retry_timeout"));
                MonoBehaviourUtil.Instance.StartCoroutine(JoinLobbyCoroutine(lobbyIdToRetry, username));
                return;
            }
        }

        _connecting = false;
        _pendingHolePunchRetryLobbyId = null;

        var message = GetFailureMessage(result);
        ShowError(message);
    }

    #endregion

    #region Helper Methods

    /// <summary>
    /// Converts a connection failure result into a user-friendly error message.
    /// </summary>
    /// <param name="result">The connection failure details.</param>
    /// <returns>A formatted error message string.</returns>
    private static string GetFailureMessage(ConnectionFailedResult result) {
        return result.Reason switch {
            ConnectionFailedReason.InvalidAddons => ErrorInvalidAddons,
            ConnectionFailedReason.SocketException => ErrorUnreachable,
            ConnectionFailedReason.IOException => ErrorInternal,
            ConnectionFailedReason.TimedOut => ErrorTimeout,
            ConnectionFailedReason.InvalidVersion =>
                Texts.Get("errors.connect.version_mismatch", ("serverVersion", ((ConnectionVersionMismatchResult) result).ServerVersion), ("yourVersion", VersionInfo.Current)),
            ConnectionFailedReason.UsernameTaken => Texts.Get("errors.connect.username_taken"),
            ConnectionFailedReason.Other =>
                Texts.Get("errors.connect.other", ("reason", ((ConnectionFailedMessageResult) result).Message)),
            _ => ErrorUnknown
        };
    }

    /// <summary>
    /// Creates and configures a UDP socket for hole-punching.
    /// </summary>
    private static Socket CreateHolePunchSocket(string? bindIpAddress) {
        var socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp
        );

        var bindAddress = NetworkingUtil.ResolveBindAddress(bindIpAddress);

        try {
            socket.Bind(new IPEndPoint(bindAddress, 26960));
        } catch (SocketException) {
            socket.Bind(new IPEndPoint(bindAddress, 0));
        }

        return socket;
    }

    /// <summary>
    /// Gets the local port from a bound socket.
    /// </summary>
    private static int GetSocketPort(Socket socket) {
        return ((IPEndPoint) socket.LocalEndPoint!).Port;
    }

    /// <summary>
    /// Handles connection to a matchmaking lobby with LAN/public fallback.
    /// </summary>
    private void ConnectToMatchmakingLobby(
        string connectionData,
        string? lanConnectionData,
        bool preferLanFastPath,
        string username,
        Socket? holePunchSocket
    ) {
        var connectionInfo = DetermineConnectionInfo(connectionData, lanConnectionData, preferLanFastPath);

        if (connectionInfo == null) {
            _connecting = false;
            ShowError(ErrorConnectionData);
            CleanupHolePunchSocket(holePunchSocket);
            return;
        }

        ShowStatus(connectionInfo.Value.FeedbackMessage);

        // Pass the pre-bound socket to the transport layer before connecting
        HolePunchEncryptedTransport.HolePunchSocket = holePunchSocket;

        ConnectButtonPressed?.Invoke(
            connectionInfo.Value.PrimaryIp,
            connectionInfo.Value.PrimaryPort,
            username,
            TransportType.HolePunch,
            connectionInfo.Value.FallbackAddress
        );
    }

    /// <summary>
    /// Determines the optimal connection strategy (LAN first, then public).
    /// </summary>
    private static ConnectionInfo? DetermineConnectionInfo(
        string publicConnectionData,
        string? lanConnectionData,
        bool preferLanFastPath
    ) {
        // Public connection is required in all cases
        if (!TryParseConnectionData(publicConnectionData, out var publicIp, out var publicPort))
            return null;

        // Prefer LAN if available, using public as the fallback relay
        if (!preferLanFastPath || string.IsNullOrEmpty(lanConnectionData) ||
            !TryParseConnectionData(lanConnectionData, out var lanIp, out var lanPort)) {
            return new ConnectionInfo(publicIp, publicPort, null, Texts.Get("connecting.connecting_to", ("publicIp", publicIp), ("publicPort", publicPort)));
        }

        // If the LAN endpoint resolves to one of this machine's own IPv4 addresses,
        // the client and host are running on the same device. In that case, prefer
        // loopback instead of connecting back through the LAN adapter, since some
        // network setups handle that path inconsistently.
        // The public endpoint is still kept as the fallback if the local attempt fails.
        return NetworkingUtil.IsLocalInterfaceIpv4(lanIp)
            ? new ConnectionInfo("127.0.0.1", lanPort, $"{publicIp}:{publicPort}", Texts.Get("connecting.connecting_local", ("lanPort", lanPort)))
            : new ConnectionInfo(lanIp, lanPort, $"{publicIp}:{publicPort}", Texts.Get("connecting.connecting_lan", ("lanIp", lanIp), ("lanPort", lanPort)));
    }

    /// <summary>
    /// Parses connection data in format "IP:Port".
    /// </summary>
    private static bool TryParseConnectionData(string connectionData, out string ip, out int port) {
        ip = string.Empty;
        port = 0;

        var parts = connectionData.Split(':');
        if (parts.Length != 2)
            return false;

        ip = parts[0];
        return int.TryParse(parts[1], out port);
    }

    /// <summary>
    /// Safely disposes the hole-punch socket.
    /// </summary>
    private static void CleanupHolePunchSocket(Socket? socket) {
        if (socket == null) {
            return;
        }

        socket.Dispose();
        HolePunchEncryptedTransport.HolePunchSocket = null;
    }

    #endregion
}
