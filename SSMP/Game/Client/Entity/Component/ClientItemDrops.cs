// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Reflection;
using SSMP.Util;

namespace SSMP.Game.Client.Entity.Component;

/// <summary>
/// The personal item drop of an enemy (<c>PersistentEnemyItemDrop</c>) on a scene client, where the copy dies instead
/// of the original. The drop is saved under the copy's name ("... (Clone)"), so a player who later hosts the room, or
/// sees the original start dead, would get the item a second time.
/// </summary>
internal static class ClientItemDrops {
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static readonly FieldInfo? OnDeathField = typeof(HealthManager).GetField("OnDeath", Private);
    private static readonly FieldInfo? DropIdField =
        typeof(PersistentEnemyItemDrop).GetField("droppedItemID", Private);
    private static readonly FieldInfo? ItemDataField =
        typeof(PersistentEnemyItemDrop).GetField("enemyItemData", Private);

    /// <summary>
    /// Call right before the copy dies: saves its drop under the original's name, or removes the drop if this player
    /// already picked it up.
    /// </summary>
    public static void Prepare(HealthManager copy, HealthManager? original) {
        if (original == null || OnDeathField?.GetValue(copy) is not Delegate handlers) {
            return;
        }

        foreach (var handler in handlers.GetInvocationList()) {
            if (handler.Target is not PersistentEnemyItemDrop drop ||
                DropIdField?.GetValue(drop) is not string id ||
                ItemDataField?.GetValue(drop) is not PersistentItemData<bool> itemData) {
                continue;
            }

            var copyName = copy.gameObject.name;
            var name = original.gameObject.name;
            if (copyName != name && id.StartsWith(copyName, StringComparison.Ordinal)) {
                id = name + id.Substring(copyName.Length);
                DropIdField.SetValue(drop, id);
            }

            var collected = SceneData.instance.PersistentBools.GetValueOrDefault(itemData.SceneName, id);
            if (collected) {
                copy.OnDeath -= (HealthManager.DeathEvent) handler;
            }

            TestEventLog.Log("client_item_drop", ("id", id), ("collected", collected));
        }
    }

    /// <summary>
    /// For a boss whose copy stays alive (bind sequence): spawns the drop now, once.
    /// </summary>
    public static void Drop(HealthManager? copy, HealthManager? original, ushort entityId) {
        if (copy == null) {
            return;
        }

        Prepare(copy, original);
        if (OnDeathField?.GetValue(copy) is not Delegate handlers) {
            return;
        }

        foreach (var handler in handlers.GetInvocationList()) {
            if (handler.Target is not PersistentEnemyItemDrop) {
                continue;
            }

            copy.OnDeath -= (HealthManager.DeathEvent) handler;
            ((HealthManager.DeathEvent) handler)();
            TestEventLog.Log("client_item_drop_fired", ("object", copy.gameObject.name), ("ssmpId", entityId));
        }
    }
}
