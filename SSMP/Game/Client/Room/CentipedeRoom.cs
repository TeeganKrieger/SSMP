// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Arena;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The room of the Bell Eater, for who enters the running fight. The segments of the body walls are woken once by the
/// walls in the intro, which the entrant does not see, so they stay as they were loaded. The collapse behind the arena
/// is a wall across the way in: it falls for the entrant only once they are between the body walls
/// (<see cref="BodyWalls"/>). Until then the way back out stays open. The same for who was in the room when the fight
/// began but not between the walls: the fight's word that drops the collapse reaches their game too.
/// </summary>
internal class CentipedeRoom {
    /// <summary>The first part of an answer about this room.</summary>
    public const string Type = "bell";

    private const string Scene = "Bellway_Centipede_Arena";
    private const string Controller = "Collapse Blocker Control";
    private const string Blocker = "Collapse Blocker";
    private const string SegmentFsm = "centipede_boss_seg";

    /// <summary>The states of the fight's conductor in which the room is not set up for it.</summary>
    private static readonly string[] NotFighting = ["", "Init", "Briefly Activate Bell Beast NPC", "Dormant"];

    /// <summary>The states of its death: the way in is no longer shut for who comes now.</summary>
    private static readonly string[] Beaten = [
        "Death Head Antic", "Death Head Up", "Death Head Roar", "Bellbeast Jumps In", "Bell Beast Connect",
        "Yank Wall L", "Shake Sequence", "Spit Head Out", "Bell Best Appear"
    ];

    /// <summary>Segments that die are told by the fight itself.</summary>
    private static readonly string[] Dying = ["Init", "Death", "Final Explode Pause", "Explode"];

    /// <summary>The path of the collapse that waits for the hero to be inside the arena, or null.</summary>
    private string? _pending;

    private float _next;

    /// <summary>The waiting collapse had fallen here and was taken back: it only returns while the walls stand.</summary>
    private bool _heldBack;

    private Transform? _blocker;

    public void Clear() {
        _pending = null;
        _heldBack = false;
    }

    /// <summary>Whether the object is the collapse, which only this class switches on for an entrant.</summary>
    public static bool IsBlocker(GameObject target) =>
        target.scene.name == Scene && target.name == Blocker && target.transform.parent?.name == Controller;

    /// <summary>Scene host: the answers for an entrant.</summary>
    public IEnumerable<string> Answers() {
        if (SceneUtil.GetCurrentSceneName() != Scene) yield break;

        var fsms = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None);
        var conductor = fsms.FirstOrDefault(f => f.name == "Centipede Control" && f.FsmName == "Control");
        if (conductor == null || NotFighting.Contains(conductor!.ActiveStateName)) yield break;

        foreach (var fsm in fsms.Where(f => f.FsmName == SegmentFsm)) {
            if (Dying.Contains(fsm.ActiveStateName)) continue;

            yield return $"{Type}|{RoomSync.PathOf(fsm.transform)}|{fsm.ActiveStateName}";
        }

        // Also while this game holds it back for itself
        var blocker = Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                            .FirstOrDefault(t => IsBlocker(t.gameObject));
        if (blocker != null && !Beaten.Contains(conductor.ActiveStateName)) yield return $"{Type}|{RoomSync.PathOf(blocker!)}|{Blocker}";
    }

    /// <returns>What was done, empty if nothing.</returns>
    public string Apply(string[] parts) {
        var target = RoomSync.FindByPath<Transform>(parts[1]);
        if (target == null) return "missing";

        if (parts[2] == Blocker) {
            if (!IsBlocker(target!.gameObject) || target.gameObject.activeSelf) return "";

            _pending = parts[1];
            _heldBack = false;
            _next = 0f;
            return "waiting";
        }

        var fsm = target!.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == SegmentFsm);
        // Only what was never woken: one that runs follows its wall by itself
        if (fsm == null || !fsm!.isActiveAndEnabled || fsm.ActiveStateName != "Init") return "";

        var head = parts[2] == "Head End";
        if (head) {
            var animator = target.GetComponent<tk2dSpriteAnimator>();
            if (animator != null) animator.Play("Head Travel");
        }

        // The body plays the end of its move and goes on to rest
        fsm.SetState(head ? "Head End" : "IntroMove End");
        return "state";
    }

    public void Update() {
        if (Time.unscaledTime < _next) return;

        _next = Time.unscaledTime + 0.25f;
        if (SceneUtil.GetCurrentSceneName() != Scene) return;

        var hero = HeroController.SilentInstance;
        if (hero == null || hero.cState.transitioning) return;
        if (!BodyWalls.TryGetInner(out var left, out _)) return;

        var x = hero.transform.position.x;
        if (_pending == null) {
            HoldBack(left, x);
            return;
        }

        var target = RoomSync.FindByPath<Transform>(_pending);
        if (target == null) return;

        // Never in front of the hero: they stand between the collapse and the left body wall until they are teleported
        // in or leave
        if (x < left) return;

        // Walls that burst: the fight is over, the way out stays as it is
        if (_heldBack && !BodyWalls.Solid()) {
            Clear();
            return;
        }

        target.gameObject.SetActive(true);
        TestEventLog.Log("room_collapse_closed", ("scene", Scene), ("x", x));
        Clear();
    }

    /// <summary>
    /// Take back a collapse that fell in front of the hero in a running fight: it would shut them out of the arena,
    /// with its camera zone showing the other side of it.
    /// </summary>
    private void HoldBack(float left, float x) {
        if (x >= left || !BodyWalls.Solid()) return;

        if (_blocker == null) {
            var root = SceneManager.GetActiveScene().GetRootGameObjects().FirstOrDefault(o => o.name == Controller);
            _blocker = root == null ? null : root!.transform.Find(Blocker);
        }

        if (_blocker == null || !_blocker!.gameObject.activeSelf) return;

        _blocker.gameObject.SetActive(false);
        _pending = RoomSync.PathOf(_blocker);
        _heldBack = true;
        TestEventLog.Log("room_collapse_held", ("scene", Scene), ("x", x));
    }
}
