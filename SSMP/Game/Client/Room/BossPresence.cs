// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Whether a boss and its arena are there follows the save host's world for everybody. Some objects of bosses ask a
/// value that every player has of their own (how far the story went, an ability, a place seen), so a guest further along
/// than the host (or behind) stood in another room: e.g. no gates and no boss. For the listed objects, and only for
/// them, the tests of the game answer with the host's value (see <see cref="FollowedTests"/>). Nothing is written to
/// the player data, and values of the world (such as the boss being beaten) are not listed: every player has the host's.
/// </summary>
internal static class BossPresence {
    /// <summary>The fields whose values the host sends, one bit each. Only ever add at the end.</summary>
    public static readonly string[] Fields = [
        "laceLeftDocks", "visitedCitadel", "hasSilkBomb", "hasBrolly", "hasWalljump", "blueWhale_encountered",
        "upgradedSeafarerCrest", "completedMemory_seafarer", "visitedBellhart", "soulSnareReady"
    ];

    /// <summary>Per scene and object path: the fields that decide whether a boss is there.</summary>
    private static readonly Dictionary<string, Dictionary<string, string[]>> Objects = new() {
        // Lace 1
        ["Bone_East_12"] = new() { ["Boss Scene"] = ["laceLeftDocks", "visitedCitadel"] },
        // First Sinner
        ["Slab_10b"] = new() { ["Boss Scene"] = ["hasSilkBomb"] },
        // Fourth Chorus: the loader of the golem and its control
        ["Bone_East_08"] = new() {
            ["Boss Golem Loader"] = ["hasBrolly"],
            ["Boss Scene"] = ["hasBrolly"]
        },
        // Vampire Gnat: the loader
        ["Greymoor_08"] = new() { ["Boss Scene Loader"] = ["visitedBellhart"] },
        // Bay town assault: the loader
        ["Bay_01"] = new() { ["invasion loader"] = ["completedMemory_seafarer"] },
        // Great Conchfly and the floor that falls at its start
        ["Bay_Island_Basement_boss"] = new() {
            ["Boss Intro Collapser Scene/Collapser Small"] = ["blueWhale_encountered"],
            ["Boss Intro Collapser Scene/Collapser Small (1)"] = ["blueWhale_encountered"],
            ["Boss Intro Collapser Scene/Collapser Init"] = ["blueWhale_encountered"],
            ["Boss Scene"] = ["blueWhale_encountered"],
            ["Boss Scene/Blue Whale Boss/Sorting Group/Head"] = ["blueWhale_encountered"]
        },
        // The pirate captain and the state of the island around the fight
        ["Bay_Treasure_Island"] = new() {
            ["Boss Scene Control"] = ["upgradedSeafarerCrest"],
            ["Scene States"] = ["upgradedSeafarerCrest"],
            ["Music Region"] = ["upgradedSeafarerCrest"]
        },
        // Grand Mother Silk: the snare on the floor, and the needolin that the ending listens for only with it. Both
        // endings of a shared fight come from one room
        ["Cradle_03"] = new() {
            ["Boss Scene/Soul_Snare"] = ["soulSnareReady"],
            ["Boss Scene/Death Sequence"] = ["soulSnareReady"]
        },
        // The arena at the end of a pilgrim's quest
        ["Bone_18"] = new() { ["Quest Scene/Final Encounter/Battle Scene"] = ["hasWalljump"] }
    };

    /// <summary>The host's values, -1 while none are known (also for the host, who uses the own).</summary>
    private static int _mask = -1;

    /// <summary>What was logged already, per object and field.</summary>
    private static readonly HashSet<string> Reported = [];

    public static int MaskOf(PlayerData playerData) =>
        Fields.Select((name, bit) => playerData.GetBool(name) ? 1 << bit : 0).Sum();

    public static byte[] Encode(int mask) => [(byte) mask, (byte) (mask >> 8)];

    public static void Receive(byte[] value) {
        if (value.Length < 2) return;

        var mask = value[0] | value[1] << 8;
        if (mask == _mask) return;

        _mask = mask;
        Reported.Clear();
        TestEventLog.Log("boss_presence_received", ("mask", mask));
    }

    public static void Clear() {
        _mask = -1;
        Reported.Clear();
    }

    /// <summary>The host's values for the tests of this object, or null if it asks the own ones.</summary>
    public static Dictionary<string, bool>? ValuesFor(GameObject owner) {
        if (_mask < 0 || !Objects.TryGetValue(owner.scene.name, out var objects)) return null;

        var path = owner.name;
        for (var t = owner.transform.parent; t; t = t.parent) path = t.name + "/" + path;
        if (!objects.TryGetValue(path, out var fields)) return null;

        return fields.ToDictionary(f => f, f => (_mask & 1 << System.Array.IndexOf(Fields, f)) != 0);
    }

    /// <summary>Log a test that was answered for an object with the host's value, where the own one differs.</summary>
    public static void Report(GameObject owner, string field, bool host) {
        var own = PlayerData.instance.GetBool(field);
        if (own == host || !Reported.Add(owner.scene.name + "|" + owner.name + "|" + field)) return;

        TestEventLog.Log(
            "boss_presence_test", ("room", owner.scene.name), ("object", owner.name), ("field", field),
            ("own", own), ("used", host)
        );
    }
}
