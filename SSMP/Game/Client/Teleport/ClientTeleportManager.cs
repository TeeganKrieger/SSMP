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
    /// The last reported boss fight status.
    /// </summary>
    private bool _lastReportedBossFight;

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
        SceneManager.activeSceneChanged += OnActiveSceneChanged;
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
        SceneManager.activeSceneChanged -= OnActiveSceneChanged;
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

        if (!CanTeleportNow(out var reason)) {
            Refuse(data, reason, null);
            return;
        }

        // Memory scenes are left through the game's own memory exit sequence; a plain scene load from or into one
        // leaves the game stuck in EXITING_LEVEL
        if (IsMemoryScene(data.SceneName)) {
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

        var gameManager = global::GameManager.instance;
        _pending = new PendingTeleport {
            RequestId = data.RequestId,
            TargetUsername = data.TargetUsername,
            SceneName = data.SceneName,
            Position = new Vector2(data.Position.X, data.Position.Y),
            From = from,
            StartTime = Time.unscaledTime
        };

        Logger.Info($"Starting scene transition to {data.SceneName} for teleport {data.RequestId}");
        TestEventLog.Log(
            "teleport_started",
            ("requestId", data.RequestId),
            ("target", data.TargetUsername),
            ("from", from),
            ("to", TestEventLog.Position(data.SceneName, data.Position.X, data.Position.Y))
        );
        UiManager.InternalChatBox.AddMessage($"Teleporting to '{data.TargetUsername}'...");

        try {
            gameManager.BeginSceneTransition(new global::GameManager.SceneLoadInfo {
                SceneName = data.SceneName,
                EntryGateName = DreamGateEntryName,
                HeroLeaveDirection = GatePosition.unknown,
                EntryDelay = 0f,
                PreventCameraFadeOut = false,
                WaitForSceneTransitionCameraFade = true,
                Visualization = global::GameManager.SceneLoadVisualizations.Default,
                AlwaysUnloadUnusedAssets = false,
                IsFirstLevelForPlayer = false
            });
        } catch (Exception e) {
            Logger.Error($"Could not start scene transition for teleport:\n{e}");
            Fail("Could not start scene transition");
        }
    }

    /// <summary>
    /// Check whether the local player is in a state in which teleporting is safe.
    /// </summary>
    /// <param name="reason">The reason if teleporting is not possible.</param>
    /// <returns>True if teleporting is possible, false otherwise.</returns>
    private static bool CanTeleportNow(out string reason) {
        var heroController = HeroController.SilentInstance;
        var gameManager = global::GameManager.SilentInstance;

        if (heroController == null || gameManager == null) {
            reason = "Not in game";
            return false;
        }

        var state = heroController.cState;

        if (state.dead || state.hazardDeath || state.hazardRespawning) {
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
        } else if (gameManager.GetCurrentMapZoneEnum() == MapZone.MEMORY ||
                   IsMemoryScene(SceneManager.GetActiveScene().name)) {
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

        if (newScene.name != _pending.SceneName) {
            // Intermediate scenes (if any) are ignored, the timeout handles a transition that never arrives
            Logger.Debug($"Teleport pending, but active scene changed to other scene: {newScene.name}");
            return;
        }

        _pending.SceneActive = true;
        PlaceHero(_pending.Position);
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
        PlaceHero(_pending.Position);
    }

    /// <summary>
    /// Callback for when the hero is in position after entering a scene.
    /// </summary>
    private void OnAfterEnterSceneHeroTransformed() {
        if (_pending == null || !_pending.SceneActive) {
            return;
        }

        _pending.InPositionTime = Time.unscaledTime;
        PlaceHero(_pending.Position);
        SetHazardRespawn(_pending.Position);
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
            playerData.SetHazardRespawn(new Vector3(position.x, position.y, 0f), heroController.cState.facingRight);
        } catch (Exception e) {
            Logger.Debug($"Could not set hazard respawn after teleport: {e.Message}");
        }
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

        var now = Time.unscaledTime;
        if (now - _pending.StartTime > TeleportTimeoutSeconds) {
            Fail("Timed out while changing scene");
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

        var pending = _pending;
        _pending = null;

        UiManager.InternalChatBox.AddMessage($"Teleported to '{pending.TargetUsername}'");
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
        var inBossFight = _fullSyncFunc() &&
                          _entityManager.ActiveEntities.Any(e =>
                              BossRegistry.IsLivingActiveBoss(e, _entityManager.IsSceneHost)
                          );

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
    /// Fail the pending teleport with the given reason.
    /// </summary>
    private void Fail(string reason) {
        if (_pending == null) {
            return;
        }

        var pending = _pending;
        _pending = null;

        Logger.Warn($"Teleport {pending.RequestId} failed: {reason}");
        UiManager.InternalChatBox.AddMessage($"Teleport failed: {reason}");
        TestEventLog.Log(
            "teleport",
            ("requestId", pending.RequestId),
            ("target", pending.TargetUsername),
            ("mode", "scene_transition"),
            ("ok", false),
            ("reason", reason),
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

        /// <summary>Unscaled time at which the teleport started.</summary>
        public float StartTime { get; init; }

        /// <summary>Whether the target scene has become the active scene.</summary>
        public bool SceneActive { get; set; }

        /// <summary>Unscaled time at which the hero was in position in the target scene.</summary>
        public float? InPositionTime { get; set; }

        /// <summary>Whether we had to force the game to finish entering the scene.</summary>
        public bool ForcedFinish { get; set; }
    }
}
