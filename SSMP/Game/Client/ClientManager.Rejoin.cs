// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using GlobalEnums;
using SSMP.Networking.Client;
using SSMP.Networking.Transport.Common;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Out of the game into the menu and into the same server again, with the host's server running on. A match takes this
/// way back to its lobby, and to a new character: everything of the session starts anew, as after any join.
/// </summary>
internal partial class ClientManager {
    private const int RejoinAttempts = 5;
    private const float RejoinSeconds = 30f;

    /// <summary>How the current session was joined.</summary>
    private (string Address, int Port, string Username, TransportType Transport, bool Auto, string? Fallback)?
        _lastJoin;

    private bool _rejoining;

    /// <summary>Whether the way through the menu into the same server is under way: a host's server has to run on.</summary>
    internal bool IsRejoining => _rejoining;

    private IEnumerator RejoinThroughMenu() {
        if (_rejoining || !_netClient.IsConnected || _lastJoin is not { } join) yield break;

        _rejoining = true;
        try {
            TestEventLog.Log("hunt_rejoin", ("step", "leave"), ("host", join.Auto));
            // Nothing of the match's character is saved or sent from here on
            _worldSession.Abandon();
            Disconnect();
            _uiManager.ReturnToMainMenuFromGame(false);

            var until = Time.unscaledTime + RejoinSeconds;
            // Not only the scene: a menu of the mod that opens while the title fades in would lie under its entries
            while (Time.unscaledTime < until && !_uiManager.IsTitleStanding) yield return null;
            if (!IsAtTitle()) {
                TestEventLog.Log("hunt_rejoin", ("step", "no_menu"));
                yield break;
            }

            // After the limit the way goes on: the title menu is hidden under ours whatever it does
            if (!_uiManager.IsTitleStanding) TestEventLog.Log("hunt_rejoin", ("step", "no_title_menu"));

            for (var attempt = 1; attempt <= RejoinAttempts; attempt++) {
                // Somebody chose something else meanwhile
                if (_netClient.ConnectionStatus != ClientConnectionStatus.NotConnected || !IsAtTitle()) yield break;

                _uiManager.OpenMultiplayerMenuForMessage();
                yield return new WaitForSecondsRealtime(2f);
                TestEventLog.Log("hunt_rejoin", ("step", "join"), ("attempt", attempt));
                _autoConnect = join.Auto;
                Connect(join.Address, join.Port, join.Username, join.Transport, join.Fallback);
                until = Time.unscaledTime + RejoinSeconds;
                while (Time.unscaledTime < until &&
                       _netClient.ConnectionStatus == ClientConnectionStatus.Connecting) yield return null;

                if (_netClient.IsConnected) yield break;

                yield return new WaitForSecondsRealtime(3f);
            }

            _autoConnect = false;
            _uiManager.ShowSessionMessage("Could not join the match again. Join the server once more.");
        } finally {
            _rejoining = false;
        }
    }

    private static bool IsAtTitle() =>
        global::GameManager.SilentInstance is { GameState: GameState.MAIN_MENU } &&
        SceneUtil.GetCurrentSceneName() == "Menu_Title";
}
