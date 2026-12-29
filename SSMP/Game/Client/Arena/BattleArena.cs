// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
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
    public Rect? Inside { get; private set; }

    /// <summary>The battle trigger, or null (also one that tells nothing about where the fight is).</summary>
    public Rect? Trigger { get; private set; }

    /// <summary>The trigger is no part of the arena: it is switched off and lies away from the doors.</summary>
    public readonly bool TriggerDropped;

    /// <summary>The trigger's footprint and the number of camera areas, for the log.</summary>
    public readonly Rect? FoundTrigger;
    public readonly int Cameras;
    public bool TriggerWasEnabled => _triggerWasEnabled;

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

    /// <summary>Scene host: the battle ran here, and no boss was in it.</summary>
    public bool RanAsGauntlet;

    public bool RanWithBoss;

    public float NextRequestTime;

    /// <summary>A start was wanted here and has not happened yet: keep trying until then (0: none).</summary>
    public float WantsStartUntil;

    /// <summary>When to take dead originals out of the waves after a takeover (0: not pending).</summary>
    public float RecountAt;

    /// <summary>A running battle found this soon after entering the room started before this player came.</summary>
    private const float ArrivalSeconds = 3f;

    private readonly float _seenSince = Time.unscaledTime;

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

        var enemies = new List<Vector2>();
        if (scene.waves != null) {
            foreach (var wave in scene.waves) {
                if (wave == null) continue;

                foreach (var health in wave.GetComponentsInChildren<HealthManager>(true)) {
                    enemies.Add(health.transform.position);
                }
            }
        }

        var sum = Vector2.zero;
        foreach (var enemy in enemies) sum += enemy;

        var floor = TrapdoorFloor(scene, enemies.Count > 0 ? sum.y / enemies.Count : null);

        var cameras = new List<Rect>();
        if (scene.camLocks != null) {
            foreach (var area in scene.camLocks.GetComponentsInChildren<CameraLockArea>(true)) {
                if (floor != null) CutBelow(area.GetComponent<Collider2D>() as BoxCollider2D, floor.Value);

                var footprint = ArenaBounds.Footprint(area.GetComponent<Collider2D>());
                if (footprint != null) cameras.Add(footprint.Value);
            }
        }

        Trigger = ArenaBounds.Footprint(scene.GetComponent<BoxCollider2D>()) ??
                  ArenaBounds.Footprint(scene.GetComponent<PolygonCollider2D>());
        FoundTrigger = Trigger;
        Cameras = cameras.Count;

        // A trigger that was never on can be a left-over anywhere in the room. It counts only where something else of
        // the fight is: its doors, the cameras or its enemies
        if (Trigger is { } trigger && !_triggerWasEnabled && !enemies.Exists(trigger.Contains)) {
            var fight = ArenaBounds.Compute(cameras, Gates, null);
            if (fight == null || !fight.Value.Overlaps(trigger)) {
                TriggerDropped = true;
                Trigger = null;
            }
        }

        var outer = new List<Rect>(cameras);
        if (Trigger != null) outer.Add(Trigger.Value);

        Inside = ArenaBounds.Compute(outer, Gates, enemies.Count > 0 ? sum / enemies.Count : Trigger?.center);
        if (Inside is { } bounds) {
            bounds.xMax = ArenaFixes.RightEnd(scene.gameObject.scene.name, bounds.xMin, bounds.xMax);
            Inside = bounds;
        }
        // Below the trapdoor is the way in, not the arena
        if (floor != null && Inside is { } above && above.yMin < floor.Value && above.yMax > floor.Value) {
            above.yMin = floor.Value;
            Inside = above;
            TestEventLog.Log("arena_trapdoor_floor", ("key", key), ("y", floor.Value));
        }

        if (!TriggerDropped || cameras.Count > 0 || Inside is not { } doors) return;

        // Only the doors are left. Apart, the arena is between them (they limit the sides only); else unknown here
        if (Gates.Count > 1 && doors.width > 4f) {
            doors.yMin -= 10f;
            doors.yMax += 20f;
            Inside = doors;
        } else {
            Inside = null;
        }
    }

    /// <summary>
    /// The height of a trapdoor that the battle is fought on top of: a floor that is struck open from below and that
    /// is no gate of the battle. The camera areas of such a battle reach into the shaft under it.
    /// </summary>
    private static float? TrapdoorFloor(BattleScene scene, float? enemyHeight) {
        if (enemyHeight == null) return null;

        float? floor = null;
        foreach (var trapdoor in scene.GetComponentsInChildren<Trapdoor>(true)) {
            // Only a floor of the battle itself: what hangs under its gates or extra doors is a ceiling hatch or a
            // way out (CrowCourt's bridge above the arena)
            if (trapdoor.transform.parent != scene.transform) continue;

            var y = trapdoor.transform.position.y;
            if (y < enemyHeight && (floor == null || y > floor)) floor = y;
        }

        return floor;
    }

    /// <summary>Cut a camera area off at the floor, so that who waits below keeps their own camera.</summary>
    private static void CutBelow(BoxCollider2D? box, float floor) {
        if (box == null) return;

        var bottom = box.transform.InverseTransformPoint(new Vector3(box.transform.position.x, floor)).y;
        var top = box.offset.y + box.size.y / 2f;
        if (bottom <= box.offset.y - box.size.y / 2f || bottom >= top) return;

        box.offset = new Vector2(box.offset.x, (top + bottom) / 2f);
        box.size = new Vector2(box.size.x, top - bottom);
    }

    /// <summary>Whether there is an area but no door and no camera that bounds it: it may be anywhere.</summary>
    public bool UnboundedByRoom => Inside != null && Gates.Count == 0;

    /// <summary>The fight turned out to be elsewhere: the area and the trigger tell nothing.</summary>
    public void DropArea() {
        Inside = null;
        Trigger = null;
    }

    /// <summary>For a dropped trigger and one door: the side of it that the fight is on.</summary>
    public void SetArea(Rect? area) {
        Inside = area;
    }

    private static bool IsGate(Transform transform) =>
        Array.Exists(
            transform.GetComponents<PlayMakerFSM>(), fsm => fsm.FsmName == "BG Control" || ArenaSync.IsGateFsm(fsm.Fsm)
        );

    /// <summary>For the safety net of gauntlets: when to look next, how long nothing was to fight, and who was seen or
    /// killed.</summary>
    public float NextStuckCheck, StuckFor;

    public int StuckWave = -1;
    public readonly Dictionary<HealthManager, ArenaSync.EnemyWatch> Watched = new();
    public readonly HashSet<HealthManager> Killed = [];
    public readonly Dictionary<HealthManager, ArenaSync.Stray> Strays = new();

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
            // The start is seen as it happens: the doors locked first, or this player has been here for a while
            var live = wave == 0 && (StartCalled || Time.unscaledTime - _seenSince > ArrivalSeconds);
            if (!StartCalled) Lock();

            TrackingTrail.FadeDownAll();
            if (Scene.activeDuringBattle != null) Scene.activeDuringBattle.SetActive(true);
            EventRegister.SendEvent(Scene.battleStartEventRegister);
            Scene.started = true;

            // Only the game's own start plays the sting, and the music follows it after its pause
            if (live && Scene.audioSource != null && Scene.battleStartClip != null) {
                Scene.audioSource.PlayOneShot(Scene.battleStartClip);
                TestEventLog.Log(
                    "arena_start_sting", ("key", Key), ("clip", Scene.battleStartClip.name)
                );
                Scene.StartCoroutine(StartMusicAfter(Scene.battleStartClipPause));
            } else {
                StartMusic();
            }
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
                    ArenaDrops.Clear(health);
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

    private IEnumerator StartMusicAfter(float pause) {
        yield return new WaitForSeconds(pause);
        // Not over the end of a fight that was shorter than the pause
        if (!Scene.completed) StartMusic();
    }

    private void StartMusic() {
        var audio = global::GameManager.instance.AudioManager;
        if (Scene.musicCueNone != null) audio.ApplyMusicCue(Scene.musicCueNone, 0f, 0f, false);
        if (Scene.musicCueStart != null) audio.ApplyMusicCue(Scene.musicCueStart, 0f, 0f, false);
        if (Scene.snapshotStart != null) Scene.snapshotStart.TransitionTo(Scene.snapshotStartTime);
    }
}
