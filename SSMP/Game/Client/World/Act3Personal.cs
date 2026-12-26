// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Reflection;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.World;

/// <summary>
/// The start of Act 3 (<c>GameManager.StartAct3</c>) also rewrites what every player has of their own: wishes end, quest
/// items go, deliveries break, the tools are unequipped. A character that lives in an Act 3 world and did not play the
/// start itself gets the same once, without the cutscene: whether it was online elsewhere, offline or is new.
/// </summary>
internal static class Act3Personal {
    public const string ActFlag = "blackThreadWorld";
    public const string WokeUp = "act3_wokeUp";
    public const string IntroScene = "Song_Tower_Destroyed";
    public const string IntroMarker = "Death Respawn Marker Init";

    /// <summary>The respawn marker of that room that the wake-up sets when it is over.</summary>
    public const string AwakeMarker = "Death Respawn Marker";

    /// <summary>An entry among the wishes, which the game ignores: it travels with the save of the character.</summary>
    private const string Marker = "SSMP Act 3 applied";

    /// <summary>The main wish of Act 3, which the scenes of its start give.</summary>
    private const string MainWish = "Black Thread Pt0";

    public static bool IsMarked(PlayerData pd) => pd.QuestCompletionData.GetData(Marker).HasBeenSeen;

    public static void Mark(PlayerData pd) =>
        pd.QuestCompletionData.SetData(Marker, new QuestCompletionData.Completion { HasBeenSeen = true });

    /// <summary>
    /// Give the loaded character what the start of Act 3 changes, keeping its respawn point. Logs
    /// <c>act3_personal_applied</c>.
    /// </summary>
    /// <returns>False if it could not be done.</returns>
    public static bool Apply(global::GameManager gameManager, PlayerData pd) {
        var scene = pd.respawnScene;
        var marker = pd.respawnMarkerName;
        var type = pd.respawnType;
        var zone = pd.mapZone;
        var extra = pd.extraRestZone;
        try {
            var startAct3 = typeof(global::GameManager).GetMethod(
                "StartAct3", BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            try {
                startAct3.Invoke(gameManager, null);
            } finally {
                pd.respawnScene = scene;
                pd.respawnMarkerName = marker;
                pd.respawnType = type;
                pd.mapZone = zone;
                pd.extraRestZone = extra;
                // Both are given back by the wake-up, which is not played
                pd.bindCutscenePlayed = true;
                pd.act3_wokeUp = true;
            }

            pd.act3MapUpdated = true;
            var wish = pd.QuestCompletionData.GetData(MainWish);
            if (!wish.IsAccepted) {
                wish.IsAccepted = true;
                pd.QuestCompletionData.SetData(MainWish, wish);
            }

            Mark(pd);
            TestEventLog.Log("act3_personal_applied", ("scene", scene));
            return true;
        } catch (Exception e) {
            Logger.Error($"Could not apply the changes of Act 3 to the character:\n{e}");
            TestEventLog.Log("act3_personal_failed", ("message", e.GetBaseException().Message));
            return false;
        }
    }
}
