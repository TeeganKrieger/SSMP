// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using GlobalEnums;
using SSMP.Game.Client.Hunt;
using SSMP.Game.Client.Save;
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
    /// <summary>Leaving a game can take long on a slow machine, and so can loading one.</summary>
    private const float RejoinMenuSeconds = 90f;

    private const float RejoinLoadSeconds = 150f;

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
        var arrived = false;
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
            ExpectOthersBack();
            // Nothing of the match's character is saved or sent from here on
            _worldSession.Abandon();
            Disconnect();
            _uiManager.ReturnToMainMenuFromGame(false);

            yield return WaitOnRejoin(IsAtTitle, RejoinMenuSeconds);
            // Then for the title to have faded in: its fades and ours must not run against each other
            yield return WaitOnRejoin(() => _uiManager.IsTitleStanding, RejoinSeconds);
            if (cover.LeaveAsked) {
                arrived = true;
                yield return LeaveRejoin(join.Auto);
                yield break;
            }

            if (!IsAtTitle()) {
                TestEventLog.Log("hunt_rejoin", ("step", "no_menu"));
                yield break;
            }

            // After the limit the way goes on: the title menu is hidden under ours whatever it does
            if (!_uiManager.IsTitleStanding) TestEventLog.Log("hunt_rejoin", ("step", "no_title_menu"));

            // Not the multiplayer menu itself: it is a screen like the cover and would take its place
            yield return _uiManager.PrepareRejoin();
            yield return WaitOnRejoin(
                () => !MultiplayerSaveLocation.IsRequired || MultiplayerSaveLocation.IsMultiplayerActive,
                RejoinSeconds
            );

            for (var attempt = 1; attempt <= RejoinAttempts; attempt++) {
                yield return WaitOnRejoin(() => false, attempt == 1 ? 1f : 3f);
                if (cover.LeaveAsked) break;

                // Somebody chose something else meanwhile
                if (_netClient.ConnectionStatus != ClientConnectionStatus.NotConnected || !IsAtTitle()) yield break;

                if (MultiplayerSaveLocation.IsRequired && !MultiplayerSaveLocation.IsMultiplayerActive) break;

                TestEventLog.Log("hunt_rejoin", ("step", "join"), ("attempt", attempt));
                if (attempt > 1) {
                    var again = join.Auto ? HuntUiTexts.Retrying : HuntUiTexts.NoAnswer;
                    cover.Say(Texts.Get("errors.session.retrying", ("again", again), ("attempt", attempt), ("attempts", RejoinAttempts)));
                }
                _autoConnect = join.Auto;
                Connect(join.Address, join.Port, join.Username, join.Transport, join.Fallback);
                yield return WaitOnRejoin(
                    () => _netClient.ConnectionStatus != ClientConnectionStatus.Connecting, RejoinSeconds
                );
                if (cover.LeaveAsked || _netClient.IsConnected) break;
            }

            if (cover.LeaveAsked) {
                arrived = true;
                yield return LeaveRejoin(join.Auto);
                yield break;
            }

            if (!_netClient.IsConnected) {
                _autoConnect = false;
                FailRejoin(join.Auto);
                yield break;
            }

            // Connected: a next way back may start from here on
            _rejoining = false;
            // Until the lobby or the list opens, or the new character stands in the match, however long it loads
            var waiting = Time.unscaledTime;
            // A question that is open holds the lobby back and this way with it: the answer counts
            while (turn == _rejoinTurn && !cover.LeaveAsked && _netClient.IsConnected &&
                   (cover.Asking || !HasRejoinArrived() && Time.unscaledTime - waiting <
                       (_uiManager.IsEnteringWorld ? RejoinLoadSeconds : RejoinSeconds))) {
                yield return null;
            }

            if (turn != _rejoinTurn) yield break;

            if (cover.LeaveAsked) {
                arrived = true;
                yield return LeaveRejoin(join.Auto);
                yield break;
            }

            arrived = HasRejoinArrived();
            TestEventLog.Log("hunt_rejoin", ("step", "done"), ("arrived", arrived));
            if (!arrived) FailRejoin(join.Auto);
        } finally {
            if (turn == _rejoinTurn) _rejoining = false;
            // A message stays for the player to read, and leads on by itself
            if (turn == _rejoinTurn && !cover.IsMessage) {
                cover.Close();
                // The title has faded away for the join: never leave it with nothing to choose
                if (!arrived && IsAtTitle()) _uiManager.OpenMultiplayerMenuForMessage();
            }
        }
    }

    /// <summary>The way back has ended nowhere: out of whatever there is of a session, and say so.</summary>
    private void FailRejoin(bool host) {
        var connected = _netClient.IsConnected;
        TestEventLog.Log("hunt_rejoin", ("step", "failed"), ("connected", connected));
        if (connected) {
            _worldSession.Abandon();
            // Does nothing at the menu; a character that is still loading must not be played on offline
            _uiManager.ReturnToMainMenuFromGame(false);
            Disconnect();
            if (host) _uiManager.RequestServerStop();
        }

        var gone = !host && !connected;
        var title = gone ? HuntUiTexts.HostGone : HuntUiTexts.JoinFailed;
        var line = gone ? HuntUiTexts.HostGoneLine : HuntUiTexts.JoinFailedLine;
        _uiManager.ShowSessionMessage($"{title} {line}");
        var read = false;
        _uiManager.RejoinCover.Tell(
            title, line, () => {
                if (read) return;

                read = true;
                MonoBehaviourUtil.Instance.StartCoroutine(AfterRejoinMessage());
            }
        );
    }

    /// <summary>From the message of a failed way back to the multiplayer menu, where one joins again.</summary>
    private IEnumerator AfterRejoinMessage() {
        var turn = _rejoinTurn;
        // The key that closed the message may be the pause key, which leaves the menu while it is held
        var until = Time.unscaledTime + RejoinMenuSeconds;
        yield return null;
        while (Time.unscaledTime < until &&
               (!IsAtTitle() || InputHandler.Instance.inputActions.Pause.IsPressed)) yield return null;

        if (turn != _rejoinTurn) yield break;

        _uiManager.RejoinCover.Close();
        _uiManager.OpenMultiplayerMenuForMessage();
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
        var turn = _rejoinTurn;
        _rejoining = false;
        _autoConnect = false;
        // A character may be loading already: nothing of it is kept, and the game goes back to the menu after it
        _worldSession.Abandon();
        _uiManager.ReturnToMainMenuFromGame(false);
        if (_netClient.ConnectionStatus != ClientConnectionStatus.NotConnected) Disconnect();
        else if (SteamManager.IsInLobby) SteamManager.LeaveLobby();

        if (host) _uiManager.RequestServerStop();

        // The game may still be on its way to the menu
        var until = Time.unscaledTime + RejoinMenuSeconds;
        while (Time.unscaledTime < until && !(IsAtTitle() && !_uiManager.IsGoingToMultiplayerMenu &&
               !_uiManager.IsEnteringWorld)) yield return null;

        if (turn != _rejoinTurn) yield break;

        _uiManager.RejoinCover.Close();
        if (IsAtTitle()) _uiManager.ShowTitleAfterRejoin();
    }

    private static bool IsAtTitle() =>
        global::GameManager.SilentInstance is { GameState: GameState.MAIN_MENU } &&
        SceneUtil.GetCurrentSceneName() == "Menu_Title";
}
