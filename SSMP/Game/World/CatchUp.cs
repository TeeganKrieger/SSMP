// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SSMP.Util;

namespace SSMP.Game.World;

/// <summary>The server setting "Catch-up for players".</summary>
internal enum CatchUpMode : byte { Off = 0, Abilities = 1, Everything = 2 }

/// <summary>Who gets it by joining.</summary>
internal enum CatchUpWho : byte { Everyone = 0, NewCharacters = 1 }

/// <summary>
/// What a player gets who joins behind the others (docs/design/catch-up.md): everything that more than half of the
/// other characters of the world have. Works on the saved JSON, so it runs in any server.
/// <para>
/// A grant is a text: <c>pd:bool</c>, <c>int:field:value</c> (raise to), <c>tool:name</c>, <c>skill:name</c> (the tool
/// only if it is a silk skill), <c>crest:name</c>, <c>item:name</c> and, for single pieces,
/// <c>shard|spool|kit|pouch:source</c>. A source is <c>scene|room|object</c>, <c>shop|bool</c>, <c>wish|name</c> or <c>count|field|value</c>;
/// an empty source is a piece from nowhere (the /give command).
/// </para>
/// </summary>
internal static class CatchUp {
    /// <summary>Movement, silk skills and needle arts.</summary>
    public static readonly string[] Abilities = [
        "hasDash", "hasBrolly", "hasWalljump", "hasDoubleJump", "hasHarpoonDash", "hasSuperJump", "hasChargeSlash",
        "hasNeedolin", "hasNeedolinMemoryPowerup", "hasNeedleThrow", "hasThreadSphere", "hasParry", "hasSilkCharge",
        "hasSilkBomb", "hasSilkBossNeedle", "hasSilkSpecial"
    ];

    private static readonly string[] MapAreas = [
        "MossGrotto", "Wilds", "Boneforest", "Docks", "Greymoor", "Bellhart", "Shellwood", "Crawl", "HuntersNest",
        "JudgeSteps", "Dustpens", "Slab", "Peak", "CitadelUnderstore", "Coral", "Swamp", "Clover", "Abyss", "Hang",
        "SongGate", "Halls", "Ward", "Cog", "Library", "Cradle", "Arborium", "Aqueduct", "Weavehome", "BayTown",
        "BaySea", "BayFort", "BlueIsland", "BayGalleon", "BayKelpForest"
    ];

    private static readonly string[] Pins = [
        "Bench", "Cocoon", "Shop", "Spa", "Stag", "Tube", "FleaMarrowlands", "FleaMidlands", "FleaBlastedlands",
        "FleaCitadel", "FleaPeaklands", "FleaMucklands"
    ];

    private static readonly string[] Memories = ["reaper", "wanderer", "beast", "witch", "toolmaster", "shaman"];

    /// <summary>Other bools that open a way or a part of the inventory.</summary>
    public static readonly string[] Progress = [
        "hasQuill", "hasJournal", "UnlockedExtraBlueSlot", "UnlockedExtraYellowSlot",
        "HasSlabKeyA", "HasSlabKeyB", "HasSlabKeyC", "collectedWardKey", "collectedWardBossKey", "collectedFortCellKey",
        "CollectedDustCageKey", "completedMemory_seafarer", "upgradedSeafarerCrest",
        "hasMarker", "hasMarker_a", "hasMarker_b", "hasMarker_c", "hasMarker_d", "hasMarker_e",
        .. Memories.Select(m => "completedMemory_" + m), .. Memories.Select(m => "chapelClosed_" + m),
        .. MapAreas.Select(a => "Has" + a + "Map"), .. Pins.Select(p => "hasPin" + p)
    ];

    /// <summary>Counters that are raised to what most have, with their maximum in the game.</summary>
    public static readonly IReadOnlyDictionary<string, int> Counters = new Dictionary<string, int> {
        ["nailUpgrades"] = 4, ["silkRegenMax"] = 3, ["QuillState"] = 3
    };

    private const string PieceScene = "scene|";
    private const string PieceShop = "shop|";
    private const string PieceWish = "wish|";
    private const string PieceCount = "count|";

    private const string MaskObject = "Heart Piece";
    private const string SpoolObject = "Silk Spool";

    /// <summary>Every single piece that can be given, by kind.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Pieces = new Dictionary<string, string[]> {
        ["shard"] = [
            .. new[] {
                "Bone_East_20", "Coral_19b", "Crawl_02", "Dock_08", "Library_05", "Peak_04c", "Peak_06", "Shadow_13",
                "Shellwood_14", "Slab_17", "Song_09", "Weave_05b", "Wisp_07"
            }.Select(s => PieceScene + s + "|" + MaskObject),
            PieceScene + "Bone_East_LavaChallenge|" + MaskObject + " (1)",
            PieceShop + "PurchasedBonebottomHeartPiece", PieceShop + "MerchantEnclaveShellFragment",
            // Savage Beastfly, The Hidden Hunter, Dark Hearts, Fastest in Pharloom
            PieceWish + "Beastfly Hunt", PieceWish + "Ant Trapper", PieceWish + "Destroy Thread Cores",
            PieceWish + "Sprintmaster Race"
        ],
        ["spool"] = [
            .. new[] {
                "Arborium_09", "Bone_11b", "Bone_East_13", "Cog_07", "Dock_03c", "Greymoor_02", "Hang_03_top",
                "Library_11b", "Peak_01", "Song_19_entrance", "Under_10", "Ward_01", "Weave_11"
            }.Select(s => PieceScene + s + "|" + SpoolObject),
            PieceShop + "purchasedGrindleSpoolPiece", PieceShop + "PurchasedBelltownSpoolSegment",
            PieceShop + "MerchantEnclaveSpoolPiece", PieceShop + "MetCaravanTroupeLeaderJudge"
            // The wish's piece (Save Sherma) comes with the shared wish rewards
        ],
        ["kit"] = [
            PieceShop + "PurchasedForgeToolKit", PieceShop + "purchasedGrindleToolKit",
            PieceShop + "PurchasedArchitectToolKit", PieceWish + "Crow Feathers"
        ],
        ["pouch"] = [
            PieceShop + "PurchasedPilgrimsRestToolPouch",
            // Bugs of Pharloom
            PieceWish + "Journal",
            // Loddie's first pin game
            PieceCount + "pinGalleriesCompleted|1",
            // The Fleamaster, at the first meeting in Fleatopia
            PieceScene + "Aqueduct_05|Caravan Troupe Leader Fleatopia NPC"
        ]
    };

    /// <summary>Crests that are no progress: the curse passes, and Cloakless is a state of the story.</summary>
    private static readonly string[] NoCrests = ["Cursed", "Cloakless", "Cloakless_v2", "Hunter"];

    /// <summary>
    /// Whether the piece of this source is still to give; the source counts as done from now on. None for a source in
    /// the room the player is in: the thing lies there to be picked up.
    /// </summary>
    public static bool TakeSource(
        string source, string room, Func<string, string, bool> isPicked, Action<string, string> markPicked,
        Func<string, bool> isBought, Action<string> markBought, Func<string, bool> isWishDone, Action<string> finishWish,
        Func<string, int> count, Action<string, int> setCount
    ) {
        // A piece from nowhere (the command)
        if (source.Length == 0) return true;

        var parts = source.Split('|');
        if (source.StartsWith(PieceScene, StringComparison.Ordinal) && parts.Length == 3) {
            if (parts[1] == room || isPicked(parts[1], parts[2])) return false;

            markPicked(parts[1], parts[2]);
        } else if (source.StartsWith(PieceShop, StringComparison.Ordinal)) {
            if (isBought(parts[1])) return false;

            markBought(parts[1]);
        } else if (source.StartsWith(PieceWish, StringComparison.Ordinal)) {
            if (isWishDone(parts[1])) return false;

            finishWish(parts[1]);
        } else if (source.StartsWith(PieceCount, StringComparison.Ordinal) && parts.Length == 3) {
            var value = int.Parse(parts[2]);
            if (count(parts[1]) >= value) return false;

            setCount(parts[1], value);
        } else {
            throw new ArgumentException($"Unknown source '{source}'");
        }

        return true;
    }

    /// <summary>More than half of the others.</summary>
    public static bool IsMajority(int have, int others) => have * 2 > others;

    /// <summary>
    /// The grants for a player from the saves of the other characters. Saves that cannot be read count as not there.
    /// </summary>
    public static List<string> Compute(IEnumerable<string> otherSaves, CatchUpMode mode) {
        var others = new List<HashSet<string>>();
        var counters = new List<Dictionary<string, int>>();
        foreach (var save in otherSaves) {
            try {
                var json = JObject.Parse(save);
                if (json["playerData"] is not JObject pd) continue;

                others.Add(HasOf(pd, json["sceneData"] as JObject));
                counters.Add(Counters.Keys.ToDictionary(k => k, k => Number(pd[k])));
            } catch (Exception e) when (e is Newtonsoft.Json.JsonException or InvalidOperationException
                                            or ArgumentException or FormatException or OverflowException) {
                Logging.Logger.Warn($"Catch-up: a character cannot be read: {e.Message}");
            }
        }

        var grants = new List<string>();
        if (mode == CatchUpMode.Off || others.Count == 0) return grants;

        var common = others.SelectMany(has => has)
                           .GroupBy(id => id)
                           .Where(g => IsMajority(g.Count(), others.Count))
                           .Select(g => g.Key)
                           // The base of a tool or crest before its better form
                           .OrderBy(id => id, StringComparer.Ordinal)
                           .ToList();

        if (mode == CatchUpMode.Abilities) {
            grants.AddRange(common.Where(id => id.StartsWith("pd:", StringComparison.Ordinal) &&
                                               Abilities.Contains(id.Substring(3))));
            grants.AddRange(common.Where(id => id.StartsWith("tool:", StringComparison.Ordinal))
                                  .Select(id => "skill:" + id.Substring(5)));
            return grants;
        }

        grants.AddRange(common);
        foreach (var (name, max) in Counters) {
            var values = counters.Select(c => c[name]).OrderByDescending(v => v).ToList();
            // The highest value that more than half have reached
            var value = System.Math.Min(values[others.Count / 2], max);
            if (value > 0) grants.Add($"int:{name}:{value}");
        }

        return grants;
    }

    /// <summary>Everything of the lists that one character has, as grant texts.</summary>
    private static HashSet<string> HasOf(JObject pd, JObject? sceneData) {
        var has = new HashSet<string>();
        foreach (var name in Abilities.Concat(Progress)) {
            if (IsTrue(pd[name])) has.Add("pd:" + name);
        }

        foreach (var (name, data) in Named(pd["Tools"])) {
            if (IsTrue(data["IsUnlocked"])) AddWithBase(has, "tool:", name);
        }

        foreach (var (name, data) in Named(pd["ToolEquips"])) {
            if (IsTrue(data["IsUnlocked"]) && !NoCrests.Contains(name)) AddWithBase(has, "crest:", name);
        }

        foreach (var (name, data) in Named(pd["Collectables"])) {
            // Only keys: whatever else is collected is used up, a counter of a wish or a memento
            if (name.Contains("Key") && Number(data["Amount"]) > 0) has.Add("item:" + name);
        }

        var wishes = Named(pd["QuestCompletionData"])
                     .Where(q => IsTrue(q.Data["IsCompleted"]) || IsTrue(q.Data["WasEverCompleted"]))
                     .Select(q => q.Name)
                     .ToHashSet();
        var picked = new HashSet<string>(
            (sceneData?["persistentBools"]?["serializedList"] as JArray ?? [])
            .OfType<JObject>()
            .Where(item => IsTrue(item["Value"]))
            .Select(item => $"{PieceScene}{(string?) item["SceneName"]}|{(string?) item["ID"]}")
        );

        foreach (var (kind, sources) in Pieces) {
            foreach (var source in sources) {
                var done = source.StartsWith(PieceScene, StringComparison.Ordinal) ? picked.Contains(source)
                    : source.StartsWith(PieceShop, StringComparison.Ordinal) ? IsTrue(pd[source.Substring(PieceShop.Length)])
                    : source.StartsWith(PieceCount, StringComparison.Ordinal) ? source.Split('|') is var parts &&
                        Number(pd[parts[1]]) >= int.Parse(parts[2])
                    : wishes.Contains(source.Substring(PieceWish.Length));
                if (done) has.Add(kind + ":" + source);
            }
        }

        return has;
    }

    /// <summary>Whoever has the better form of a thing has had the base form too.</summary>
    private static void AddWithBase(HashSet<string> has, string kind, string name) {
        has.Add(kind + name);
        foreach (var suffix in new[] { " Upgraded", "_v2", "_v3" }) {
            if (!name.EndsWith(suffix, StringComparison.Ordinal)) continue;

            var lower = name.Substring(0, name.Length - suffix.Length);
            if (suffix == "_v3") lower += "_v2";
            if (!NoCrests.Contains(lower)) AddWithBase(has, kind, lower);
        }
    }

    private static IEnumerable<(string Name, JObject Data)> Named(JToken? list) =>
        ((list as JObject)?["savedData"] as JArray ?? [])
        .OfType<JObject>()
        .Where(entry => entry["Name"]?.Type == JTokenType.String && entry["Data"] is JObject)
        .Select(entry => ((string) entry["Name"]!, (JObject) entry["Data"]!));

    private static bool IsTrue(JToken? token) => token?.Type == JTokenType.Boolean && (bool) token;

    private static int Number(JToken? token) => token?.Type == JTokenType.Integer ? (int) token : 0;

    /// <summary>The one line the player is told, null where nothing has a name.</summary>
    public static string? Message(IReadOnlyList<string> names) {
        if (names.Count == 0) return null;

        var list = names.Count switch {
            1 => names[0],
            2 => Texts.Get("items.two_things", ("first", names[0]), ("second", names[1])),
            3 => Texts.Get("rewards.three_things", ("first", names[0]), ("second", names[1]), ("third", names[2])),
            _ => Texts.Get("rewards.and_more", ("first", names[0]), ("second", names[1]), ("count", names.Count - 2))
        };
        return Texts.Get("rewards.caught_up", ("items", list));
    }
}
