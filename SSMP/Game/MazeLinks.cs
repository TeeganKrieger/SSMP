// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SSMP.Game;

/// <summary>One door of a room of the Mist as somebody's game linked it.</summary>
internal record MazeDoor(string Name, string Scene, string Gate, bool Correct);

/// <summary>How far somebody is in the Mist.</summary>
internal record MazeCount(int Correct, int Incorrect, bool Rested) {
    /// <summary>
    /// Nobody loses progress: whoever has more right doors counts, with its wrong ones. Equal in right doors, the more
    /// wrong ones count, so that everybody is thrown out at the same door or nobody.
    /// </summary>
    public static MazeCount Join(MazeCount a, MazeCount b) {
        var rested = a.Rested || b.Rested;
        if (a.Correct != b.Correct) return (a.Correct > b.Correct ? a : b) with { Rested = rested };

        return new MazeCount(a.Correct, System.Math.Max(a.Incorrect, b.Incorrect), rested);
    }

    public string Write() => string.Join(
        ",", Correct.ToString(CultureInfo.InvariantCulture), Incorrect.ToString(CultureInfo.InvariantCulture),
        Rested ? "1" : "0"
    );

    public static MazeCount? Parse(string text) {
        var parts = text.Split(',');
        return parts.Length == 3 &&
               int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var correct) &&
               int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var incorrect)
            ? new MazeCount(correct, incorrect, parts[2] == "1")
            : null;
    }
}

/// <summary>The doors of a room of the Mist, as the first one in it has them. No Unity or game code.</summary>
internal record MazeRoom(MazeCount Count, IReadOnlyList<MazeDoor> Doors) {
    public bool HasCorrect => Doors.Any(d => d.Correct);

    public string Write() => string.Join(
        "|", new[] { Count.Write() }.Concat(
            Doors.Select(d => string.Join(",", d.Name, d.Scene, d.Gate, d.Correct ? "1" : "0"))
        )
    );

    public static MazeRoom? Parse(string text) {
        var parts = text.Split('|');
        var count = MazeCount.Parse(parts[0]);
        if (count == null || parts.Length < 2) return null;

        var doors = new List<MazeDoor>();
        foreach (var part in parts.Skip(1)) {
            var values = part.Split(',');
            if (values.Length != 4 || values[0].Length == 0) return null;

            doors.Add(new MazeDoor(values[0], values[1], values[2], values[3] == "1"));
        }

        return new MazeRoom(count, doors);
    }

    /// <summary>
    /// The doors of a game that follows: the others' links and right door, except for the door this player came in
    /// by, which stays as the own game has it, and for a link that leads nowhere here. A player is never left without
    /// a right door that the own game had one for.
    /// </summary>
    public static IReadOnlyList<MazeDoor> Follow(
        IReadOnlyList<MazeDoor> own, IReadOnlyList<MazeDoor> shared, string wayBack, Func<MazeDoor, bool> exists
    ) {
        var result = own.Select(door => {
            if (door.Name == wayBack) return door;

            var theirs = shared.FirstOrDefault(d => d.Name == door.Name);
            return theirs != null && exists(theirs) ? theirs : door;
        }).ToList();

        if (result.Any(d => d.Correct)) return result;

        for (var i = 0; i < result.Count; i++) {
            if (own[i].Correct) result[i] = result[i] with { Correct = true };
        }

        return result;
    }
}
