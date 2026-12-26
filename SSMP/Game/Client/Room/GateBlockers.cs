// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A block of an arena that is not one of its doors: the FSM of the fight switches it on and off itself, so only for
/// who runs that FSM. It is made to follow a door of the same fight instead, which is shared: it blocks while the
/// local door is shut, and opens whenever that door opens, whoever opens it.
/// </summary>
internal class GateBlockers {
    private const float Interval = 0.2f;

    /// <summary>The room, the parent of both, the block and the door below the parent.</summary>
    private static readonly (string Scene, string Parent, string Blocker, string Gate)[] Blockers = [
        // Savage Beastfly in Hunter's March: the way out through the roof
        ("Ant_19", "Boss Control/Boss Scene", "Top Blocker", "Gates/Battle Gate Ant")
    ];

    private float _nextTick;
    private GameObject? _blocker;
    private PlayMakerFSM? _gate;

    public void Clear() {
        _blocker = null;
        _gate = null;
    }

    public void Update() {
        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + Interval;
        var sceneName = SceneUtil.GetCurrentSceneName();
        foreach (var (scene, parentPath, blockerPath, gatePath) in Blockers) {
            if (scene != sceneName) continue;

            if (_blocker == null || _gate == null) {
                var parent = GameObject.Find(parentPath);
                if (parent == null) return;

                var block = parent.transform.Find(blockerPath);
                var gate = parent.transform.Find(gatePath);
                if (block == null || gate == null) return;

                _blocker = block.gameObject;
                _gate = gate.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "BG Control");
                if (_gate == null) return;
            }

            Follow(_blocker, _gate);
        }
    }

    private static void Follow(GameObject blocker, PlayMakerFSM gate) {
        var shut = gate.isActiveAndEnabled &&
                   gate.ActiveStateName is "Close 1" or "Close 2" or "Quick Close" or "Double Close";
        if (blocker.activeSelf == shut) return;

        blocker.SetActive(shut);
        var hero = HeroController.SilentInstance;
        if (shut && hero != null && Overlaps(blocker, hero)) {
            // Never on top of a player: tried again at the next tick
            blocker.SetActive(false);
            return;
        }

        TestEventLog.Log("gate_blocker", ("path", blocker.name), ("shut", shut));
    }

    private static bool Overlaps(GameObject blocker, HeroController hero) {
        var body = hero.GetComponent<Collider2D>();
        return body != null &&
               blocker.GetComponentsInChildren<Collider2D>().Any(c => !c.isTrigger && c.bounds.Intersects(body.bounds));
    }
}
