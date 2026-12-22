using System;
using System.Collections.Generic;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// One BattleScene of the current scene and what this client does to it.
/// </summary>
internal class BattleArena {
    public readonly BattleScene Scene;
    public readonly string Key;

    /// <summary>The footprints of the gates.</summary>
    public readonly List<Rect> Gates = [];

    /// <summary>The inside area, or null when it cannot be told.</summary>
    public readonly Rect? Inside;

    /// <summary>The battle trigger, or null.</summary>
    public readonly Rect? Trigger;

    /// <summary>The trigger was on when this arena was first seen here.</summary>
    private readonly bool _triggerWasEnabled;

    /// <summary>The start was decided (also while the game's own start pause runs).</summary>
    public bool StartCalled;

    /// <summary>Until then a second start call is the same start.</summary>
    public float StartGuardUntil;

    /// <summary>The doors wait for the local player to walk in.</summary>
    public bool DoorsPending;

    /// <summary>The last wave that was set up here for a fight of another player.</summary>
    public int ReplicaWave = -1;

    /// <summary>What was last sent as scene host, to send changes only.</summary>
    public (ArenaPhase, int) Sent;

    public ArenaMemberState Member;

    public float NextRequestTime;

    /// <summary>A start was wanted here and has not happened yet: keep trying until then (0: none).</summary>
    public float WantsStartUntil;

    /// <summary>When to take dead originals out of the waves after a takeover (0: not pending).</summary>
    public float RecountAt;

    public BattleArena(BattleScene scene, string key) {
        Scene = scene;
        Key = key;
        _triggerWasEnabled = scene.boxCollider2D != null && scene.boxCollider2D.enabled ||
                             scene.polygonCollider2D != null && scene.polygonCollider2D.enabled;

        // The gates object of a battle can be something else, also something with a collider (Crawfather: the darkness
        // of the fight). The real gates are beside it then, closed by a broadcast
        var fallback = new List<Rect>();
        if (scene.gates != null) {
            foreach (Transform child in scene.gates.transform) {
                var footprint = ArenaBounds.Footprint(child.GetComponent<Collider2D>());
                if (footprint != null) (IsGate(child) ? Gates : fallback).Add(footprint.Value);
            }
        }

        if (Gates.Count == 0) {
            foreach (var fsm in scene.GetComponentsInChildren<PlayMakerFSM>(true)) {
                if (!IsGate(fsm.transform)) continue;

                var footprint = ArenaBounds.Footprint(fsm.GetComponent<Collider2D>());
                if (footprint != null) Gates.Add(footprint.Value);
            }
        }

        if (Gates.Count == 0) Gates.AddRange(fallback);

        var outer = new List<Rect>();
        Trigger = ArenaBounds.Footprint(scene.GetComponent<BoxCollider2D>()) ??
                  ArenaBounds.Footprint(scene.GetComponent<PolygonCollider2D>());
        if (Trigger != null) outer.Add(Trigger.Value);

        if (scene.camLocks != null) {
            foreach (var area in scene.camLocks.GetComponentsInChildren<CameraLockArea>(true)) {
                var footprint = ArenaBounds.Footprint(area.GetComponent<Collider2D>());
                if (footprint != null) outer.Add(footprint.Value);
            }
        }

        var sum = Vector2.zero;
        var count = 0;
        if (scene.waves != null) {
            foreach (var wave in scene.waves) {
                if (wave == null) continue;

                foreach (var health in wave.GetComponentsInChildren<HealthManager>(true)) {
                    sum += (Vector2) health.transform.position;
                    count++;
                }
            }
        }

        Inside = ArenaBounds.Compute(outer, Gates, count > 0 ? sum / count : Trigger?.center);
    }

    private static bool IsGate(Transform transform) =>
        Array.Exists(
            transform.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == "BG Control" || ArenaSync.IsGateFsm(fsm.Fsm)
        );

    /// <summary>The phase of the local BattleScene.</summary>
    public ArenaPhase Phase {
        get {
            if (Scene.completed) return ArenaPhase.Completed;
            if (Scene.started) return ArenaPhase.Started;
            return StartCalled ? ArenaPhase.Locked : ArenaPhase.Idle;
        }
    }

    public void DisableTrigger() {
        if (Scene.boxCollider2D != null) Scene.boxCollider2D.enabled = false;
        if (Scene.polygonCollider2D != null) Scene.polygonCollider2D.enabled = false;
    }

    /// <summary>
    /// Give a battle that nobody runs its trigger back (it can be switched off on a client without any battle, by a
    /// replayed action of the scene host). Never one that started out switched off.
    /// </summary>
    /// <returns>Whether a trigger was switched on again.</returns>
    public bool RestoreTrigger() {
        if (!_triggerWasEnabled) return false;

        var restored = false;
        if (Scene.boxCollider2D != null && !Scene.boxCollider2D.enabled) {
            Scene.boxCollider2D.enabled = restored = true;
        }

        if (Scene.polygonCollider2D != null && !Scene.polygonCollider2D.enabled) {
            Scene.polygonCollider2D.enabled = restored = true;
        }

        return restored;
    }

    /// <summary>
    /// The first step of the game's start: the trigger goes off and the doors lock (through the door policy hook).
    /// </summary>
    public void Lock() {
        StartCalled = true;
        DisableTrigger();
        Scene.LockInBattle();
    }

    /// <summary>
    /// Bring the battle to the given wave without running it: what the game's start and wave start switch and send,
    /// but no enemy is activated or counted (the entity synchronisation shows the enemies of the scene host).
    /// </summary>
    /// <param name="wave">The wave of the scene host.</param>
    /// <param name="isEntity">Whether an object is a synchronised entity.</param>
    public void Replicate(int wave, Func<GameObject, bool> isEntity) {
        if (ReplicaWave < 0 && !Scene.started) {
            if (!StartCalled) Lock();

            TrackingTrail.FadeDownAll();
            if (Scene.activeDuringBattle != null) Scene.activeDuringBattle.SetActive(true);
            EventRegister.SendEvent(Scene.battleStartEventRegister);
            Scene.started = true;

            var audio = global::GameManager.instance.AudioManager;
            if (Scene.musicCueNone != null) audio.ApplyMusicCue(Scene.musicCueNone, 0f, 0f, false);
            if (Scene.musicCueStart != null) audio.ApplyMusicCue(Scene.musicCueStart, 0f, 0f, false);
            if (Scene.snapshotStart != null) Scene.snapshotStart.TransitionTo(Scene.snapshotStartTime);
        }

        wave = Mathf.Min(wave, Scene.waves.Count - 1);
        for (var i = ReplicaWave + 1; i <= wave; i++) {
            var battleWave = Scene.waves[i];
            // Enables the enemies' FSMs on the originals, which take over if this player becomes scene host
            battleWave.SetActive(true);

            if (i == wave) {
                battleWave.WaveStarting();
                if (battleWave.HasFSM) {
                    battleWave.Fsm.SendEvent("WAVE QUEUED");
                    battleWave.Fsm.SendEvent("WAVE START");
                }
            }

            foreach (Transform child in battleWave.transform) {
                var health = child.GetComponent<HealthManager>();
                if (health != null && battleWave.clearDeathDrops) {
                    health.SetGeoSmall(0);
                    health.SetGeoMedium(0);
                    health.SetGeoLarge(0);
                    health.SetShellShards(0);
                    health.ClearItemDropsBattleScene();
                }

                if (isEntity(child.gameObject)) continue;

                if (battleWave.activateEnemiesOnStart) child.gameObject.SetActive(true);
                if (child.GetComponent<PlayMakerFSM>() != null) {
                    FSMUtility.SendEventToGameObject(child.gameObject, "BATTLE START");
                }
            }

            Scene.currentWave = i;
            Scene.enemiesToNext = battleWave.remainingEnemyToEnd;
        }

        ReplicaWave = Mathf.Max(ReplicaWave, wave);
    }
}
