// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.BossDeath;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>Where somebody who joins a running fight is put.</summary>
internal partial class ArenaSync {
    /// <summary>How far below the given spot the ground is looked for.</summary>
    private const float JoinReach = 5f;

    /// <summary>
    /// The spot itself if it is clear of the fight's doors, else the nearest safe ground further inside that is. The
    /// spot as given when there is none: the doors still shut as soon as the player is not in them.
    /// </summary>
    public Vector2 ClearOfDoors(Vector2 spot) {
        var hero = HeroController.SilentInstance;
        if (hero == null) return spot;

        var (inside, doors) = JoinDoors();
        var places = JoinSpot.Candidates(
            spot.x, spot.y, doors.Select(d => (d.xMin, d.yMin, d.xMax, d.yMax)), inside?.center.x
        );
        if (places.Count == 0) return spot;

        Vector2? found = null;
        foreach (var x in places) {
            var from = new Vector3(x, spot.y + 1f, hero.transform.position.z);
            if (BossDeathManager.SafeStandBelow(hero, from, JoinReach) is not { } at || IsAtEnemy(at)) continue;

            found = at;
            break;
        }

        TestEventLog.Log(
            "boss_join_spot", ("scene", CurrentScene), ("x", System.Math.Round(spot.x, 1)),
            ("y", System.Math.Round(spot.y, 1)),
            ("movedX", found == null ? null : System.Math.Round(found.Value.x, 1)),
            ("movedY", found == null ? null : System.Math.Round(found.Value.y, 1))
        );
        return found ?? spot;
    }

    /// <summary>Whether something that hurts on touch, a boss above all, is there.</summary>
    private static bool IsAtEnemy(Vector2 at) => Physics2D.OverlapBoxAll(at, new Vector2(3f, 3f), 0f)
        .Any(c => c.GetComponent<DamageHero>() is { } damage && damage != null && damage.damageDealt > 0);

    /// <summary>The area of the running fight and the doors that are or will be shut around it.</summary>
    private (Rect? Inside, List<Rect> Doors) JoinDoors() {
        var arena = _arenas.Values.FirstOrDefault(a => a.Scene != null && a.Gates.Count > 0 &&
                                                       a.Phase is ArenaPhase.Locked or ArenaPhase.Started);
        if (arena != null) return (arena.Inside, arena.Gates);

        var doors = _gates.Values
                          .Where(g => g.Footprint != null &&
                                      (_received.TryGetValue((ArenaDataKind.Gate, g.Key), out var data)
                                          ? data.State == (byte) ArenaGateState.Closed
                                          : g.Closed))
                          .Select(g => g.Footprint!.Value)
                          .ToList();
        var inside = GateArenaArea();
        // Last Judge's door is no gate
        if (_roomDoorArea is { } room) {
            doors.Add(room);
            inside = Rect.MinMaxRect(room.xMax, room.yMin, room.xMax + 500f, room.yMax);
        }

        return (inside, doors);
    }
}
