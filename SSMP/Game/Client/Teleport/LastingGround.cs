// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Teleport;

/// <summary>
/// Ground that is still there later. A floor that belongs to a battle can be broken by it (Under_10), and whoever is
/// put on it, or above where it was, then falls for ever. Such places are swapped for one of the room's own hazard
/// spots. Used for arrivals (join, /tp) and for getting up again.
/// </summary>
internal static class LastingGround {
    /// <summary>The game's layers that a hero stands on.</summary>
    private const int Mask = 1 << 8 | 1 << 13;

    /// <summary>Further down than this there is no ground: the rest of the way is a fall.</summary>
    private const float Reach = 60f;

    /// <summary>Ground within this height of the first one is the same floor.</summary>
    private const float SameFloor = 0.5f;

    /// <summary>Whether anything to stand on is below a spot.</summary>
    public static bool HasGround(Vector2 position, float reach = Reach) => Look(position, reach, out _);

    /// <summary>The colliders of the floor right below a spot.</summary>
    public static List<Collider2D> Floor(Vector2 position, float reach) => Look(position, reach, out _, out var floor)
        ? floor
        : [];

    /// <summary>
    /// Whether nothing of a floor is left. One that only moved away, as a bobbing platform does, is still there.
    /// </summary>
    public static bool IsGone(List<Collider2D> floor) =>
        floor.Count > 0 && floor.All(c => c == null || !c.enabled || !c.gameObject.activeInHierarchy);

    /// <summary>Whether a floor that is gone was taken out of the room as a whole, not only its collision.</summary>
    public static bool IsRemoved(List<Collider2D> floor) =>
        floor.All(c => c == null || !c.gameObject.activeInHierarchy);

    /// <summary>
    /// Where a hero may be put: the spot itself, unless there is nothing below it any more.
    /// </summary>
    /// <param name="position">The spot that is wanted.</param>
    /// <param name="use">What for, told in the test event log.</param>
    public static Vector2 Arrival(Vector2 position, string use) =>
        HasGround(position) ? position : Swap(position, use, "no_ground");

    /// <summary>
    /// Where a hazard may put the hero back later: not above nothing, and not on a floor of a battle.
    /// </summary>
    /// <inheritdoc cref="Arrival"/>
    public static Vector2 Respawn(Vector2 position, string use) {
        if (!Look(position, Reach, out var battle)) return Swap(position, use, "no_ground");

        return battle ? Swap(position, use, "battle_floor") : position;
    }

    /// <summary>The room's nearest own hazard spot with ground that lasts, else the spot as it was.</summary>
    private static Vector2 Swap(Vector2 position, string use, string why) {
        var markers = Object.FindObjectsByType<HazardRespawnMarker>(FindObjectsSortMode.None)
                            .Select(m => (Vector2) m.transform.position)
                            .OrderBy(p => Vector2.Distance(p, position));
        foreach (var marker in markers) {
            if (!Look(marker, Reach, out var battle) || battle) continue;

            TestEventLog.Log(
                "spot_off_lost_floor", ("use", use), ("why", why), ("x", position.x), ("y", position.y),
                ("toX", marker.x), ("toY", marker.y)
            );
            return marker;
        }

        return position;
    }

    /// <summary>The first floor below a spot, and whether all of it is part of a battle.</summary>
    private static bool Look(Vector2 position, float reach, out bool battle) =>
        Look(position, reach, out battle, out _);

    private static bool Look(Vector2 position, float reach, out bool battle, out List<Collider2D> floor) {
        var hits = Physics2D.BoxCastAll(position, new Vector2(0.5f, 0.1f), 0f, Vector2.down, reach, Mask)
                            .Where(h => !h.collider.isTrigger).ToList();
        battle = false;
        floor = [];
        if (hits.Count == 0) return false;

        var first = hits.Min(h => h.distance);
        floor = hits.Where(h => h.distance <= first + SameFloor).Select(h => h.collider).ToList();
        battle = floor.All(c => c.GetComponentInParent<BattleScene>() != null);
        return true;
    }
}
