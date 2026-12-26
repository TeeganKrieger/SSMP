// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.World;

/// <summary>What a server takes from the copy of a joining player.</summary>
/// <param name="World">Whether the world part (values, boss rewards, quests) comes from that copy.</param>
/// <param name="Characters">The IDs of the characters that come from it.</param>
/// <param name="Conflict">The part that keeps the copies apart, null if none does. With one nothing at all is taken.</param>
internal record MergePlan(bool World, List<string> Characters, string? Conflict);

/// <summary>
/// Puts two copies of a world together again if they do not contradict each other. A world has parts: the world itself
/// and each character. Every part carries the save that last changed it (<see cref="SaveVersion"/>), and every copy the
/// last save it knows of each line of copies (<see cref="WorldMeta.Hosts"/>). A part whose last change the other copy
/// knows is unchanged since the two went apart, or older. Only the joining player's own character is taken, and only if
/// nothing else is newer in their copy: which world is played is up to the host. Otherwise the copies stay apart, so that
/// what a player has and what is gone from the world always fit together.
/// </summary>
internal static class WorldMerge {
    /// <param name="server">The world of the server.</param>
    /// <param name="offer">The copy of the joining player, complete (<see cref="Complete"/>) as the server's.</param>
    /// <param name="inUse">The characters that somebody plays right now.</param>
    /// <param name="isOwn">Whether a character of the offer was last played by the joining player.</param>
    /// <param name="everything">Take also the world part and the characters of others if they are newer.</param>
    public static MergePlan Plan(
        WorldSave server, WorldSave offer, ICollection<string> inUse, Func<WorldCharacter, bool> isOwn, bool everything
    ) {
        var characters = new List<string>();
        var world = false;
        var worldSide = Compare(server.Meta, server.Meta.WorldVersion, offer.Meta, offer.Meta.WorldVersion);
        if (worldSide != Side.Server && !SaveProgress.SameWorld(server, offer)) {
            if (worldSide == Side.Both || !everything) return Refused("world");

            world = true;
        }

        foreach (var (id, theirs) in offer.Characters.Select(c => (c.Key, c.Value))) {
            // Deleted on the server, if it knew this version. A character that only the offer lacks stays
            if (!server.Characters.TryGetValue(id, out var own)) {
                if (server.Meta.Knows(theirs.Version)) continue;
                if (!everything && !isOwn(theirs)) return Refused(id);

                characters.Add(id);
                continue;
            }

            var side = Compare(server.Meta, own.Version, offer.Meta, theirs.Version);
            if (side == Side.Server || SaveProgress.SameCharacter(own, theirs)) continue;

            // Whoever plays it goes on from the version of the server
            if (side == Side.Both || inUse.Contains(id) || !everything && !isOwn(theirs)) return Refused(id);

            characters.Add(id);
        }

        return new MergePlan(world, characters, null);

        MergePlan Refused(string part) => new(false, [], part);
    }

    private enum Side { Server, Offer, Both }

    private static Side Compare(WorldMeta server, SaveVersion? own, WorldMeta offer, SaveVersion? theirs) =>
        server.Knows(theirs) ? Side.Server : offer.Knows(own) ? Side.Offer : Side.Both;

    /// <summary>
    /// Give the parts of a save from before there were versions one: the last save of all, as they cannot have changed
    /// later.
    /// </summary>
    public static void Complete(WorldSave save) {
        if (save.Meta.Hosts.Count == 0) return;

        var last = save.Meta.Hosts.OrderByDescending(h => h.Value).First();
        save.Meta.WorldVersion ??= new SaveVersion { Host = last.Key, Counter = last.Value };
        foreach (var character in save.Characters.Values) {
            character.Version ??= new SaveVersion { Host = last.Key, Counter = last.Value };
        }
    }
}
