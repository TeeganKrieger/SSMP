// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using System.Reflection;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The game's own picture of a reward, from what is loaded. Null where there is none: the message then has the name
/// alone.
/// </summary>
internal static class RewardIcons {
    public static Sprite? For(string rewardId) {
        var split = rewardId.IndexOf(':');
        var name = rewardId.Substring(split + 1);
        Sprite? sprite = null;
        try {
            sprite = rewardId.Substring(0, split) switch {
                "tool" => ToolItemManager.GetToolByName(name).GetPopupIcon(),
                "crest" => CrestPicture(ToolItemManager.GetCrestByName(name)),
                "item" => CollectableItemManager.GetItemByName(name).GetPopupIcon(),
                "pd" when name == "hasParry" => ToolItemManager.GetToolByName("Parry").GetPopupIcon(),
                "pd" when name == "hasSilkBomb" => ToolItemManager.GetToolByName("Silk Bomb").GetPopupIcon(),
                "pd" when name == "hasNeedolin" => InventoryNeedolin(),
                "pdint" when rewardId == SilkHearts.RewardId => InventorySilkHeart(),
                _ => null
            };
        } catch (Exception e) {
            Logger.Debug($"No icon for reward {rewardId}: {e.Message}");
        }

        TestEventLog.Log("boss_reward_icon", ("reward", rewardId), ("sprite", sprite == null ? "" : sprite.name));
        return sprite;
    }

    /// <summary>The filled shape of a crest: its popup picture is thin lines, lost at the size of text.</summary>
    private static Sprite? CrestPicture(ToolCrest crest) =>
        crest.CrestSilhouette != null ? crest.CrestSilhouette : crest.GetPopupIcon();

    /// <summary>The picture of the inventory entry that shows with the ability.</summary>
    private static Sprite? InventoryNeedolin() {
        var entry = Resources.FindObjectsOfTypeAll<InventoryItemConditional>().FirstOrDefault(
            item => item.Test.TestGroups != null && item.Test.TestGroups.Any(
                group => group.Tests != null && group.Tests.Any(test => test.FieldName == "hasNeedolin")
            )
        );
        return entry == null ? null : SpriteOf(entry.gameObject);
    }

    /// <summary>The picture of a heart on the silk spool of the inventory.</summary>
    private static Sprite? InventorySilkHeart() {
        var field = typeof(InventoryItemSpool).GetField("hearts", BindingFlags.NonPublic | BindingFlags.Instance);
        foreach (var spool in Resources.FindObjectsOfTypeAll<InventoryItemSpool>()) {
            if (field?.GetValue(spool) is GameObject[] { Length: > 0 } hearts && hearts[0] != null) {
                return SpriteOf(hearts[0]);
            }
        }

        return null;
    }

    private static Sprite? SpriteOf(GameObject gameObject) => gameObject
        .GetComponentsInChildren<SpriteRenderer>(true)
        .Select(renderer => renderer.sprite)
        .FirstOrDefault(sprite => sprite != null);
}
