// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// The area that counts as "inside" an arena: the space between the doors. Camera lock areas reach far past the
/// doors and battle triggers cover only a part of the arena, so they only give the outer limits.
/// </summary>
internal static class ArenaBounds {
    /// <summary>
    /// Compute the inside area.
    /// </summary>
    /// <param name="outer">Camera lock areas and trigger: the outer limits.</param>
    /// <param name="gates">The footprints of the gates when closed.</param>
    /// <param name="fallbackAnchor">A point inside the arena (enemies), for gates on one side only.</param>
    public static Rect? Compute(IReadOnlyList<Rect> outer, IReadOnlyList<Rect> gates, Vector2? fallbackAnchor) {
        Rect? area = null;
        foreach (var rect in outer) {
            area = Union(area, rect);
        }

        foreach (var gate in gates) {
            area = Union(area, gate);
        }

        if (area == null) {
            return null;
        }

        var anchorX = Anchor(gates, true) ?? fallbackAnchor?.x;
        var anchorY = Anchor(gates, false) ?? fallbackAnchor?.y;

        var result = area.Value;
        foreach (var gate in gates) {
            // A tall gate is a wall to the left or right, a wide one a floor or ceiling
            if (gate.height >= gate.width) {
                if (anchorX == null) continue;
                if (anchorX > gate.center.x) result.xMin = Mathf.Max(result.xMin, gate.center.x);
                else result.xMax = Mathf.Min(result.xMax, gate.center.x);
            } else {
                if (anchorY == null) continue;
                if (anchorY > gate.center.y) result.yMin = Mathf.Max(result.yMin, gate.center.y);
                else result.yMax = Mathf.Min(result.yMax, gate.center.y);
            }
        }

        return result;
    }

    /// <summary>
    /// The middle of the gates that block the given axis, if they are far enough apart to have the arena between them.
    /// </summary>
    private static float? Anchor(IReadOnlyList<Rect> gates, bool horizontal) {
        var min = float.MaxValue;
        var max = float.MinValue;
        foreach (var gate in gates) {
            if (gate.height >= gate.width != horizontal) continue;

            var value = horizontal ? gate.center.x : gate.center.y;
            min = Mathf.Min(min, value);
            max = Mathf.Max(max, value);
        }

        return max - min > 4f ? (min + max) / 2f : null;
    }

    private static Rect Union(Rect? a, Rect b) {
        if (a == null) return b;

        var r = a.Value;
        return Rect.MinMaxRect(
            Mathf.Min(r.xMin, b.xMin), Mathf.Min(r.yMin, b.yMin), Mathf.Max(r.xMax, b.xMax), Mathf.Max(r.yMax, b.yMax)
        );
    }

    /// <summary>The area of an arena's door, else null if it has no box or polygon.</summary>
    public static Rect? DoorFootprint(GameObject gate) {
        var own = Footprint(gate.GetComponent<Collider2D>());
        // The door of the Second Sentinel has a flat box of its own that lies along the floor; its child wall is what
        // shuts it. Read as a floor, the fight is taken to be above it and everybody on the ground to have left
        if (own is not { } flat || flat.width <= flat.height) return own;

        var child = gate.transform.Find("Wall Collider");
        var wall = child == null ? null : Footprint(child.GetComponent<Collider2D>());
        return wall is { } upright && upright.height > upright.width ? upright : own;
    }

    /// <summary>
    /// The world area of a box or polygon collider, also while it is disabled or inactive (its bounds are empty then).
    /// </summary>
    public static Rect? Footprint(Collider2D? collider) {
        Vector2[] points;
        switch (collider) {
            case BoxCollider2D box:
                var half = box.size / 2f;
                points = [
                    box.offset - half, box.offset + half,
                    box.offset + new Vector2(-half.x, half.y), box.offset + new Vector2(half.x, -half.y)
                ];
                break;
            case PolygonCollider2D polygon:
                points = polygon.points;
                for (var i = 0; i < points.Length; i++) points[i] += polygon.offset;
                break;
            default:
                return null;
        }

        Rect? result = null;
        foreach (var point in points) {
            var world = (Vector2) collider.transform.TransformPoint(point);
            result = Union(result, new Rect(world, Vector2.zero));
        }

        return result;
    }
}
