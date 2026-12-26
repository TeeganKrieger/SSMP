// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// How far from the doors of a fight a joining player is put: far enough that they shut at once behind them, and that
/// the next knockback does not take them out through the doorway.
/// </summary>
internal static class JoinSpot {
    /// <summary>Units between a door and the middle of who joins: the doors' own margin, half a hero and a knockback.</summary>
    public const float Clear = 4f;

    /// <summary>Units above and below a door within which it is beside the spot.</summary>
    private const float Beside = 4f;

    /// <summary>Units searched further in when the first place is no place to stand.</summary>
    private const int Search = 8;

    /// <summary>
    /// The places to try, best first: empty when the spot is clear of every door as it is.
    /// </summary>
    /// <param name="x">The spot the server gave.</param>
    /// <param name="y">Its height.</param>
    /// <param name="doors">The doors of the fight, as left, bottom, right, top.</param>
    /// <param name="insideX">The middle of the fight's area, null when unknown: the spot's side of a door counts.</param>
    public static List<float> Candidates(
        float x,
        float y,
        IEnumerable<(float Left, float Bottom, float Right, float Top)> doors,
        float? insideX
    ) {
        var min = float.MinValue;
        var max = float.MaxValue;
        foreach (var door in doors) {
            // A floor or ceiling is not left sideways
            if (door.Top - door.Bottom < door.Right - door.Left) continue;
            if (y < door.Bottom - Beside || y > door.Top + Beside) continue;

            var middle = (door.Left + door.Right) / 2f;
            if ((insideX ?? x) >= middle) min = System.Math.Max(min, door.Right + Clear);
            else max = System.Math.Min(max, door.Left - Clear);
        }

        var places = new List<float>();
        if (x >= min && x <= max) return places;

        // Doors closer together than twice that: the middle
        if (min > max) {
            places.Add((min + max) / 2f);
            return places;
        }

        var first = x < min ? min : max;
        var inward = x < min ? 1f : -1f;
        for (var step = 0; step <= Search; step++) {
            var place = first + inward * step;
            if (place >= min && place <= max) places.Add(place);
        }

        return places;
    }
}
