// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The history credits the player whose game says first that a flea is saved. The one carried by an enemy is set free
/// in every game at once, so every game that did not strike the carrier down itself waits with its word: the scene
/// host when another player struck, everybody else when this player did not.
/// </summary>
internal static class FleaCredit {
    private const string Carrier = "Aspid Collector";
    private const string CarriedFlag = "SavedFlea_Crawl_06";

    private const float Window = 30f;
    private const float Wait = 2f;

    private static float _struckByOtherAt = float.NegativeInfinity;
    private static float _struckHereAt = float.NegativeInfinity;

    /// <summary>Scene host: another player's hit took the last HP of an enemy.</summary>
    public static void RemoteKill(GameObject? enemy) {
        if (IsCarrier(enemy)) _struckByOtherAt = Time.unscaledTime;
    }

    /// <summary>Scene client: a hit of this player took the last HP of an enemy's copy.</summary>
    public static void LocalKill(GameObject? copy) {
        if (IsCarrier(copy)) _struckHereAt = Time.unscaledTime;
    }

    private static bool IsCarrier(GameObject? enemy) =>
        enemy && enemy!.name.StartsWith(Carrier, StringComparison.Ordinal);

    /// <summary>Send a flag's value, a little later if the killer's game should be first with it.</summary>
    public static void Send(string flag, bool isSceneHost, Action send) {
        var wait = flag == CarriedFlag && (isSceneHost
            ? Time.unscaledTime - _struckByOtherAt <= Window
            : Time.unscaledTime - _struckHereAt > Window);
        if (!wait) {
            send();
            return;
        }

        TestEventLog.Log("flea_credit_held", ("flag", flag));
        MonoBehaviourUtil.Instance.StartCoroutine(Later(send));
    }

    private static IEnumerator Later(Action send) {
        yield return new WaitForSecondsRealtime(Wait);
        send();
    }
}
