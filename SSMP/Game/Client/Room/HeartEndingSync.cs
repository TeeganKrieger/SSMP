using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The heart endings of the memory fights (Crust King Khann and the other hearts). The boss runs the shared template
/// "heart_death_outro" on itself, which leads the local hero to the heart and out of the memory. Bosses only run on the
/// scene host, so everybody else was left in the arena. Here everybody is told and plays the ending with their own copy
/// of the original boss, with their own hero and their own save.
///
/// Also the way out for a player who is left in a memory with a beaten boss and no ending: the room's own exit.
/// </summary>
internal class HeartEndingSync {
    public const string PulseType = "heartend";

    private const string TemplateName = "heart_death";

    /// <summary>A heard ending that cannot be started is given up after this long.</summary>
    private const float StartWait = 15f;

    /// <summary>How long a player stands around before the exit, after a heard ending that did not start here.</summary>
    private const float ExitAfterEnding = 10f;

    /// <summary>The same when only a boss is known to be dead.</summary>
    private const float ExitAfterDeath = 30f;

    /// <summary>An ending that runs longer than this hangs, whatever it waits for.</summary>
    private const float LongestEnding = 180f;

    /// <summary>
    /// How often the scene host says that an ending runs. An entrant asks for the state of the room only once, and in
    /// Memory_Coral_Tower no answer to that was ever seen.
    /// </summary>
    private const float Repeat = 2f;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>The flag that puts the heart into the room outside, set together with the defeat flag.</summary>
    private static readonly Dictionary<string, string> AppearedFlags = new() {
        { "defeatedCoralKing", "coralKingHeartAppeared" },
        { "defeatedFlowerQueen", "flowerQueenHeartAppeared" }
    };

    private static readonly FieldInfo? RunFsmField = typeof(RunFSMAction).GetField("runFsm", Members);

    private readonly EntityManager _entityManager;
    private readonly Func<bool> _connected;
    private readonly Action<string> _send;
    private Hook? _hook;

    /// <summary>The ending of this room, run by this player or heard of.</summary>
    private (string Path, string Fsm, string State)? _ending;

    /// <summary>The ending that runs here.</summary>
    private RunFSM? _local;

    private float _localSince;
    private float _startUntil;
    private float _idleSince;
    private float _nextCheck;
    private float _nextRepeat;
    private bool _exited;

    public HeartEndingSync(EntityManager entityManager, Func<bool> connected, Action<string> send) {
        _entityManager = entityManager;
        _connected = connected;
        _send = send;
    }

    public void RegisterHooks() {
        try {
            _hook = new Hook(
                typeof(RunFSM).GetMethod(nameof(RunFSM.OnEnter), Members),
                (Action<Action<RunFSM>, RunFSM>) OnRunFsm
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook RunFSM.OnEnter for the heart endings:\n{e}");
        }
    }

    public void DeregisterHooks() {
        _hook?.Dispose();
        _hook = null;
        Clear();
    }

    public void Clear() {
        _ending = null;
        _local = null;
        _startUntil = 0f;
        _idleSince = 0f;
        _exited = false;
    }

    /// <summary>What a player who enters the room is told, null without an ending.</summary>
    public string? Message() =>
        _ending is { } ending ? $"{PulseType}|{ending.Path}|{ending.Fsm}|{ending.State}" : null;

    private void OnRunFsm(Action<RunFSM> orig, RunFSM self) {
        try {
            if (_connected() && IsHeartEnding(self) && self.Fsm?.GameObject != null && self.State != null) {
                var template = self.fsmTemplateControl.fsmTemplate;
                _local = self;
                _localSince = Time.unscaledTime;
                var heard = _ending != null;
                _ending = (RoomSync.PathOf(self.Fsm.GameObject.transform), self.Fsm.Name, self.State.Name);
                if (!heard) _send(Message()!);

                TestEventLog.Log(
                    "heart_ending_started", ("scene", SceneUtil.GetCurrentSceneName()),
                    ("object", self.Fsm.GameObject.name), ("template", template.name), ("heard", heard),
                    ("runs", RunFsmField?.GetValue(self) != null),
                    ("states", string.Join(",", template.fsm.States.Select(s => s.Name)))
                );
            }
        } catch (Exception e) {
            Logger.Error($"Could not note a heart ending:\n{e}");
        }

        orig(self);
    }

    /// <summary>"heartend|path|fsm|state": another player's boss runs its ending.</summary>
    public void OnMessage(string[] parts) {
        if (parts.Length < 4 || _ending != null) return;

        _ending = (parts[1], parts[2], parts[3]);
        _startUntil = Time.unscaledTime + StartWait;
        TestEventLog.Log("heart_ending_heard", ("scene", SceneUtil.GetCurrentSceneName()), ("object", parts[1]));
    }

    public void Update() {
        // Before anything about the local hero: the one who says it is in the ending itself
        if (_ending != null && _entityManager.IsSceneHost && Time.unscaledTime >= _nextRepeat) {
            _nextRepeat = Time.unscaledTime + Repeat;
            _send(Message()!);
        }

        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        if (gameManager == null || hero == null || gameManager.GameState != GameState.PLAYING ||
            gameManager.IsInSceneTransition || hero.cState.transitioning || hero.cState.dead ||
            hero.cState.hazardDeath || hero.cState.hazardRespawning) {
            _idleSince = 0f;
            return;
        }

        if (_startUntil > 0f) Start();

        if (Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + 0.5f;
        WatchForStranded(gameManager, hero);
    }

    private void Start() {
        var (path, fsmName, stateName) = _ending!.Value;
        var fsm = RoomSync.FindByPath<Transform>(path)?.GetComponents<PlayMakerFSM>()
            .FirstOrDefault(f => f.FsmName == fsmName);
        if (fsm == null || !_entityManager.IsSceneRoleDetermined) {
            // The room may still be loading
            if (Time.unscaledTime > _startUntil) Skip("not_found");
            return;
        }

        var entity = _entityManager.ActiveEntities.FirstOrDefault(e => e.Object.Host == fsm.gameObject);
        if (entity == null) {
            // A room object that is no synced enemy runs on its own for everybody
            Skip("not_an_enemy");
            return;
        }

        // An own copy that is on its way to the ending by itself
        if (fsm.gameObject.activeInHierarchy && fsm.ActiveStateName != "" && fsm.ActiveStateName != stateName) {
            Skip("runs_itself");
            return;
        }

        _startUntil = 0f;
        try {
            var boss = fsm.gameObject;
            entity.PlayLocally();
            foreach (var other in boss.GetComponents<PlayMakerFSM>()) {
                if (other != fsm) other.enabled = false;
            }

            // It only plays the ending: it neither hurts nor takes hits
            foreach (var damage in boss.GetComponentsInChildren<DamageHero>(true)) damage.enabled = false;
            if (boss.TryGetComponent<HealthManager>(out var health)) {
                health.IsInvincible = true;
            }

            if (boss.TryGetComponent<Rigidbody2D>(out var body)) {
                body.isKinematic = true;
                body.linearVelocity = Vector2.zero;
            }

            // As for a new scene host: initialised, and not started over from its first state
            EntityInitializer.InitializeFsm(fsm);
            fsm.Fsm.RestartOnEnable = false;
            fsm.Fsm.Started = true;
            fsm.enabled = true;
            boss.SetActive(true);
            fsm.SetState(stateName);
            ArenaSync.NoteBossDead(entity.Id);
        } catch (Exception e) {
            Logger.Error($"Could not play the heart ending:\n{e}");
        }

        if (_local == null) TestEventLog.Log("heart_ending_failed", ("object", path), ("state", stateName));
    }

    private void Skip(string reason) {
        _startUntil = 0f;
        TestEventLog.Log("heart_ending_skipped", ("object", _ending!.Value.Path), ("reason", reason));
    }

    /// <summary>
    /// A player with control, in a memory whose boss is dead, and no ending running here: after a while the room's own
    /// exit is taken. That the boss is dead is known from the fight, from a heard ending, or from the room itself (for
    /// who entered after the kill).
    /// </summary>
    private void WatchForStranded(global::GameManager gameManager, HeroController hero) {
        var running = _local != null && RunFsmField?.GetValue(_local) is HutongGames.PlayMaker.Fsm { Finished: false };
        var hangs = running && Time.unscaledTime - _localSince > LongestEnding;
        // A hanging ending keeps the control of the hero, so that is no sign of something going on then
        if (_exited || !gameManager.IsMemoryScene() || _startUntil > 0f ||
            !hangs && (running || !hero.acceptingInput || hero.controlReqlinquished ||
                       _ending == null && !(ArenaSync.BossDied && !IsBossAlive()) && !IsRoomBeaten())) {
            _idleSince = 0f;
            return;
        }

        if (_idleSince <= 0f) _idleSince = Time.unscaledTime;
        var waited = Time.unscaledTime - _idleSince;
        if (waited < (_ending != null && _local == null ? ExitAfterEnding : ExitAfterDeath)) return;

        _idleSince = 0f;
        if (!hangs && HasOwnEnding()) return;

        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            var exit = ExitState(fsm);
            if (exit == null) continue;

            _exited = true;
            TestEventLog.Log(
                "heart_ending_exit", ("scene", SceneUtil.GetCurrentSceneName()), ("object", fsm.gameObject.name),
                ("state", exit.Name), ("waited", waited), ("heard", _ending != null)
            );
            ApplyFlags();
            fsm.SetState(exit.Name);
            return;
        }
    }

    /// <summary>
    /// Whether this memory is over: the own defeat flag of its heart ending is set and that very boss is dead. A memory
    /// that is visited again, or a fight again after the defeat, has a boss with health (also while it waits for its
    /// intro), so nobody is thrown out of that.
    /// </summary>
    private bool IsRoomBeaten() {
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            var beaten = fsm.FsmStates.Any(state =>
                state.Actions.Any(IsHeartEnding) &&
                state.Actions.OfType<HutongGames.PlayMaker.Actions.SetPlayerDataBool>()
                    .Any(set => set.value.Value && PlayerData.instance.GetBool(set.boolName.Value)));
            if (!beaten) continue;

            var entity = _entityManager.ActiveEntities.FirstOrDefault(e => e.Object.Host == fsm.gameObject);
            if (entity != null && (IsDead(entity.Object.Host) || IsDead(entity.Object.Client))) return true;
        }

        return false;
    }

    private static bool IsDead(GameObject? body) =>
        body != null && body.TryGetComponent<HealthManager>(out var health) && (health.isDead || health.hp <= 0);

    /// <summary>
    /// Whether this game has the ending on an object of its own that is no synced enemy (the corpse of the Clover
    /// Dancers): it plays by itself, once the player gets to it.
    /// </summary>
    private bool HasOwnEnding() => Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None).Any(fsm =>
        fsm.FsmStates.Any(state => state.Actions.Any(IsHeartEnding)) &&
        _entityManager.ActiveEntities.All(e => e.Object.Host != fsm.gameObject && e.Object.Client != fsm.gameObject)
    );

    /// <summary>Whether another boss of the room still fights, when only one of them is dead.</summary>
    private bool IsBossAlive() => _entityManager.ActiveEntities.Any(entity => {
        if (!BossRegistry.IsBoss(entity.Type)) return false;

        var body = entity.Object.Host != null && entity.Object.Host.activeInHierarchy
            ? entity.Object.Host
            : entity.Object.Client;
        return body != null && body.activeInHierarchy && body.TryGetComponent<HealthManager>(out var health) &&
               !health.isDead && health.hp > 0;
    });

    /// <summary>
    /// The room's way out after a fight: a state that loads a scene, reached by an "END ..." event or named for leaving
    /// the memory.
    /// </summary>
    private static FsmState? ExitState(PlayMakerFSM fsm) {
        if (fsm.gameObject.scene != UnityEngine.SceneManagement.SceneManager.GetActiveScene()) return null;

        var ends = fsm.FsmStates.SelectMany(s => s.Transitions)
            .Where(t => t.EventName.StartsWith("END ", StringComparison.Ordinal))
            .Select(t => t.ToState)
            .ToList();
        return fsm.FsmStates.FirstOrDefault(
            s => (ends.Contains(s.Name) || s.Name.StartsWith("Exit Memory", StringComparison.Ordinal)) &&
                 s.Actions.Any(a => a is BeginSceneTransition)
        );
    }

    /// <summary>
    /// The flags that the heart ending of this room sets, for a player who did not play it: without them the heart does
    /// not wait outside.
    /// </summary>
    private static void ApplyFlags() {
        var fsms = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var state in fsms.SelectMany(f => f.FsmStates)) {
            if (!state.Actions.Any(IsHeartEnding)) continue;

            foreach (var set in state.Actions.OfType<HutongGames.PlayMaker.Actions.SetPlayerDataBool>()) {
                if (!set.value.Value) continue;

                PlayerData.instance.SetBool(set.boolName.Value, true);
                if (AppearedFlags.TryGetValue(set.boolName.Value, out var appeared)) {
                    PlayerData.instance.SetBool(appeared, true);
                }
            }
        }
    }

    private static bool IsHeartEnding(FsmStateAction action) =>
        action is RunFSM run && run.fsmTemplateControl?.fsmTemplate != null &&
        run.fsmTemplateControl.fsmTemplate.name.IndexOf(TemplateName, StringComparison.OrdinalIgnoreCase) >= 0;
}
