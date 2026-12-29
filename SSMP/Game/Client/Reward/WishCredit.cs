// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// Quests are personal, but a boss is dead for everyone. Where the game ends a wish in the boss's own script, only
/// one player hears it; where a boss drops the item a wish asks for, a player who did not take it in the room cannot
/// get it later. So a player who accepted such a wish gets it ended, or the missing item, once the boss's flag is
/// theirs and they are not in its room: whether they were there, elsewhere or join later. A wish that was not
/// accepted is never touched, and nobody gets more than the dead bosses are worth.
/// Wishes that a player ends at an NPC, at a board or with a thing that stays in the room need nothing here.
/// </summary>
internal class WishCredit {
    /// <summary>
    /// A boss of a wish.
    /// </summary>
    internal class Boss {
        /// <summary>The flag that says it is owed: the defeat of the boss, or what takes its drop away.</summary>
        public string Flag = "";

        /// <summary>
        /// Start of scene names in which this player may still get it from the game itself: the script that ends the
        /// wish runs, or the item lies there. The credit waits until they are left.
        /// </summary>
        public string[] Rooms = [];
    }

    internal class Wish {
        public string Quest = "";

        /// <summary>Whether each boss owes one item of the wish; otherwise the boss's death ends the wish.</summary>
        public bool Items;

        public Boss[] Bosses = [];
    }

    internal static readonly Wish[] Wishes = [
        // Ended in the state of the corpse script that sets the flag
        new() { Quest = "Tormented Trobbio", Bosses = [new() { Flag = nameof(PlayerData.defeatedTormentedTrobbio) }] },
        // Ended at the end of the bind, in the memory and the shrine
        new() {
            Quest = "The Threadspun Town",
            Bosses = [new() { Flag = nameof(PlayerData.spinnerDefeated), Rooms = ["Belltown_Shrine", "Memory_"] }]
        },
        // Ended by the talk with the dying knight; the flag may be set at his death
        new() {
            Quest = "Song Knight",
            Bosses = [new() { Flag = nameof(PlayerData.defeatedSongChevalierBoss), Rooms = ["Hang_07", "Hang_17b"] }]
        },
        new() {
            Quest = "Rock Rollers", Items = true,
            Bosses = [
                new() { Flag = nameof(PlayerData.rockRollerDefeated_bone01), Rooms = ["Bone_01"] },
                new() { Flag = nameof(PlayerData.rockRollerDefeated_bone06), Rooms = ["Bone_04", "Bone_06"] },
                new() { Flag = nameof(PlayerData.rockRollerDefeated_bone07), Rooms = ["Bone_07"] }
            ]
        },
        // Her eye lies with her body for whoever has not taken it, until the small mother appears. That follows the
        // hand-in of any one player, and takes the body away for everyone
        new() {
            Quest = "Broodmother Hunt", Items = true,
            Bosses = [new() { Flag = nameof(PlayerData.tinyBroodMotherAppeared), Rooms = ["Slab_16b"] }]
        },
        new() {
            Quest = "Ant Trapper", Items = true,
            Bosses = [new() { Flag = nameof(PlayerData.defeatedAntTrapper), Rooms = ["Bone_East_18b"] }]
        }
    ];

    /// <summary>Seconds between two checks.</summary>
    private const float Interval = 2f;

    private float _next;

    /// <summary>A wish is about to be ended for this player.</summary>
    public Action<string>? Credited { get; set; }

    /// <summary>Called a few times a second while the game is played in a session.</summary>
    public void Update(PlayerData pd) {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + Interval;

        // The message of a new item does not belong into a cutscene
        var hero = HeroController.SilentInstance;
        if (hero == null || hero.controlReqlinquished) return;

        var scene = SceneManager.GetActiveScene().name;
        foreach (var wish in Wishes) {
            var owed = wish.Bosses.Count(boss =>
                boss.Flag != "" && pd.GetBool(boss.Flag) && !Array.Exists(boss.Rooms, room => scene.StartsWith(room))
            );
            if (owed == 0) continue;

            var quest = QuestManager.GetQuest(wish.Quest);
            if (quest == null || !quest.IsAccepted || quest.IsCompleted) continue;

            if (!wish.Items) {
                // Forced, as the boss's script does it, but without the banner: it covers the screen until a button is
                // pressed, while this player goes on playing somewhere else
                Credited?.Invoke(wish.Quest);
                quest.TryEndQuest(null, false, true, false);
                UiManager.InternalChatBox.AddMessage(Texts.Get("quests.wish_granted", ("wish", quest.GetPopupName())));
                TestEventLog.Log("wish_credited", ("quest", wish.Quest), ("scene", scene));
                continue;
            }

            // The items are only used up when the wish is handed in, so what is held is what was received
            var held = quest.Counters.FirstOrDefault();
            for (var i = held; i < owed && quest.CanGetMore(); i++) {
                // As the boss's own drop, which gives the wish
                quest.Get();
                TestEventLog.Log("wish_item_credited", ("quest", wish.Quest), ("item", i + 1), ("scene", scene));
            }
        }
    }
}
