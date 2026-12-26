// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Manhunt: the area of the boss of a room, worked out from what is loaded. It must never block the way through a room,
/// so an area that reaches two ways out does not count.
/// </summary>
internal static class HuntArea {
    private static readonly Rect WholeRoom = Rect.MinMaxRect(-1e5f, -1e5f, 1e5f, 1e5f);

    /// <summary>
    /// The area and where it is from, null where it cannot be told. In the order of trust: the table, the battle's
    /// doors and trigger, the boss's camera zones, the room's walls, the whole room if it has one way in.
    /// </summary>
    /// <param name="room">The room's entry in the table.</param>
    /// <param name="battles">The inside areas of the room's battles.</param>
    public static (Rect Area, string Source)? Find(HuntBossRooms.Room room, IEnumerable<Rect> battles) {
        if (room.Area is { } a) return (Rect.MinMaxRect(a[0], a[1], a[2], a[3]), "table");

        var exits = Exits();
        bool Passes(Rect? area) => area != null && (exits.Count < 2 || exits.Count(area.Value.Overlaps) < 2);

        var battle = Union(battles);
        if (Passes(battle)) return (battle!.Value, "battle");

        var camera = Union(CameraZones());
        if (Passes(camera)) return (camera!.Value, "camera");

        var walls = Walls();
        if (Passes(walls)) return (walls!.Value, "walls");

        return exits.Count == 1 ? (WholeRoom, "room") : null;
    }

    private static List<Rect> Exits() =>
        UnityEngine.Object.FindObjectsByType<TransitionPoint>(FindObjectsSortMode.None)
                   .Select(point => ArenaBounds.Footprint(point.GetComponent<Collider2D>()))
                   .Where(area => area != null)
                   .Select(area => area!.Value)
                   .ToList();

    /// <summary>The camera zones that belong to a boss, told by the names above them.</summary>
    private static IEnumerable<Rect> CameraZones() {
        foreach (var zone in UnityEngine.Object.FindObjectsByType<CameraLockArea>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            var named = false;
            for (var t = zone.transform; t != null && !named; t = t.parent) {
                named = t.name.IndexOf("Boss", StringComparison.OrdinalIgnoreCase) >= 0;
            }

            if (named && ArenaBounds.Footprint(zone.GetComponent<Collider2D>()) is { } area) yield return area;
        }
    }

    /// <summary>Between the room's doors, or between the walls that a boss puts up.</summary>
    private static Rect? Walls() {
        if (BodyWalls.TryGetInner(out var left, out var right)) {
            return Rect.MinMaxRect(left, -1e4f, right, 1e4f);
        }

        var doors = UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)
                               .Where(fsm => fsm.FsmName == "BG Control" || ArenaSync.IsGateFsm(fsm.Fsm))
                               .Select(fsm => ArenaBounds.Footprint(fsm.GetComponent<Collider2D>()))
                               .Where(area => area != null)
                               .Select(area => area!.Value)
                               .ToList();
        if (doors.Count < 2 || doors.Max(r => r.center.x) - doors.Min(r => r.center.x) <= 4f) return null;

        var between = ArenaBounds.Compute([], doors, null)!.Value;
        // The doors only limit the sides
        between.yMin -= 10f;
        between.yMax += 20f;
        return between;
    }

    private static Rect? Union(IEnumerable<Rect> areas) => ArenaBounds.Compute(areas.ToList(), [], null);
}
