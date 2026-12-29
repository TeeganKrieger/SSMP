// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using PmFsm = HutongGames.PlayMaker.Fsm;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Synchronises the arenas. The scene host runs the game's BattleScene (waves, enemy count, end) and reports its phase
/// and wave. Everybody else never runs their own battle: their trigger asks the scene host to start, their scene
/// follows the reported phase (doors, camera locks, switched objects, events, music, the game's own end). A new scene
/// host continues from the reported wave. Arenas that only FSMs drive follow through their gates' battle gate events.
/// Each client also reports whether its hero is inside a running fight.
/// </summary>
internal partial class ArenaSync {
    /// <summary>Seconds between two checks.</summary>
    private const float TickInterval = 0.1f;

    /// <summary>Seconds after a takeover before the enemy count of a taken-over wave is checked.</summary>
    private const float TakeoverCheckDelay = 1.5f;

    /// <summary>Seconds a wanted start is kept up.</summary>
    private const float StartWishSeconds = 30f;

    /// <summary>The membership key of a fight that only FSMs and gates make up.</summary>
    private const string GateArenaKey = "gates";

    private const float GateVerifySeconds = 3f;

    private const string GateClose = "BG CLOSE";
    private const string GateOpen = "BG OPEN";
    private const string GateQuickOpen = "BG QUICK OPEN";
    private const string GateQuickClose = "BG QUICK CLOSE";

    private class Gate {
        public PlayMakerFSM Fsm = null!;
        public string Key = "";
        public bool Closed;
        public bool WasClosed;
        /// <summary>Scene host: it stood shut here since it was reported closed.</summary>
        public bool SeenShut;
        /// <summary>Since when a gate that was shut stands open, 0 while it does not.</summary>
        public float OpenSince;
        public bool Pending;
        /// <summary>When to look whether a gate that was told to close is shut, 0 for not.</summary>
        public float VerifyAt;
        public bool WaitLogged;
        public bool InactiveLogged;
        /// <summary>This client's own FSMs closed it (not the state of another player).</summary>
        public bool LocalClose;
        public Rect? Footprint;
    }

    private readonly NetClient _netClient;
    private readonly EntityManager _entityManager;
    private readonly Func<bool> _othersInScene;

    private readonly Dictionary<string, BattleArena> _arenas = new();
    private readonly Dictionary<BattleScene, BattleArena> _byScene = new();
    private readonly Dictionary<string, Gate> _gates = new();

    /// <summary>Scene client: the gates that were shut already when this player entered.</summary>
    private readonly HashSet<string> _shutBefore = [];

    /// <summary>The latest states that the server sent for the current scene.</summary>
    private readonly Dictionary<(ArenaDataKind, string), ArenaData> _received = new();

    private readonly List<Hook> _hooks = [];

    private bool _dirty = true;
    private bool? _lastHost;
    private float _nextTick;
    /// <summary>The server reset the scene's arenas: report nothing until the scene is reloaded.</summary>
    private bool _muted;

    /// <summary>States up to this number are from before a reset.</summary>
    private uint _resetSequence;
    private ArenaMemberState _gateMember;
    private Gate? _applyingGate;

    public ArenaSync(NetClient netClient, EntityManager entityManager, Func<bool> othersInScene) {
        _current = this;
        HuntFights.ActiveEntities = () => entityManager.ActiveEntities;
        _netClient = netClient;
        _entityManager = entityManager;
        _othersInScene = othersInScene;
        _finalParry = new Reward.FinalParry(
            () => IsHost, state => Send(ArenaDataKind.FinalParry, "final_parry", state, 0)
        );
    }

    /// <summary>The parry prompt that ends a boss, for every player in the room.</summary>
    private readonly Reward.FinalParry _finalParry;

    /// <summary>
    /// Whether the local player may not get into the running fight (boss death mode RespawnOutside).
    /// </summary>
    public Func<bool>? LockedOut;

    /// <summary>
    /// Whether the hero is inside a running arena, of a BattleScene or of gates that only FSMs drive. In a room whose
    /// arena bounds are unknown (one gate only) the whole room counts, as for the membership.
    /// </summary>
    public bool IsHeroInRunningArena => _gateMember == ArenaMemberState.Inside ||
                                        _arenas.Values.Any(a => a.Scene != null && a.Member == ArenaMemberState.Inside);

    /// <summary>
    /// Whether an enemy of a started battle lives and is switched on, in the waves up to the running one. Later waves
    /// do not count: their enemies can stand there long before they fight.
    /// </summary>
    public bool HasLivingWaveEnemy => _arenas.Values.Any(a =>
        a.Scene != null && a.Phase == ArenaPhase.Started &&
        a.Scene.waves.Take(a.Scene.currentWave + 1).Any(wave =>
            wave != null && wave.GetComponentsInChildren<HealthManager>().Any(h => h.hp > 0 && !h.isDead)
        )
    );

    /// <summary>
    /// Whether doors of the room may still shut: those of a battle that is not finished, or gates that FSMs drive. A
    /// room with a gate that has been shut since it loaded has its doors in that state already.
    /// </summary>
    public bool HasDoors => !_gateWatches.Exists(ShutSinceLoad) &&
                            (_gateWatches.Exists(w => w.Fsm != null) || _gates.Values.Any(g => g.Fsm != null)) ||
                            _arenas.Values.Any(a => a.Scene != null && a.Gates.Count > 0 &&
                                                    a.Phase != ArenaPhase.Completed);

    /// <summary>
    /// Whether a running arena has no known bounds (e.g. one gate only), so that the whole room counts as inside.
    /// </summary>
    public bool BoundsUnknown =>
        _gateMember != ArenaMemberState.None && GateArenaArea() == null ||
        _arenas.Values.Any(a => a.Scene != null && a.Member != ArenaMemberState.None && a.Inside == null);

    private bool IsLockedOut => LockedOut?.Invoke() == true;

    private static string CurrentScene => SceneUtil.GetCurrentSceneName();

    private bool IsHost => _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost;

    public void RegisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnSceneChanged;
        SSMP.Util.SceneEvents.SceneLoaded += OnSceneLoaded;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;

        AddHook(typeof(BattleScene), nameof(BattleScene.StartBattle), OnStartBattle);
        AddHook(typeof(BattleScene), nameof(BattleScene.LockInBattle), OnLockInBattle);
        AddHook(typeof(BattleScene), nameof(BattleScene.WaveEnd), OnWaveEnd);
        AddHook(typeof(Translate), nameof(Translate.OnEnter), OnTranslate);
        try {
            _hooks.Add(new Hook(
                typeof(BatchKillEvent).GetMethod("OnReceivedEvent", BindingFlags.Instance | BindingFlags.NonPublic),
                OnBatchKill
            ));
        } catch (Exception e) {
            Logger.Warn($"Could not hook BatchKillEvent.OnReceivedEvent: {e.Message}");
        }

        try {
            var method = typeof(PmFsm).GetMethod(
                "ProcessEvent", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            );
            _hooks.Add(new Hook(method, OnProcessEvent));
        } catch (Exception e) {
            Logger.Warn($"Could not hook Fsm.ProcessEvent: {e.Message}");
        }

        Clear();
    }

    public void DeregisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnSceneChanged;
        SSMP.Util.SceneEvents.SceneLoaded -= OnSceneLoaded;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;

        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        Clear();
    }

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterClientUpdatePacketHandler<ArenaData>(ClientUpdatePacketId.Arena, OnArenaData);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.Arena);
    }

    private void AddHook(Type type, string name, Delegate detour) {
        try {
            _hooks.Add(new Hook(type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public), detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {type.Name}.{name}: {e.Message}");
        }
    }

    private void Clear() {
        _beatenRooms = this;
        _arenas.Clear();
        _byScene.Clear();
        _gates.Clear();
        _emptySince = -1f;
        ClearHeldGates();
        _received.Clear();
        _shutBefore.Clear();
        ClearBossGates();
        ClearRoomDoor();
        ClearBeatenDoors();
        _finalParry.Clear();
        _gateWatches.Clear();
        _forced.Clear();
        _brokenApplied.Clear();
        _sceneLoadedAt = Time.unscaledTime;
        _dirty = true;
        _lastHost = null;
        _muted = false;
        _resetSequence = 0;
        _gateMember = ArenaMemberState.None;
        _fightSide = null;
        _fought = false;
        ClearTargetFights();
    }

    private void OnSceneChanged(Scene oldScene, Scene newScene) {
        Clear();
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
        _dirty = true;
        if (_netClient.IsConnected) KeepMapper(scene.name);
    }

    private void OnArenaData(ArenaData data) {
        var scene = SceneUtil.GetCurrentSceneName();
        if (data.Scene != scene) {
            return;
        }

        if (data.Kind == ArenaDataKind.FinalParry) {
            _finalParry.OnData((ArenaParryState) data.State);
            return;
        }

        if (data.Kind == ArenaDataKind.StartRequest) {
            OnStartRequest(data);
            return;
        }

        if (data.Kind == ArenaDataKind.Reset) {
            _resetSequence = data.Sequence;
            _received.Clear();
            _muted = true;
            foreach (var arena in _arenas.Values) {
                arena.WantsStartUntil = 0f;
                // Doors that waited for this player to walk in belong to the fight that is gone
                arena.DoorsPending = false;
            }

            ClearTargetFights();

            TestEventLog.Log("arena_reset", ("scene", data.Scene), ("seq", data.Sequence));
            return;
        }

        if (data.Sequence <= _resetSequence) return;

        var key = (data.Kind, data.Key);
        if (_received.TryGetValue(key, out var stored) && stored.Sequence >= data.Sequence) {
            return;
        }

        _received[key] = data;
        _nextTick = 0f;
        TestEventLog.Log(
            "arena_state_received",
            ("scene", data.Scene), ("kind", data.Kind.ToString()), ("key", data.Key), ("state", data.State),
            ("wave", data.Wave), ("seq", data.Sequence)
        );

        if (data.Kind == ArenaDataKind.Gate && !IsHost) {
            // What comes in this soon after entering happened before: no slam for it
            if (data.State == (byte) ArenaGateState.Closed && Time.unscaledTime - _sceneLoadedAt < QuietBreakSeconds) {
                _shutBefore.Add(data.Key);
            } else {
                _shutBefore.Remove(data.Key);
            }

            var gate = FindGate(data.Key);
            if (gate != null) gate.Pending = true;
        }
    }

    #region Broken scene objects

    /// <summary>
    /// A state that arrives this soon after entering the scene happened before: it is applied without effects.
    /// </summary>
    private const float QuietBreakSeconds = 3f;

    private static readonly FieldInfo? BatchHealthField =
        typeof(BatchKillEvent).GetField("healthManagers", BindingFlags.Instance | BindingFlags.NonPublic);

    private readonly List<BatchKillEvent> _batches = [];
    private readonly HashSet<string> _brokenApplied = new();
    private float _sceneLoadedAt;

    /// <summary>
    /// The scene kills a batch of objects at once on a broadcast event (e.g. Moss Mother's roar breaks the cocoons of
    /// her arena). Only the scene host's boss sends that event, so report it.
    /// </summary>
    private void OnBatchKill(Action<BatchKillEvent> orig, BatchKillEvent self) {
        var report = _netClient.IsConnected && IsHost && self.isActiveAndEnabled;
        orig(self);
        if (!report) return;

        var key = PathOf(self.transform);
        _brokenApplied.Add(key);
        Send(ArenaDataKind.Broken, key, 0, 0);
        TestEventLog.Log("arena_broken_sent", ("scene", CurrentScene), ("key", key));
    }

    /// <summary>
    /// Break what the scene host reported as broken, as soon as the object is active here.
    /// </summary>
    private void ApplyBroken() {
        foreach (var (kind, key) in _received.Keys) {
            if (kind != ArenaDataKind.Broken || _brokenApplied.Contains(key)) continue;

            var batch = _batches.FirstOrDefault(b => b != null && PathOf(b.transform) == key);
            if (batch == null || !batch.isActiveAndEnabled) continue;

            _brokenApplied.Add(key);
            var quiet = Time.unscaledTime - _sceneLoadedAt < QuietBreakSeconds;
            var count = 0;
            if (BatchHealthField?.GetValue(batch) is not List<HealthManager> healthManagers) continue;

            // Also the children: they can listen to the same event with their own FSM (Moss Mother's cocoons)
            foreach (var health in healthManagers.Union(batch.GetComponentsInChildren<HealthManager>(true)).ToArray()) {
                // Entities (e.g. summoned enemies) die through their own synchronisation
                if (health == null || health.isDead || IsEntity(health.gameObject)) continue;

                count++;
                if (quiet) {
                    health.gameObject.SetActive(false);
                } else {
                    // As BatchKillEvent does it
                    health.Die(
                        health.GetAttackDirection(), AttackTypes.Generic, NailElements.None, null, false, 1f, true
                    );
                }
            }

            TestEventLog.Log(
                "arena_broken_applied",
                ("scene", CurrentScene), ("key", key), ("count", count), ("quiet", quiet)
            );
        }
    }

    #endregion

    /// <summary>
    /// Scene host: another player walked into a battle trigger.
    /// </summary>
    private void OnStartRequest(ArenaData data) {
        Scan();
        var result = "started";
        if (!IsHost) {
            result = "not_scene_host";
        } else if (!_arenas.TryGetValue(data.Key, out var arena)) {
            result = "unknown_arena";
        } else if (arena.Phase != ArenaPhase.Idle) {
            result = "already_" + arena.Phase;
        } else if (!arena.Scene.isActiveAndEnabled) {
            result = "inactive_here";
        } else {
            _startingForOther = true;
            try {
                arena.Scene.StartBattle();
            } finally {
                _startingForOther = false;
            }
        }

        TestEventLog.Log(
            "arena_start_request_applied", ("scene", data.Scene), ("key", data.Key), ("result", result)
        );
    }

    /// <summary>
    /// Start a battle without counting this player as the one who started the fight.
    /// </summary>
    private void StartUnnoted(BattleScene scene) {
        _startingForOther = true;
        try {
            scene.StartBattle();
        } finally {
            _startingForOther = false;
        }
    }

    /// <summary>
    /// Every start of a battle (trigger or FSM call). Only the scene host runs battles.
    /// </summary>
    private void OnStartBattle(Action<BattleScene> orig, BattleScene self) {
        if (!_netClient.IsConnected) {
            orig(self);
            return;
        }

        var arena = GetArena(self);
        // Manhunt: a hunter who walks into the trigger starts nothing
        var own = HeroController.SilentInstance;
        if (!_startingForOther && HuntFights.LocalIsHunter && own != null &&
            arena.Trigger?.Contains((Vector2) own.transform.position) == true) {
            TestEventLog.Log("hunt_start_refused", ("scene", CurrentScene), ("key", arena.Key));
            return;
        }

        if (IsHost) {
            // The game only guards a double start through the trigger, which a requested start bypasses
            if (arena.Phase is ArenaPhase.Started or ArenaPhase.Completed ||
                arena.Phase == ArenaPhase.Locked && Time.time < arena.StartGuardUntil) return;

            arena.StartCalled = true;
            arena.StartGuardUntil = Time.time + self.battleStartPause + 1f;
            TestEventLog.Log("arena_started", ("scene", CurrentScene), ("key", arena.Key));
            if (!_startingForOther && Time.unscaledTime - RemoteWakeAt > RemoteWakeSeconds) NoteStartedHere();
            orig(self);
            _nextTick = 0f;
            return;
        }

        // The game calls this once (trigger entry, or a boss FSM): remember it until the battle is there
        if (arena.Phase != ArenaPhase.Idle) return;

        if (Time.unscaledTime > arena.WantsStartUntil) {
            arena.WantsStartUntil = Time.unscaledTime + StartWishSeconds;
            arena.NextRequestTime = 0f;
            TestEventLog.Log(
                "arena_start_pending",
                ("scene", CurrentScene), ("key", arena.Key),
                ("role", _entityManager.IsSceneRoleDetermined ? "client" : "unknown")
            );
            // A boss FSM's call may be a replayed one: only a player in the trigger walked in
            var hero = HeroController.SilentInstance;
            if (hero != null && arena.Trigger?.Contains((Vector2) hero.transform.position) == true) NoteStartedHere();
        }

        if (_entityManager.IsSceneRoleDetermined) UpdateStartWish(arena, false);
    }

    /// <summary>
    /// Fulfil a wanted start: the scene host runs it, everybody else asks the scene host again and again (it may be
    /// changing, loading or have the arena inactive), until the battle is there or the wish runs out.
    /// </summary>
    private void UpdateStartWish(BattleArena arena, bool host) {
        if (arena.WantsStartUntil <= 0f) return;

        if (arena.Phase != ArenaPhase.Idle) {
            arena.WantsStartUntil = 0f;
        } else if (Time.unscaledTime > arena.WantsStartUntil) {
            arena.WantsStartUntil = 0f;
            TestEventLog.Log(
                "arena_start_pending", ("scene", CurrentScene), ("key", arena.Key), ("role", "expired")
            );
        } else if (host) {
            if (!arena.Scene.isActiveAndEnabled) return;

            arena.WantsStartUntil = 0f;
            // Who walked in is noted when the wish is made
            StartUnnoted(arena.Scene);
        } else if (Time.unscaledTime >= arena.NextRequestTime) {
            arena.NextRequestTime = Time.unscaledTime + 2f;
            Send(ArenaDataKind.StartRequest, arena.Key, 0, 0);
            TestEventLog.Log("arena_start_requested", ("scene", CurrentScene), ("key", arena.Key));
        }
    }

    /// <summary>
    /// The doors and camera locks of a battle: wait while the local player is outside.
    /// </summary>
    private void OnLockInBattle(Action<BattleScene> orig, BattleScene self) {
        if (!_netClient.IsConnected) {
            orig(self);
            return;
        }

        var arena = GetArena(self);
        // Alone in the scene the own hero started the fight: exactly the unmodded game
        var lockedOut = IsLockedOut;
        if ((!_othersInScene() && IsHost) ||
            ArenaDoorPolicy.MayClose(arena.Inside, arena.Trigger, arena.Gates, lockedOut)) {
            arena.DoorsPending = false;
            orig(self);
            LogDoors("arena_doors_closed", arena);
            if (lockedOut) {
                TestEventLog.Log("respawn_blocked_door", ("scene", CurrentScene), ("action", "doors_closed"));
            }

            return;
        }

        arena.DoorsPending = true;
        LogDoors("arena_doors_deferred", arena);
    }

    private void LogDoors(string name, BattleArena arena) {
        var hero = HeroController.SilentInstance;
        var inside = arena.Inside;
        TestEventLog.Log(
            name,
            ("scene", CurrentScene), ("key", arena.Key),
            ("heroX", hero == null ? null : System.Math.Round(hero.transform.position.x, 2)),
            ("heroY", hero == null ? null : System.Math.Round(hero.transform.position.y, 2)),
            ("inside", inside == null
                ? null
                : new[] { inside.Value.xMin, inside.Value.yMin, inside.Value.xMax, inside.Value.yMax })
        );
    }

    /// <summary>
    /// The end of a wave or of the battle: only the scene host decides it. On a client the disabled originals stay in
    /// the waves, and an enemy removed here must not move the battle on.
    /// </summary>
    private void OnWaveEnd(Action<BattleScene> orig, BattleScene self) {
        if (!_netClient.IsConnected) {
            orig(self);
            return;
        }

        var arena = GetArena(self);
        if (IsHost) {
            // Just taken over: the count is the one of a client, and a death now would end the wave with enemies left.
            // The recount that is due counts anew and ends it if it is over
            if (arena.RecountAt > 0f && self.started) {
                TestEventLog.Log("arena_wave_end_deferred", ("scene", CurrentScene), ("key", arena.Key));
                return;
            }

            orig(self);
            return;
        }

        // No role yet: count again should this player turn out to be the scene host
        if (!_entityManager.IsSceneRoleDetermined) arena.RecountAt = Time.unscaledTime + TakeoverCheckDelay;
        TestEventLog.Log("arena_wave_end_blocked", ("scene", CurrentScene), ("key", arena.Key));
    }

    private delegate void ProcessEventOrig(PmFsm self, FsmEvent fsmEvent, FsmEventData eventData);

    /// <summary>
    /// Watches the battle gate events of all FSMs.
    /// </summary>
    private void OnProcessEvent(ProcessEventOrig orig, PmFsm self, FsmEvent fsmEvent, FsmEventData eventData) {
        orig(self, fsmEvent, eventData);

        var name = fsmEvent?.Name;
        if (name == null || name.Length < 7 || name[0] != 'B' || name[1] != 'G' || name[2] != ' ') return;

        try {
            var close = name is GateClose or GateQuickClose;
            if (!close && name is not (GateOpen or GateQuickOpen)) return;

            var component = self.Owner as PlayMakerFSM;
            if (component == null || !IsGateFsm(self) || IsBattleSceneGate(component)) return;

            var gate = GetGate(component);
            gate.Closed = close;
            if (_applyingGate != gate) gate.LocalClose = close;

            // A gate that only reports being open since the scene loaded is no news
            if (_muted || !_netClient.IsConnected || !IsHost || (!close && !gate.WasClosed)) return;

            // A door of a freshly loaded room that stands shut after the fight: not the others' business
            if (close && IsBeatenAndQuiet()) return;

            var changed = gate.WasClosed != close;
            gate.WasClosed = close;
            if (!changed) return;

            var state = close ? ArenaGateState.Closed : ArenaGateState.Open;
            Send(ArenaDataKind.Gate, gate.Key, (byte) state, 0);
            TestEventLog.Log(
                "arena_gate_sent", ("scene", CurrentScene), ("key", gate.Key), ("state", state.ToString()), ("by", name)
            );
        } catch (Exception e) {
            Logger.Warn($"Could not handle gate event '{name}': {e.Message}");
        }
    }

    /// <summary>
    /// Whether the FSM listens to the close event (others may receive a broadcast of it).
    /// </summary>
    internal static bool IsGateFsm(PmFsm fsm) {
        bool Listens(FsmTransition[] transitions) =>
            transitions.Any(t => t.EventName is GateClose or GateQuickClose);

        return Listens(fsm.GlobalTransitions) || fsm.States.Any(s => Listens(s.Transitions));
    }

    private static bool IsBattleSceneGate(PlayMakerFSM fsm) {
        var battle = fsm.GetComponentInParent<BattleScene>(true);
        return battle != null && battle.gates != null && fsm.transform.parent == battle.gates.transform;
    }

    private Gate GetGate(PlayMakerFSM fsm) {
        var key = PathOf(fsm.transform) + "/" + fsm.FsmName;
        if (!_gates.TryGetValue(key, out var gate) || gate.Fsm != fsm) {
            _gates[key] = gate = new Gate {
                Fsm = fsm, Key = key,
                Footprint = ArenaBounds.DoorFootprint(fsm.gameObject),
                Pending = _received.ContainsKey((ArenaDataKind.Gate, key))
            };
        }

        return gate;
    }

    private Gate? FindGate(string key) {
        if (_gates.TryGetValue(key, out var gate) && gate.Fsm != null) return gate;

        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            if (PathOf(fsm.transform) + "/" + fsm.FsmName == key) return GetGate(fsm);
        }

        return null;
    }

    /// <summary>
    /// The hierarchy path of a transform; siblings with the same name are numbered.
    /// </summary>
    private static string PathOf(Transform transform) {
        var path = "";
        for (var t = transform; t != null; t = t.parent) {
            var name = t.name;
            if (t.parent != null) {
                var twins = 0;
                for (var i = 0; i < t.GetSiblingIndex(); i++) {
                    if (t.parent.GetChild(i).name == name) twins++;
                }

                if (twins > 0) name += "#" + twins;
            }

            path = path.Length == 0 ? name : name + "/" + path;
        }

        return path;
    }

    private void Scan() {
        if (!_dirty) return;

        _dirty = false;
        foreach (var scene in Object.FindObjectsByType<BattleScene>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            GetArena(scene);
        }

        _batches.Clear();
        _batches.AddRange(
            Object.FindObjectsByType<BatchKillEvent>(FindObjectsInactive.Include, FindObjectsSortMode.None)
        );

        ScanGateWatches();

        // Gates of states that arrived before their object was there
        foreach (var (kind, key) in _received.Keys) {
            if (kind == ArenaDataKind.Gate && FindGate(key) is { } gate) gate.Pending = true;
        }
    }

    private BattleArena GetArena(BattleScene scene) {
        if (_byScene.TryGetValue(scene, out var arena)) return arena;

        arena = new BattleArena(scene, PathOf(scene.transform));
        _byScene[scene] = arena;
        _arenas[arena.Key] = arena;
        TestEventLog.Log(
            "arena_found",
            ("scene", CurrentScene), ("key", arena.Key),
            ("gatesObject", scene.gates != null ? scene.gates.name : null), ("gates", arena.Gates.Count),
            ("inside", Corners(arena.Inside)), ("trigger", Corners(arena.FoundTrigger)),
            ("triggerOn", arena.TriggerWasEnabled), ("cameras", arena.Cameras),
            ("unknownDoors", arena.Gates.Count == 0 ? DescribeParts(scene.gates) : null)
        );
        if (arena.TriggerDropped) LogTriggerIgnored(arena, "off");
        return arena;
    }

    /// <summary>The objects in the gates object of an arena without a known door, with their colliders.</summary>
    private static string? DescribeParts(GameObject? gates) => gates == null
        ? null
        : string.Join("; ", gates.GetComponentsInChildren<Collider2D>(true).Take(12).Select(c => {
            var area = ArenaBounds.Footprint(c);
            return $"{c.transform.parent?.name}/{c.name}" +
                   (area is { } r ? $" {r.xMin:0.#},{r.yMin:0.#},{r.xMax:0.#},{r.yMax:0.#}" : "") +
                   (c.isTrigger ? " trigger" : "");
        }));

    private static float[]? Corners(Rect? rect) =>
        rect is { } area ? [area.xMin, area.yMin, area.xMax, area.yMax] : null;

    private static void LogTriggerIgnored(BattleArena arena, string why) =>
        TestEventLog.Log("arena_area_ignored", ("scene", CurrentScene), ("key", arena.Key), ("reason", why));

    /// <summary>Units around an area without doors within which a boss still belongs to it.</summary>
    private const float BossAreaMargin = 5f;

    /// <summary>
    /// A running fight whose area no door bounds and no living boss is near: the fighters are elsewhere too, so nobody
    /// may be judged by it. With a dropped trigger and one door, the boss tells the side.
    /// </summary>
    private void CheckArea(BattleArena arena) {
        if (arena.TriggerDropped && arena.Inside == null && arena.Gates.Count > 0) {
            arena.SetArea(BehindSingleGate(arena.Gates[0]));
            return;
        }

        if (!arena.UnboundedByRoom || arena.Inside is not { } area) return;

        area.xMin -= BossAreaMargin;
        area.yMin -= BossAreaMargin;
        area.xMax += BossAreaMargin;
        area.yMax += BossAreaMargin;
        var host = _entityManager.IsSceneHost;
        var bosses = 0;
        foreach (var entity in _entityManager.ActiveEntities) {
            if (!BossRegistry.IsLivingActiveBoss(entity, host)) continue;
            if (area.Contains((Vector2) (host ? entity.Object.Host : entity.Object.Client).transform.position)) return;

            bosses++;
        }

        if (bosses == 0) return;

        arena.DropArea();
        LogTriggerIgnored(arena, "boss_elsewhere");
    }

    private void OnUpdate() {
        TickRoomDoor();
        _finalParry.Tick();
        if (_targetFights.Count > 0 && _netClient.IsConnected) TickSideDoors();
        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + TickInterval;
        if (!_netClient.IsConnected || !_entityManager.IsSceneRoleDetermined) return;

        try {
            Tick();
        } catch (Exception e) {
            // Not every tick: a broken arena must not flood the log
            _nextTick = Time.unscaledTime + 5f;
            Logger.Error($"Arena synchronisation failed:\n{e}");
        }
    }

    private void Tick() {
        Scan();

        var host = _entityManager.IsSceneHost;
        if (host && _lastHost == false) {
            TakeOver();
        } else if (!host && _lastHost == true) {
            // Demoted: what already runs here needs no second setup
            foreach (var arena in _arenas.Values) {
                if (arena.Scene != null && arena.Scene.started) arena.ReplicaWave = arena.Scene.currentWave;
            }
        }

        _lastHost = host;
        if (!host) ClearHeldGates();

        ApplyBroken();
        TickGateWatches();
        if (host) ReportOpenedGates();
        TickBossGates(host);

        foreach (var arena in _arenas.Values) {
            if (arena.Scene == null) continue;

            Follow(arena, host);
            if (arena.DoorsPending) UpdateDoors(arena);
            UpdateStartWish(arena, host);
            if (host) UpdateRecount(arena);
            if (host) TickStuckGauntlet(arena);
            if (_muted) continue;

            if (host) Report(arena);
            if (host) NoteGauntlet(arena);
            UpdateMember(arena);
        }

        if (host) {
            ReleaseGates();
        } else {
            UpdateGates();
        }

        if (!_muted) UpdateGateMember();
        TickEmptyArena();
        TickBeatenDoors();
        TickMapper();
        RefreshTargetFights();
    }

    /// <summary>
    /// Count the waves again after a takeover (or a wave end that came in before the role was known), once the battle
    /// runs and its current wave is out: a count during the start would end a wave that has not begun.
    /// </summary>
    private void UpdateRecount(BattleArena arena) {
        if (arena.RecountAt <= 0f) return;

        var scene = arena.Scene;
        if (arena.Phase == ArenaPhase.Completed) {
            arena.RecountAt = 0f;
        } else if (arena.Phase != ArenaPhase.Started) {
            var wave = scene.currentWave < scene.waves.Count ? scene.waves[scene.currentWave] : null;
            arena.RecountAt = Time.unscaledTime + TakeoverCheckDelay + (wave != null ? wave.startDelay : 0f);
        } else if (Time.unscaledTime >= arena.RecountAt && scene.isActiveAndEnabled) {
            arena.RecountAt = 0f;
            Recount(arena);
        }
    }

    /// <summary>
    /// Bring the local battle up to the reported one, if it is behind.
    /// </summary>
    private void Follow(BattleArena arena, bool host) {
        if (!_received.TryGetValue((ArenaDataKind.Battle, arena.Key), out var data)) return;

        var phase = (ArenaPhase) data.State;
        var local = arena.Phase;
        var waveBehind = !host && phase == ArenaPhase.Started && data.Wave > arena.ReplicaWave &&
                         local == ArenaPhase.Started;
        if (phase <= local && !waveBehind) return;
        // A scene host only catches up from a fresh scene; a battle that runs here is the authoritative one
        if (host && phase != ArenaPhase.Completed && local != ArenaPhase.Idle) return;
        // Starting and ending run coroutines on the object; try again when the game activates it
        if (!arena.Scene.isActiveAndEnabled) return;

        if (phase == ArenaPhase.Completed) {
            if (local == ArenaPhase.Idle) {
                // Never seen running: the quiet end state, as on loading a finished arena
                arena.StartCalled = true;
                arena.Scene.completed = true;
                arena.Scene.BattleCompleted();
            } else {
                // The game's own end (doors, events, music, objects, flags)
                arena.Scene.DoEndBattle();
            }

            arena.DoorsPending = false;
        } else if (host) {
            ContinueAsHost(arena, phase, data.Wave);
        } else if (phase == ArenaPhase.Locked) {
            arena.Lock();
        } else {
            arena.Replicate(data.Wave, IsEntity);
        }

        TestEventLog.Log(
            "arena_state_applied",
            ("scene", CurrentScene), ("key", arena.Key), ("phase", phase.ToString()), ("wave", data.Wave),
            ("from", local.ToString()), ("host", host)
        );
    }

    /// <summary>
    /// A new scene host whose own battle is behind (it respawned or returned with a fresh scene): continue at the
    /// reported wave.
    /// </summary>
    private void ContinueAsHost(BattleArena arena, ArenaPhase phase, int wave) {
        var scene = arena.Scene;
        arena.RecountAt = Time.unscaledTime + TakeoverCheckDelay;
        if (phase == ArenaPhase.Locked || wave == 0) {
            arena.StartCalled = false;
            StartUnnoted(scene);
            return;
        }

        wave = Mathf.Min(wave, scene.waves.Count - 1);
        // The earlier waves are done: take their enemies out of the count
        for (var i = 0; i < wave; i++) {
            foreach (var child in scene.waves[i].transform.Cast<Transform>().ToList()) {
                if (child.GetComponent<HealthManager>() != null) Remove(child);
            }
        }

        // The game's wave start below activates the enemies itself
        arena.Replicate(wave, _ => true);
        scene.currentEnemies = 0;
        scene.waves[wave].WaveStarted(scene.waves[wave].activateEnemiesOnStart, ref scene.currentEnemies);
    }

    /// <summary>
    /// This client became scene host while staying in the scene.
    /// </summary>
    private void TakeOver() {
        var gates = DescribeGates();
        if (gates.Length > 0) {
            TestEventLog.Log("arena_gates_at_takeover", ("scene", CurrentScene), ("gates", gates));
        }

        foreach (var arena in _arenas.Values) {
            arena.Sent = default;
            if (arena.Scene == null || arena.Phase == ArenaPhase.Completed) continue;

            if (arena.Phase == ArenaPhase.Idle) {
                // A reported battle is continued by Follow; one that nobody started must still be startable
                if (!_received.ContainsKey((ArenaDataKind.Battle, arena.Key)) && arena.RestoreTrigger()) {
                    TestEventLog.Log("arena_trigger_restored", ("scene", CurrentScene), ("key", arena.Key));
                }

                continue;
            }

            TestEventLog.Log(
                "arena_host_takeover",
                ("scene", CurrentScene), ("key", arena.Key), ("phase", arena.Phase.ToString()),
                ("wave", arena.Scene.currentWave)
            );

            // In every running phase: enemies may have died while this player could not count them
            arena.RecountAt = Time.unscaledTime + TakeoverCheckDelay;
            if (arena.Phase == ArenaPhase.Locked) {
                // Only the doors were locked here, run the start
                arena.StartCalled = false;
                if (arena.Scene.isActiveAndEnabled) StartUnnoted(arena.Scene);
            }
        }

    }

    /// <summary>
    /// After a takeover: the originals of enemies that died while this player was a client are still in their waves,
    /// so the wave would never end. Take them out and let the game count.
    /// </summary>
    private void Recount(BattleArena arena) {
        var scene = arena.Scene;
        var alive = 0;
        var removed = 0;
        // All waves: a later one may have run on the previous host before its wave number arrived here
        for (var i = 0; i < scene.waves.Count; i++) {
            foreach (var child in scene.waves[i].transform.Cast<Transform>().ToList()) {
                var health = child.GetComponent<HealthManager>();
                if (health == null) continue;

                var entity = _entityManager.ActiveEntities.FirstOrDefault(e => e.Object.Host == child.gameObject);
                var copy = entity?.Object.Client;
                if (IsDead(health) ||
                    (entity != null && (copy == null || copy.GetComponent<HealthManager>() is { } h && IsDead(h)))) {
                    Remove(child);
                    removed++;
                } else if (i <= scene.currentWave) {
                    alive++;
                }
            }
        }

        scene.currentEnemies = alive;
        TestEventLog.Log(
            "arena_recount",
            ("scene", CurrentScene), ("key", arena.Key), ("wave", scene.currentWave), ("alive", alive), ("removed", removed)
        );
        scene.DoCheckEnemies();
    }

    private static bool IsDead(HealthManager health) {
        return health.isDead || (health.hp <= 0 && !health.hasSpecialDeath);
    }

    private static void Remove(Transform enemy) {
        enemy.gameObject.SetActive(false);
        enemy.SetParent(null, true);
    }

    private bool IsEntity(GameObject gameObject) {
        return _entityManager.ActiveEntities.Any(e => e.Object.Host == gameObject);
    }

    private void UpdateDoors(BattleArena arena) {
        if (arena.Phase == ArenaPhase.Completed) {
            arena.DoorsPending = false;
        } else if (ArenaDoorPolicy.MayClose(arena.Inside, arena.Trigger, arena.Gates, IsLockedOut)) {
            arena.Scene.LockInBattle();
        }
    }

    /// <summary>
    /// Scene host: send the phase and wave when they change.
    /// </summary>
    private void Report(BattleArena arena) {
        var phase = arena.Phase;
        var state = (phase, phase == ArenaPhase.Started ? arena.Scene.currentWave : 0);
        if (phase == ArenaPhase.Idle || state == arena.Sent) return;

        arena.Sent = state;
        Send(ArenaDataKind.Battle, arena.Key, (byte) phase, (byte) state.Item2);
        TestEventLog.Log(
            "arena_state_sent",
            ("scene", CurrentScene), ("key", arena.Key), ("phase", phase.ToString()), ("wave", state.Item2)
        );
    }

    /// <summary>
    /// Scene client: apply the gates of arenas that only FSMs drive.
    /// </summary>
    /// <summary>
    /// A gate that was told to close and is still open after a while (its state did not take the event) is told once
    /// more, with the quick close that every gate takes from its resting states.
    /// </summary>
    private void VerifyShut(Gate gate) {
        if (gate.VerifyAt <= 0f || Time.unscaledTime < gate.VerifyAt) return;

        gate.VerifyAt = 0f;
        if (gate.Fsm == null || !gate.Fsm.isActiveAndEnabled || IsShut(gate.Fsm.gameObject) ||
            !_received.TryGetValue((ArenaDataKind.Gate, gate.Key), out var data) ||
            data.State != (byte) ArenaGateState.Closed ||
            gate.Footprint != null && !MayClose(gate, gate.Footprint.Value)) {
            return;
        }

        var before = gate.Fsm.ActiveStateName;
        _applyingGate = gate;
        gate.Fsm.SendEvent(GateQuickClose);
        _applyingGate = null;
        TestEventLog.Log(
            "arena_gate_reapplied",
            ("scene", CurrentScene), ("key", gate.Key), ("fromState", before), ("fsmState", gate.Fsm.ActiveStateName)
        );
    }

    private void UpdateGates() {
        foreach (var gate in _gates.Values) {
            VerifyShut(gate);
            if (!gate.Pending || gate.Fsm == null) continue;
            if (!gate.Fsm.isActiveAndEnabled) {
                LogInactiveGate(gate);
                continue;
            }

            if (!_received.TryGetValue((ArenaDataKind.Gate, gate.Key), out var data)) continue;

            var close = data.State == (byte) ArenaGateState.Closed;
            // Opening an open gate does nothing, while a gate that starts closed never reported it. Only a gate that
            // really is shut: its own room may have sent it a close event that its state did not take
            if (close && gate.Closed && IsShut(gate.Fsm.gameObject)) {
                gate.Pending = false;
                continue;
            }

            // Nobody shuts a player in with a beaten boss, whatever was reported before
            if (close && IsBeatenAndQuiet()) {
                gate.Pending = false;
                gate.WaitLogged = false;
                TestEventLog.Log("arena_beaten_gate_kept_open", ("scene", CurrentScene), ("key", gate.Key));
                continue;
            }

            if (close && ForcedOpen(gate)) {
                gate.Pending = false;
                continue;
            }

            if (close && gate.Footprint != null &&
                !MayClose(gate, gate.Footprint.Value)) {
                if (!gate.WaitLogged) {
                    gate.WaitLogged = true;
                    TestEventLog.Log(
                        "arena_gate_waiting",
                        ("scene", CurrentScene), ("key", gate.Key), ("fsmState", gate.Fsm.ActiveStateName)
                    );
                }

                continue;
            }

            var quick = close && _shutBefore.Remove(gate.Key) && Listens(gate.Fsm.Fsm, GateQuickClose);
            _applyingGate = gate;
            gate.Fsm.SendEvent(close ? quick ? GateQuickClose : GateClose : GateOpen);
            _applyingGate = null;
            gate.Pending = false;
            gate.WaitLogged = false;
            gate.VerifyAt = close ? Time.unscaledTime + GateVerifySeconds : 0f;
            TestEventLog.Log(
                "arena_gate_applied",
                ("scene", CurrentScene), ("key", gate.Key), ("closed", close), ("fsmState", gate.Fsm.ActiveStateName)
            );
        }
    }

    /// <summary>
    /// A state for a gate that is off here waits, and nothing else shows it: say once which object is off.
    /// </summary>
    private void LogInactiveGate(Gate gate) {
        if (gate.InactiveLogged || !_received.TryGetValue((ArenaDataKind.Gate, gate.Key), out var data)) return;

        gate.InactiveLogged = true;
        string? off = null;
        for (var t = gate.Fsm.transform; t != null; t = t.parent) {
            if (!t.gameObject.activeSelf) off = t.name;
        }

        TestEventLog.Log(
            "arena_gate_inactive",
            ("scene", CurrentScene), ("key", gate.Key), ("closed", data.State == (byte) ArenaGateState.Closed),
            ("inactive", off)
        );
    }

    private static bool Listens(PmFsm fsm, string name) =>
        fsm.GlobalTransitions.Any(t => t.EventName == name) ||
        fsm.States.Any(s => s.Transitions.Any(t => t.EventName == name));

    /// <summary>
    /// Whether doors that a battle does not close itself may close on the local player now, or null once it is over.
    /// </summary>
    public bool? MayCloseBattleDoors(BattleScene scene, IReadOnlyList<Rect> doors, out bool lockedOut) {
        lockedOut = IsLockedOut;
        var arena = GetArena(scene);
        if (arena.Phase == ArenaPhase.Completed) return null;

        return ArenaDoorPolicy.MayClose(arena.Inside, arena.Trigger, arena.Gates.Concat(doors).ToList(), lockedOut);
    }

    /// <summary><see cref="MayCloseNow"/> for those who have no hold of this object.</summary>
    public static bool MayCloseHere(IReadOnlyList<PlayMakerFSM> gates) => _current?.MayCloseNow(gates) != false;

    /// <summary>
    /// Whether these gates may close now, for a fight without a BattleScene whose room FSM is about to close them.
    /// </summary>
    public bool MayCloseNow(IReadOnlyList<PlayMakerFSM> gates) {
        var footprints = new List<Rect>();
        foreach (var fsm in gates) {
            if (!fsm || !IsGateFsm(fsm.Fsm)) continue;

            var footprint = ArenaBounds.Footprint(fsm.GetComponent<Collider2D>());
            if (footprint != null) footprints.Add(footprint.Value);
        }

        if (footprints.Count == 0) return true;

        var inside = ArenaBounds.Compute([], footprints, null);
        if (footprints.Max(r => r.center.x) - footprints.Min(r => r.center.x) <= 4f) {
            inside = BehindSingleGate(footprints[0]);
        } else if (inside is { } area) {
            // The gates only limit the sides
            area.yMin -= 10f;
            area.yMax += 20f;
            inside = area;
        }

        return ArenaDoorPolicy.MayClose(inside, null, footprints, IsLockedOut);
    }

    /// <summary>The inside areas of the room's battles, for <see cref="HuntArea"/>.</summary>
    public IEnumerable<Rect> BattleAreas() =>
        UnityEngine.Object.FindObjectsByType<BattleScene>(FindObjectsSortMode.None)
                   .Select(battle => GetArena(battle).Inside)
                   .Where(area => area != null)
                   .Select(area => area!.Value);

    private bool MayClose(Gate gate, Rect footprint) {
        // A gate of a battle that the battle does not close itself
        var battle = gate.Fsm.GetComponentInParent<BattleScene>(true);
        var arena = battle != null ? GetArena(battle) : null;
        return arena is { Gates.Count: > 0 }
            ? ArenaDoorPolicy.MayClose(arena.Inside, arena.Trigger, arena.Gates, IsLockedOut)
            : ArenaDoorPolicy.MayClose(GateArenaArea(), null, [footprint], IsLockedOut);
    }

    /// <summary>
    /// The area between the closed gates of a fight without a BattleScene, unknown with less than two gates apart.
    /// </summary>
    private Rect? GateArenaArea() {
        var footprints = new List<Rect>();
        var fight = new List<Rect>();
        foreach (var gate in _gates.Values) {
            var reported = _received.TryGetValue((ArenaDataKind.Gate, gate.Key), out var data);
            var closed = reported ? data!.State == (byte) ArenaGateState.Closed : gate.Closed;
            if (!closed || gate.Footprint == null) continue;

            footprints.Add(gate.Footprint.Value);
            if (reported || gate.WasClosed) fight.Add(gate.Footprint.Value);
        }

        // A door that is always shut (the far "Exit Gate" of Ant_19) must not move the arena: where the doors that
        // the fight shut enclose an area on their own, only they count
        if (Apart(fight)) footprints = fight;

        if (!Apart(footprints)) {
            return footprints.Count > 0 ? BehindSingleGate(footprints[0]) : null;
        }

        var area = ArenaBounds.Compute([], footprints, null)!.Value;
        // The gates only limit the sides
        area.yMin -= 10f;
        area.yMax += 20f;
        return area;
    }

    /// <summary>The one door in a side wall that the area was last told by, else null.</summary>
    private Rect? _onlyDoor;

    /// <summary>Units below the bottom of a door in a side wall at which the floor of its fight is left.</summary>
    private const float BelowDoor = 5f;

    /// <summary>
    /// The area that makes a player a fighter. The side of one door reaches to the far end of the room, past floors and
    /// passages that do not lead to the fight (under the Clover Dancers), so it ends below the door and at
    /// <see cref="FightReach"/> from it. Not for who has fought: they stay in wherever the fight took them. The other
    /// uses of the area stay wide, as bosses leave the stage for a moment.
    /// </summary>
    private Rect? MemberArea() {
        _onlyDoor = null;
        var area = GateArenaArea();
        if (area is not { } side || _onlyDoor is not { } door || _fought) return area;

        return Rect.MinMaxRect(
            System.Math.Max(side.xMin, door.xMin - FightReach), System.Math.Max(side.yMin, door.yMin - BelowDoor),
            System.Math.Min(side.xMax, door.xMax + FightReach), side.yMax
        );
    }

    private static bool Apart(List<Rect> footprints) =>
        footprints.Count >= 2 && footprints.Max(r => r.center.x) - footprints.Min(r => r.center.x) > 4f;

    /// <summary>Units from the only door within which a boss tells where its fight is.</summary>
    private const float FightReach = 60f;

    /// <summary>Where the boss was seen from the only door, kept for as long as the doors are shut.</summary>
    private Vector2? _fightSide;

    /// <summary>
    /// The side of the only door that a living boss is on: the fight is there. Null while there is none to go by.
    /// </summary>
    private Vector2? FightSide(Rect gate) {
        if (_fightSide != null) return _fightSide;

        var host = _entityManager.IsSceneHost;
        foreach (var entity in _entityManager.ActiveEntities) {
            if (!BossRegistry.IsLivingActiveBoss(entity, host)) continue;

            var position = (Vector2) (host ? entity.Object.Host : entity.Object.Client).transform.position;
            // Not one that waits off stage, far from the room, or that hangs in the door and tells no side
            var offset = position - gate.center;
            if (offset.magnitude > FightReach || (gate.height >= gate.width
                    ? System.Math.Abs(offset.x) <= gate.width / 2f + 1f
                    : System.Math.Abs(offset.y) <= gate.height / 2f + 1f)) continue;

            _fightSide = position;
            TestEventLog.Log(
                "arena_gate_side", ("scene", CurrentScene), ("boss", entity.Type.ToString()),
                ("x", System.Math.Round(position.x, 1)), ("y", System.Math.Round(position.y, 1)), ("door", Corners(gate))
            );
            break;
        }

        return _fightSide;
    }

    /// <summary>
    /// A point of the fight of a room that has one door only, so that the side of the door that is inside is known.
    /// </summary>
    internal static Vector2? SingleGateSide;

    private Rect? BehindSingleGate(Rect gate) {
        if ((SingleGateSide ?? FightSide(gate)) is not { } side) return null;

        // A wall is passed sideways, a floor or ceiling up or down
        if (gate.height >= gate.width) {
            _onlyDoor = gate;
            return side.x >= gate.center.x
                ? Rect.MinMaxRect(gate.xMax, gate.yMin - 10f, gate.xMax + 200f, gate.yMax + 20f)
                : Rect.MinMaxRect(gate.xMin - 200f, gate.yMin - 10f, gate.xMin, gate.yMax + 20f);
        }

        return side.y >= gate.center.y
            ? Rect.MinMaxRect(gate.xMin - 100f, gate.yMax, gate.xMax + 100f, gate.yMax + 100f)
            : Rect.MinMaxRect(gate.xMin - 100f, gate.yMin - 100f, gate.xMax + 100f, gate.yMin);
    }

    private void UpdateMember(BattleArena arena) {
        var running = arena.Phase is ArenaPhase.Locked or ArenaPhase.Started;
        if (running) CheckArea(arena);
        ReportMember(arena.Key, ref arena.Member, running ? MemberState(arena.Inside, arena.Trigger) : default);
    }

    private void UpdateGateMember() {
        var running = !_arenas.Values.Any(a => a.Scene != null &&
                                               a.Phase is ArenaPhase.Locked or ArenaPhase.Started) &&
                      _gates.Values.Any(g => _entityManager.IsSceneHost
                          ? g.WasClosed
                          : _received.TryGetValue((ArenaDataKind.Gate, g.Key), out var data) &&
                            data.State == (byte) ArenaGateState.Closed);
        // What is still shut after the fight is no fight: the server must not start one for it
        if (running && IsBeatenAndQuiet()) running = false;
        if (!running) _fightSide = null;
        // Over, not yet to come: who started it is noted before the doors shut
        if (!running && _gateMember != ArenaMemberState.None) _fought = false;
        ReportMember(GateArenaKey, ref _gateMember, running ? MemberState(MemberArea(), null) : default);
        if (_gateMember == ArenaMemberState.Dead) _fought = false;
    }

    private ArenaMemberState MemberState(Rect? inside, Rect? trigger) {
        var hero = HeroController.SilentInstance;
        if (hero == null) return ArenaMemberState.Outside;
        if (hero.cState.dead) return ArenaMemberState.Dead;

        // Without a known area the room tells nothing: the same judgement as for the join offer decides, so that who
        // waits and is asked to join does not count as a living fighter
        var here = inside == null && AtFight != null
            ? trigger?.Contains((Vector2) hero.transform.position) == true || AtFight()
            : ArenaDoorPolicy.IsInside(inside, trigger, hero.transform.position);
        return here
            ? ArenaMemberState.Inside
            : ArenaMemberState.Outside;
    }

    private void ReportMember(string key, ref ArenaMemberState current, ArenaMemberState state) {
        if (current == state) return;

        current = state;
        Send(ArenaDataKind.Membership, key, (byte) state, 0);
        TestEventLog.Log("arena_membership", ("scene", CurrentScene), ("key", key), ("state", state.ToString()));
    }

    private void Send(ArenaDataKind kind, string key, byte state, byte wave) {
        _netClient.UpdateManager.AddArenaData(
            new ArenaData { Kind = kind, Scene = CurrentScene, Key = key, State = state, Wave = wave }
        );
    }
}
