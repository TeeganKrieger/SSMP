// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-12-27: the toll of a bell shrine is heard everywhere
// 2026-12-29: catch-up of players and admin commands on their own values
// 2026-12-27: the room sync tells who has a hidden Hornet
// 2026-12-27: no chat lines for the ways out and in of a Manhunt match
// 2026-11-15 to 2026-12-04: Enabled entity and save sync; a stopped player sends its position once more
// 2026-12-18 to 2026-12-20: Added difficulty, health scaling, teleport, /return, boss rewards and commands
// 2026-12-19 to 2026-12-25: Session end finalizes saves on disconnect, quit and timeout; reasons are shown
// 2026-12-19 to 2026-12-23: Scene host demotion and epochs, early entity data, late snapshots, semi reset, death
// 2026-12-21 to 2026-12-23: Wired in arena, room, boss fight, ending, history and title card sync
// 2026-12-24: Worlds: joining, hosts too, picks a server character; added shared quests and settings menu link
// 2026-12-24 to 2026-12-25: Map whereabouts, web page face pictures, arena door checks, session state flag
// 2026-12-25: Character difficulty of worlds and the client side of Steel Soul runs
// 2026-12-25: Manhunt matches on the players' side, joining again through the menu
// 2026-12-25: Wired in spectating anywhere in the world; nothing of a watched room is sent
// 2026-12-27: Gauntlets count as boss fights for the status report
// 2026-12-25: The pause menu gets what a dead player can do
// 2026-12-25: The debug command tries out the looks of carried cocoons
// 2026-12-26: The debug command no longer gets what tried out looks; watching needs no gamemode
// 2026-12-26: the own name is given to the run, for the label over the own body
// 2026-12-27: Who watches in a boss fight gets the watched player's masks and silk
// 2026-12-27: Others can be shown see-through in boss fights; Tab changes inventory panes
// 2026-12-27: /unstick gets the return manager
// 2026-12-27: Shared traps setting handed to the room sync
// 2026-12-27: Chat news
// 2026-12-27: The boss starter guard learns whether a boss fight runs
// 2026-12-27: /door and /flags for admins
// 2026-12-27: The own settings can be changed while connected, and a player can take another name
// 2026-12-29: A room left by a ride is left too (no name of the old scene); logs an entry that ends in water
// 2026-12-29: The texts that players read come from texts.json
// 2026-12-29: Tells which add-ons were refused

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using GlobalEnums;
using Steamworks;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.BossJoin;
using SSMP.Animation;
using SSMP.Api.Addon;
using SSMP.Api.Client;
using SSMP.Api.Server;
using SSMP.Eventing;
using SSMP.Fsm;
using SSMP.Game.Client.Difficulty;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Hunt;
using SSMP.Game.Client.Save;
using SSMP.Game.Client.World;
using SSMP.Game.Client.Reward;
using SSMP.Game.Client.Teleport;
using SSMP.Game.Command.Client;
using SSMP.Game.Server;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Internals;
using SSMP.Logging;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Transport.Common;
using SSMP.Networking.Transport.HolePunch;
using SSMP.Networking.Transport.SteamP2P;
using SSMP.Networking.Transport.UDP;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Math_Vector2 = SSMP.Math.Vector2;
using Object = UnityEngine.Object;
using Vector2 = SSMP.Math.Vector2;

namespace SSMP.Game.Client;

/// <summary>
/// Class that manages the client state (similar to ServerManager).
/// </summary>
internal partial class ClientManager : IClientManager {
    #region Internal client manager variables and properties

    /// <summary>
    /// The net client instance.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The packet manager instance for registering packet handler when we connect to a server.
    /// </summary>
    private readonly PacketManager _packetManager;

    /// <summary>
    /// The UI manager instance.
    /// </summary>
    private readonly UiManager _uiManager;

    /// <summary>
    /// The current server settings.
    /// </summary>
    private readonly ServerSettings _serverSettings;

    /// <summary>The client's side of the server settings menu.</summary>
    private readonly ServerSettingsLink _settingsLink;

    /// <summary>The player's own settings while connected.</summary>
    private OwnSettingsLink _ownSettings = null!;

    /// <summary>
    /// The loaded mod settings.
    /// </summary>
    private readonly ModSettings _modSettings;

    /// <summary>
    /// The player manager instance.
    /// </summary>
    private readonly PlayerManager _playerManager;

    /// <summary>
    /// The animation manager instance.
    /// </summary>
    private readonly AnimationManager _animationManager;

    /// <summary>
    /// The map manager instance.
    /// </summary>
    private readonly MapManager _mapManager;

    /// <summary>
    /// Tells the server where on the map the local player is.
    /// </summary>
    private readonly WhereaboutsReporter _whereaboutsReporter;

    /// <summary>
    /// The entity manager instance.
    /// </summary>
    private readonly EntityManager _entityManager;

    /// <summary>
    /// The save manager instance.
    /// </summary>
    private readonly SaveManager _saveManager;

    /// <summary>
    /// The pause manager instance.
    /// </summary>
    private readonly PauseManager _pauseManager;

    /// <summary>
    /// Diagnostics for respawns after the local hero's death.
    /// </summary>
    private readonly DeathWatchdog _deathWatchdog = new();

    /// <summary>Fades in again when a playing player is left with a black screen.</summary>
    private readonly BlackScreenWatch _blackScreenWatch;

    /// <summary>
    /// The game patcher instance.
    /// </summary>
    private readonly GamePatcher _gamePatcher;

    /// <summary>
    /// The FSM patcher instance.
    /// </summary>
    private readonly FsmPatcher _fsmPatcher;

    /// <summary>
    /// The client addon manager instance.
    /// </summary>
    private readonly ClientAddonManager _addonManager;

    /// <summary>
    /// The client difficulty (assist) manager instance.
    /// </summary>
    private readonly ClientDifficultyManager _difficultyManager;

    /// <summary>
    /// The client teleport manager instance.
    /// </summary>
    private readonly ClientTeleportManager _teleportManager;

    /// <summary>
    /// Syncs the boss title card.
    /// </summary>
    private readonly SceneEffectSync _sceneEffectSync;

    /// <summary>
    /// Synchronisation of the arenas (battle scenes and their gates).
    /// </summary>
    private readonly ArenaSync _arenaSync;
    private readonly Room.RoomSync _roomSync;

    /// <summary>The end of the Lost Lace fight, watched and finished together.</summary>
    private readonly Ending.EndingSync _endingSync;

    /// <summary>
    /// The boss fight death modes.
    /// </summary>
    private readonly BossDeathManager _bossDeathManager;

    /// <summary>Watching living players anywhere in the world.</summary>
    private readonly Spectate.WorldSpectator _worldSpectator;

    /// <summary>
    /// Joining a running boss fight.
    /// </summary>
    private readonly BossJoinManager _bossJoinManager;

    /// <summary>
    /// Sends the player back to the bench (<c>/return</c>).
    /// </summary>
    private ClientReturnManager? _returnManager;

    /// <summary>The players' part of a Manhunt match.</summary>
    private readonly HuntManager _huntManager;

    /// <summary>The client side of a Steel Soul run.</summary>
    private readonly Run.RunManager _runManager;

    /// <summary>
    /// Shares direct boss rewards (docs/design/boss-rewards.md).
    /// </summary>
    private readonly BossRewardManager _bossRewardManager;

    /// <summary>The History page of the inventory.</summary>
    private readonly History.HistoryManager _history;

    /// <summary>The news in the chat.</summary>
    private readonly History.ChatNews _chatNews;

    /// <summary>The toll of a bell shrine.</summary>
    private readonly World.BellToll _bellToll;

    /// <summary>The quests that belong to the world.</summary>
    private readonly Quest.QuestSync _questSync;

    /// <summary>Guards the room objects that start a boss fight.</summary>
    private readonly BossDeath.BossStarterGuard _bossStarterGuard;
    private readonly BossDeath.IntroTalkSync _introTalkSync;

    /// <summary>
    /// The enemy health scaler instance.
    /// </summary>
    private readonly EnemyHealthScaler _enemyHealthScaler;

    /// <summary>
    /// Periodic logger of the client-side <c>net_stats</c> test event, also used by <c>/netstats</c>.
    /// </summary>
    private readonly NetStatsReporter _netStatsReporter;

    /// <summary>
    /// The client command manager instance.
    /// </summary>
    private readonly ClientCommandManager _commandManager;

    /// <summary>
    /// Dictionary containing a mapping from user IDs to the client player data.
    /// </summary>
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;

    /// <summary>
    /// Whether we are automatically connected to an in-game hosted server.
    /// This is used to determine whether to apply save data from the server to the client and warp them to a bench.
    /// </summary>
    private bool _autoConnect;

    /// <summary>
    /// Stores the fallback address (IP:Port) of the last connection attempt for automatic retries.
    /// </summary>
    private string? _lastFallbackAddress;

    /// <summary>
    /// The username that was last used to connect with.
    /// </summary>
    private string? _username;

    /// <summary>
    /// Keeps track of the last updated location of the local player object.
    /// </summary>
    private Vector3 _lastPosition;

    /// <summary>
    /// Whether the position was sent once more after the local player stopped moving.
    /// </summary>
    private bool _stopPositionSent = true;

    /// <summary>
    /// Stopwatch to keep track of the last time that the position of the local player object was updated.
    /// Used to throttle position updates to 60 Hz maximum to avoid having to update the packet every frame.
    /// </summary>
    private readonly Stopwatch _lastPositionStopwatch;

    /// <summary>
    /// Keeps track of the last updated scale of the local player object.
    /// </summary>
    private Vector3 _lastScale;

    /// <summary>
    /// The last scene that the player was in, to check whether we should be sending that we left a certain scene.
    /// </summary>
    private string? _lastScene;

    /// <summary>
    /// Whether full synchronisation is enabled for the server we are connected to.
    /// </summary>
    private bool _fullSynchronisation;

    /// <summary>
    /// Whether we have already determined whether we are scene host or not for the entity system.
    /// </summary>
    private bool _sceneHostDetermined;

    /// <summary>
    /// Entity data that arrived before the scene host was determined.
    /// </summary>
    private readonly Entity.EarlyEntityData _earlyEntityData = new();

    #endregion

    #region IClientManager properties

    /// <inheritdoc />
    public IPlayerManager PlayerManager => _playerManager;

    /// <inheritdoc />
    public IMapManager MapManager => _mapManager;

    /// <inheritdoc />
    public IServerSettings ServerSettings => _serverSettings;

    /// <inheritdoc />
    public IModSettings ModSettings => _modSettings;

    /// <inheritdoc />
    public string Username => !_netClient.IsConnected
        ? throw new Exception("Client is not connected, username is undefined")
        : _username!;

    /// <inheritdoc />
    public IReadOnlyCollection<IClientPlayer> Players => _playerData.Values;

    /// <inheritdoc />
    public event Action? ConnectEvent;

    /// <inheritdoc />
    public event Action? DisconnectEvent;

    /// <inheritdoc />
    public event Action<IClientPlayer>? PlayerConnectEvent;

    /// <inheritdoc />
    public event Action<IClientPlayer>? PlayerDisconnectEvent;

    /// <inheritdoc />
    public event Action<IClientPlayer>? PlayerEnterSceneEvent;

    /// <inheritdoc />
    public event Action<IClientPlayer>? PlayerLeaveSceneEvent;

    /// <inheritdoc />
    public Team Team => _playerManager.LocalPlayerTeam;

    #endregion

    public ClientManager(
        NetClient netClient,
        PacketManager packetManager,
        UiManager uiManager,
        ServerSettings serverSettings,
        ModSettings modSettings
    ) {
        _netClient = netClient;
        _packetManager = packetManager;
        _uiManager = uiManager;
        _serverSettings = serverSettings;
        _settingsLink = new ServerSettingsLink(netClient, serverSettings);
        _modSettings = modSettings;

        _playerData = new Dictionary<ushort, ClientPlayerData>();

        _playerManager = new PlayerManager(serverSettings, netClient, _playerData);
        _animationManager = new AnimationManager(netClient, _playerManager, serverSettings, _playerData);
        _mapManager = new MapManager(netClient, serverSettings);
        _whereaboutsReporter = new WhereaboutsReporter(netClient);

        _entityManager = new EntityManager(netClient);
        Entity.EntitySpawner.GenericSpawnEnabled = () => modSettings.GenericEntitySpawn;
        Entity.EntityManager.SuppressClientSummons = () => modSettings.SuppressClientSummons;

        _saveManager = new SaveManager(netClient, _entityManager);

        _pauseManager = new PauseManager(netClient);
        _gamePatcher = new GamePatcher(netClient, _entityManager);
        GamePatcher.ConfigureAggro(serverSettings, () => _username);
        _fsmPatcher = new FsmPatcher();
        _difficultyManager = new ClientDifficultyManager(() => _username, modSettings, netClient);
        _teleportManager = new ClientTeleportManager(netClient, _entityManager, _playerData, () => _fullSynchronisation);
        _sceneEffectSync = new SceneEffectSync(netClient, _entityManager);
        PlayerEnterSceneEvent += _ => _sceneEffectSync.OnPlayerEnterScene();
        _blackScreenWatch = new BlackScreenWatch(netClient);
        _arenaSync = new ArenaSync(netClient, _entityManager, () => _playerData.Values.Any(p => p.IsInLocalScene));
        _sceneEffectSync.RoomAdminAsked += new Room.RoomAdminTools(_arenaSync, _entityManager, _saveManager).OnRequest;
        // Gauntlets count as boss fights
        _teleportManager.GauntletRuns = () => _arenaSync.GauntletRuns;
        _roomSync = new Room.RoomSync(
            netClient, _entityManager, () => _playerData.Values.Any(p => p.IsInLocalScene),
            () => _playerData.Values.Count(p => p.IsInLocalScene), () => _username ?? "",
            () => _serverSettings.SharedTraps
        );
        _roomSync.HeroHidden.OwnName = () => _username;
        _roomSync.HeroHidden.AvatarOf =
            name => _playerData.Values.FirstOrDefault(p => p.Username == name)?.PlayerObject;
        _roomSync.MayCloseGates = _arenaSync.MayCloseNow;
        _roomSync.MayCloseBattleDoors = _arenaSync.MayCloseBattleDoors;
        _bossStarterGuard = new BossDeath.BossStarterGuard(netClient, _entityManager, _arenaSync);
        _introTalkSync = new BossDeath.IntroTalkSync(
            netClient, _entityManager, _arenaSync, () => _playerData.Values.Count(p => p.IsInLocalScene),
            () => _bossJoinManager?.ReportOver()
        );
        _roomSync.TalkPulse = parts => {
            _introTalkSync.OnPulse(parts);
            _bossStarterGuard.OnPulse(parts);
        };
        _bossDeathManager = new BossDeathManager(
            netClient, _serverSettings, _playerData, _arenaSync, _teleportManager,
            () => _returnManager?.Execute(true, true)
        );
        _worldSpectator = new Spectate.WorldSpectator(
            netClient, _playerData, _teleportManager, _saveManager
        );
        _bossDeathManager.Display = _worldSpectator.Display;
        // Down in a fight, dead in a Steel Soul run or watching
        Func<bool> isOut = () =>
            _bossDeathManager.IsDown || _runManager?.IsOut == true || _huntManager?.IsOut == true ||
            _worldSpectator.IsActive;
        _arenaSync.LocalDown = isOut;
        InventoryTab.Create();
        OtherPlayersFade.Create(
            _playerData, () => _modSettings.BossFightOpacity, () => netClient.IsConnected && _bossDeathManager.InRealFight,
            () => _bossDeathManager.IsDown || _worldSpectator.IsActive,
            id => _bossDeathManager.MustBeSeen(id) || _worldSpectator.Target == id
        );
        _bossJoinManager = new BossJoinManager(
            netClient, _serverSettings, modSettings, _entityManager, _arenaSync, _teleportManager, _bossDeathManager
        );
        _sceneEffectSync.BossTitleShown += _bossJoinManager.OnBossTitle;
        _bossJoinManager.Joined += _sceneEffectSync.OnFightJoined;
        _roomSync.FightRunning = () => _bossJoinManager.IsFightRunning;
        _bossJoinManager.Joined += _introTalkSync.OnFightJoined;
        _bossStarterGuard.FightRunning = () => _bossJoinManager.IsFightRunning;
        _endingSync = new Ending.EndingSync(netClient, _playerData, () => _username ?? "");
        _roomSync.EndingMessage = _endingSync.OnMessage;
        _bossDeathManager.KeepSpectating = _endingSync.KeepsSpectators;
        _bossDeathManager.SpectateTarget = () => _endingSync.SpectateTarget;
        _bossDeathManager.HidesSpectateText = () => _endingSync.OnScreen;
        _saveManager.ActThreeArrived = _endingSync.OnActThreeArrived;
        // The history is made further down: only looked up when the news come
        _endingSync.ActThreeNews = players => _history.NoteActThree(players);
        Entity.Action.RoarStun.HasOthers =
            () => netClient.IsConnected && _playerData.Values.Any(p => p.IsInLocalScene);
        Entity.Action.RoarStun.IsAway = () => _teleportManager.IsTeleporting || BossDeath.BossDeathManager.IsHolding ||
                                              Spectate.WorldSpectator.IsSpectating || _runManager?.IsOut == true;
        _history = new History.HistoryManager(netClient);
        _chatNews = new History.ChatNews(netClient, modSettings);
        _history.Gained = _chatNews.Report;
        _bellToll = new World.BellToll(netClient);
        _chatNews.Rung = _bellToll.OnRung;
        _arenaSync.GauntletWon += subject => _chatNews.Report(Game.History.NewsKind.Gauntlet, subject);
        _bossRewardManager = new BossRewardManager(
            netClient, _entityManager, serverSettings, () => _username ?? ""
        ) {
            ChatNews = _chatNews,
            Granted = _chatNews.NoteGranted,
            WishCredited = _history.NoteCredited,
            InBossFight = () => _teleportManager.IsInBossFight,
            // Hunters get no boss rewards: what they get follows the runners
            OwnCharacter = () => _saveManager.HasSessionCharacter && !HuntLink.Current.IsHunter,
            IsDown = isOut
        };
        _bossRewardManager.DefeatedHere += _sceneEffectSync.OnBossFell;
        _saveManager.GrantMemoryRewards = _bossRewardManager.GrantMemoryRewards;
        _bossRewardManager.RewardWaitsAtHome = _saveManager.RewardWaitsAtHome;
        Reward.BindSequence.IsConnected = id => _playerData.ContainsKey(id);
        PlayerEnterSceneEvent += player => Reward.BindSequence.OnPlayerEnterScene(player.Id);
        PlayerLeaveSceneEvent += player => Reward.BindSequence.OnPlayerLeaveScene(player.Id);
        _enemyHealthScaler = new EnemyHealthScaler(_entityManager, serverSettings, _playerData);
        _netStatsReporter = new NetStatsReporter(
            _netClient,
            _entityManager,
            _playerData,
            () => _saveManager.IsHostingServer
        );

        _saveManager.IsDown = isOut;
        _saveManager.SendsNothing = () => HuntLink.Current.IsHunter;
        _questSync = new Quest.QuestSync(
            netClient, serverSettings, _saveManager, _history, isOut
        );
        _saveManager.OwnOpeningRuns = () => _endingSync.TakesPart && PlayerData.instance is { act3_wokeUp: false };
        _worldSession = new WorldSession(
            netClient, _saveManager, uiManager, modSettings, Disconnect, () => _endingSync.TakesPart,
            () => {
                _netClient.UpdateManager.AddPlayerSettingUpdate(
                    crestType: CrestTypeExt.TryFromInternal(PlayerData.instance.CurrentCrestID)
                );
                _runManager?.OnCharacterLoaded();
                _huntManager?.OnCharacterLoaded();
            }
        );

        _runManager = new Run.RunManager(netClient, _playerData, _saveManager, _worldSession, _bossDeathManager);
        _runManager.Spectator = _worldSpectator;
        _runManager.OwnName = () => _username ?? "";
        _worldSession.CharacterPicked += result => _difficultyManager.SetCharacterProfile(result.Difficulty, false);
        _worldSession.DifficultyChanged += profile => _difficultyManager.SetCharacterProfile(profile, true);

        _catchUp = new CatchUpApplier(netClient) {
            OwnCharacter = () => _saveManager.HasSessionCharacter && !HuntLink.Current.IsHunter,
            IsDown = isOut,
            Changed = line => {
                _bossRewardManager.Rebaseline();
                _history.Absorb(line);
            }
        };
        _worldSession.CatchUp = _catchUp.CatchUp;
        _worldSession.Personal = _catchUp.Handle;

        _huntManager = new HuntManager(
            netClient, _playerData, _worldSession, _bossDeathManager, _runManager, _worldSpectator,
            () => _username ?? "", () => MonoBehaviourUtil.Instance.StartCoroutine(RejoinThroughMenu())
        );

        _commandManager = new ClientCommandManager();
        var eventAggregator = new EventAggregator();

        var clientApi = new ClientApi(this, _commandManager, uiManager, netClient, eventAggregator);
        _addonManager = new ClientAddonManager(clientApi, _modSettings);

        _lastPositionStopwatch = new Stopwatch();
    }

    #region Internal client-manager methods

    /// <summary>
    /// Initialize the client manager by initializing other classes and setting, hooking, or otherwise handling things
    /// that only need to be done once.
    /// </summary>
    public void Initialize(ServerManager serverManager) {
        _playerManager.Initialize();
        _animationManager.Initialize(_serverSettings);
        _uiManager.ServerSettingsMenu.Source = _settingsLink;
        _ownSettings = new OwnSettingsLink(_modSettings, _netClient, () => _username, () => _endingSync.TakesPart);
        _uiManager.ServerSettingsMenu.Own = _ownSettings;
        _uiManager.ServerSettingsMenu.Run = (object) _runManager as Run.IRunMenu;
        _mapManager.Initialize();
        _whereaboutsReporter.Initialize();

        _entityManager.Initialize();
        _saveManager.Initialize();
        _worldSession.Initialize(serverManager);

        RegisterCommands();

        _addonManager.LoadAddons();
        AddonCheck.NoteNotLoaded(BepInEx.Bootstrap.Chainloader.DependencyErrors);
        if (AddonCheck.Refused.Count > 0) {
            _uiManager.ShowTitleNotice(
                Texts.Get("errors.addons.not_supported", ("addons", string.Join(", ", AddonCheck.Refused)))
            );
        }

        // Check if there is a valid authentication key and if not, generate a new one
        if (!AuthUtil.IsValidAuthKey(_modSettings.AuthKey)) {
            _modSettings.AuthKey = AuthUtil.GenerateAuthKey();
        }

        // Then authorize the key on the locally hosted server
        serverManager.AuthorizeKey(_modSettings.AuthKey!);

        SessionState.Connected = () => _netClient.IsConnected;

        // Register handlers for events from UI
        _uiManager.RequestClientConnectEvent +=
            (address, port, username, transportType, autoConnect, fallbackAddress) => {
                _lastJoin = (address, port, username, transportType, autoConnect, fallbackAddress);
                _autoConnect = autoConnect;
                Connect(address, port, username, transportType, fallbackAddress);
            };
        _uiManager.RequestClientDisconnectEvent += Disconnect;
        _uiManager.RequestServerStartHostEvent += (_, _, _, _, _) => { _saveManager.IsHostingServer = true; };
        _uiManager.RequestServerStopHostEvent += () => { _saveManager.IsHostingServer = false; };

        // Every way back to the menu goes through GameManager.ReturnToMainMenu, which resets the profile ID, so the
        // world must be finalized at its start
        EventHooks.GameManagerReturnToMainMenu += () => {
            if (_fullSynchronisation) {
                _saveManager.EndSession("menu_return");
            }
        };

        UiManager.ChatInputEvent += OnChatInput;

        _netClient.ConnectEvent += _ => _uiManager.OnSuccessfulConnect();
        _netClient.ConnectFailedEvent += OnConnectFailed;

        // Register client connect and timeout handler
        _netClient.ConnectEvent += OnClientConnect;
        _netClient.TimeoutEvent += OnTimeout;

        EventHooks.GameManagerQuitGame += () => { _modSettings.Save(); };
    }

    /// <summary>
    /// Register the hooks of the client manager and the internal instances.
    /// </summary>
    private void RegisterHooks() {
        // Have internal components register their hooks
        _playerManager.RegisterHooks();
        _animationManager.RegisterHooks();
        _mapManager.RegisterHooks();
        _whereaboutsReporter.RegisterHooks();
        _pauseManager.RegisterHooks();
        _deathWatchdog.RegisterHooks();
        _blackScreenWatch.RegisterHooks();
        _netStatsReporter.RegisterHooks();
        _gamePatcher.RegisterHooks();
        _fsmPatcher.RegisterHooks();
        _difficultyManager.RegisterHooks(_fullSynchronisation);
        _teleportManager.RegisterHooks();
        _sceneEffectSync.RegisterHooks();

        if (_fullSynchronisation) {
            _entityManager.RegisterHooks();
            _saveManager.RegisterHooks();
            _bossRewardManager.RegisterHooks();
            _catchUp.RegisterHooks();
            _history.Connect();
            _bellToll.RegisterHooks();
            _questSync.RegisterHooks();
            _arenaSync.RegisterHooks();
            _roomSync.RegisterHooks();
            _endingSync.RegisterHooks();
            _bossStarterGuard.RegisterHooks();
            _introTalkSync.RegisterHooks();
            Entity.Action.RoarStun.RegisterHooks();
            _bossDeathManager.RegisterHooks();
            _runManager.RegisterHooks();
            // After both: it stands before them at a death
            _huntManager.RegisterHooks();
            _bossJoinManager.RegisterHooks();
            _enemyHealthScaler.RegisterHooks();
        }

        // Register handlers for various things
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnSceneChange;
        CustomHooks.HeroControllerStartAction += OnHeroControllerStart;

        EventHooks.HeroControllerUpdate += OnHeroControllerUpdate;

        CustomHooks.AfterEnterSceneHeroTransformed += OnEnterScene;

        EventHooks.ToolItemManagerSetEquippedCrest += OnSetEquippedCrest;
    }

    /// <summary>
    /// Deregister the hooks of the client manager and the internal instances.
    /// </summary>
    private void DeregisterHooks() {
        // Have internal components deregister their hooks
        _playerManager.DeregisterHooks();
        _animationManager.DeregisterHooks();
        _mapManager.DeregisterHooks();
        _whereaboutsReporter.DeregisterHooks();
        _pauseManager.DeregisterHooks();
        _deathWatchdog.DeregisterHooks();
        _blackScreenWatch.DeregisterHooks();
        _netStatsReporter.DeregisterHooks();
        _gamePatcher.DeregisterHooks();
        _fsmPatcher.DeregisterHooks();
        _difficultyManager.DeregisterHooks();
        _teleportManager.DeregisterHooks();
        _sceneEffectSync.DeregisterHooks();

        if (_fullSynchronisation) {
            _entityManager.DeregisterHooks();
            _saveManager.DeregisterHooks();
            _bossRewardManager.DeregisterHooks();
            _catchUp.DeregisterHooks();
            _history.Disconnect();
            _chatNews.Reset();
            _bellToll.DeregisterHooks();
            _questSync.DeregisterHooks();
            _arenaSync.DeregisterHooks();
            _roomSync.DeregisterHooks();
            _endingSync.DeregisterHooks();
            _bossStarterGuard.DeregisterHooks();
            _introTalkSync.DeregisterHooks();
            Entity.Action.RoarStun.DeregisterHooks();
            _huntManager.DeregisterHooks();
            _bossDeathManager.DeregisterHooks();
            // After the death modes: it leaves a guard in the place they had for deaths
            _runManager.DeregisterHooks();
            _bossJoinManager.DeregisterHooks();
            _enemyHealthScaler.DeregisterHooks();
        }

        // Deregister handlers for various things
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnSceneChange;
        CustomHooks.HeroControllerStartAction -= OnHeroControllerStart;

        EventHooks.HeroControllerUpdate -= OnHeroControllerUpdate;

        CustomHooks.AfterEnterSceneHeroTransformed -= OnEnterScene;

        EventHooks.ToolItemManagerSetEquippedCrest -= OnSetEquippedCrest;

        // Deregister application quit handler
        // ModHooks.ApplicationQuitHook -= OnApplicationQuit;
    }

    private readonly CatchUpApplier _catchUp;

    /// <summary>Worlds and characters: picking, loading, uploading, the import into single player.</summary>
    private readonly WorldSession _worldSession;

    /// <summary>
    /// Register the default client commands.
    /// </summary>
    private void RegisterCommands() {
        _commandManager.RegisterCommand(new AddonCommand(_addonManager, _netClient));
        _commandManager.RegisterCommand(
            new DebugCommand(
                variant => _bossDeathManager.ShowDemo(variant)
            )
        );
        _commandManager.RegisterCommand(new InviteCommand());
        _commandManager.RegisterCommand(new EnemyHealthCommand(_enemyHealthScaler.ReportState));
        _commandManager.RegisterCommand(new DifficultyCommand(
            _modSettings, SendChatToServer,
            () => _netClient.IsConnected && _fullSynchronisation ? _username : null
        ));
        _commandManager.RegisterCommand(new MultiplayerSavesCommand());
        _commandManager.RegisterCommand(new SsmpInfoCommand(_modSettings));
        _commandManager.RegisterCommand(new JoinSlotCommand(_modSettings));
        _returnManager = new ClientReturnManager(
            _serverSettings,
            // The host has no exception in a gamemode with rules
            () => _saveManager.IsHostingServer && _worldSession.Gamemode == Game.World.Gamemode.Standard,
            () => _teleportManager.IsInBossFight
        ) {
            ReleaseHeldRespawn = () => _bossDeathManager.TryRelease("return_command"),
            RunForbids = () => HuntLink.Current.InMatch ? Texts.Get("errors.session.not_during_match") : _runManager.NoReturn()
        };
        _commandManager.RegisterCommand(new ReturnCommand(_returnManager));
        _commandManager.RegisterCommand(new UnstickCommand(_returnManager));
        _commandManager.RegisterCommand(new NetStatsCommand(_netStatsReporter.Report));
    }

    /// <summary>
    /// Register the packet handlers.
    /// </summary>
    private void RegisterPacketHandlers() {
        _packetManager.RegisterClientUpdatePacketHandler<ServerClientDisconnect>(
            ClientUpdatePacketId.ServerClientDisconnect,
            OnDisconnect
        );
        _packetManager.RegisterClientUpdatePacketHandler<PlayerConnect>(
            ClientUpdatePacketId.PlayerConnect,
            OnPlayerConnect
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerDisconnect>(
            ClientUpdatePacketId.PlayerDisconnect,
            OnPlayerDisconnect
        );
        _packetManager.RegisterClientUpdatePacketHandler<GenericClientData>(
            ClientUpdatePacketId.PlayerDeath,
            OnPlayerDeath
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerEnterScene>(
            ClientUpdatePacketId.PlayerEnterScene,
            OnPlayerEnterScene
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerAlreadyInScene>(
            ClientUpdatePacketId.PlayerAlreadyInScene,
            OnPlayerAlreadyInScene
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerLeaveScene>(
            ClientUpdatePacketId.PlayerLeaveScene,
            OnPlayerLeaveScene
        );
        _packetManager.RegisterClientUpdatePacketHandler<PlayerUpdate>(
            ClientUpdatePacketId.PlayerUpdate,
            OnPlayerUpdate
        );
        _packetManager.RegisterClientUpdatePacketHandler<PlayerMapUpdate>(
            ClientUpdatePacketId.PlayerMapUpdate,
            OnPlayerMapUpdate
        );
        _packetManager.RegisterClientUpdatePacketHandler<ServerSettingsUpdate>(
            ClientUpdatePacketId.ServerSettingsUpdated,
            OnServerSettingsUpdated
        );
        _packetManager.RegisterClientUpdatePacketHandler<PictureRequest>(
            ClientUpdatePacketId.PictureRequest,
            request => HornetFace.Answer(_netClient, request)
        );
        _packetManager.RegisterClientUpdatePacketHandler<SettingsAccessData>(
            ClientUpdatePacketId.SettingsAccess,
            _settingsLink.OnAccess
        );
        _packetManager.RegisterClientUpdatePacketHandler<ChatMessage>(
            ClientUpdatePacketId.ChatMessage,
            OnChatMessage
        );
        _packetManager.RegisterClientUpdatePacketHandler<ClientPlayerSettingUpdate>(
            ClientUpdatePacketId.PlayerSetting,
            OnPlayerSettingUpdate
        );
        _teleportManager.RegisterPacketHandlers(_packetManager);
        _worldSpectator.RegisterPacketHandlers(_packetManager);
        _sceneEffectSync.RegisterPacketHandlers(_packetManager);

        // Register packet handlers related to full synchronisation
        if (_fullSynchronisation) {
            _packetManager.RegisterClientUpdatePacketHandler<EntitySpawn>(
                ClientUpdatePacketId.EntitySpawn,
                OnEntitySpawn
            );
            _packetManager.RegisterClientUpdatePacketHandler<EntityUpdate>(
                ClientUpdatePacketId.EntityUpdate,
                OnEntityUpdate
            );
            _packetManager.RegisterClientUpdatePacketHandler<ReliableEntityUpdate>(
                ClientUpdatePacketId.ReliableEntityUpdate,
                OnReliableEntityUpdate
            );
            _packetManager.RegisterClientUpdatePacketHandler<HostTransfer>(
                ClientUpdatePacketId.SceneHostTransfer,
                OnSceneHostTransfer
            );
            _packetManager.RegisterClientUpdatePacketHandler<SaveUpdate>(
                ClientUpdatePacketId.SaveUpdate,
                OnSaveUpdate
            );
            _packetManager.RegisterClientUpdatePacketHandler<SemiResetData>(
                ClientUpdatePacketId.SemiReset,
                OnSemiReset
            );
            _packetManager.RegisterClientUpdatePacketHandler<BossRewardData>(
                ClientUpdatePacketId.BossReward,
                _bossRewardManager.OnBossReward
            );
            _packetManager.RegisterClientUpdatePacketHandler<NewsData>(ClientUpdatePacketId.News, _chatNews.OnNews);
            _packetManager.RegisterClientUpdatePacketHandler<HistoryData>(
                ClientUpdatePacketId.History,
                _history.OnHistory
            );
            _questSync.RegisterPacketHandlers(_packetManager);
            _arenaSync.RegisterPacketHandlers(_packetManager);
            _roomSync.RegisterPacketHandlers(_packetManager);
            _bossDeathManager.RegisterPacketHandlers(_packetManager);
            _runManager.RegisterPacketHandlers(_packetManager);
            _huntManager.RegisterPacketHandlers(_packetManager);
            _bossJoinManager.RegisterPacketHandlers(_packetManager);
        }
    }

    /// <summary>
    /// De-register packet handlers.
    /// </summary>
    private void DeregisterPacketHandlers() {
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.ServerClientDisconnect);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerConnect);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerDisconnect);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerEnterScene);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerAlreadyInScene);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerLeaveScene);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerUpdate);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerMapUpdate);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.ServerSettingsUpdated);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.SettingsAccess);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PictureRequest);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.ChatMessage);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerDeath);
        _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.PlayerSetting);
        _teleportManager.DeregisterPacketHandlers(_packetManager);
        _worldSpectator.DeregisterPacketHandlers(_packetManager);
        _sceneEffectSync.DeregisterPacketHandlers(_packetManager);

        if (_fullSynchronisation) {
            _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.EntitySpawn);
            _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.EntityUpdate);
            _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.ReliableEntityUpdate);
            _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.SceneHostTransfer);
            _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.SaveUpdate);
            _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.SemiReset);
            _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.BossReward);
            _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.History);
            _packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.News);
            _questSync.DeregisterPacketHandlers(_packetManager);
            _arenaSync.DeregisterPacketHandlers(_packetManager);
            _roomSync.DeregisterPacketHandlers(_packetManager);
            _bossDeathManager.DeregisterPacketHandlers(_packetManager);
            _runManager.DeregisterPacketHandlers(_packetManager);
            _huntManager.DeregisterPacketHandlers(_packetManager);
            _bossJoinManager.DeregisterPacketHandlers(_packetManager);
        }
    }

    /// <summary>
    /// Connect the client to the server with the given address, port, username and TransportType.
    /// </summary>
    /// <param name="address">The address of the server.</param>
    /// <param name="port">The port of the server.</param>
    /// <param name="username">The username of the client.</param>
    /// <param name="transportType">The transport type to use.</param>
    /// <param name="fallbackAddress">Optional fallback address for hole punching.</param>
    private void Connect(
        string address,
        int port,
        string username,
        TransportType transportType,
        string? fallbackAddress = null
    ) {
        // Store fallback address for potential retry on failure
        _lastFallbackAddress = fallbackAddress;
        // If we are hosting and using Steam, we need to connect to our own Steam ID
        if (_autoConnect && transportType == TransportType.Steam) {
            address = SteamUser.GetSteamID().ToString();
        }

        // Log connection details based on transport type
        if (transportType == TransportType.Steam) {
            Logger.Info($"Connecting client via Steam to {address} as {username}");
        } else {
            var fallbackString = fallbackAddress == null ? "" : $" (Fallback: {fallbackAddress})";
            Logger.Info($"Connecting client to server: {address}:{port} as {username}{fallbackString}");
        }

        // Stop existing client
        if (_netClient.IsConnected) {
            Logger.Info("Client was already connected, disconnecting first");
            Disconnect();
        }

        // Store username, so we know what to send the server if we are connected
        _username = username;

        // Create the appropriate transport
        // Create the appropriate transport
        IEncryptedTransport transport = transportType switch {
            TransportType.Udp => new UdpEncryptedTransport(),
            TransportType.Steam => new SteamEncryptedTransport(),
            TransportType.HolePunch => new HolePunchEncryptedTransport(),
            _ => throw new ArgumentOutOfRangeException(
                nameof(transportType), transportType, "Unsupported transport type"
            )
        };

        // Connect the network client
        _netClient.Connect(
            address,
            port,
            username,
            _modSettings.AuthKey!,
            _addonManager.GetNetworkedAddonData(),
            transport
        );
    }

    /// <inheritdoc />
    public void Disconnect() {
        if (_netClient.IsConnected) {
            // Send the server that we are disconnecting
            Logger.Info("Sending PlayerDisconnect packet");
            _netClient.UpdateManager.SetPlayerDisconnect();

            InternalDisconnect();
        }
    }

    /// <summary>
    /// Disconnect from the server while the application is quitting: tell the server that we disconnect and stop
    /// the network client, but skip the Unity-side cleanup (UI, player objects, hooks, events), since game objects
    /// may already be destroyed and coroutines can no longer run. Never throws.
    /// </summary>
    public void DisconnectForQuit() {
        try {
            if (!_netClient.IsConnected) {
                return;
            }

            Logger.Info("Application quitting, disconnecting from server");
            if (_fullSynchronisation) {
                _runManager.OnLeaving();
                _saveManager.EndSession("quit");
            }

            _netClient.UpdateManager.SetPlayerDisconnect();
            _netClient.Disconnect();
        } catch (Exception e) {
            Logger.Warn($"Error while disconnecting on application quit: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Internal logic for disconnecting from the server.
    /// </summary>
    private void InternalDisconnect() {
        Logger.Info("Disconnecting from server");

        _autoConnect = false;

        SessionState.OnDisconnected();
        _netClient.Disconnect();
        _worldSession.OnDisconnected();
        _settingsLink.OnDisconnect();

        // Leave Steam Lobby in case we are connected, unless we join again at once
        if (SteamManager.IsInLobby && !_rejoining) {
            Logger.Info("Leaving Steam lobby.");
            SteamManager.LeaveLobby();
        }

        // Let the player manager know we disconnected
        _playerManager.OnDisconnect();

        // Clear the player data dictionary
        Logger.Info($"Clearing {_playerData.Count} player(s) from store");
        _playerData.Clear();
        _earlyEntityData.Clear();

        _uiManager.OnClientDisconnect();

        _addonManager.ClearNetworkedAddonIds();

        // Check whether the game is in the pause menu and reset timescale to 0 in that case
        if (UIManager.instance.uiState.Equals(UIState.PAUSED)) {
            PauseManager.SetTimeScale(0);
        }

        // Deregister the hooks and handlers
        DeregisterHooks();
        DeregisterPacketHandlers();

        try {
            DisconnectEvent?.Invoke();
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking Disconnect event:\n{e}"
            );
        }
    }

    /// <summary>
    /// Callback method for when the connection to the server fails with a given result.
    /// </summary>
    /// <param name="result">The result of the failed connection.</param>
    private void OnConnectFailed(ConnectionFailedResult result) {
        if (_rejoining) {
            // Tried again by the rejoin; the host's server stays
            TestEventLog.Log("connect_failed", ("reason", result.Reason.ToString()), ("rejoin", true));
            return;
        }

        _uiManager.OnFailedConnect(result, _lastFallbackAddress);

        // A joined Steam lobby is of no use without the connection
        if (!_autoConnect && SteamManager.IsInLobby) {
            SteamManager.LeaveLobby();
        }

        TestEventLog.Log("connect_failed", ("reason", result.Reason.ToString()), ("hosting", _autoConnect));

        if (_autoConnect) {
            // The host's save is already loading: it must not be played without the server
            _autoConnect = false;
            _uiManager.FailHosting(Texts.Get("errors.session.own_server_failed", ("reason", result.Reason)));
            return;
        }

        // The menu shows these itself, but e.g. a Steam invite is accepted without it
        if (!_uiManager.IsMultiplayerMenuOpen && result.Reason is ConnectionFailedReason.TimedOut or
                ConnectionFailedReason.SocketException or ConnectionFailedReason.IOException or
                ConnectionFailedReason.Other) {
            var detail = result is ConnectionFailedMessageResult rejected ? rejected.Message : result.Reason.ToString();
            _uiManager.ShowSessionMessage(Texts.Get("errors.session.could_not_connect", ("detail", detail)));
            _uiManager.ShowTitleNotice(Texts.Get("errors.session.could_not_connect", ("detail", detail)));
        }

        if (result.Reason == ConnectionFailedReason.UsernameTaken) {
            if (!_uiManager.IsMultiplayerMenuOpen) {
                _uiManager.ShowTitleNotice(Texts.Get("errors.session.name_in_use", ("name", _username)));
            }

            UiManager.InternalChatBox.AddMessage(
                Texts.Get("errors.session.name_in_use_by_player", ("name", _username))
            );
            return;
        }

        if (result.Reason == ConnectionFailedReason.InvalidVersion) {
            // Where the refusal can be read, also when the join was started without the menu (e.g. a Steam invite)
            _uiManager.OpenMultiplayerMenuForMessage();
            var mismatch =
                Texts.Get("errors.session.version_mismatch", ("server", ((ConnectionVersionMismatchResult) result).ServerVersion), ("you", VersionInfo.Current));
            UiManager.InternalChatBox.AddMessage(mismatch);
            _uiManager.ShowTitleNotice(mismatch);
            return;
        }

        if (result.Reason != ConnectionFailedReason.InvalidAddons) {
            return;
        }

        // Inform the user of the correct addons that the server needs
        UiManager.InternalChatBox.AddMessage(Texts.Get("errors.session.addons_required"));

        // Keep track of addons that the client has that the server does not, by removing all addons
        // that the server reports to have
        var clientAddonData = _addonManager.GetNetworkedAddonData();
        var serverAddonData = ((ConnectionInvalidAddonsResult) result).AddonData;

        // First check for each of the addons that the server has, whether the client has them or not
        foreach (var addonData in serverAddonData) {
            var addonName = addonData.Identifier;
            var addonVersion = addonData.Version;
            var message = $"  {addonName} v{addonVersion}";

            if (_addonManager.TryGetNetworkedAddon(addonName, addonVersion, out var addon)) {
                if (addon is TogglableClientAddon { Disabled: true }) {
                    message = Texts.Get("errors.session.addon_disabled", ("addon", message));
                } else {
                    message = Texts.Get("errors.session.addon_installed", ("addon", message));
                }
            } else {
                message = Texts.Get("errors.session.addon_missing", ("addon", message));
            }

            UiManager.InternalChatBox.AddMessage(message);

            clientAddonData.Remove(addonData);
        }

        // If the client has additional addons that the server does not, we list these as well
        if (clientAddonData.Count > 0) {
            UiManager.InternalChatBox.AddMessage(Texts.Get("errors.session.addons_incompatible"));

            foreach (var addonData in clientAddonData) {
                UiManager.InternalChatBox.AddMessage($"  {addonData.Identifier} v{addonData.Version}");
            }
        }
    }

    /// <summary>
    /// Callback method for when chat is input by the local user.
    /// </summary>
    /// <param name="message">The message that was submitted by the user.</param>
    private void OnChatInput(string message) {
        if (_commandManager.ProcessCommand(message)) {
            Logger.Debug("Chat input was processed as command");
            return;
        }

        if (!_netClient.IsConnected) {
            return;
        }

        _netClient.UpdateManager.SetChatMessage(message);
    }

    /// <summary>
    /// Send a chat message to the server without processing it as a local command.
    /// </summary>
    /// <param name="message">The message to send.</param>
    /// <returns>True if the message was sent, false if not connected.</returns>
    private bool SendChatToServer(string message) {
        if (!_netClient.IsConnected) {
            return false;
        }

        _netClient.UpdateManager.SetChatMessage(message);
        return true;
    }

    /// <summary>
    /// Callback method for when the net client establishes a connection with a server.
    /// </summary>
    /// <param name="serverInfo">The server info received from the server.</param>
    private void OnClientConnect(ServerInfo serverInfo) {
        Logger.Info("Received server info from server");

        // Update the locally stored server settings
        _serverSettings.SetAllProperties(serverInfo.ServerSettingsUpdate.ServerSettings);

        // Note whether full synchronization is enabled
        _fullSynchronisation = serverInfo.FullSynchronisation;

        // Register hooks and packet handlers before we load into the game
        RegisterHooks();
        RegisterPacketHandlers();
        _settingsLink.Ask();

        // Relay the addon order from the server info to the addon manager
        _addonManager.UpdateNetworkedAddonOrder(serverInfo.AddonOrder);

        if (_fullSynchronisation) {
            // The host too: the player picks a character of the server's world, which is then laid over it
            _saveManager.BeginJoin(serverInfo.CurrentSave);
            _worldSession.Begin(_autoConnect, _username ?? "");
        } else if (!_autoConnect) {
            // Full synchronisation is disabled: the player chooses a local save file to use
            _uiManager.OpenSaveSlotSelection(saveSelected => {
                    // If this callback executes, but we have not selected a save (by pressing the back button on
                    // the save selection screen, we need to disconnect from the server again, because we are not
                    // entering the world
                    if (saveSelected) {
                        _netClient.UpdateManager.AddPlayerSettingUpdate(
                            crestType: CrestTypeExt.TryFromInternal(PlayerData.instance.CurrentCrestID)
                        );
                        return;
                    }

                    Disconnect();
                }
            );
        } else {
            _netClient.UpdateManager.AddPlayerSettingUpdate(
                crestType: CrestTypeExt.TryFromInternal(PlayerData.instance.CurrentCrestID)
            );
        }

        // Fill the player data dictionary with the info from the packet
        foreach (var playerInfo in serverInfo.PlayerInfos) {
            _playerData[playerInfo.Id] = new ClientPlayerData {
                Id = playerInfo.Id,
                Username = playerInfo.Username,
                Team = playerInfo.Team,
                SkinId = playerInfo.SkinId,
                CrestType = playerInfo.CrestType
            };
        }

        // Add the username to the player if we are in-game already
        if (HeroController.instance && HeroController.instance.gameObject) {
            _playerManager.AddNameToPlayer(
                HeroController.instance.gameObject,
                _username!,
                _playerManager.LocalPlayerTeam
            );
        }

        try {
            ConnectEvent?.Invoke();
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking Connect event:\n{e}"
            );
        }
    }

    /// <summary>
    /// Callback method for when the HeroController is started so we can add the username to the player object.
    /// </summary>
    private void OnHeroControllerStart() {
        Logger.Debug($"OnHeroControllerStart called, netclient connected: {_netClient.IsConnected}");

        if (_netClient.IsConnected) {
            _playerManager.AddNameToPlayer(
                HeroController.instance.gameObject,
                _username!,
                _playerManager.LocalPlayerTeam
            );
        }
    }

    /// <summary>
    /// Callback method for when we receive a server disconnect.
    /// </summary>
    private void OnDisconnect(ServerClientDisconnect disconnect) {
        Logger.Info($"Received ServerClientDisconnect, reason: {disconnect.Reason}");

        var message = disconnect.Reason switch {
            DisconnectReason.Banned => Texts.Get("errors.session.banned"),
            DisconnectReason.Kicked => Texts.Get("errors.session.kicked"),
            DisconnectReason.Shutdown => Texts.Get("errors.session.server_closed"),
            DisconnectReason.SaveCopy => Texts.Get("errors.session.save_copied"),
            // Still leave: a reason added by a newer server must not keep the player in a dead session
            _ => Texts.Get("errors.session.disconnected")
        };

        _bossDeathManager.RiseBeforeLeaving();
        if (_fullSynchronisation) {
            _saveManager.EndSession(disconnect.Reason == DisconnectReason.Shutdown ? "host_left" : "disconnect");
        }

        // Shown now and again on the title screen, so that the player knows why they are there
        _uiManager.ReturnToMainMenuFromGame(true, message);

        // Disconnect without sending the server that we disconnect, because the server knows that already
        InternalDisconnect();
    }

    /// <summary>
    /// Callback method for when a player connects to the server.
    /// </summary>
    /// <param name="playerConnect">The PlayerConnect packet data.</param>
    private void OnPlayerConnect(PlayerConnect playerConnect) {
        Logger.Info($"Received PlayerConnect data for ID: {playerConnect.Id}");

        var playerData = new ClientPlayerData {
            Id = playerConnect.Id,
            Username = playerConnect.Username,
        };
        _playerData[playerConnect.Id] = playerData;
        _mapManager.Resend();

        SayJoined(playerConnect.Username);

        try {
            PlayerConnectEvent?.Invoke(playerData);
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking PlayerConnect event:\n{e}"
            );
        }
    }

    /// <summary>
    /// Callback method for when a player disconnects from the server.
    /// </summary>
    /// <param name="playerDisconnect">The ClientPlayerDisconnect packet data.</param>
    private void OnPlayerDisconnect(ClientPlayerDisconnect playerDisconnect) {
        var id = playerDisconnect.Id;
        var username = playerDisconnect.Username;

        Logger.Info($"Received PlayerDisconnect data for ID: {id}, timed out: {playerDisconnect.TimedOut}");

        // Instruct the player manager to recycle the player object
        _playerManager.RecyclePlayer(id);

        // Destroy map icon
        _mapManager.RemoveEntryForPlayer(id);

        // Store a reference of the player data before removing it to pass to the API event
        // TODO: out var playerData might be null here, check before passing to event (currently, event parameter has
        // null-forgiving operator
        _playerData.TryGetValue(id, out var playerData);
        
        // Tell the animation manager that the player left the scene (because they disconnected)
        if (playerData != null) {
            _animationManager.OnPlayerLeaveScene(playerData);
        }

        // Clear the player from the player data mapping
        _playerData.Remove(id);

        SayLeft(username, playerDisconnect.TimedOut);

        try {
            PlayerDisconnectEvent?.Invoke(playerData!);
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking PlayerDisconnect event:\n{e}"
            );
        }
    }

    /// <summary>
    /// Callback method for when we receive that a player is already in the scene we are entering.
    /// </summary>
    /// <param name="alreadyInScene">The ClientPlayerAlreadyInScene packet data.</param>
    private void OnPlayerAlreadyInScene(ClientPlayerAlreadyInScene alreadyInScene) {
        Logger.Info("Received AlreadyInScene packet");

        // A snapshot that comes late can belong to the room before this one
        if (alreadyInScene.SceneName != SceneUtil.GetCurrentSceneName()) {
            Logger.Info($"  AlreadyInScene is for {alreadyInScene.SceneName}, ignoring");
            TestEventLog.Log("net_stale_snapshot", ("scene", alreadyInScene.SceneName));
            return;
        }

        foreach (var playerEnterScene in alreadyInScene.PlayerEnterSceneList) {
            Logger.Info($"Updating already in scene player with ID: {playerEnterScene.Id}");
            OnPlayerEnterScene(playerEnterScene);
        }

        if (_fullSynchronisation) {
            if (alreadyInScene.SceneHost) {
                // Notify the entity manager that we are scene host
                _entityManager.InitializeSceneHost(alreadyInScene.SceneHostEpoch);
            } else {
                // Notify the entity manager that we are scene client (non-host)
                _entityManager.InitializeSceneClient(alreadyInScene.SceneHostEpoch);
            }

            foreach (var entitySpawn in alreadyInScene.EntitySpawnList) {
                Logger.Info(
                    $"Updating already in scene spawned entity with ID: {entitySpawn.Id}, types: {entitySpawn.SpawningType}, {entitySpawn.SpawnedType}"
                );
                _entityManager.SpawnEntity(entitySpawn);
            }

            foreach (var entityUpdate in alreadyInScene.EntityUpdateList) {
                Logger.Info($"Updating already in scene entity with ID: {entityUpdate.Id}");
                if (_entityManager.HandleEntityUpdate(entityUpdate, true)) {
                    ObjectPool<EntityUpdate>.Return(entityUpdate);
                }
            }

            foreach (var entityUpdate in alreadyInScene.ReliableEntityUpdateList) {
                Logger.Info($"Updating already in scene reliable entity data with ID: {entityUpdate.Id}");
                if (_entityManager.HandleReliableEntityUpdate(entityUpdate, true)) {
                    ObjectPool<ReliableEntityUpdate>.Return(entityUpdate);
                }
            }

            // Whether there were players in the scene or not, we have now determined whether
            // we are the scene host
            _sceneHostDetermined = true;

            _earlyEntityData.Drain(alreadyInScene.ReceivedOrder, OnEntityUpdate, early => {
                TestEventLog.Log("net_early_entity_applied", ("ssmpId", early.Id));
                OnReliableEntityUpdate(early);
            });
        }
    }

    /// <summary>
    /// Callback method for when another player enters our scene.
    /// </summary>
    /// <param name="enterSceneData">The ClientPlayerEnterScene packet data.</param>
    private void OnPlayerEnterScene(ClientPlayerEnterScene enterSceneData) {
        // Read ID from player data
        var id = enterSceneData.Id;

        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Warn($"Could not find player data for player '{id}' entering scene");
            return;
        }

        Logger.Info($"Player {id} entered scene");

        playerData.IsInLocalScene = true;

        _playerManager.SpawnPlayer(
            playerData,
            enterSceneData.Position,
            enterSceneData.Scale
        );
        _animationManager.UpdatePlayerAnimation(id, enterSceneData.AnimationClipId, 0, playerData.CrestType);

        try {
            PlayerEnterSceneEvent?.Invoke(playerData);
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking PlayerEnterScene event:\n{e}"
            );
        }
    }

    /// <summary>
    /// Callback method for when a player leaves our scene.
    /// </summary>
    /// <param name="data">The client player leave scene packet data.</param>
    private void OnPlayerLeaveScene(ClientPlayerLeaveScene data) {
        var id = data.Id;

        Logger.Info($"Player {id} left scene");

        if (!_playerData.TryGetValue(id, out var playerData)) {
            Logger.Info($"Could not find player data for player with ID {id}");
            return;
        }

        if (SceneManager.GetActiveScene().name != data.SceneName) {
            Logger.Info($"Player is leaving other scene than we are currently in ({data.SceneName}), ignoring");
            return;
        }

        // Tell the animation manager that the player left the scene
        _animationManager.OnPlayerLeaveScene(playerData);

        // Recycle corresponding player
        _playerManager.RecyclePlayer(id);

        playerData.IsInLocalScene = false;
        if (playerData.PlayerObject) {
            foreach (Transform child in playerData.PlayerObject.transform) {
                foreach (Transform grandChild in child) {
                    Object.Destroy(grandChild.gameObject);
                }
            }
        }

        try {
            PlayerLeaveSceneEvent?.Invoke(playerData);
        } catch (Exception e) {
            Logger.Warn(
                $"Exception thrown while invoking PlayerLeaveScene event:\n{e}"
            );
        }
    }

    /// <summary>
    /// Callback method for when a player update is received.
    /// </summary>
    /// <param name="playerUpdate">The PlayerUpdate packet data.</param>
    private void OnPlayerUpdate(PlayerUpdate playerUpdate) {
        // Update the values of the player objects in the packet
        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.Position)) {
            _playerManager.UpdatePosition(playerUpdate.Id, playerUpdate.Position);
        }

        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.Scale)) {
            _playerManager.UpdateScale(playerUpdate.Id, playerUpdate.Scale);
        }

        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.MapPosition)) {
            _mapManager.UpdatePlayerIcon(playerUpdate.Id, playerUpdate.MapPosition, playerUpdate.MapZone);
        }

        if (playerUpdate.UpdateTypes.Contains(PlayerUpdateType.Animation)) {
            foreach (var animationInfo in playerUpdate.AnimationInfos) {
                _animationManager.OnPlayerAnimationUpdate(
                    playerUpdate.Id,
                    animationInfo.ClipId,
                    animationInfo.Frame,
                    animationInfo.EffectInfo
                );
            }
        }
    }

    /// <summary>
    /// Callback method for when a player's map icon updates.
    /// </summary>
    /// <param name="playerMapUpdate">The PlayerMapUpdate packet data.</param>
    private void OnPlayerMapUpdate(PlayerMapUpdate playerMapUpdate) {
        if (playerMapUpdate.HasPosition) {
            _mapManager.UpdatePlayerIcon(playerMapUpdate.Id, playerMapUpdate.Position, playerMapUpdate.Zone);
        }

        _mapManager.UpdatePlayerHasIcon(playerMapUpdate.Id, playerMapUpdate.HasIcon);
        TestEventLog.Log(
            "map_icon_state", ("player", playerMapUpdate.Id), ("hasIcon", playerMapUpdate.HasIcon),
            ("hasPosition", playerMapUpdate.HasPosition)
        );
    }

    /// <summary>
    /// Callback method for when an entity spawn is received.
    /// </summary>
    /// <param name="entitySpawn">The EntitySpawn packet data.</param>
    private void OnEntitySpawn(EntitySpawn entitySpawn) {
        if (!_fullSynchronisation) {
            return;
        }

        _entityManager.SpawnEntity(entitySpawn);
    }

    /// <summary>
    /// Callback method for when an entity update is received.
    /// </summary>
    /// <param name="entityUpdate">The EntityUpdate packet data.</param>
    private void OnEntityUpdate(EntityUpdate entityUpdate) {
        if (!_fullSynchronisation) {
            return;
        }

        // We only propagate entity updates to the entity manager if we have determined the scene host
        if (!_sceneHostDetermined) {
            _earlyEntityData.Add(entityUpdate);
            return;
        }

        if (_entityManager.HandleEntityUpdate(entityUpdate)) {
            ObjectPool<EntityUpdate>.Return(entityUpdate);
        }
    }

    /// <summary>
    /// Callback method for when a reliable entity update is received.
    /// </summary>
    /// <param name="entityUpdate">The ReliableEntityUpdate packet data.</param>
    private void OnReliableEntityUpdate(ReliableEntityUpdate entityUpdate) {
        if (!_fullSynchronisation) {
            return;
        }

        // We only propagate entity updates to the entity manager if we have determined the scene host
        if (!_sceneHostDetermined) {
            _earlyEntityData.Add(entityUpdate);
            return;
        }

        if (_entityManager.HandleReliableEntityUpdate(entityUpdate)) {
            ObjectPool<ReliableEntityUpdate>.Return(entityUpdate);
        }
    }

    /// <summary>
    /// Callback method for when a host transfer is received.
    /// </summary>
    /// <param name="hostTransfer">The HostTransfer packet data.</param>
    private void OnSceneHostTransfer(HostTransfer hostTransfer) {
        if (!_fullSynchronisation) {
            return;
        }

        Logger.Info(
            $"Received scene host transfer for scene: {hostTransfer.SceneName} (demote: {hostTransfer.Demote})"
        );

        var currentScene = SceneManager.GetActiveScene().name;
        if (currentScene != hostTransfer.SceneName) {
            Logger.Info($"  Current scene ({currentScene}) does not match scene for host transfer, ignoring");
            return;
        }

        if (hostTransfer.Demote) {
            _entityManager.InitializeSceneClient(hostTransfer.SceneHostEpoch);
        } else {
            _roomSync.OnBecomingSceneHost();
            _entityManager.BecomeSceneHost(hostTransfer.SceneHostEpoch);
        }

        _entityManager.LogSceneHostTransfer(hostTransfer.SceneName, !hostTransfer.Demote);
    }

    /// <summary>The chat line for a setting with choices that has another value now.</summary>
    private static string ChoiceChanged(string id, ServerSettings settings) => Texts.Get(
        "server_settings.changed.choice",
        ("setting", SettingCatalog.Find(id)?.Name ?? id), ("choice", SettingCatalog.Describe(id, settings))
    );

    /// <summary>
    /// Callback method for when the server settings are updated by the server.
    /// </summary>
    /// <param name="update">The <see cref="ServerSettingsUpdate"/> packet data.</param>
    private void OnServerSettingsUpdated(ServerSettingsUpdate update) {
        var displayNamesChanged = false;
        var alwaysShowMapChanged = false;
        var onlyCompassChanged = false;
        var teamsChanged = false;
        var allowSkinsChanged = false;

        var newServerSettings = update.ServerSettings;

        // Check whether the PvP state changed
        if (_serverSettings.IsPvpEnabled != newServerSettings.IsPvpEnabled) {
            var message = newServerSettings.IsPvpEnabled
                ? Texts.Get("server_settings.changed.pvp_on")
                : Texts.Get("server_settings.changed.pvp_off");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Check whether the always show map icons state changed
        if (_serverSettings.AlwaysShowMapIcons != newServerSettings.AlwaysShowMapIcons) {
            alwaysShowMapChanged = true;

            var message =
                newServerSettings.AlwaysShowMapIcons
                ? Texts.Get("server_settings.changed.icons_on")
                : Texts.Get("server_settings.changed.icons_off");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Check whether the wayward compass broadcast state changed
        if (_serverSettings.OnlyBroadcastMapIconWithCompass !=
            newServerSettings.OnlyBroadcastMapIconWithCompass) {
            onlyCompassChanged = true;

            var message =
                newServerSettings.OnlyBroadcastMapIconWithCompass
                ? Texts.Get("server_settings.changed.compass_on")
                : Texts.Get("server_settings.changed.compass_off");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Check whether the display names setting changed
        if (_serverSettings.DisplayNames != newServerSettings.DisplayNames) {
            displayNamesChanged = true;

            var message = newServerSettings.DisplayNames
                ? Texts.Get("server_settings.changed.names_on")
                : Texts.Get("server_settings.changed.names_off");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Check whether the teams enabled setting changed
        if (_serverSettings.TeamsEnabled != newServerSettings.TeamsEnabled) {
            teamsChanged = true;

            var message = newServerSettings.TeamsEnabled
                ? Texts.Get("server_settings.changed.teams_on")
                : Texts.Get("server_settings.changed.teams_off");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Check whether allow skins setting changed
        if (_serverSettings.AllowSkins != newServerSettings.AllowSkins) {
            allowSkinsChanged = true;

            var message = newServerSettings.AllowSkins
                ? Texts.Get("server_settings.changed.skins_on")
                : Texts.Get("server_settings.changed.skins_off");

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        if (_serverSettings.BossDeathMode != newServerSettings.BossDeathMode) {
            var message = ChoiceChanged(nameof(ServerSettings.BossDeathMode), newServerSettings);

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        if (_serverSettings.BossJoinMode != newServerSettings.BossJoinMode) {
            var message = ChoiceChanged(nameof(ServerSettings.BossJoinMode), newServerSettings);

            UiManager.InternalChatBox.AddMessage(message);
            Logger.Info(message);
        }

        // Update the settings so callbacks can read updated values
        _serverSettings.SetAllProperties(newServerSettings);

        // Only update the player manager if the either PvP or body damage have been changed
        if (displayNamesChanged) {
            _playerManager.OnServerSettingsUpdated(displayNamesChanged);
        }

        if (alwaysShowMapChanged || onlyCompassChanged) {
            if (_serverSettings is { AlwaysShowMapIcons: false, OnlyBroadcastMapIconWithCompass: false }) {
                _mapManager.RemoveAllIcons();
            }
        }

        // If the teams setting changed, we invoke the registered event handler if they exist
        if (teamsChanged) {
            // If the team setting was disabled, we reset all teams and call the event
            if (!_serverSettings.TeamsEnabled) {
                _playerManager.ResetAllTeams();
            }

            // _uiManager.OnTeamSettingChange();
        }

        // If the allow skins setting changed, and it is no longer allowed, we reset all existing skins and call the
        // event
        if (allowSkinsChanged && !_serverSettings.AllowSkins) {
            _playerManager.ResetAllPlayerSkins();
        }
    }

    /// <summary>
    /// Callback method for when the Unity scene changes.
    /// </summary>
    /// <param name="oldScene">The old scene instance.</param>
    /// <param name="newScene">The new scene instance.</param>
    private void OnSceneChange(Scene oldScene, Scene newScene) {
        Logger.Info($"Scene changed from {oldScene.name} to {newScene.name}");
        Logger.Debug($"  Current scene: {SceneManager.GetActiveScene().name}");

        // Always recycle existing players, because we changed scenes
        _playerManager.RecycleAllPlayers();

        // For each known player set that they are not in our scene anymore
        foreach (var playerData in _playerData.Values) {
            playerData.IsInLocalScene = false;
        }

        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected) {
            return;
        }

        // Reset the status of whether we determined the scene host or not
        _sceneHostDetermined = false;
        _earlyEntityData.Clear();

        // A watched room is not one this player is in: nothing to leave, now or after watching
        if (_worldSpectator.IsActive) {
            _lastScene = "";
            return;
        }

        // If the old scene is a gameplay scene, we need to notify the server that we left
        var leftScene = SceneLeave.LeftScene(_lastScene, oldScene.name, newScene.name);
        if (leftScene != null) {
            Logger.Debug("Left scene, sending to server");
            _netClient.UpdateManager.SetLeftScene(leftScene);
            _lastScene = "";
        }
    }

    /// <summary>
    /// Callback method on the HeroController#Update method.
    /// </summary>
    /// <param name="self">The HeroController instance.</param>
    private void OnHeroControllerUpdate(HeroController self) {
        // Ignore player position updates on non-gameplay scenes
        var currentSceneName = SceneUtil.GetCurrentSceneName();
        if (SceneUtil.IsNonGameplayScene(currentSceneName)) {
            return;
        }

        // If we are not connected, there is nothing to send to
        if (!_netClient.IsConnected || _worldSpectator.IsActive) {
            return;
        }

        var heroTransform = HeroController.instance.transform;

        // For position updating, we use a stopwatch to check whether the latest update wasn't too soon ago.
        // Because each update of the player position in a packet needs to acquire the packet lock, which without
        // this rate-limit might happen every frame
        if (!_lastPositionStopwatch.IsRunning) {
            _lastPositionStopwatch.Start();
        }

        // Update rate of 60 Hz
        const int updateRate = 1000 / 60;
        if (_lastPositionStopwatch.ElapsedMilliseconds > updateRate) {
            var newPosition = heroTransform.position;

            // If the position changed since last check
            if (newPosition != _lastPosition) {
                // Update the last position, since it changed
                _lastPosition = newPosition;
                // Restart the stopwatch
                _lastPositionStopwatch.Restart();
                _stopPositionSent = false;

                _netClient.UpdateManager.UpdatePlayerPosition(new Vector2(newPosition.x, newPosition.y));
            } else if (!_stopPositionSent) {
                // Send the unchanged position once more, a send interval after the last move so it lands in a later
                // packet. Other clients then see the player stopped and stop predicting its movement right away
                _stopPositionSent = true;

                _netClient.UpdateManager.UpdatePlayerPosition(new Vector2(newPosition.x, newPosition.y));
            }
        }

        var newScale = heroTransform.localScale;
        // If the scale changed since last check
        if (newScale != _lastScale) {
            _netClient.UpdateManager.UpdatePlayerScale(newScale.x > 0);

            // Update the last scale, since it changed
            _lastScale = newScale;
        }
    }

    /// <summary>
    /// Callback method for the local player enters a scene. Used to network to the server that a scene is entered.
    /// </summary>
    private void OnEnterScene() {
        if (_worldSpectator.IsActive) return;

        var sceneName = SceneManager.GetActiveScene().name;

        Logger.Debug($"OnEnterScene, scene: {sceneName}");

        _lastScene = sceneName;

        // Set some default values for the packet variables in case we don't have a HeroController instance
        // This might happen when we are in a non-gameplay scene without the knight
        var position = Vector2.Zero;
        var scale = Vector3.zero;
        ushort animationClipId = 0;

        // If we do have a HeroController instance, use its values
        if (HeroController.instance) {
            var transform = HeroController.instance.transform;
            var transformPos = transform.position;

            position = new Math_Vector2(transformPos.x, transformPos.y);
            scale = transform.localScale;
            animationClipId = (ushort) AnimationManager.GetCurrentAnimationClip();
        }

        HeroEntryCheck.OnEntered(sceneName);

        Logger.Debug($"Sending EnterScene packet");

        _netClient.UpdateManager.SetEnterSceneData(
            SceneUtil.GetCurrentSceneName(),
            position,
            scale.x > 0,
            animationClipId
        );
    }

    /// <summary>
    /// Callback method for when a chat message is received.
    /// </summary>
    /// <param name="chatMessage">The ChatMessage packet data.</param>
    private void OnChatMessage(ChatMessage chatMessage) {
        // Convert &-codes to Unity Rich Text so the client renders colors/bold/italic.
        UiManager.InternalChatBox.AddMessage(ColorCodeParser.ParseToUnityRichText(chatMessage.Message));
    }

    /// <summary>
    /// Callback method for when another player in the same scene died. The death itself is already shown through
    /// the player's death animation, so this only logs it.
    /// </summary>
    /// <param name="data">The data with the ID of the player.</param>
    private void OnPlayerDeath(GenericClientData data) {
        var username = _playerData.TryGetValue(data.Id, out var playerData) ? playerData.Username : "unknown";
        Logger.Info($"Player {data.Id} ({username}) died");
        PlayerTargetRegistry.MarkRemotePlayerDead(data.Id);
        TestEventLog.Log("player_death", ("id", data.Id), ("player", username));
    }

    /// <summary>The server's answer to a new name of the own player.</summary>
    private void OnOwnName(string name, string refusal) {
        _ownSettings.Answered(refusal);
        if (refusal.Length > 0 || name == _username) return;

        _username = name;
        _modSettings.Username = name;
        _modSettings.Save();
        // A rejoin uses the new name as well
        if (_lastJoin is { } join) {
            join.Username = name;
            _lastJoin = join;
        }

        _worldSession.Rename(name);
        if (HeroController.instance && HeroController.instance.gameObject) {
            _playerManager.SetName(HeroController.instance.gameObject, name);
        }

        TestEventLog.Log("name_changed", ("player", name));
    }

    /// <summary>Another player has a new name.</summary>
    private void OnOtherName(ushort id, string name) {
        if (!_playerData.TryGetValue(id, out var playerData)) return;

        TestEventLog.Log("player_name_changed", ("id", id), ("from", playerData.Username), ("to", name));
        playerData.Username = name;
        PlayerTargetRegistry.RenameRemotePlayer(id, name);
        if (playerData.PlayerContainer != null) _playerManager.SetName(playerData.PlayerContainer, name);
    }

    /// <summary>
    /// Callback method for when a player setting update is received.
    /// </summary>
    /// <param name="settingUpdate">The <see cref="ClientPlayerSettingUpdate"/> packet data.</param>
    private void OnPlayerSettingUpdate(ClientPlayerSettingUpdate settingUpdate) {
        if (settingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Name)) {
            if (settingUpdate.Self) {
                OnOwnName(settingUpdate.Name, settingUpdate.NameRefusal);
            } else {
                OnOtherName(settingUpdate.Id, settingUpdate.Name);
            }
        }

        if (settingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Team)) {
            if (settingUpdate.Self) {
                _playerManager.OnPlayerTeamUpdate(true, settingUpdate.Team);
            } else {
                _playerManager.OnPlayerTeamUpdate(false, settingUpdate.Team, settingUpdate.Id);
            }
        }

        if (settingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Skin)) {
            if (settingUpdate.Self) {
                _playerManager.OnPlayerSkinUpdate(true, settingUpdate.SkinId);
            } else {
                _playerManager.OnPlayerSkinUpdate(false, settingUpdate.SkinId, settingUpdate.Id);
            }
        }

        if (settingUpdate.UpdateTypes.Contains(PlayerSettingUpdateType.Crest)) {
            if (!_playerData.TryGetValue(settingUpdate.Id, out var playerData)) {
                Logger.Warn($"Received crest update, but player with ID: {settingUpdate.Id} is not in local mapping");
            } else {
                Logger.Info($"Received crest update for player: {settingUpdate.Id}, {settingUpdate.CrestType}");
                playerData.CrestType = settingUpdate.CrestType;
            }
        }
    }

    /// <summary>
    /// Callback method for when a save update is received.
    /// </summary>
    /// <param name="saveUpdate">The SaveUpdate packet data.</param>
    private void OnSaveUpdate(SaveUpdate saveUpdate) {
        if (!_fullSynchronisation) {
            return;
        }

        _saveManager.UpdateSaveWithData(saveUpdate);
    }

    /// <summary>
    /// Callback method for when another player rested at a bench: reset the semi-persistent items locally.
    /// </summary>
    /// <param name="data">The SemiReset packet data.</param>
    private void OnSemiReset(SemiResetData data) {
        if (!_fullSynchronisation) {
            return;
        }

        _saveManager.ApplyRemoteSemiReset(data.Removed);

        foreach (var newer in data.Newer) {
            OnSaveUpdate(newer);
        }
    }

    /// <summary>
    /// Callback method for when the net client is timed out.
    /// </summary>
    private void OnTimeout() {
        if (!_netClient.IsConnected) {
            return;
        }

        Logger.Info("Connection to server timed out, moving to main menu");

        _bossDeathManager.RiseBeforeLeaving();
        if (_fullSynchronisation) {
            _saveManager.EndSession("timeout");
        }

        _uiManager.ReturnToMainMenuFromGame(true, Texts.Get("errors.session.timed_out"));

        Disconnect();
    }

    /// <summary>
    /// Callback method for when the equipped crest is changed. Used to network the new crest to the server.
    /// </summary>
    /// <param name="orig">The original method as an action.</param>
    /// <param name="crestId">The new crest ID as a string.</param>
    private void OnSetEquippedCrest(Action<string> orig, string crestId) {
        if (!_netClient.IsConnected) {
            orig(crestId);
            return;
        }

        // Store the currently used crest ID before the original method is executed
        var currentCrestId = PlayerData.instance.CurrentCrestID;

        // Execute original method
        orig(crestId);

        // If the crest ID is the same as the one we had equipped, we don't need to network anything to the server
        if (currentCrestId == crestId) {
            return;
        }

        Logger.Info($"Player's Crest has changed from '{currentCrestId}' to '{crestId}', networking to server");

        try {
            // An empty ID makes the game substitute its first crest, so use the crest that is now equipped
            var effectiveId = string.IsNullOrEmpty(crestId) ? PlayerData.instance.CurrentCrestID : crestId;
            var crestType = CrestTypeExt.TryFromInternal(effectiveId);
            _netClient.UpdateManager.AddPlayerSettingUpdate(crestType: crestType);
        } catch (Exception e) {
            Logger.Error($"Could not network crest change to '{crestId}': {e}");
        }
    }

    #endregion

    #region IClientManager methods

    /// <inheritdoc />
    public IClientPlayer? GetPlayer(ushort id) {
        return TryGetPlayer(id, out var player) ? player : null;
    }

    /// <inheritdoc />
    public bool TryGetPlayer(ushort id, out IClientPlayer? player) {
        var found = _playerData.TryGetValue(id, out var playerData);
        player = playerData;

        return found;
    }

    #endregion
}
