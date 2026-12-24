using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// What a death costs, put into <see cref="PlayerData"/> while a player is down and taken out again when they get up.
/// <para>
/// A player who leaves while down is dead: whatever saves then (the game, a quit to menu, the copy on a server) finds
/// the death in the player data, with nothing to hook. The values are those of <c>HeroController.Die</c>.
/// </para>
/// </summary>
internal static class DeathState {
    private static readonly FieldInfo? PendingMoney = typeof(HeroController).GetField(
        "pendingCocoonMoneyPool", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );

    /// <summary>
    /// Write the death at the hero's place into the player data.
    /// </summary>
    /// <param name="hero">The hero, at the place where the cocoon would be.</param>
    /// <param name="memory">A death in a memory costs no rosaries and leaves no cocoon.</param>
    /// <returns>What puts the living values back.</returns>
    public static Action Apply(HeroController hero, bool memory) {
        var pd = PlayerData.instance;
        var gm = global::GameManager.instance;

        var silk = pd.silk;
        var silkParts = pd.silkParts;
        var geo = pd.geo;
        var scene = pd.HeroCorpseScene;
        var guid = pd.HeroCorpseMarkerGuid;
        var position = pd.HeroDeathScenePos;
        var size = pd.HeroDeathSceneSize;
        var type = pd.HeroCorpseType;
        var pool = pd.HeroCorpseMoneyPool;
        var spool = pd.IsSilkSpoolBroken;
        var deliveries = new List<Action>();

        pd.silk = 0;
        pd.silkParts = 0;
        try {
            BreakDeliveries(pd, deliveries);
        } catch (Exception e) {
            Logger.Warn($"Could not take the deliveries for the time down: {e.Message}");
        }

        if (!memory) {
            var marker = HeroCorpseMarkerProxy.Instance;
            if (marker != null) {
                pd.HeroCorpseScene = marker.TargetSceneName;
                pd.HeroCorpseMarkerGuid = marker.TargetGuid;
                pd.HeroDeathScenePos = marker.TargetScenePos;
            } else {
                var at = hero.transform.position;
                pd.HeroCorpseScene = gm.GetSceneNameString();
                var closest = HeroCorpseMarker.GetClosest(at);
                pd.HeroCorpseMarkerGuid = closest != null ? closest.Guid.ToByteArray() : null;
                pd.HeroDeathScenePos = closest != null ? closest.Position : (Vector2) at;
            }

            var map = gm.tilemap;
            pd.HeroDeathSceneSize = new Vector2(map.width, map.height);
            pd.IsSilkSpoolBroken = true;
            pd.HeroCorpseType = GlobalEnums.HeroDeathCocoonTypes.Normal;

            var money = geo + (PendingMoney?.GetValue(hero) as int? ?? 0);
            var purse = GlobalSettings.Gameplay.DeadPurseTool.IsEquipped;
            var kept = purse ? Mathf.RoundToInt(money * GlobalSettings.Gameplay.DeadPurseHoldPercent) : 0;
            pd.geo = kept;
            pd.HeroCorpseMoneyPool = money - kept;
            if (pd.IsAnyCursed) pd.HeroCorpseType |= GlobalEnums.HeroDeathCocoonTypes.Cursed;
            if (purse && pd.HeroCorpseMoneyPool >= 10) pd.HeroCorpseType |= GlobalEnums.HeroDeathCocoonTypes.Rosaries;
        }

        var left = pd.geo;
        return () => {
            pd.silk = silk;
            pd.silkParts = silkParts;
            // Not the old number: rosaries that came while down (a reward for the win) stay
            pd.geo += geo - left;
            pd.HeroCorpseScene = scene;
            pd.HeroCorpseMarkerGuid = guid;
            pd.HeroDeathScenePos = position;
            pd.HeroDeathSceneSize = size;
            pd.HeroCorpseType = type;
            pd.HeroCorpseMoneyPool = pool;
            pd.IsSilkSpoolBroken = spool;
            foreach (var undo in deliveries) undo();
            CollectableItemManager.IncrementVersion();
            QuestManager.IncrementVersion();
        };
    }

    /// <summary>A death loses what was being delivered: the data of it, without the game's effects.</summary>
    private static void BreakDeliveries(PlayerData pd, List<Action> undo) {
        var active = DeliveryQuestItem.GetActiveItems().ToList();
        if (active.Count == 0) return;

        var queued = pd.BelltownCouriersBrokenDlgQueued;
        undo.Add(() => pd.BelltownCouriersBrokenDlgQueued = queued);
        foreach (var entry in active) {
            var item = entry.Item.name;
            var had = pd.Collectables.GetData(item);
            undo.Add(() => pd.Collectables.SetData(item, had));
            var none = had;
            none.Amount = 0;
            pd.Collectables.SetData(item, none);

            if (entry.Quest) {
                var quest = entry.Quest.name;
                var state = pd.QuestCompletionData.GetData(quest);
                undo.Add(() => pd.QuestCompletionData.SetData(quest, state));
                var lost = state;
                if (entry.Quest.WasEverCompleted) {
                    lost.SetCompleted();
                    lost.IsAccepted = true;
                    pd.QuestCompletionData.SetData(quest, lost);
                } else {
                    pd.QuestCompletionData.SetData(quest, default);
                }
            }

            pd.BelltownCouriersBrokenDlgQueued = true;
        }

        CollectableItemManager.IncrementVersion();
        QuestManager.IncrementVersion();
    }
}
