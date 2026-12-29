// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-29: Which quest is only the offer of a wish

using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using SSMP.Util;

namespace SSMP.Game.World;

/// <summary>
/// What the mod knows about each quest (Resource/quests.json), by the name of the quest asset.
/// </summary>
internal static class QuestTable {
    /// <summary>
    /// The offer of a wish is a quest of its own with the wish's title, which ends along with the wish: told or listed
    /// as well, the same line would stand twice.
    /// </summary>
    public static bool IsOfferStage(string quest) =>
        quest.EndsWith(" Pre", System.StringComparison.Ordinal) && ByName.TryGetValue(quest, out var offer) &&
        System.Linq.Enumerable.Any(ByName, q => q.Key != quest && q.Value.Title == offer.Title);

    /// <summary>A reward of a quest comes as a boss reward with this before the quest name as its flag.</summary>
    public const string RewardFlagPrefix = "quest:";

    private const string ResourcePath = "SSMP.Resource.quests.json";

    internal class Reward {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("enabled")] public bool Enabled { get; set; }
        [JsonProperty("confidence")] public string Confidence { get; set; } = "";
        [JsonProperty("note")] public string Note { get; set; } = "";

        /// <summary>A room in which the game may still hand it out itself: the reward waits until it is left.</summary>
        [JsonProperty("waitScene")] public string WaitScene { get; set; } = "";

        /// <summary>PlayerData bool that stays once the player received it, also after it was used up.</summary>
        [JsonProperty("ownedFlag")] public string OwnedFlag { get; set; } = "";

        /// <summary>
        /// PlayerData bool of the game that says the player handed the reward over. Unlike <see cref="OwnedFlag"/> it
        /// is only read: setting it would skip what the game does at the handover.
        /// </summary>
        [JsonProperty("usedFlag")] public string UsedFlag { get; set; } = "";
    }

    internal class Pool {
        [JsonProperty("price")] public int Price { get; set; }

        /// <summary>"Money" (rosaries) or "Shard", the names of the game's currency types.</summary>
        [JsonProperty("currency")] public string Currency { get; set; } = "";
    }

    internal class Quest {
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("title")] public string Title { get; set; } = "";
        [JsonProperty("group")] public string Group { get; set; } = "E";
        [JsonProperty("rewards")] public List<Reward> Rewards { get; set; } = [];

        /// <summary>Present (also if empty) for a mixed quest.</summary>
        [JsonProperty("worldResult")] public List<string>? WorldResult { get; set; }

        [JsonProperty("pooled")] public Pool? Pooled { get; set; }

        /// <summary>Whether the progress of the quest belongs to the world.</summary>
        public bool IsShared => Group is "A" or "B" or "C";

        /// <summary>Whether only the first turn-in is remembered in the world.</summary>
        public bool IsMixed => !IsShared && WorldResult != null;
    }

    private class TableFile {
        [JsonProperty("quests")] public List<Quest> Quests { get; set; } = [];
    }

    private static readonly Lazy<Dictionary<string, Quest>> Table = new(Load);

    public static IReadOnlyDictionary<string, Quest> ByName => Table.Value;

    /// <summary>
    /// What a donation quest costs the world with this multiplier of the server.
    /// </summary>
    public static int Price(Quest quest, float multiplier) =>
        quest.Pooled == null ? 0 : System.Math.Max(1, (int) System.Math.Ceiling(quest.Pooled.Price * (double) multiplier - 0.001));

    private static Dictionary<string, Quest> Load() {
        var file = FileUtil.LoadObjectFromEmbeddedJson<TableFile>(ResourcePath) ?? new TableFile();
        var result = new Dictionary<string, Quest>();
        foreach (var quest in file.Quests) {
            result[quest.Name] = quest;
        }

        return result;
    }
}
