// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using GlobalEnums;
using SSMP.Game.Client.Hunt;
using SSMP.Game.World;
using SSMP.Networking.Client;
using SSMP.Networking.Transport.Common;
using SSMP.Ui.Hunt;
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

    /// <summary>Which way back is the latest: an earlier one that still waits leaves its cover to the newer one.</summary>
    private int _rejoinTurn;

    private IEnumerator RejoinThroughMenu() {
        if (_rejoining || !_netClient.IsConnected || _lastJoin is not { } join) yield break;

        _rejoining = true;
        var turn = ++_rejoinTurn;
        var cover = _uiManager.RejoinCover;
        try {
            TestEventLog.Log("hunt_rejoin", ("step", "leave"), ("host", join.Auto));
            // Read before the session ends, which forgets the match
            var turned = HuntLink.Current.Status is { Phase: not HuntPhase.Lobby };
            cover.Show(
                turned ? HuntUiTexts.TurnedTitle : HuntUiTexts.BackToLobby, turned ? HuntUiTexts.TurnedLine : "",
                join.Auto ? HuntUiTexts.LeaveHosted : HuntUiTexts.LeaveJoined
            );
            // The key that leaves the cover must not pause the game under it on the way out
            if (PlayerData.instance != null) PlayerData.instance.disablePause = true;
            // Nothing of the match's character is saved or sent from here on
            _worldSession.Abandon();
            Disconnect();
            _uiManager.ReturnToMainMenuFromGame(false);

            // Not only the scene: a menu of the mod that opens while the title fades in would lie under its entries
            yield return WaitOnRejoin(() => _uiManager.IsTitleStanding, RejoinSeconds);
            if (cover.LeaveAsked) {
                yield return LeaveRejoin(join.Auto);
                yield break;
            }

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
                yield return WaitOnRejoin(() => false, 2f);
                if (!cover.LeaveAsked) {
                    TestEventLog.Log("hunt_rejoin", ("step", "join"), ("attempt", attempt));
                    _autoConnect = join.Auto;
                    Connect(join.Address, join.Port, join.Username, join.Transport, join.Fallback);
                    yield return WaitOnRejoin(
                        () => _netClient.ConnectionStatus != ClientConnectionStatus.Connecting, RejoinSeconds
                    );
                }

                if (cover.LeaveAsked) {
                    yield return LeaveRejoin(join.Auto);
                    yield break;
                }

                if (_netClient.IsConnected) {
                    _rejoining = false;
                    // Until the lobby or the list opens, or the new character stands in the match
                    yield return WaitOnRejoin(() => !_netClient.IsConnected || HasRejoinArrived(), RejoinSeconds);
                    if (cover.LeaveAsked) yield return LeaveRejoin(join.Auto);
                    else TestEventLog.Log("hunt_rejoin", ("step", "done"), ("arrived", HasRejoinArrived()));
                    yield break;
                }

                yield return WaitOnRejoin(() => false, 3f);
                if (cover.LeaveAsked) {
                    yield return LeaveRejoin(join.Auto);
                    yield break;
                }
            }

            _autoConnect = false;
            cover.Close();
            _uiManager.ShowSessionMessage("Could not join the match again. Join the server once more.");
        } finally {
            if (turn == _rejoinTurn) {
                _rejoining = false;
                cover.Close();
            }
        }
    }

    /// <summary>Wait for something on the way back, unless the player wants out or it takes too long.</summary>
    private IEnumerator WaitOnRejoin(Func<bool> done, float seconds) {
        var until = Time.unscaledTime + seconds;
        while (Time.unscaledTime < until && !_uiManager.RejoinCover.LeaveAsked && !done()) yield return null;
    }

    private bool HasRejoinArrived() {
        if (_uiManager.HasRejoinArrived) return true;

        var gameManager = global::GameManager.SilentInstance;
        return gameManager is { GameState: GameState.PLAYING, IsInSceneTransition: false } &&
               SceneUtil.GetCurrentSceneName() != "Menu_Title" && HeroController.SilentInstance != null;
    }

    /// <summary>The player stops the way back: out as from any session, a host's server stopped, the title usable.</summary>
    private IEnumerator LeaveRejoin(bool host) {
        TestEventLog.Log("hunt_rejoin", ("step", "given_up"), ("host", host));
        _rejoining = false;
        _autoConnect = false;
        if (_netClient.ConnectionStatus != ClientConnectionStatus.NotConnected) Disconnect();
        else if (SteamManager.IsInLobby) SteamManager.LeaveLobby();

        if (host) _uiManager.RequestServerStop();

        // The game may still be on its way to the menu
        var until = Time.unscaledTime + RejoinSeconds;
        while (Time.unscaledTime < until && !(IsAtTitle() && !_uiManager.IsGoingToMultiplayerMenu &&
               (_uiManager.IsMultiplayerMenuOpen || _uiManager.IsTitleStanding))) yield return null;

        _uiManager.RejoinCover.Close();
        _uiManager.ShowTitleAfterRejoin();
    }

    private static bool IsAtTitle() =>
        global::GameManager.SilentInstance is { GameState: GameState.MAIN_MENU } &&
        SceneUtil.GetCurrentSceneName() == "Menu_Title";
}
