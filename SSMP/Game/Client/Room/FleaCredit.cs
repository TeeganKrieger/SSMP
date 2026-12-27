// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The history credits the player whose game says first that a flea is saved. The one carried by an enemy is set free
/// in every game at once, and the scene host's word arrives first. So the scene host waits with it when another player
/// struck the carrier down.
/// </summary>
internal static class FleaCredit {
    private const string Carrier = "Aspid Collector";
    private const string CarriedFlag = "SavedFlea_Crawl_06";

    private const float Window = 30f;
    private const float Wait = 2f;

    private static float _struckByOtherAt = float.NegativeInfinity;

    /// <summary>Scene host: another player's hit took the last HP of an enemy.</summary>
    public static void RemoteKill(GameObject? enemy) {
        if (enemy && enemy!.name.StartsWith(Carrier, StringComparison.Ordinal)) _struckByOtherAt = Time.unscaledTime;
    }

    /// <summary>Send a flag's value, a little later if the killer's game should be first with it.</summary>
    public static void Send(string flag, Action send) {
        if (flag != CarriedFlag || Time.unscaledTime - _struckByOtherAt > Window) {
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
