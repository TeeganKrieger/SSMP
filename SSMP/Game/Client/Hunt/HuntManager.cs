// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Run;
using SSMP.Game.Client.Spectate;
using SSMP.Game.Client.World;
using SSMP.Game.World;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Update;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Hunt;

/// <summary>
/// The players' part of a Manhunt match (docs/design/manhunt-build.md): it fills and answers <see cref="HuntLink"/>,
/// holds, hides and spawns the own hero as the match says, keeps hunters from changing the world and takes the game
/// back to the lobby. Outside of a Manhunt world it does nothing.
/// </summary>
internal partial class HuntManager {
    private const float TickSeconds = 0.2f;
    private const float LoadedSeconds = 3f;

    /// <summary>From the decision to the way back to the lobby: the show is black by then (<c>HuntShow</c>).</summary>
    private const float ResultSeconds = 5f;

    /// <summary>Without a result the screen only fades first.</summary>
    private const float QuietSeconds = 0.6f;

    /// <summary>When the match was decided, 0 while it is open.</summary>
    private float _decidedAt;

    private readonly HuntLink _link = HuntLink.Current;
    private readonly NetClient _netClient;
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;
    private readonly WorldSession _worldSession;
    private readonly BossDeathManager _bossDeath;
    private readonly IWorldSpectator _spectator;
    private readonly Func<string> _username;
    private readonly Action _leaveForLobby;

    private bool _registered;
    private bool _loaded;
    private float _nextTick;
    private float _nextLoaded;
    private float _leaveAt;

    // Below the line of a watcher, who may still be watching when the match ends
    private readonly WatchText _text = new(855f);
    private readonly Run.CocoonMap _map = new();
    private readonly HuntAlarm _alarm = new();
    private List<HuntSighting> _sightings = [];

    /// <summary>The map that was shown last and not closed since.</summary>
    private GameMap? _openMap;

    public HuntManager(
        NetClient netClient,
        Dictionary<ushort, ClientPlayerData> playerData,
        WorldSession worldSession,
        BossDeathManager bossDeath,
        RunManager runManager,
        IWorldSpectator spectator,
        Func<string> username,
        Action leaveForLobby
    ) {
        _netClient = netClient;
        _playerData = playerData;
        _worldSession = worldSession;
        _bossDeath = bossDeath;
        _spectator = spectator;
        _username = username;
        _leaveForLobby = leaveForLobby;

        worldSession.CharacterPicked += _ => {
            _loaded = false;
            ResetCharacter();
        };
        worldSession.CharacterLoading += OnLoading;
        runManager.Died += () => SendDeath();
    }

    /// <summary>Whether the game holds the character of a match.</summary>
    private bool Active => _loaded && _worldSession.Gamemode == Gamemode.Manhunt && _worldSession.HoldsCharacter;

    private HuntTeam Team => _link.OwnTeam;
    private HuntRole Role => _link.Own?.Role ?? HuntRole.None;
    private bool Hunter => Active && Team == HuntTeam.Hunter;

    /// <summary>Whether the own hero is out of the game for now: dead, waiting, watching or held.</summary>
    public bool IsOut => Active && (_life != Life.Alive || _held);

    public void RegisterHooks() {
        if (_registered) return;

        _registered = true;
        _link.Send = OnAction;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
        EventHooks.GameMapPositionCompassAndCorpse += OnMapShown;
        EventHooks.GameMapCloseQuickMap += OnMapClosed;
        RegisterRuleHooks();
        // After the death modes: who does not die the way of Steel Soul is handled here before them
        _deathsBefore = EventHooks.InterceptsDeath;
        EventHooks.InterceptsDeath = _deaths = OnDeath;
    }

    public void DeregisterHooks() {
        if (!_registered) return;

        _registered = false;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
        EventHooks.GameMapPositionCompassAndCorpse -= OnMapShown;
        EventHooks.GameMapCloseQuickMap -= OnMapClosed;
        DeregisterRuleHooks();
        if (EventHooks.InterceptsDeath == _deaths) EventHooks.InterceptsDeath = _deathsBefore;

        _link.Send = null;
        ResetCharacter();
        _loaded = false;
        _map.Clear();
        _openMap = null;
        _sightings = [];
        _link.Clear();
    }

    public void RegisterPacketHandlers(PacketManager packetManager) =>
        packetManager.RegisterClientUpdatePacketHandler<RunData>(ClientUpdatePacketId.Hunt, OnData);

    public void DeregisterPacketHandlers(PacketManager packetManager) =>
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.Hunt);

    /// <summary>The character has entered the game.</summary>
    public void OnCharacterLoaded() {
        _loaded = true;
        if (!Active) return;

        _nextLoaded = 0f;
        TestEventLog.Log(
            "hunt_character", ("team", Team.ToString()), ("role", Role.ToString()),
            ("phase", _link.Status?.Phase.ToString())
        );
    }

    private void ResetCharacter() {
        _leaveAt = _decidedAt = 0f;
        ResetLife();
        ResetRuleState();
        _text.Set(null);
    }

    private void OnData(RunData data) {
        // Handlers run a frame after the packet: one may come after the session it belongs to has ended
        if (!_netClient.IsConnected) return;

        HuntMessage message;
        try {
            message = data.Read<HuntMessage>();
        } catch (Exception e) {
            Logger.Error($"Could not read a message of the match:\n{e}");
            return;
        }

        if (message.Status is { } status) OnStatus(status);
        if (message.Notice is { } notice) OnNotice(notice);
    }

    private void OnStatus(HuntStatus status) {
        var own = status.Players.FirstOrDefault(
            p => string.Equals(p.Name, _username(), StringComparison.OrdinalIgnoreCase)
        );
        var before = (_link.Status?.Phase, _link.Own?.Role, _link.OwnTeam);
        _link.Receive(status, own?.Id ?? _link.OwnId);
        if (status.Phase == HuntPhase.Loading) _decidedAt = 0f;
        if (status.Decided != null && _decidedAt <= 0f) {
            _decidedAt = Time.unscaledTime;
            OnDecided();
        }
        var after = ((HuntPhase?) status.Phase, own?.Role, own?.Team ?? HuntTeam.None);
        if (before != after) {
            TestEventLog.Log(
                "hunt_status", ("phase", status.Phase.ToString()), ("role", own?.Role.ToString()),
                ("team", own?.Team.ToString()), ("clock", (int) status.Clock), ("spawnAt", own?.SpawnAt)
            );
        }

        _worldSession.OnHuntStatus();
    }

    private void OnNotice(HuntNotice notice) {
        _link.Receive(notice);
        if (notice.Alarm) {
            _alarm.Play();
            TestEventLog.Log("hunt_alarm");
        }

        if (notice.Sightings is { } sightings) {
            _sightings = sightings;
            // Also on a map that is open: the marks go when the lifeline is over
            if (_openMap != null) ShowSightings(_openMap);
            TestEventLog.Log("hunt_sightings", ("count", sightings.Count));
        }
    }

    /// <summary>What the menus, the HUD or this part itself send.</summary>
    private void OnAction(HuntAction action) {
        if (!_netClient.IsConnected) return;

        // The station that a hunter chose is where this game puts them once the server has said yes. One chosen ahead
        // of the time is only kept: it is asked for when the time is near
        if (action.Kind == HuntActionKind.Spawn && !NoteSpawn(action.Id)) return;
        _netClient.UpdateManager.AddHuntAction(action);
        TestEventLog.Log("hunt_action", ("kind", action.Kind.ToString()), ("id", action.Id), ("amount", action.Amount));
    }

    private void Send(HuntActionKind kind, string? id = null) => OnAction(new HuntAction { Kind = kind, Id = id });

    private void OnUpdate() {
        try {
            if (Active) HoldEveryFrame();
            if (Time.unscaledTime < _nextTick) return;

            _nextTick = Time.unscaledTime + TickSeconds;
            UpdateLeaving();
            if (!Active) return;

            UpdateLoaded();
            UpdateLife();
            UpdateRules();
        } catch (Exception e) {
            _nextTick = Time.unscaledTime + 2f;
            Logger.Error($"Update of the match failed:\n{e}");
        }
    }

    private void UpdateLoaded() {
        if (_link.Status?.Phase != HuntPhase.Loading || !InRoom() || Time.unscaledTime < _nextLoaded) return;

        _nextLoaded = Time.unscaledTime + LoadedSeconds;
        Send(HuntActionKind.Loaded);
    }

    /// <summary>
    /// The match is over, or it gave the player another character (a runner who turned): the game leaves for the menu
    /// and joins again, and finds the lobby or the new character there.
    /// </summary>
    private void UpdateLeaving() {
        var status = _link.Status;
        var other = _link.Own?.Character is { Length: > 0 } id && id != _worldSession.CharacterId;
        if (!Active || status == null || status.Phase != HuntPhase.Lobby && !other) {
            _leaveAt = 0f;
            return;
        }

        if (_leaveAt <= 0f) {
            var over = status.Phase == HuntPhase.Lobby;
            var end = over ? _link.Recap : null;
            _leaveAt = !over ? Time.unscaledTime + 3f
                : _decidedAt > 0f ? _decidedAt + ResultSeconds
                : Time.unscaledTime + QuietSeconds;
            var line = !over ? Texts.Get("manhunt.leaving.turned")
                : end?.Winner == HuntTeam.Runner ? Texts.Get("manhunt.leaving.runners_won")
                : end?.Winner == HuntTeam.Hunter ? Texts.Get("manhunt.leaving.hunters_won")
                : Texts.Get("manhunt.leaving.over");
            // The end has its own show; who turned has no other word of it
            if (!over) _text.Set(line);
            UiManager.InternalChatBox.AddMessage(line);
            TestEventLog.Log("hunt_leaving", ("reason", status.Phase == HuntPhase.Lobby ? "end" : "new_character"));
        }

        if (Time.unscaledTime < _leaveAt || !CanLeave()) return;

        _leaveAt = float.MaxValue;
        _text.Set(null);
        _leaveForLobby();
    }

    private static bool CanLeave() {
        var gameManager = global::GameManager.SilentInstance;
        return gameManager != null && !gameManager.IsInSceneTransition && !WorldSpectator.IsLoadingRoom;
    }

    private void OnMapShown(GameMap map) {
        _openMap = map;
        ShowSightings(map);
    }

    private void ShowSightings(GameMap map) {
        if (!Hunter || _sightings.Count == 0) {
            _map.Clear();
            return;
        }

        _map.Show(map, _sightings.Select(s => (s.Scene, s.X, s.Y)).ToList(), map.compassIcon.gameObject);
    }

    private void OnMapClosed(GameMap map) {
        _openMap = null;
        _map.Clear();
    }
}
