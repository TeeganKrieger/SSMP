using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// The one place that decides when the doors of a running fight close for the local player.
/// </summary>
internal static class ArenaDoorPolicy {
    /// <summary>
    /// A player who is outside when the fight starts keeps their doors open until they walk in. The choice for now;
    /// meant to become a setting.
    /// </summary>
    private const bool OutsidersKeepDoorsOpen = true;

    /// <summary>Distance the hero has to keep from a gate before it closes.</summary>
    private const float GateMargin = 0.5f;

    /// <summary>
    /// Whether the doors may close now: the hero is inside and no gate would close on top of them.
    /// </summary>
    /// <param name="inside">The inside area, or null when unknown.</param>
    /// <param name="trigger">The battle trigger (standing in it counts as inside), or null.</param>
    /// <param name="gates">The footprints of the gates.</param>
    /// <param name="lockedOut">The player may not join the fight: the doors close while they are outside.</param>
    public static bool MayClose(Rect? inside, Rect? trigger, IReadOnlyList<Rect> gates, bool lockedOut = false) {
        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return true;
        }

        var collider = hero.GetComponent<Collider2D>();
        var position = (Vector2) hero.transform.position;
        var body = collider != null
            ? Rect.MinMaxRect(
                collider.bounds.min.x, collider.bounds.min.y, collider.bounds.max.x, collider.bounds.max.y
            )
            : new Rect(position.x - 0.5f, position.y - 1f, 1f, 2f);

        foreach (var gate in gates) {
            var blocked = Rect.MinMaxRect(
                gate.xMin - GateMargin, gate.yMin - GateMargin, gate.xMax + GateMargin, gate.yMax + GateMargin
            );
            if (blocked.Overlaps(body)) {
                return false;
            }
        }

        if (lockedOut) {
            return (inside == null && trigger == null) || !IsInside(inside, trigger, position);
        }

        return !OutsidersKeepDoorsOpen || IsInside(inside, trigger, position);
    }

    /// <summary>
    /// Whether a position counts as inside the arena (unknown area: yes, as in the unmodded game).
    /// </summary>
    public static bool IsInside(Rect? inside, Rect? trigger, Vector2 position) {
        return inside == null || inside.Value.Contains(position) || trigger?.Contains(position) == true;
    }
}
