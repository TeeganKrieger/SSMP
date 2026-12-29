// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The arithmetic of a Steel Soul run on the side of the player (docs/design/gamemodes-and-settings.md, 4). Nothing of
/// the game in here.
/// </summary>
internal static class RunRules {
    /// <summary>The most silk that one message may carry (docs/design/gamemodes-build.md).</summary>
    public const int FillPerMessage = 5;

    /// <summary>The maximum masks with this many lost: never below <see cref="WorldRules.LeastMasks"/>.</summary>
    public static int MaxMasks(int baseMasks, int lost) =>
        System.Math.Max(System.Math.Min(baseMasks, WorldRules.LeastMasks), baseMasks - System.Math.Max(0, lost));

    /// <summary>
    /// How many masks are really gone after the server's count went from <paramref name="counted"/> to
    /// <paramref name="serverLost"/>. A loss at the floor takes nothing, also not from a later mask upgrade.
    /// </summary>
    public static int Lost(int baseMasks, int lost, int counted, int serverLost) {
        if (serverLost <= counted) return lost;

        var room = System.Math.Max(0, baseMasks - lost - WorldRules.LeastMasks);
        return lost + System.Math.Min(serverLost - counted, room);
    }

    /// <summary>Half of the masks, for who was revived.</summary>
    public static int HalfMasks(int maxMasks) => System.Math.Max(1, (maxMasks + 1) / 2);

    /// <summary>Whether Bind heals one mask less.</summary>
    public static bool BindWeakened(WorldRules rules, int revivals) => rules.BindPenalty && revivals >= 2;

    // The rooms the game chooses from, one for each of the first two places and one of the rest for the third
    private static readonly string[] FirstSpots = ["Shellwood_26", "Bone_East_14", "Aspid_01"];
    private static readonly string[] SecondSpots = ["Hang_08", "Coral_28", "Aqueduct_05"];

    /// <summary>
    /// The three places of the wish "A Vassal Lost" for a world: the game chooses them at random for each save, and
    /// here they have to be the same for everybody who plays in the world.
    /// </summary>
    public static string[] VassalSpots(string worldId) {
        // FNV-1a, then xorshift: the same on every computer and runtime
        var state = 14695981039346656037UL;
        foreach (var c in worldId) {
            state ^= c;
            state *= 1099511628211UL;
        }

        if (state == 0) state = 1;
        var first = new List<string>(FirstSpots);
        var second = new List<string>(SecondSpots);
        var one = Take(first);
        var two = Take(second);
        return [one, two, Take(first.Concat(second).ToList())];

        string Take(List<string> from) {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            var index = (int) (state % (ulong) from.Count);
            var value = from[index];
            from.RemoveAt(index);
            return value;
        }
    }

    /// <summary>A line of news about one character, or null if the change is none that everybody is told.</summary>
    public static string? News(
        RunCharacter before, RunCharacter now, string name, string deathArea, string revivalArea
    ) {
        if (before.Life == now.Life) return null;

        var here = deathArea.Length > 0;
        var back = revivalArea.Length > 0;
        return now.Life switch {
            LifeState.Bound => here
                ? Texts.Get("cocoons.news_died_in", ("name", name), ("area", deathArea))
                : Texts.Get("cocoons.news_died", ("name", name)),
            LifeState.Fallen => here
                ? Texts.Get("cocoons.news_fallen_in", ("name", name), ("area", deathArea))
                : Texts.Get("cocoons.news_fallen", ("name", name)),
            _ => back
                ? Texts.Get("cocoons.news_revived_in", ("name", name), ("area", revivalArea))
                : Texts.Get("cocoons.news_revived", ("name", name))
        };
    }
}
