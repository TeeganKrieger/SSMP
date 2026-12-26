// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.History;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.History;

/// <summary>
/// Sees what the player gets, by comparing the save with what it had before. Only reads. What was seen once stays seen
/// until another save is loaded, so that a crest or memory that takes things away for a while is not news.
/// </summary>
internal class PersonalTracker {
    /// <summary>
    /// More new things than this at once are not somebody receiving them (a restored or imported save).
    /// </summary>
    private const int MaxAtOnce = 6;

    private const float WishInterval = 2f;

    /// <summary>The abilities by PlayerData flag; the silk skills are tools and come with those.</summary>
    public static readonly IReadOnlyDictionary<string, string> Abilities = new Dictionary<string, string> {
        ["hasDash"] = "Swift Step",
        ["hasBrolly"] = "the Drifter's Cloak",
        ["hasWalljump"] = "Cling Grip",
        ["hasDoubleJump"] = "the Faydown Cloak",
        ["hasHarpoonDash"] = "Clawline",
        ["hasChargeSlash"] = "Needle Strike",
        ["hasSuperJump"] = "Silk Soar",
        ["hasNeedolin"] = "the Needolin",
        ["hasNeedolinMemoryPowerup"] = "the Elegy of the Deep",
        ["HasMelodyArchitect"] = "the Architect's Melody",
        ["HasMelodyConductor"] = "the Conductor's Melody",
        ["HasMelodyLibrarian"] = "the Vaultkeeper's Melody"
    };

    private readonly HashSet<string> _seen = [];
    private readonly Dictionary<string, int> _numbers = new();
    private float _nextWishes;
    private bool _wishesKnown;
    private bool _itemsKnown;
    private bool _toolsKnown;

    public void Reset() {
        _seen.Clear();
        _numbers.Clear();
        _nextWishes = 0f;
        _wishesKnown = _itemsKnown = _toolsKnown = false;
    }

    /// <summary>What is new since the last call. The first call of a save only takes note.</summary>
    public List<(HistoryKind Kind, string Subject)> Poll(PlayerData pd, float now) {
        var found = new List<(HistoryKind, string)>();
        var first = _numbers.Count == 0;

        foreach (var flag in Abilities.Keys) {
            if (pd.GetBool(flag) && _seen.Add("ability:" + flag) && !first) found.Add((HistoryKind.Ability, flag));
        }

        Number("masks", pd.maxHealthBase, found);
        Number("shard", pd.heartPieces, found);
        Number("spool", pd.silkMax, found);
        Number("fragment", pd.silkSpoolParts, found);
        Number("heart", pd.silkRegenMax, found);
        Number("needle", pd.nailUpgrades, found);
        Number("pouch", pd.ToolPouchUpgrades, found);
        Number("kit", pd.ToolKitUpgrades, found);

        try {
            var tools = ToolItemManager.GetAllTools().Where(t => t != null && t.IsUnlocked).Select(t => t.name)
                                       .ToList();
            var crests = ToolItemManager.GetAllCrests().Where(c => c != null && c.IsUnlocked).Select(c => c.name)
                                        .ToList();
            Names(HistoryKind.Tool, tools, _toolsKnown, found);
            Names(HistoryKind.Crest, crests, _toolsKnown, found);
            _toolsKnown = true;

            // With a bare inventory the game lists only a part of the items
            if (!CollectableItemManager.IsInHiddenMode()) {
                var items = CollectableItemManager.GetCollectedItems()
                                                  .Where(i => i != null && i.CollectedAmount > 0 && !i.IsConsumable())
                                                  .Select(i => i.name)
                                                  .ToList();
                Names(HistoryKind.Item, items, _itemsKnown, found);
                _itemsKnown = true;
            }

            if (now >= _nextWishes) {
                _nextWishes = now + WishInterval;
                var wishes = QuestManager.GetAllQuests().OfType<FullQuestBase>()
                                         .Where(q => q != null && q.IsCompleted)
                                         .Select(q => q.name)
                                         .ToList();
                Names(HistoryKind.Wish, wishes, _wishesKnown, found);
                _wishesKnown = true;
            }
        } catch (Exception e) {
            // The managers are not ready during a scene change
            Logger.Debug($"History could not read the inventory: {e.Message}");
        }

        if (found.Count > MaxAtOnce) {
            TestEventLog.Log("history_bulk_skipped", ("count", found.Count));
            found.Clear();
        }

        return found;
    }

    private void Names(HistoryKind kind, List<string> names, bool known, List<(HistoryKind, string)> found) {
        foreach (var name in names) {
            if (_seen.Add($"{kind}:{name}") && known) found.Add((kind, name));
        }
    }

    /// <summary>An upgrade counter that went up. The subject carries the number, so that each step is noted.</summary>
    private void Number(string what, int value, List<(HistoryKind, string)> found) {
        if (!_numbers.TryGetValue(what, out var before)) {
            _numbers[what] = value;
            return;
        }

        if (value <= before) {
            // Shards and fragments start over when they make a whole one
            if (what is "shard" or "fragment") _numbers[what] = value;
            return;
        }

        _numbers[what] = value;
        // The pieces of one mask or spool are told apart by how many of the whole ones there are
        var whole = what switch { "shard" => _numbers["masks"], "fragment" => _numbers["spool"], _ => 0 };
        found.Add((HistoryKind.Upgrade, $"{what}:{whole}:{value}"));
    }
}
