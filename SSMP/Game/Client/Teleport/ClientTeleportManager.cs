// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-27: a teleport never ends beyond a gate of the room
// 2026-12-27: the hazard respawn of an arrival is never left on a floor that the battle there can break

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using SSMP.Game.Client.Entity;
using SSMP.Hooks;
using MonoMod.RuntimeDetour;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Teleport;

/// <summary>
/// Client-side manager that performs teleports requested by the server (see <c>/tp</c>), and reports whether the
/// local player is in an active boss arena so that the server can refuse teleports into boss fights.
/// <para>
/// Same scene: the hero is placed at the target position directly, with velocity cleared.
/// Different scene: a regular scene transition is started with the special "dreamGate" entry gate (the game then
/// does not enter through a transition point and leaves the hero where it is). The game's initial placement of the
/// hero at the scene entrance is replaced by placing the hero at the target position (otherwise the game falls back
/// to the first transition point of the scene), and the hero is placed again when the new scene becomes active, when
/// the hero is "in position", and a final time once the transition has finished. The hazard respawn point is moved
/// to the target position as well.
/// </para>
/// </summary>
internal class ClientTeleportManager {
    /// <summary>
    /// Entry gate name that makes the game skip searching for a transition point when entering a scene.
    /// </summary>
    private const string DreamGateEntryName = "dreamGate";

    /// <summary>
    /// Maximum time in seconds that a cross-scene teleport may take before it is considered failed.
    /// </summary>
    private const float TeleportTimeoutSeconds = 30f;

    /// <summary>
    /// Seconds without progress to a next stage before a teleport that has not reached the target scene is aborted
    /// and the transition recovered.
    /// </summary>
    private const float StallAbortSeconds = 12f;

    /// <summary>
    /// Seconds after which a transition that never started at all (game ignored the request) is aborted.
    /// </summary>
    private const float NotStartedAbortSeconds = 3f;

    /// <summary>
    /// Interval in seconds at which a stalled teleport logs its state.
    /// </summary>
    private const float StallLogIntervalSeconds = 4f;

    /// <summary>
    /// Time in seconds after the hero is in position in the new scene, after which we force the game to finish
    /// entering the scene if it has not done so itself.
    /// </summary>
    private const float FinishEnteringFallbackSeconds = 3f;

    /// <summary>
    /// Interval in seconds for checking whether the local player is in a boss fight.
    /// </summary>
    private const float StatusCheckIntervalSeconds = 1f;

    /// <summary>
    /// The net client for sending status updates.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The entity manager, for detecting living bosses in the current scene.
    /// </summary>
    private readonly EntityManager _entityManager;

    /// <summary>
    /// The client player data of remote players, for using their live position when available.
    /// </summary>
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;

    /// <summary>
    /// Function returning whether full synchronisation (entity sync) is enabled on the server.
    /// </summary>
    private readonly Func<bool> _fullSyncFunc;

    /// <summary>
    /// The ID of the last teleport request that was handled, to ignore duplicate deliveries.
    /// </summary>
    private ushort? _lastRequestId;

    /// <summary>
    /// The currently pending cross-scene teleport, or null if none.
    /// </summary>
    private PendingTeleport? _pending;

    /// <summary>
    /// Whether a teleport to another player is under way.
    /// </summary>
    public bool IsTeleporting => _pending != null;

    /// <summary>
    /// The last reported boss fight status.
    /// </summary>
    private bool _lastReportedBossFight;

    /// <summary>Whether a gauntlet runs in the current scene: it counts as a boss fight.</summary>
    public Func<bool>? GauntletRuns { get; set; }

    /// <summary>
    /// Whether the local player is currently in an active boss arena, as reported to the server.
    /// </summary>
    public bool IsInBossFight => _lastReportedBossFight && _lastReportedScene == SceneManager.GetActiveScene().name;

    /// <summary>
    /// The scene of the last reported boss fight status.
    /// </summary>
    private string _lastReportedScene = "";

    /// <summary>
    /// Unscaled time of the next boss fight status check.
    /// </summary>
    private float _nextStatusCheck;

    /// <summary>
    /// Hook on <c>GameManager.PositionHeroAtSceneEntrance</c>, or null if not registered.
    /// </summary>
    private Hook? _positionHeroAtSceneEntranceHook;

    public ClientTeleportManager(
        NetClient netClient,
        EntityManager entityManager,
        Dictionary<ushort, ClientPlayerData> playerData,
        Func<bool> fullSyncFunc
    ) {
        _netClient = netClient;
        _entityManager = entityManager;
        _playerData = playerData;
        _fullSyncFunc = fullSyncFunc;
        Reward.BindSequence.ReloadRoom = TryReloadScene;
    }

    /// <summary>
    /// Register the packet handler for teleport requests.
    /// </summary>
    /// <param name="packetManager">The packet manager to register on.</param>
    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterClientUpdatePacketHandler<TeleportData>(ClientUpdatePacketId.Teleport, OnTeleport);
    }

    /// <summary>
    /// Deregister the packet handler for teleport requests.
    /// </summary>
    /// <param name="packetManager">The packet manager to deregister from.</param>
    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.Teleport);
    }

    /// <summary>
    /// Register the hooks. Called when connecting to a server.
    /// </summary>
    public void RegisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnActiveSceneChanged;
        CustomHooks.AfterEnterSceneHeroTransformed += OnAfterEnterSceneHeroTransformed;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;

        try {
            var method = typeof(global::GameManager).GetMethod(
                "PositionHeroAtSceneEntrance",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
            );
            if (method == null) {
                Logger.Warn("Could not find GameManager#PositionHeroAtSceneEntrance, teleports enter at a gate");
            } else {
                _positionHeroAtSceneEntranceHook = new Hook(
                    method,
                    (Action<Action<global::GameManager>, global::GameManager>) OnPositionHeroAtSceneEntrance
                );
            }
        } catch (Exception e) {
            Logger.Error($"Could not hook GameManager#PositionHeroAtSceneEntrance:\n{e}");
        }
    }

    /// <summary>
    /// Deregister the hooks and reset state. Called when disconnecting from a server.
    /// </summary>
    public void DeregisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnActiveSceneChanged;
        CustomHooks.AfterEnterSceneHeroTransformed -= OnAfterEnterSceneHeroTransformed;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;

        _positionHeroAtSceneEntranceHook?.Dispose();
        _positionHeroAtSceneEntranceHook = null;

        _pending = null;
        _lastRequestId = null;
        _lastReportedBossFight = false;
        _lastReportedScene = "";
    }

    /// <summary>
    /// Callback for a teleport request from the server.
    /// </summary>
    /// <param name="data">The teleport data.</param>
    private void OnTeleport(TeleportData data) {
        if (_lastRequestId == data.RequestId) {
            Logger.Debug($"Ignoring duplicate teleport request {data.RequestId}");
            return;
        }

        _lastRequestId = data.RequestId;

        Logger.Info(
            $"Received teleport request {data.RequestId} to '{data.TargetUsername}' in {data.SceneName} " +
            $"({data.Position.X}, {data.Position.Y})"
        );

        if (_pending != null) {
            Refuse(data, "A teleport is already in progress", null);
            return;
        }

        if (!CanTeleportNow(out var reason, SceneManager.GetActiveScene().name == data.SceneName)) {
            Refuse(data, reason, null);
            return;
        }

        // Memory scenes are left through the game's own memory exit sequence; a plain scene load from or into one
        // leaves the game stuck in EXITING_LEVEL
        if (IsMemoryScene(data.SceneName) && SceneManager.GetActiveScene().name != data.SceneName) {
            Refuse(data, "Cannot teleport into a memory", null);
            return;
        }

        var heroController = HeroController.instance;
        var currentScene = SceneManager.GetActiveScene().name;
        var heroPosition = heroController.transform.position;
        var from = TestEventLog.Position(currentScene, heroPosition.x, heroPosition.y);

        if (currentScene == data.SceneName) {
            var target = GetLiveTargetPosition(data.TargetUsername) ??
                         new Vector2(data.Position.X, data.Position.Y);

            PlaceHero(target);

            UiManager.InternalChatBox.AddMessage($"Teleported to '{data.TargetUsername}'");
            TestEventLog.Log(
                "teleport",
                ("requestId", data.RequestId),
                ("target", data.TargetUsername),
                ("mode", "same_scene"),
                ("ok", true),
                ("from", from),
                ("to", TestEventLog.Position(currentScene, target.x, target.y))
            );
            return;
        }

        StartSceneTransition(data, from);
    }

    /// <summary>
    /// Place the hero at a position of the current scene to join a boss fight. False if the player cannot be moved
    /// right now.
    /// </summary>
    public bool TryJoinAt(Vector2 position, out string reason) {
        if (_pending != null) {
            reason = "A teleport is already in progress";
            return false;
        }

        if (!CanTeleportNow(out reason, true)) {
            return false;
        }

        PlaceHero(position);
        // A hazard right after must not put the hero back outside
        SetHazardRespawn(position);
        return true;
    }

    /// <summary>
    /// Load the current scene again with the hero where it stands (a lost boss fight is reset); a memory starts at its
    /// way in. False if the player cannot be moved right now.
    /// </summary>
    public bool TryReloadScene() {
        if (_pending != null) {
            return false;
        }

        if (FindMemoryEntry() is { } entry) {
            return TryReloadMemory(entry);
        }

        if (!CanTeleportNow(out _)) {
            return false;
        }

        var scene = SceneManager.GetActiveScene().name;
        var position = HeroController.instance.transform.position;
        StartSceneTransition(
            new TeleportData {
                TargetUsername = "",
                SceneName = scene,
                Position = new SSMP.Math.Vector2(position.x, position.y)
            },
            TestEventLog.Position(scene, position.x, position.y)
        );
        return true;
    }

    /// <summary>The gate by which a memory is entered.</summary>
    private const string MemoryEntryName = "door_wakeInMemory";

    private static string? FindMemoryEntry() =>
        IsMemoryScene(SceneManager.GetActiveScene().name) &&
        UnityEngine.Object.FindObjectsByType<TransitionPoint>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                   .Any(gate => gate.name == MemoryEntryName)
            ? MemoryEntryName
            : null;

    /// <summary>
    /// A memory may only be left the game's own way, but it can be loaded again from within: its map zone stays, so the
    /// game neither records nor gives back the items, and the point to return to stays. It is entered as on the way in.
    /// </summary>
    private bool TryReloadMemory(string entry) {
        if (!CanTeleportNow(out _, true)) {
            return false;
        }

        var scene = SceneManager.GetActiveScene().name;
        TestEventLog.Log("memory_reload", ("scene", scene), ("gate", entry));
        global::GameManager.instance.BeginSceneTransition(
            new global::GameManager.SceneLoadInfo {
                SceneName = scene,
                EntryGateName = entry,
                HeroLeaveDirection = GatePosition.unknown,
                EntryDelay = 0f,
                PreventCameraFadeOut = false,
                WaitForSceneTransitionCameraFade = true,
                Visualization = global::GameManager.SceneLoadVisualizations.Default,
                AlwaysUnloadUnusedAssets = false,
                IsFirstLevelForPlayer = false
            }
        );
        return true;
    }

    /// <summary>
    /// Load a room for watching it: the hero is put at the given spot, nothing is said and the screen is left as it is.
    /// False if a teleport runs already or the request could not be made; <see cref="IsTeleporting"/> says when it is
    /// over, the active scene whether it worked.
    /// </summary>
    public bool TryLoadUnseen(string scene, Vector2 spot) => TryStartLoad(scene, spot, true);

    /// <summary>Load a room and stand at the given position in it, the way back after watching by command.</summary>
    public bool TryLoadAt(string scene, Vector2 position) => TryStartLoad(scene, position, false);

    /// <summary>
    /// Load a room and stand at the given position in it while the screen is black, which it stays: the caller shows
    /// the room when it suits them.
    /// </summary>
    public bool TryLoadDark(string scene, Vector2 position) => TryStartLoad(scene, position, false, true);

    private bool TryStartLoad(string scene, Vector2 position, bool unseen, bool dark = false) {
        var gameManager = global::GameManager.SilentInstance;
        if (_pending != null || gameManager == null || gameManager.IsInSceneTransition ||
            HeroController.SilentInstance == null) {
            return false;
        }

        StartSceneTransition(
            new TeleportData {
                TargetUsername = "",
                SceneName = scene,
                Position = new SSMP.Math.Vector2(position.x, position.y)
            },
            SceneManager.GetActiveScene().name,
            unseen,
            dark
        );
        return _pending != null;
    }

    /// <summary>
    /// Start the scene transition of a teleport.
    /// </summary>
    private void StartSceneTransition(TeleportData data, object from, bool unseen = false, bool dark = false) {
        var gameManager = global::GameManager.instance;
        _pending = new PendingTeleport {
            RequestId = data.RequestId,
            TargetUsername = data.TargetUsername,
            SceneName = data.SceneName,
            Position = new Vector2(data.Position.X, data.Position.Y),
            From = from,
            StartTime = Time.unscaledTime,
            Unseen = unseen,
            Dark = dark
        };

        Logger.Info($"Starting scene transition to {data.SceneName} for teleport {data.RequestId}");
        TestEventLog.Log(
            "teleport_started",
            ("requestId", data.RequestId),
            ("target", data.TargetUsername),
            ("from", from),
            ("to", TestEventLog.Position(data.SceneName, data.Position.X, data.Position.Y))
        );
        if (data.TargetUsername.Length > 0) {
            UiManager.InternalChatBox.AddMessage($"Teleporting to '{data.TargetUsername}'...");
        }

        try {
            var info = new TeleportSceneLoadInfo(this) {
                SceneName = data.SceneName,
                EntryGateName = DreamGateEntryName,
                HeroLeaveDirection = GatePosition.unknown,
                EntryDelay = 0f,
                // For an unseen load the screen is black already, and the game's fade to black starts from clear
                PreventCameraFadeOut = unseen || dark,
                WaitForSceneTransitionCameraFade = !(unseen || dark),
                Visualization = global::GameManager.SceneLoadVisualizations.Default,
                AlwaysUnloadUnusedAssets = false,
                IsFirstLevelForPlayer = false
            };
            _pending.Info = info;
            EnterStage(Stage.Requested, "requested");
            gameManager.BeginSceneTransition(info);
            EnterStage(Stage.BeginCalled, "begin_called");
        } catch (Exception e) {
            Logger.Error($"Could not start scene transition for teleport:\n{e}");
            Abort("begin_exception", e.GetType().Name + ": " + e.Message);
        }
    }

    /// <summary>
    /// Check whether the local player is in a state in which teleporting is safe.
    /// </summary>
    /// <param name="reason">The reason if teleporting is not possible.</param>
    /// <param name="withinScene">
    /// Whether the player stays in the scene. Only leaving a memory needs the game's own way out: Nyleth's room is one
    /// too, and players fight there together.
    /// </param>
    /// <returns>True if teleporting is possible, false otherwise.</returns>
    internal static bool CanTeleportNow(out string reason, bool withinScene = false) {
        var heroController = HeroController.SilentInstance;
        var gameManager = global::GameManager.SilentInstance;

        if (heroController == null || gameManager == null) {
            reason = "Not in game";
            return false;
        }

        var state = heroController.cState;

        if (Spectate.WorldSpectator.IsSpectating) {
            reason = "Cannot teleport while spectating";
        } else if (state.dead || state.hazardDeath || state.hazardRespawning) {
            reason = "Cannot teleport while dead or respawning";
        } else if (gameManager.IsInSceneTransition ||
                   heroController.transitionState != HeroTransitionState.WAITING_TO_TRANSITION) {
            reason = "Cannot teleport during a scene transition";
        } else if (gameManager.GameState != GameState.PLAYING || gameManager.IsGamePaused()) {
            reason = "Cannot teleport right now (paused, cutscene or loading)";
        } else if (PlayerData.instance != null && PlayerData.instance.atBench) {
            reason = "Cannot teleport while sitting at a bench";
        } else if (!heroController.acceptingInput ||
                   heroController.controlReqlinquished ||
                   state.isInCutsceneMovement) {
            reason = "Cannot teleport right now (cutscene, dialogue or other interaction)";
        } else if (state.recoiling || state.recoilFrozen) {
            reason = "Cannot teleport while recoiling from a hit, try again";
        } else if (!withinScene && (gameManager.GetCurrentMapZoneEnum() == MapZone.MEMORY ||
                                    IsMemoryScene(SceneManager.GetActiveScene().name))) {
            reason = "Cannot teleport out of a memory, leave it first";
        } else {
            reason = "";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the given scene is a memory scene (by name, since the map zone of a scene that is not loaded is not
    /// known).
    /// </summary>
    /// <param name="sceneName">The scene name.</param>
    /// <returns>True if the scene is a memory scene.</returns>
    internal static bool IsMemoryScene(string? sceneName) {
        return sceneName != null && sceneName.StartsWith("Memory_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Place the hero at the given position, clearing its velocity and snapping the camera.
    /// </summary>
    /// <param name="position">The position to place the hero at.</param>
    private static void PlaceHero(Vector2 position) {
        var heroController = HeroController.SilentInstance;
        if (heroController == null) {
            return;
        }

        position = InsideRoom(position);
        var transform = heroController.transform;
        transform.position = new Vector3(position.x, position.y, transform.position.z);

        var rigidbody = heroController.rb2d;
        if (rigidbody != null) {
            rigidbody.linearVelocity = Vector2.zero;
            rigidbody.position = position;
        }

        try {
            global::GameManager.instance.cameraCtrl.PositionToHeroInstant(true);
        } catch (Exception e) {
            // Positioning the camera is not essential, the camera will follow the hero by itself
            Logger.Debug($"Could not snap camera to hero after teleport: {e.Message}");
        }
    }

    /// <summary>
    /// A player who walks out of a room is told to be beyond its gate, where nobody would see whoever is put there
    /// (#488). Such a spot is swapped for the gate's own respawn spot.
    /// </summary>
    private static Vector2 InsideRoom(Vector2 position) {
        foreach (var gate in TransitionPoint.TransitionPoints) {
            if (!gate || gate.gameObject.scene != SceneManager.GetActiveScene() ||
                !gate.TryGetComponent<Collider2D>(out var collider)) continue;

            var bounds = collider.bounds;
            var level = position.y > bounds.min.y - 1f && position.y < bounds.max.y + 1f;
            var across = position.x > bounds.min.x - 1f && position.x < bounds.max.x + 1f;
            var name = gate.name;
            var beyond =
                name.StartsWith("left", StringComparison.Ordinal) && level && position.x < bounds.max.x ||
                name.StartsWith("right", StringComparison.Ordinal) && level && position.x > bounds.min.x ||
                name.StartsWith("top", StringComparison.Ordinal) && across && position.y > bounds.min.y ||
                name.StartsWith("bot", StringComparison.Ordinal) && across && position.y < bounds.max.y;
            if (!beyond || !gate.respawnMarker) continue;

            Vector2 inside = gate.respawnMarker.transform.position;
            TestEventLog.Log(
                "teleport_moved_inside", ("gate", name), ("fromX", position.x), ("fromY", position.y),
                ("x", inside.x), ("y", inside.y)
            );
            return inside;
        }

        return position;
    }

    /// <summary>
    /// Get the live position of the remote player with the given username if they are in our scene.
    /// </summary>
    /// <param name="username">The username of the player.</param>
    /// <returns>The position, or null if the player is not in our scene.</returns>
    private Vector2? GetLiveTargetPosition(string username) {
        var playerData = _playerData.Values.FirstOrDefault(p => p.Username == username);
        if (playerData == null || !playerData.IsInLocalScene || playerData.PlayerObject == null) {
            return null;
        }

        var position = playerData.PlayerObject.transform.position;
        return new Vector2(position.x, position.y);
    }

    /// <summary>
    /// Callback for when the active scene changes. Places the hero at the target position as early as possible, so
    /// that the game positions the camera at the right place when the hero enters the scene.
    /// </summary>
    private void OnActiveSceneChanged(Scene oldScene, Scene newScene) {
        if (_pending == null) {
            return;
        }

        if (newScene.name != _pending.SceneName && _pending.SceneActive) {
            // The target stood right at a gate: the hero arrived and went through it at once. The game's own entry
            // places it in the next scene, the coordinates of the target mean nothing there
            Logger.Info($"Teleport to {_pending.SceneName} ended by a gate to {newScene.name}");
            TestEventLog.Log(
                "teleport",
                ("requestId", _pending.RequestId),
                ("target", _pending.TargetUsername),
                ("mode", "scene_transition"),
                ("ok", true),
                ("tookGateTo", newScene.name)
            );
            EnterStage(Stage.Finished, "finished");
            _pending = null;
            return;
        }

        if (newScene.name != _pending.SceneName) {
            // Intermediate scenes (if any) are ignored, the timeout handles a transition that never arrives
            Logger.Debug($"Teleport pending, but active scene changed to other scene: {newScene.name}");
            return;
        }

        _pending.SceneActive = true;
        PlacePending(_pending);
    }

    /// <summary>
    /// Detour for <c>GameManager.PositionHeroAtSceneEntrance</c>. While a cross-scene teleport into the loaded scene
    /// is pending, the hero is placed at the target position instead of at the entry gate, since the "dreamGate"
    /// entry does not exist and the game would otherwise fall back to the first transition point of the scene.
    /// </summary>
    private void OnPositionHeroAtSceneEntrance(Action<global::GameManager> orig, global::GameManager self) {
        if (_pending == null ||
            self.entryGateName != DreamGateEntryName ||
            SceneManager.GetActiveScene().name != _pending.SceneName) {
            orig(self);
            return;
        }

        Logger.Debug($"Placing hero at teleport target instead of scene entrance in {_pending.SceneName}");
        PlacePending(_pending);
    }

    /// <summary>Put the hero where the pending load wants it. A watched room keeps the camera to itself.</summary>
    private static void PlacePending(PendingTeleport pending) {
        if (!pending.Unseen) {
            PlaceHero(pending.Position);
            return;
        }

        var hero = HeroController.SilentInstance;
        if (hero != null) {
            hero.transform.position =
                new Vector3(pending.Position.x, pending.Position.y, hero.transform.position.z);
        }
    }

    /// <summary>
    /// Callback for when the hero is in position after entering a scene.
    /// </summary>
    private void OnAfterEnterSceneHeroTransformed() {
        if (_pending == null || !_pending.SceneActive) {
            return;
        }

        _pending.InPositionTime = Time.unscaledTime;
        PlacePending(_pending);
        if (!_pending.Unseen) SetHazardRespawn(_pending.Position);
    }

    /// <summary>
    /// Move the hazard respawn point to the given position, so that a hazard right after a cross-scene teleport
    /// does not respawn the hero at a position from the previous scene.
    /// </summary>
    /// <param name="position">The position.</param>
    private static void SetHazardRespawn(Vector2 position) {
        var heroController = HeroController.SilentInstance;
        var playerData = PlayerData.instance;
        if (heroController == null || playerData == null) {
            return;
        }

        try {
            position = LastingRespawn(position);
            playerData.SetHazardRespawn(new Vector3(position.x, position.y, 0f), heroController.cState.facingRight);
        } catch (Exception e) {
            Logger.Debug($"Could not set hazard respawn after teleport: {e.Message}");
        }
    }

    /// <summary>
    /// A floor that belongs to a battle can be broken by it (Under_10), and a hazard respawn there then falls for ever.
    /// An arrival on such a floor respawns at the room's nearest own hazard spot with other ground under it instead.
    /// </summary>
    private static Vector2 LastingRespawn(Vector2 position) {
        if (!OnBattleGround(position, out var found) || !found) return position;

        var markers = UnityEngine.Object.FindObjectsByType<HazardRespawnMarker>(FindObjectsSortMode.None)
                                 .Select(m => (Vector2) m.transform.position)
                                 .OrderBy(p => Vector2.Distance(p, position));
        foreach (var marker in markers) {
            // Ground that is not only the battle's
            if (OnBattleGround(marker, out var ground) || !ground) continue;

            TestEventLog.Log(
                "teleport_respawn_off_battle_floor", ("x", position.x), ("y", position.y), ("toX", marker.x),
                ("toY", marker.y)
            );
            return marker;
        }

        return position;
    }

    /// <summary>Whether all the ground right below a spot is part of a battle.</summary>
    private static bool OnBattleGround(Vector2 position, out bool ground) {
        var hits = Physics2D.BoxCastAll(
            position, new Vector2(0.5f, 0.1f), 0f, Vector2.down, 4f, LayerMask.GetMask("Terrain")
        ).Where(h => !h.collider.isTrigger).ToList();

        ground = hits.Count > 0;
        return ground && hits.All(h => h.collider.GetComponentInParent<BattleScene>() != null);
    }

    /// <summary>
    /// Update callback for finishing pending teleports and reporting the boss fight status.
    /// </summary>
    private void OnUpdate() {
        UpdatePendingTeleport();
        UpdateBossFightStatus();
    }

    /// <summary>
    /// Finish or time out the pending cross-scene teleport.
    /// </summary>
    private void UpdatePendingTeleport() {
        if (_pending == null) {
            return;
        }

        // Watching ends on the way to the menu; a recovery then would get in the way of it
        if (_pending.Unseen && EventHooks.IsReturningToMainMenu) {
            _pending = null;
            return;
        }

        var now = Time.unscaledTime;
        TrackStage(now);
        if (_pending == null) {
            return;
        }

        if (now - _pending.StartTime > TeleportTimeoutSeconds) {
            Abort("timeout", "Timed out while changing scene");
            return;
        }

        if (!_pending.SceneActive) {
            return;
        }

        var heroController = HeroController.SilentInstance;
        var gameManager = global::GameManager.SilentInstance;
        if (heroController == null || gameManager == null) {
            return;
        }

        // The hero of a watched room never finishes entering it
        if (_pending.Unseen) {
            if (!gameManager.IsInSceneTransition) {
                EnterStage(Stage.Finished, "finished");
                _pending = null;
            }

            return;
        }

        var finishedEntering = !gameManager.IsInSceneTransition &&
                               heroController.transitionState == HeroTransitionState.WAITING_TO_TRANSITION;

        if (!finishedEntering) {
            if (_pending.InPositionTime.HasValue &&
                !_pending.ForcedFinish &&
                now - _pending.InPositionTime.Value > FinishEnteringFallbackSeconds &&
                !gameManager.IsInSceneTransition) {
                Logger.Warn("Hero did not finish entering scene after teleport, forcing FinishedEnteringScene");
                _pending.ForcedFinish = true;

                try {
                    heroController.FinishedEnteringScene();
                } catch (Exception e) {
                    Logger.Error($"Could not force FinishedEnteringScene:\n{e}");
                }
            }

            return;
        }

        var position = GetLiveTargetPosition(_pending.TargetUsername) ?? _pending.Position;
        PlaceHero(position);

        // The dream gate entry of the game never fades the scene in, unlike every other entry. Whoever loads unseen
        // shows the room when it suits them
        if (!_pending.Unseen && !_pending.Dark && ScreenFaderUtils.GetColour().a > 0.01f) {
            gameManager.FadeSceneIn();
        }

        EnterStage(Stage.Finished, "finished");
        var pending = _pending;
        _pending = null;

        if (pending.TargetUsername.Length > 0) {
            UiManager.InternalChatBox.AddMessage($"Teleported to '{pending.TargetUsername}'");
        }
        TestEventLog.Log(
            "teleport",
            ("requestId", pending.RequestId),
            ("target", pending.TargetUsername),
            ("mode", "scene_transition"),
            ("ok", true),
            ("forcedFinish", pending.ForcedFinish),
            ("from", pending.From),
            ("to", TestEventLog.Position(pending.SceneName, position.x, position.y))
        );
    }

    /// <summary>
    /// Periodically check whether the local player is in a scene with a living boss and report changes to the
    /// server. Only possible with full synchronisation, since bosses are detected through registered entities.
    /// </summary>
    private void UpdateBossFightStatus() {
        var now = Time.unscaledTime;
        if (now < _nextStatusCheck) {
            return;
        }

        _nextStatusCheck = now + StatusCheckIntervalSeconds;

        if (!_netClient.IsConnected) {
            return;
        }

        var scene = SceneManager.GetActiveScene().name;
        var inBossFight = _fullSyncFunc() && !Spectate.WorldSpectator.IsSpectating &&
                          (GauntletRuns?.Invoke() == true || _entityManager.ActiveEntities.Any(e =>
                              BossRegistry.IsLivingActiveBoss(e, _entityManager.IsSceneHost)
                          ));

        if (inBossFight == _lastReportedBossFight && (!inBossFight || scene == _lastReportedScene)) {
            return;
        }

        _lastReportedBossFight = inBossFight;
        _lastReportedScene = scene;

        _netClient.UpdateManager.SetPacketData(
            ServerUpdatePacketId.PlayerStatus,
            new PlayerStatusUpdate {
                InBossFight = inBossFight,
                SceneName = scene
            }
        );

        TestEventLog.Log("boss_status", ("scene", scene), ("inBossFight", inBossFight));
    }

    /// <summary>
    /// Refuse a teleport request with the given reason.
    /// </summary>
    private static void Refuse(TeleportData data, string reason, object? from) {
        Logger.Info($"Refused teleport {data.RequestId}: {reason}");
        UiManager.InternalChatBox.AddMessage($"Cannot teleport: {reason}");
        TestEventLog.Log(
            "teleport",
            ("requestId", data.RequestId),
            ("target", data.TargetUsername),
            ("mode", "none"),
            ("ok", false),
            ("reason", reason),
            ("from", from)
        );
    }

    /// <summary>
    /// The stages of a cross-scene teleport, in the order the game normally passes them.
    /// </summary>
    private enum Stage {
        Requested,
        BeginCalled,
        TransitionRunning,
        FadedOut,
        FetchAllowed,
        FetchComplete,
        ActivationAllowed,
        SceneActive,
        HeroInPosition,
        Finished
    }

    /// <summary>
    /// Record that the pending teleport reached a stage and log it.
    /// </summary>
    private void EnterStage(Stage stage, string name) {
        if (_pending == null || stage <= _pending.Stage && _pending.StageName != "") {
            return;
        }

        var now = Time.unscaledTime;
        _pending.Stage = stage;
        _pending.StageName = name;
        _pending.StageTime = now;
        _pending.LastStallLog = now;

        var fields = new List<(string, object?)> {
            ("requestId", _pending.RequestId),
            ("stage", name),
            ("elapsedMs", (int) ((now - _pending.StartTime) * 1000f))
        };
        fields.AddRange(TeleportRecovery.Snapshot());
        TestEventLog.Log("teleport_stage", fields.ToArray());
    }

    /// <summary>
    /// Derive the current stage from the game state, log stage changes and stalls and abort a stalled teleport.
    /// </summary>
    private void TrackStage(float now) {
        var pending = _pending;
        if (pending == null || pending.Info == null) {
            return;
        }

        var gameManager = global::GameManager.SilentInstance;
        var load = TeleportRecovery.GetSceneLoad();
        if (gameManager != null && pending.Stage >= Stage.BeginCalled) {
            if (gameManager.IsInSceneTransition && load != null) {
                EnterStage(Stage.TransitionRunning, "transition_running");
            }

            if (load != null && load.TargetSceneName == pending.SceneName) {
                if (pending.Info.FadedOut) EnterStage(Stage.FadedOut, "faded_out");
                if (load.IsFetchAllowed) EnterStage(Stage.FetchAllowed, "fetch_allowed");
                if (pending.Info.FetchCompleted) EnterStage(Stage.FetchComplete, "fetch_complete");
                if (load.IsActivationAllowed) EnterStage(Stage.ActivationAllowed, "activation_allowed");
            }
        }

        if (pending.SceneActive) EnterStage(Stage.SceneActive, "scene_active");
        if (pending.InPositionTime.HasValue) EnterStage(Stage.HeroInPosition, "hero_in_position");
        if (pending != _pending) {
            return;
        }

        if (pending.Stage >= Stage.SceneActive) {
            return;
        }

        var sinceStage = now - pending.StageTime;
        if (pending.Stage <= Stage.BeginCalled && sinceStage > NotStartedAbortSeconds) {
            Abort("transition_not_started", "Game did not start the scene transition");
        } else if (sinceStage > StallAbortSeconds) {
            Abort("stalled_" + pending.StageName, "Scene transition stalled at " + pending.StageName);
        } else if (now - pending.LastStallLog > StallLogIntervalSeconds) {
            pending.LastStallLog = now;
            var fields = new List<(string, object?)> {
                ("requestId", pending.RequestId),
                ("stage", pending.StageName),
                ("stalledMs", (int) (sinceStage * 1000f))
            };
            fields.AddRange(TeleportRecovery.Snapshot());
            TestEventLog.Log("teleport_stage", fields.ToArray());
        }
    }

    /// <summary>
    /// Abort the pending teleport: log <c>teleport_aborted</c>, recover the game's transition state so that the
    /// player is not stuck, and report the teleport as failed.
    /// </summary>
    private void Abort(string reason, string message) {
        var pending = _pending;
        if (pending == null) {
            return;
        }

        if (pending.Info != null) {
            pending.Info.Aborted = true;
        }

        TestEventLog.Log(
            "teleport_aborted",
            ("requestId", pending.RequestId),
            ("stage", pending.StageName),
            ("reason", reason),
            ("elapsedMs", (int) ((Time.unscaledTime - pending.StartTime) * 1000f)),
            ("state", TeleportRecovery.ToDictionary(TeleportRecovery.Snapshot()))
        );

        bool recovered;
        try {
            recovered = TeleportRecovery.Recover(reason, "watchdog");
        } catch (Exception e) {
            Logger.Error($"Teleport recovery failed:\n{e}");
            recovered = false;
        }

        Fail(message, recovered);
    }

    /// <summary>
    /// The scene load info of a teleport. Reports the game's progress callbacks as teleport stages and holds back
    /// the activation of the target scene once the teleport was aborted.
    /// </summary>
    private class TeleportSceneLoadInfo : global::GameManager.SceneLoadInfo {
        private readonly ClientTeleportManager _manager;

        public TeleportSceneLoadInfo(ClientTeleportManager manager) {
            _manager = manager;
        }

        /// <summary>Whether the teleport was aborted, which blocks activating the scene.</summary>
        public bool Aborted { get; set; }

        /// <summary>Whether the game reported the camera fade as finished.</summary>
        public bool FadedOut { get; private set; }

        /// <summary>Whether the game reported the scene fetch as complete.</summary>
        public bool FetchCompleted { get; private set; }

        public override void NotifyFadedOut() {
            FadedOut = true;
        }

        public override void NotifyFetchComplete() {
            FetchCompleted = true;
        }

        public override bool IsReadyToActivate() {
            return !Aborted;
        }
    }

    /// <summary>
    /// Fail the pending teleport with the given reason.
    /// </summary>
    private void Fail(string reason, bool? recovered = null) {
        if (_pending == null) {
            return;
        }

        var pending = _pending;
        _pending = null;

        Logger.Warn($"Teleport {pending.RequestId} failed: {reason}");
        if (!pending.Unseen) UiManager.InternalChatBox.AddMessage($"Teleport failed: {reason}");
        TestEventLog.Log(
            "teleport",
            ("requestId", pending.RequestId),
            ("target", pending.TargetUsername),
            ("mode", "scene_transition"),
            ("ok", false),
            ("reason", reason),
            ("recovered", recovered),
            ("from", pending.From)
        );
    }

    /// <summary>
    /// State of a pending cross-scene teleport.
    /// </summary>
    private class PendingTeleport {
        /// <summary>The server request ID.</summary>
        public ushort RequestId { get; init; }

        /// <summary>The username of the player teleported to.</summary>
        public string TargetUsername { get; init; } = "";

        /// <summary>The scene to teleport to.</summary>
        public string SceneName { get; init; } = "";

        /// <summary>The position to teleport to.</summary>
        public Vector2 Position { get; init; }

        /// <summary>Log object of the position before teleporting.</summary>
        public object? From { get; init; }

        /// <summary>Whether this only loads a room to watch it.</summary>
        public bool Unseen { get; init; }

        /// <summary>Whether the screen stays black after the load.</summary>
        public bool Dark { get; init; }

        /// <summary>Unscaled time at which the teleport started.</summary>
        public float StartTime { get; init; }

        /// <summary>Whether the target scene has become the active scene.</summary>
        public bool SceneActive { get; set; }

        /// <summary>Unscaled time at which the hero was in position in the target scene.</summary>
        public float? InPositionTime { get; set; }

        /// <summary>The scene load info passed to the game.</summary>
        public TeleportSceneLoadInfo? Info { get; set; }

        /// <summary>The last stage reached.</summary>
        public Stage Stage { get; set; }

        /// <summary>The name of the last stage reached.</summary>
        public string StageName { get; set; } = "";

        /// <summary>Unscaled time at which the last stage was reached.</summary>
        public float StageTime { get; set; }

        /// <summary>Unscaled time of the last stall log.</summary>
        public float LastStallLog { get; set; }

        /// <summary>Whether we had to force the game to finish entering the scene.</summary>
        public bool ForcedFinish { get; set; }
    }
}
