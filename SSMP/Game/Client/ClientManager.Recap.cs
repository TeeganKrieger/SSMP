// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Game.Client.Hunt;
using SSMP.Ui;
using SSMP.Ui.Hunt;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>The chat lines of the ways out and in that a Manhunt match makes by itself are left out.</summary>
internal partial class ClientManager {
    private readonly RecapRejoinLines _rejoinLines = new();
    private bool _watchingLeft;

    private static bool InHuntWorld => HuntLink.Current.Status != null;

    /// <summary>Before the own game leaves to join again.</summary>
    private void ExpectOthersBack() {
        if (HuntLink.Current.Status is not { } status) return;

        _rejoinLines.Expect(status.Players.Select(p => p.Name), Time.unscaledTime);
    }

    private void SayJoined(string username) {
        if (_rejoinLines.Joined(username, Time.unscaledTime)) {
            TestEventLog.Log("chat_join_hidden", ("player", username));
            return;
        }

        UiManager.InternalChatBox.AddMessage($"Player '{username}' connected to the server");
    }

    private void SayLeft(string username, bool timedOut) {
        if (timedOut) {
            UiManager.InternalChatBox.AddMessage($"Player '{username}' timed out");
        } else if (InHuntWorld) {
            _rejoinLines.Left(username, Time.unscaledTime);
            if (_watchingLeft) return;

            _watchingLeft = true;
            MonoBehaviourUtil.Instance.OnUpdateEvent += SayWhoStayedAway;
        } else {
            UiManager.InternalChatBox.AddMessage($"Player '{username}' disconnected from the server");
        }
    }

    private void SayWhoStayedAway() {
        // Of a session that is over there is nothing to say
        if (!_netClient.IsConnected) _rejoinLines.Forget();
        foreach (var name in _rejoinLines.Due(Time.unscaledTime)) {
            UiManager.InternalChatBox.AddMessage($"Player '{name}' disconnected from the server");
        }
    }
}
