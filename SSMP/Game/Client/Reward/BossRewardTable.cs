// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SSMP.Logging;
using SSMP.Util;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The curated table of direct boss rewards (<c>Resource/boss-rewards.json</c>), keyed by the defeat flag. A file
/// <c>boss-rewards.json</c> in the SSMP config folder replaces the embedded table, so entries can be confirmed and
/// enabled after a live session without a rebuild. See docs/design/boss-rewards.md.
/// </summary>
internal static class BossRewardTable {
    private const string ResourcePath = "SSMP.Resource.boss-rewards.json";
    private const string FileName = "boss-rewards.json";

    /// <summary>
    /// One reward of a boss.
    /// </summary>
    internal class Reward {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("enabled")] public bool Enabled { get; set; }
        [JsonProperty("confidence")] public string Confidence { get; set; } = "";
        [JsonProperty("note")] public string Note { get; set; } = "";

        /// <summary>
        /// PlayerData bool that stays true once the player received an item, also after the item was used up or handed
        /// in. Without it the catch-up would give a used item again. Set together with the grant.
        /// </summary>
        [JsonProperty("ownedFlag")] public string OwnedFlag { get; set; } = "";

        /// <summary>
        /// Whether the scene host gets this reward from a pickup in the boss scene. The catch-up then waits until the
        /// player left that scene, otherwise it would give the item before the pickup gives it a second time.
        /// </summary>
        [JsonProperty("pickup")] public bool Pickup { get; set; }
    }

    /// <summary>
    /// One boss with its defeat flag and rewards.
    /// </summary>
    internal class Boss {
        [JsonProperty("flag")] public string Flag { get; set; } = "";
        [JsonProperty("boss")] public string Name { get; set; } = "";
        [JsonProperty("scene")] public string Scene { get; set; } = "";

        /// <summary>Further scenes the fight can happen in.</summary>
        [JsonProperty("otherScenes")] public List<string> OtherScenes { get; set; } = [];
        [JsonProperty("rewards")] public List<Reward> Rewards { get; set; } = [];
    }

    private class TableFile {
        [JsonProperty("bosses")] public List<Boss> Bosses { get; set; } = [];
    }

    private static Dictionary<string, Boss>? _byFlag;

    /// <summary>
    /// All bosses of the table by defeat flag.
    /// </summary>
    public static IReadOnlyDictionary<string, Boss> ByFlag {
        get {
            _byFlag ??= Load();
            return _byFlag;
        }
    }

    /// <summary>
    /// Whether every player takes this item for themselves: not when all get it as a shared reward already.
    /// </summary>
    public static bool IsOwnPickup(CollectableItemPickup pickup) {
        var item = pickup.Item;
        return item == null || !ByFlag.Values.Any(boss => boss.Rewards.Any(
            reward => reward.Enabled && (reward.Id == "item:" + item.name || reward.Id == "tool:" + item.name)
        ));
    }

    /// <summary>
    /// Look up a reward entry.
    /// </summary>
    public static bool TryGet(string flag, string rewardId, out Boss boss, out Reward reward) {
        reward = null!;
        if (!ByFlag.TryGetValue(flag, out boss!)) {
            return false;
        }

        var found = boss.Rewards.FirstOrDefault(r => r.Id == rewardId);
        if (found == null) {
            return false;
        }

        reward = found;
        return true;
    }

    private static Dictionary<string, Boss> Load() {
        TableFile? file = null;
        var source = "embedded";
        try {
            var path = Path.Combine(FileUtil.GetConfigPath(), FileName);
            if (File.Exists(path)) {
                file = JsonConvert.DeserializeObject<TableFile>(File.ReadAllText(path));
                source = path;
            }
        } catch (Exception e) {
            Logger.Warn($"Could not read the boss reward table file, using the embedded table: {e.Message}");
        }

        if (file == null) {
            source = "embedded";
            file = FileUtil.LoadObjectFromEmbeddedJson<TableFile>(ResourcePath) ?? new TableFile();
        }

        var result = new Dictionary<string, Boss>();
        foreach (var boss in file.Bosses) {
            result[boss.Flag] = boss;
        }

        TestEventLog.Log(
            "boss_reward_table",
            ("source", source),
            ("bosses", result.Count),
            ("enabled", result.Values.SelectMany(b => b.Rewards).Count(r => r.Enabled))
        );
        return result;
    }
}
