// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Save;
using SSMP.Game.Client.Teleport;
using SSMP.Game.World;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Spectate;

/// <summary>
/// Watching a living player anywhere in the world: the room of the watched player is loaded in the own game, with the
/// hero put away (<see cref="SpectatorHero"/>). Nothing of it may change anything:
/// <list type="bullet">
/// <item>The server does not count a spectator as being in any room, it only sends them what happens in the room they
/// look at.</item>
/// <item>The character is taken down at the start and put back at the end, with what the others changed meanwhile, and
/// the game writes no save in between.</item>
/// </list>
/// </summary>
internal class WorldSpectator : IWorldSpectator {
    private const float FadeSeconds = 0.3f;

    /// <summary>How fast another color than black is laid over the screen at the end.</summary>
    private const float VeilSeconds = 0.15f;

    /// <summary>Seconds after a load for the server's word about the room and for the camera to find its place.</summary>
    private const float SettleSeconds = 0.35f;

    /// <summary>Seconds after which a room is shown even though the watched player is not there to be seen.</summary>
    private const float ShowAnywaySeconds = 2f;

    /// <summary>Seconds the last picture stays while the watched player is between two rooms.</summary>
    private const float BetweenRoomsSeconds = 3f;

    /// <summary>Seconds a cutscene of the own game holds back the next room.</summary>
    private const float OwnCutsceneSeconds = 10f;

    /// <summary>Seconds after which a lost connection that did not lead to the menu ends the watching anyway.</summary>
    private const float NoMenuSeconds = 30f;

    /// <summary>Seconds with nothing to watch before the loaded room is shown.</summary>
    private const float AloneSeconds = 2f;

    /// <summary>
    /// The places among the choices, after all players: the one in slot 0 has this number, each further slot the number
    /// below.
    /// </summary>
    private const ushort PlaceChoice = ushort.MaxValue;

    private const ushort MostPlaces = 4;

    private static bool IsPlace(ushort? choice) => choice > PlaceChoice - MostPlaces;

    /// <summary>Whether the local player watches right now. Much of the client keeps still then.</summary>
    public static bool IsSpectating { get; private set; }

    /// <summary>Whether a room is being loaded for watching: leaving for the menu has to wait for it.</summary>
    public static bool IsLoadingRoom =>
        IsSpectating && global::GameManager.SilentInstance is { IsInSceneTransition: true };

    private readonly NetClient _netClient;
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;
    private readonly ClientTeleportManager _teleportManager;
    private readonly SaveManager _saveManager;
    private readonly Func<Gamemode> _gamemode;

    private readonly SpectatorHero _hero = new();
    private readonly WatchView _view = new();
    private readonly WatchColours _colours = new();
    private readonly WatchMasks _masks = new();
    private readonly WatchHud _hud = new();
    private readonly HudReporter _reporter;
    private readonly WatchText _text = new();

    private Func<IReadOnlyCollection<ushort>> _targets = () => [];
    private Func<IReadOnlyList<WatchPlace>>? _places;

    /// <summary>The chosen place as of the last choosing.</summary>
    private WatchPlace? _spot;

    /// <summary>The place was chosen by hand: a player who turns up does not take over.</summary>
    private bool _placeChosen;

    /// <summary>A player's id, a place's number (see <see cref="PlaceChoice"/>), or null.</summary>
    private ushort? _target;
    private ushort? _preferred;

    /// <summary>What the server last said about the watched player.</summary>
    private SpectateViewData? _where;

    /// <summary>The room that is loaded for watching, empty while there is none.</summary>
    private string _room = "";

    /// <summary>Whose visit of the loaded room is followed, and which one.</summary>
    private ushort _visitOf;

    private ushort _visit;

    /// <summary>The followed player left the loaded room since it was loaded: it has to be loaded again.</summary>
    private bool _stale;

    private ushort _loads;
    private bool _needsRoom;

    /// <summary>The room that is being loaded, with the visit it is loaded for, or null.</summary>
    private SpectateViewData? _loading;

    private float _loadStart;

    /// <summary>A visit of a room that could not be loaded: not tried again.</summary>
    private (string Scene, ushort Visit) _failed;

    private bool _dark;
    private float _darkAt;
    private float _showAt;
    private float _awaySince;
    private float _cutsceneSince;
    private string _waiting = "";
    private bool _snap;

    private bool _blackWhenAlone;

    /// <summary>Since when there is nothing to watch, 0 while there is.</summary>
    private float _aloneSince;

    /// <summary>The loaded room has been lit since then.</summary>
    private bool _litAlone;

    /// <summary>Where the camera last looked, or the hero lay at the start.</summary>
    private (string Room, Vector3 Position) _seenAt;

    private bool _ending;
    private Action? _ended;

    /// <summary>Where the debug command started, null for any other watching.</summary>
    private (string Scene, Vector2 Position)? _debugReturn;

    private Hook? _saveHook;
    private Hook? _restorePointHook;
    private Hook? _levelStateHook;
    private Hook? _titleHook;

    public WorldSpectator(
        NetClient netClient,
        Dictionary<ushort, ClientPlayerData> playerData,
        ClientTeleportManager teleportManager,
        SaveManager saveManager,
        Func<Gamemode> gamemode
    ) {
        _netClient = netClient;
        _playerData = playerData;
        _teleportManager = teleportManager;
        _saveManager = saveManager;
        _gamemode = gamemode;
        _reporter = new HudReporter(netClient);
    }

    public bool IsActive => IsSpectating;

    public ushort? Target => IsSpectating && !IsPlace(_target) ? _target : null;

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterClientUpdatePacketHandler<SpectateViewData>(ClientUpdatePacketId.Spectate, OnView);
        packetManager.RegisterClientUpdatePacketHandler<SpectateHudViewData>(
            ClientUpdatePacketId.SpectateHud, _hud.OnValues
        );
        packetManager.RegisterClientUpdatePacketHandler<SpectateHudWantedData>(
            ClientUpdatePacketId.SpectateHudWanted, _reporter.OnWanted
        );
        MonoBehaviourUtil.Instance.OnUpdateEvent += _reporter.Update;
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.Spectate);
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.SpectateHud);
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.SpectateHudWanted);
        MonoBehaviourUtil.Instance.OnUpdateEvent -= _reporter.Update;
    }

    public bool AtPlace => IsSpectating && IsPlace(_target);

    public void Begin(
        Func<IReadOnlyCollection<ushort>> targets, Func<IReadOnlyList<WatchPlace>>? places = null,
        bool blackWhenAlone = false
    ) {
        if (IsSpectating) return;

        // Left over from the last time if no room was loaded after it
        DropLevelStateHook();
        try {
            _saveManager.BeginSpectating();
            // The opening credits play in whatever room a character first gets to, and are not the watcher's to see.
            // With the rest of the character this is put back at the end
            PlayerData.instance.openingCreditsPlayed = true;
            HookSaves();
            HookTitles();
        } catch (Exception e) {
            // Better to watch nothing than to let rooms write into the character unchecked
            Logger.Error($"Could not start spectating:\n{e}");
            Unhook();
            _saveManager.DropSpectating();
            return;
        }

        IsSpectating = true;
        _targets = targets;
        _places = places;
        _spot = null;
        _placeChosen = false;
        _target = _preferred = null;
        _where = null;
        _room = "";
        _loading = null;
        _failed = default;
        _dark = false;
        _stale = false;
        _awaySince = _cutsceneSince = 0f;
        _waiting = "";
        _ending = false;
        _ended = null;
        _debugReturn = null;
        _needsRoom = false;
        _blackWhenAlone = blackWhenAlone;
        _aloneSince = 0f;
        _litAlone = false;
        _seenAt = HeroController.SilentInstance is { } hero
            ? (SceneUtil.GetCurrentSceneName(), hero.transform.position)
            : default;

        // The picture stays where it is until there is another room to show
        global::GameManager.instance.cameraCtrl.FreezeInPlace(true);
        _hero.Hold();
        _hud.Begin();
        // The server takes the player out of their room with this
        Send();
        TestEventLog.Log("spectate_world_started", ("scene", SceneUtil.GetCurrentSceneName()));
        MonoBehaviourUtil.Instance.StartCoroutine(Run());
    }

    public void End(Action ended) {
        if (!IsSpectating || _ending) return;

        _ending = true;
        _ended = ended;
    }

    public void EndBehind(Color veil, Action ended) {
        if (!IsSpectating || _ending) return;

        // Counts as the black of the end: nothing else is laid over it
        _dark = true;
        _darkAt = Time.unscaledTime;
        Watching.Fade(veil, VeilSeconds);
        End(ended);
    }

    /// <summary>
    /// <c>/debug spectate &lt;name&gt;</c> and <c>off</c>: watch from a living hero, who comes back to where it was.
    /// </summary>
    public void Debug(string argument) {
        if (argument == "off") {
            if (!IsSpectating || _debugReturn is not { } back) {
                Say("Not spectating by command");
                return;
            }

            End(() => {
                if (!_teleportManager.TryLoadAt(back.Scene, back.Position)) Say("Could not go back, use /return force");
            });
            return;
        }

        if (IsSpectating) {
            Say("Already spectating, /debug spectate off ends it");
            return;
        }

        if (!_netClient.IsConnected || _gamemode() != Gamemode.Standard) {
            Say("Only in a Standard world");
            return;
        }

        if (!ClientTeleportManager.CanTeleportNow(out var reason)) {
            Say(reason);
            return;
        }

        var player = _playerData.Values.FirstOrDefault(
            p => string.Equals(p.Username, argument, StringComparison.OrdinalIgnoreCase)
        );
        if (player == null) {
            Say($"No player '{argument}'");
            return;
        }

        var scene = SceneUtil.GetCurrentSceneName();
        Vector2 position = HeroController.instance.transform.position;
        Begin(() => _playerData.Keys.ToList());
        if (!IsSpectating) return;

        _debugReturn = (scene, position);
        _preferred = player.Id;
    }

    private static void Say(string message) => UiManager.InternalChatBox.AddMessage(message);

    private void OnView(SpectateViewData data) {
        if (IsSpectating) _where = data;
    }

    private void Send() {
        if (!_netClient.IsConnected) return;

        _netClient.UpdateManager.SetPacketData(
            ServerUpdatePacketId.Spectate,
            new SpectateData {
                Active = IsSpectating,
                HasTarget = Target != null,
                Target = Target ?? 0,
                Loaded = _room,
                Load = _loads,
                NeedsRoom = _needsRoom
            }
        );
    }

    private static bool IsAtMenu() =>
        global::GameManager.SilentInstance is not { } gameManager || gameManager.GameState == GameState.MAIN_MENU ||
        SceneUtil.GetCurrentSceneName() == "Menu_Title";

    private IEnumerator Run() {
        var start = Time.unscaledTime;

        while (true) {
            if (!_netClient.IsConnected || EventHooks.IsReturningToMainMenu || IsAtMenu()) break;

            var done = false;
            try {
                _hero.Hold();
                if (!_ending) _hud.Update(Target);
                if (!_ending) Tick();
                else done = ReadyToEnd();
            } catch (Exception e) {
                Logger.Error($"Spectating failed:\n{e}");
            }

            if (done) {
                Finish("ended", start);
                yield break;
            }

            yield return null;
        }

        // To the menu: no room is loaded any more and nothing is saved until the game is there
        var reason = _netClient.IsConnected ? "menu" : "disconnect";
        _text.Set(null);
        _hud.Restore();
        _colours.Restore();
        var since = Time.unscaledTime;
        while (!IsAtMenu() && (EventHooks.IsReturningToMainMenu || Time.unscaledTime - since < NoMenuSeconds)) {
            try {
                _hero.Hold();
            } catch (Exception e) {
                Logger.Warn($"Could not hold the spectator's hero: {e.Message}");
            }

            yield return null;
        }

        if (!IsAtMenu()) {
            // Nothing took the player away: put everything back where they are
            Finish(reason + "_no_menu", start, false);
            yield break;
        }

        _view.Restore();
        _masks.Restore();
        _hero.Release();
        Unhook();
        _saveManager.DropSpectating();
        IsSpectating = false;
        TestEventLog.Log("spectate_world_ended", ("reason", reason), ("seconds", Time.unscaledTime - start));
    }

    /// <summary>Under black, with no load running.</summary>
    private bool ReadyToEnd() {
        _text.Set(null);
        Darken();
        var gameManager = global::GameManager.instance;
        return Time.unscaledTime - _darkAt >= FadeSeconds && !gameManager.isPaused &&
               !gameManager.IsInSceneTransition && !_teleportManager.IsTeleporting;
    }

    private void Finish(string reason, float start, bool callBack = true) {
        var ended = _ended;
        _ended = null;
        _text.Set(null);
        _colours.Restore();
        try {
            _view.Restore();
            _masks.Restore();
            _hero.Release();
            _saveManager.EndSpectating();
        } catch (Exception e) {
            Logger.Error($"Could not put everything back after spectating:\n{e}");
        }

        // After the character is back: the display is drawn from it
        _hud.Restore();

        // The save hooks go now. What the watched room would note on leaving it stays out until it is left
        _saveHook?.Dispose();
        _saveHook = null;
        _restorePointHook?.Dispose();
        _restorePointHook = null;
        _titleHook?.Dispose();
        _titleHook = null;
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnRoomLeft;

        IsSpectating = false;
        _target = null;
        _room = "";
        Send();

        try {
            var cameras = GameCameras.SilentInstance;
            if (cameras != null && PlayerData.instance.bindCutscenePlayed) cameras.HUDIn();
        } catch (Exception e) {
            Logger.Warn($"Could not show the HUD: {e.Message}");
        }

        TestEventLog.Log(
            "spectate_world_ended", ("reason", reason), ("seconds", Time.unscaledTime - start),
            ("scene", SceneUtil.GetCurrentSceneName())
        );
        if (callBack) ended?.Invoke();
        else Watching.Fade(new Color(0f, 0f, 0f, 0f), FadeSeconds);
    }

    private void Tick() {
        var gameManager = global::GameManager.instance;
        if (_loading != null) {
            TickLoading(gameManager);
            return;
        }

        // Without the pause menu a spectator could not quit
        PlayerData.instance.disablePause = false;
        // No loads and no choosing while paused
        if (gameManager.isPaused) return;

        // The game went somewhere by itself
        if (_room.Length > 0 && SceneUtil.GetCurrentSceneName() != _room) {
            _room = "";
            Send();
            _colours.Restore();
        }

        var choices = Choose();
        if (_target is not { } target) {
            _text.Set(null);
            ShowAlone(gameManager);
            return;
        }

        _aloneSince = 0f;
        _litAlone = false;

        string name, label;
        SpectateViewData? where;
        if (IsPlace(target)) {
            name = "place";
            label = Watching.PlaceLabel(_spot!.Label, choices);
            where = new SpectateViewData { Target = target, Scene = _spot.Scene };
        } else {
            name = _playerData.TryGetValue(target, out var player) ? player.Username : "?";
            label = Watching.Label(name, choices);
            where = _where != null && _where.Target == target ? _where : null;
        }

        if (where != null && _room.Length > 0) {
            if (target == _visitOf) _stale |= where.Scene != _room || where.Visit != _visit;
            if (where.Scene == _room && !(_stale && target == _visitOf)) {
                _visitOf = target;
                _visit = where.Visit;
                _stale = false;
                Follow(gameManager, target, label);
                return;
            }
        }

        if (where == null || where.Scene.Length == 0) {
            // A change of rooms takes a moment: the picture stays for that long
            if (_awaySince <= 0f) _awaySince = Time.unscaledTime;
            Freeze(gameManager);
            if (Time.unscaledTime - _awaySince >= BetweenRoomsSeconds) Wait(name, label, "away");
            else _text.Set(label);

            return;
        }

        _awaySince = 0f;
        var active = SceneUtil.GetCurrentSceneName();
        // A memory is only left the game's own way and only entered through it
        if (RespawnHelper.IsMemoryPlace(where.Scene) || RespawnHelper.IsMemoryPlace(active)) {
            if (where.Scene != active) {
                Wait(name, label, "memory");
                return;
            }

            // In it already: watched as it is
            Take(where, needsRoom: false);
            return;
        }

        if (SceneUtil.IsNonGameplayScene(where.Scene)) {
            Wait(name, label, "cutscene");
            return;
        }

        if (_failed == (where.Scene, where.Visit)) {
            Wait(name, label, "load_failed");
            return;
        }

        _waiting = "";
        _text.Set(label);
        Darken();
        if (Time.unscaledTime - _darkAt < FadeSeconds || !MayLoad(gameManager)) return;

        _room = "";
        Send();
        _colours.Restore();
        if (!_teleportManager.TryLoadUnseen(where.Scene, SpectatorHero.Spot)) return;

        _loading = where;
        _loadStart = Time.unscaledTime;
    }

    /// <summary>Pick what is watched: a player or the place. Returns the number of choices.</summary>
    private int Choose() {
        var candidates = _targets().Where(_playerData.ContainsKey).OrderBy(id => id).ToList();
        var players = candidates.Count;
        var places = _places?.Invoke() ?? [];
        candidates.AddRange(places.Select(p => (ushort) (PlaceChoice - p.Slot)));
        ushort? next = null;
        if (candidates.Count > 0) {
            // The place was only watched for want of players
            var fresh = _target is null || IsPlace(_target) && !_placeChosen && players > 0;
            if (fresh && _preferred is { } preferred && candidates.Contains(preferred)) next = preferred;
            // Someone in this room first
            else if (fresh) {
                next = candidates
                    .OrderByDescending(id => _playerData.TryGetValue(id, out var p) && p.IsInLocalScene)
                    .First();
            } else {
                next = Watching.Next(candidates, _target);
                if (IsPlace(next) && !IsPlace(_target) && candidates.Contains(_target!.Value)) {
                    _placeChosen = true;
                }
            }
        }

        // Every time: a place moves, or another one takes its number
        _spot = IsPlace(next) ? places.First(p => p.Slot == PlaceChoice - next!.Value) : null;
        if (next == _target) return candidates.Count;

        if (!IsPlace(next)) _placeChosen = false;
        _target = next;
        _awaySince = 0f;
        _snap = false;
        Send();
        TestEventLog.Log(
            "spectate_world_target", ("choices", candidates.Count),
            ("target", IsPlace(next) ? _spot!.Label :
                next is { } id && _playerData.TryGetValue(id, out var player) ? player.Username : null)
        );
        return candidates.Count;
    }

    private void Follow(global::GameManager gameManager, ushort target, string label) {
        _awaySince = 0f;
        _waiting = "";
        _text.Set(label);

        Vector3? at = null;
        if (IsPlace(target)) at = new Vector3(_spot!.X, _spot.Y);
        else if (PlayerTargetRegistry.GetRemotePlayerObject(target) is { activeInHierarchy: true } seen) {
            at = seen.transform.position;
        }

        if (at is { } spot) {
            _seenAt = (_room, spot);
            // The light before the darkness, which keeps its own place
            _colours.Follow(spot);
            _masks.Follow(spot);
            Watching.Aim(gameManager.cameraCtrl, _view, spot, ref _snap);
        } else Freeze(gameManager);

        if (_dark && Time.unscaledTime >= _showAt &&
            (at != null || Time.unscaledTime >= _showAt + ShowAnywaySeconds)) {
            Lighten();
        }
    }

    /// <summary>
    /// There is neither a player nor a place: the run is over, or the last of a side is dead. The loaded room is seen
    /// as it is, the hero stays put away.
    /// </summary>
    private void ShowAlone(global::GameManager gameManager) {
        Freeze(gameManager);
        var room = SceneUtil.GetCurrentSceneName();
        if (_blackWhenAlone || RespawnHelper.IsMemoryPlace(room) || SceneUtil.IsNonGameplayScene(room)) {
            Darken();
            _aloneSince = 0f;
            _litAlone = false;
            return;
        }

        if (_aloneSince <= 0f) {
            _aloneSince = Time.unscaledTime;
            _snap = true;
        }

        if (Time.unscaledTime - _aloneSince < AloneSeconds) return;

        // The darkness at the screen's edges has to come from the parked hero to where the camera looks
        if (_seenAt.Room == room) {
            _colours.Follow(_seenAt.Position);
            _masks.Follow(_seenAt.Position);
            Watching.Aim(gameManager.cameraCtrl, _view, _seenAt.Position, ref _snap);
        }

        if (_litAlone) return;

        // Also lifts a black that the caller laid before the start
        _litAlone = true;
        Lighten();
        TestEventLog.Log("spectate_world_alone", ("scene", room));
    }

    private static void Freeze(global::GameManager gameManager) {
        var camera = gameManager.cameraCtrl;
        if (camera.mode != CameraController.CameraMode.FROZEN) camera.FreezeInPlace(true);
    }

    /// <summary>The watched player cannot be shown: black, and why.</summary>
    private void Wait(string name, string label, string why) {
        Darken();
        _text.Set(label);
        if (_waiting == why) return;

        _waiting = why;
        TestEventLog.Log("spectate_world_wait", ("reason", why), ("target", name), ("scene", _where?.Scene));
    }

    private bool MayLoad(global::GameManager gameManager) {
        if (gameManager.IsInSceneTransition || _teleportManager.IsTeleporting || BossSceneController.IsTransitioning) {
            return false;
        }

        if (gameManager.GameState is GameState.PLAYING or GameState.ENTERING_LEVEL) {
            _cutsceneSince = 0f;
            return true;
        }

        if (_cutsceneSince <= 0f) _cutsceneSince = Time.unscaledTime;
        return Time.unscaledTime - _cutsceneSince >= OwnCutsceneSeconds;
    }

    private void TickLoading(global::GameManager gameManager) {
        if (_teleportManager.IsTeleporting || gameManager.IsInSceneTransition) return;

        var wanted = _loading!;
        _loading = null;
        _cutsceneSince = 0f;
        var ok = SceneUtil.GetCurrentSceneName() == wanted.Scene;
        TestEventLog.Log(
            "spectate_world_room", ("scene", wanted.Scene), ("ok", ok),
            ("milliseconds", (int) ((Time.unscaledTime - _loadStart) * 1000f))
        );
        // The darkness, camera zones and colours belong to the room before
        _view.Restore();
        _colours.Restore();
        // The game may have faded in by itself: black again at once, not from where that got to
        _dark = true;
        _darkAt = Time.unscaledTime;
        Watching.Fade(Color.black, 0f);

        if (ok) Take(wanted, needsRoom: true);
        else _failed = (wanted.Scene, wanted.Visit);
    }

    /// <summary>The loaded room is the one to watch.</summary>
    private void Take(SpectateViewData where, bool needsRoom) {
        _room = where.Scene;
        _visitOf = where.Target;
        _visit = where.Visit;
        _stale = false;
        _needsRoom = needsRoom;
        _loads++;
        _snap = true;
        _showAt = Time.unscaledTime + SettleSeconds;
        Send();
    }

    private void Darken() {
        if (_dark) return;

        _dark = true;
        _darkAt = Time.unscaledTime;
        Watching.Fade(Color.black, FadeSeconds);
    }

    private void Lighten() {
        _dark = false;
        Watching.Fade(new Color(0f, 0f, 0f, 0f), FadeSeconds);
    }

    /// <summary>
    /// The game writes no save and notes nothing of the rooms while watching: whatever ends the game then, the save of
    /// the character stays as it was at the start.
    /// </summary>
    private void HookSaves() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = typeof(global::GameManager);
        _saveHook = new Hook(
            type.GetMethod("SaveGame", flags, null, [
                typeof(int), typeof(Action<bool>), typeof(bool), typeof(AutoSaveName)
            ], null),
            (Action<Action<global::GameManager, int, Action<bool>, bool, AutoSaveName>, global::GameManager, int,
                Action<bool>, bool, AutoSaveName>) OnSaveGame
        );
        _restorePointHook = new Hook(
            type.GetMethod("CreateRestorePoint", flags, null, [
                typeof(int), typeof(AutoSaveName), typeof(Action<bool>)
            ], null),
            (Action<Action<global::GameManager, int, AutoSaveName, Action<bool>>, global::GameManager, int,
                AutoSaveName, Action<bool>>) OnCreateRestorePoint
        );
        _levelStateHook = new Hook(
            type.GetMethod("SaveLevelState", flags),
            (Action<Action<global::GameManager>, global::GameManager>) OnSaveLevelState
        );
    }

    /// <summary>A watched room does not greet the watcher with the name of its area.</summary>
    private void HookTitles() {
        try {
            _titleHook = new Hook(
                typeof(AreaTitleController).GetMethod(
                    "Play", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [], null
                ),
                (Action<Action<AreaTitleController>, AreaTitleController>) ((_, _) => { })
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hold back area titles while watching: {e.Message}");
        }
    }

    private static void OnSaveGame(
        Action<global::GameManager, int, Action<bool>, bool, AutoSaveName> orig,
        global::GameManager self,
        int slot,
        Action<bool> callback,
        bool withAutoSave,
        AutoSaveName autoSaveName
    ) {
        TestEventLog.Log("spectate_world_save_held", ("slot", slot));
        callback?.Invoke(true);
    }

    private static void OnCreateRestorePoint(
        Action<global::GameManager, int, AutoSaveName, Action<bool>> orig,
        global::GameManager self,
        int slot,
        AutoSaveName autoSaveName,
        Action<bool> callback
    ) => callback?.Invoke(true);

    private static void OnSaveLevelState(Action<global::GameManager> orig, global::GameManager self) { }

    private void OnRoomLeft(UnityEngine.SceneManagement.Scene from, UnityEngine.SceneManagement.Scene to) =>
        DropLevelStateHook();

    private void DropLevelStateHook() {
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnRoomLeft;
        _levelStateHook?.Dispose();
        _levelStateHook = null;
    }

    private void Unhook() {
        _saveHook?.Dispose();
        _saveHook = null;
        _restorePointHook?.Dispose();
        _restorePointHook = null;
        _titleHook?.Dispose();
        _titleHook = null;
        DropLevelStateHook();
    }
}
