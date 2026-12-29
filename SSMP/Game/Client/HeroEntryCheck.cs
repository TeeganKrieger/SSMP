// Added in this fork of SSMP, 2026. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using System.Linq;
using GlobalEnums;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// A player who came through a side gate was twice put on the surface of water that lies under the floor of the room
/// (Greymoor_15), and swam there with the floor over her head. Each entry that ends in water is written to the event
/// log, and one that ends under the floor of the gate is put back onto that floor.
/// </summary>
internal static class HeroEntryCheck {
    /// <summary>How long after the entry the water is looked for, in seconds.</summary>
    private const float WatchSeconds = 3f;

    /// <summary>The layers of the game's ground.</summary>
    private const int TerrainMask = 1 << 8 | 1 << 13;

    /// <summary>How far down from the gate its floor is looked for.</summary>
    private const float FloorSearch = 12f;

    /// <summary>How far a floor must be above the middle of Hornet to be over her head.</summary>
    private const float HeadRoom = 0.5f;

    public static void OnEntered(string scene) {
        var hero = HeroController.instance;
        if (hero) MonoBehaviourUtil.Instance.StartCoroutine(Watch(hero, scene));
    }

    private static IEnumerator Watch(HeroController hero, string scene) {
        var start = hero.transform.position;
        var exitedSwimming = hero.exitedSwimming;
        var fps = Time.unscaledDeltaTime > 0 ? (int) (1f / Time.unscaledDeltaTime) : 0;
        for (var time = 0f; time < WatchSeconds; time += Time.unscaledDeltaTime) {
            if (!hero || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != scene) yield break;

            // Not while the game still walks her in: it would go on moving her
            if (hero.cState.swimming && hero.transitionState == HeroTransitionState.WAITING_TO_TRANSITION) {
                var position = hero.transform.position;
                var gate = global::GameManager.instance.entryGateName;
                TestEventLog.Log(
                    "hero_entry_water", ("scene", scene), ("gate", gate),
                    ("startX", start.x), ("startY", start.y), ("x", position.x), ("y", position.y),
                    ("after", time), ("exitedSwimming", exitedSwimming), ("fps", fps)
                );
                PutBackOnFloor(hero, scene, gate);
                yield break;
            }

            yield return null;
        }
    }

    /// <summary>
    /// Only if the floor of the side gate is over her head, both just inside the gate and where she is. Somebody who
    /// swims in by an honest way has the ground of the gate below her, and who jumped off a ledge has open air above.
    /// </summary>
    private static void PutBackOnFloor(HeroController hero, string scene, string gateName) {
        var gate = TransitionPoint.TransitionPoints?.FirstOrDefault(
            g => g && g.name == gateName && g.gameObject.scene.name == scene
        );
        if (!gate) return;

        var side = gate!.GetGatePosition();
        if (side != GatePosition.left && side != GatePosition.right) return;

        var inwards = side == GatePosition.left ? 1f : -1f;
        var gatePoint = gate.transform.position;
        var entryX = gatePoint.x + gate.entryOffset.x + inwards;
        var position = hero.transform.position;
        var overX = inwards > 0 ? Mathf.Max(position.x, entryX) : Mathf.Min(position.x, entryX);
        if (!FloorOver(entryX, gatePoint.y, position.y) || !FloorOver(overX, gatePoint.y, position.y)) return;

        var target = hero.FindGroundPoint(new Vector2(entryX, gatePoint.y));
        var body = hero.GetComponent<Rigidbody2D>();
        hero.transform.SetPosition2D(target);
        body.position = target;
        body.linearVelocity = Vector2.zero;
        var water = hero.GetComponent<HeroWaterController>();
        if (water) water.ExitWaterRegionIfInside();

        TestEventLog.Log(
            "hero_entry_rescued", ("scene", scene), ("gate", gateName), ("fromY", position.y), ("x", target.x),
            ("y", target.y)
        );
    }

    private static bool FloorOver(float x, float fromY, float heroY) {
        var hit = Physics2D.Raycast(new Vector2(x, fromY), Vector2.down, FloorSearch, TerrainMask);
        return hit.collider && !hit.collider.isTrigger && hit.point.y > heroY + HeadRoom;
    }
}
