using System;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// Quests are personal, but a boss is dead for everyone. Where the game ends a wish in the boss's own death script,
/// only the scene host hears it: the wish of everyone else would stay open with no boss left to fight. So a player
/// who accepted such a wish gets it ended as soon as the boss's flag is theirs, whether they were in the room,
/// elsewhere or join later. A wish that was not accepted is never touched.
/// Wishes that a player ends at an NPC, at a board or with an item still in the room need nothing here.
/// </summary>
internal class WishCredit {
    /// <summary>
    /// A wish that only the player who runs the boss's script gets ended.
    /// </summary>
    private class Wish {
        public string Quest = "";

        /// <summary>Whether the boss of this wish is beaten.</summary>
        public Func<PlayerData, bool> BossDown = _ => false;

        /// <summary>
        /// Start of scene names in which the game's own script may still end the wish for this player, long after
        /// the flag: the credit waits until they are left.
        /// </summary>
        public string[] NotIn = [];
    }

    private static readonly Wish[] Wishes = [
        // Ended in the state of the corpse script that sets the flag
        new() { Quest = "Tormented Trobbio", BossDown = pd => pd.defeatedTormentedTrobbio },
        // Ended at the end of the bind, in the memory and the shrine
        new() {
            Quest = "The Threadspun Town", BossDown = pd => pd.spinnerDefeated,
            NotIn = ["Belltown_Shrine", "Memory_"]
        }
    ];

    /// <summary>Seconds between two checks.</summary>
    private const float Interval = 2f;

    private float _next;

    /// <summary>Called a few times a second while the game is played in a session.</summary>
    public void Update(PlayerData pd) {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + Interval;

        // The banner of an ended wish does not belong into a cutscene
        var hero = HeroController.SilentInstance;
        if (hero == null || hero.controlReqlinquished) return;

        var scene = SceneManager.GetActiveScene().name;
        foreach (var wish in Wishes) {
            if (!wish.BossDown(pd) || Array.Exists(wish.NotIn, start => scene.StartsWith(start))) continue;

            var quest = QuestManager.GetQuest(wish.Quest);
            if (quest == null || !quest.IsAccepted || quest.IsCompleted) continue;

            // Forced, as the boss's script does it
            quest.TryEndQuest(null, false, true);
            TestEventLog.Log("wish_credited", ("quest", wish.Quest), ("scene", scene));
        }
    }
}
