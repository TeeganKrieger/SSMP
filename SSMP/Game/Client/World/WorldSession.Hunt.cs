// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using SSMP.Game.Client.Hunt;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.World;

/// <summary>
/// A Manhunt world shows its lobby (drawn by the menus from <see cref="HuntLink"/>) instead of the list of characters,
/// and the character that the match made is picked without asking.
/// </summary>
internal partial class WorldSession {
    /// <summary>
    /// How long a world with rules waits for the state of a match before its list is shown. A state that comes later
    /// still leads to the lobby.
    /// </summary>
    private const float HuntSeconds = 1.5f;

    private float _nextHuntPick;

    private IEnumerator PickWithoutMatch(int session, string? notice) {
        yield return new WaitForSecondsRealtime(HuntSeconds);
        if (session == _session && _state == State.WaitingForRules) ShowCharacters(notice);
    }

    /// <summary>A new state of the match is in <see cref="HuntLink"/>.</summary>
    public void OnHuntStatus() {
        if (_state is State.WaitingForRules or State.Picking || _state == State.WaitingForList && _list != null) {
            EnterLobby();
        } else if (_state == State.InLobby) {
            PickOwnCharacter();
        }
    }

    private void EnterLobby() {
        _state = State.InLobby;
        Ui.CloseCharacters();
        TestEventLog.Log("hunt_lobby", ("phase", HuntLink.Current.Status?.Phase.ToString()));
        PickOwnCharacter();
    }

    private void PickOwnCharacter() {
        var link = HuntLink.Current;
        if (!link.InMatch || link.Own?.Character is not { Length: > 0 } id || Time.unscaledTime < _nextHuntPick) return;

        _nextHuntPick = Time.unscaledTime + 3f;
        _state = State.WaitingForPick;
        TestEventLog.Log("hunt_pick", ("character", id));
        _netClient.SendWorldMessage(WorldMessage.Of(WorldMessageKind.CharacterPick, new CharacterPick { Id = id }));
        var session = _session;
        MonoBehaviourUtil.Instance.StartCoroutine(Unanswered());
        return;

        // The server stays and the lobby with it: asked again with a later state
        IEnumerator Unanswered() {
            yield return new WaitForSecondsRealtime(AnswerTimeout);
            if (session == _session && _state == State.WaitingForPick) _state = State.InLobby;
        }
    }

    /// <summary>
    /// A new character of a match starts where the game starts, without the films before: they would take minutes of a
    /// head start. The game is continued from a fresh save, as its boss rush does it.
    /// </summary>
    private void StartWithoutOpening(global::GameManager gameManager) {
        SceneData.instance = new SceneData();
        gameManager.sceneData = SceneData.instance;
        var pd = PlayerData.CreateNewSingleton(false);
        gameManager.playerData = pd;
        pd.permadeathMode = GlobalEnums.PermadeathModes.Off;
        pd.profileID = Slot;
        pd.respawnScene = "Tut_01";
        pd.respawnMarkerName = "Death Respawn Marker Init";
        pd.respawnType = 0;
        // The first Bind, which shows the HUD, is one of the films
        pd.bindCutscenePlayed = true;
        Platform.Current.PrepareForNewGame(Slot);
        CharacterLoading?.Invoke(pd);
        gameManager.ContinueGame();
    }

    /// <summary>
    /// The character is given up: nothing of the game is saved or sent from now on. The connection ends right after.
    /// </summary>
    public void Abandon() {
        _session++;
        _list = null;
        _state = State.None;
        _characterId = "";
    }
}
