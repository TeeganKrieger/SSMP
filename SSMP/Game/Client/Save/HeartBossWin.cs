// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The wins over the Silk Heart bosses, stored at the kill. The game sets their defeat flags only later: Bell Beast's
/// and the Unravelled's once the heart is collected, after its memory, Lace's after her last words. Until then the win
/// is nowhere but in the loaded room, so that a quit, a crash, a lost connection or a stopped server lose it for
/// everybody. The flag is set as soon as the room shows the win; the change goes to the world like any other. Who has
/// the heart in front of them keeps it and its memory, who is gone gets the heart by the rule for every beaten boss
/// (<see cref="Reward.SilkHearts"/>).
/// </summary>
internal static class HeartBossWin {
    /// <summary>
    /// What shows the win in each room: the flag, the FSM, its object (or for Lace the object above it) and the states
    /// that only follow the boss's death.
    /// </summary>
    private static readonly (string Scene, string Flag, string Fsm, string Object, string[] States)[] Wins = [
        ("Bone_05", "defeatedBellBeast", "Battle End", "Boss Scene", ["Activate Silk Heart", "End Pause", "End"]),
        ("Ward_02", "wardBossDefeated", "Control", "Boss Scene", ["Silk Heart", "Battle End", "Open Gate"]),
        // Her corpse, with which she talks, is only there once she is beaten
        ("Song_Tower_01", "defeatedLaceTower", "Control", "Corpse Lace2", ["Idle", "Talk 1 Start"])
    ];

    /// <summary>The flag of the heart boss of a room that still has to be looked for, null for none.</summary>
    public static string? Missing(PlayerData pd, string scene) {
        var flag = Wins.FirstOrDefault(win => win.Scene == scene).Flag;
        return flag != null && !pd.GetBool(flag) ? flag : null;
    }

    /// <summary>Whether this FSM in this state says that the heart boss of the room is beaten.</summary>
    public static bool Shows(string scene, string fsm, string objectName, string? parentName, string state) =>
        Wins.Any(
            win => win.Scene == scene && win.Fsm == fsm && win.States.Contains(state) &&
                   (objectName == win.Object ||
                    objectName == "NPC" && parentName?.StartsWith(win.Object, StringComparison.Ordinal) == true)
        );

    /// <summary>Whether the loaded room shows that its heart boss is beaten.</summary>
    public static bool RoomShows(string scene) =>
        Object.FindObjectsByType<PlayMakerFSM>(UnityEngine.FindObjectsSortMode.None).Any(
            fsm => {
                var parent = fsm.transform.parent;
                return Shows(
                    scene, fsm.FsmName, fsm.gameObject.name, parent != null ? parent.name : null, fsm.ActiveStateName
                );
            }
        );

    /// <summary>Set the flag of a win, and what the game sets together with it.</summary>
    public static void Record(PlayerData pd, string flag) {
        pd.SetBool(flag, true);
        if (flag == "defeatedBellBeast") pd.bonebottomQuestBoardFixed = true;
    }
}
