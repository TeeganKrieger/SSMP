// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using GlobalEnums;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.World;

/// <summary>
/// Act 3 for a character that did not play its start itself, see <see cref="Act3Personal"/>.
/// </summary>
internal partial class WorldSession {
    /// <summary>Seconds between two looks, and before another try after a failure.</summary>
    private const float Act3Interval = 1f;

    private float _nextAct3;

    /// <summary>The session in which it failed, which is not tried again.</summary>
    private int _act3Failed = -1;

    private void UpdateAct3() {
        if (Time.unscaledTime < _nextAct3) return;

        _nextAct3 = Time.unscaledTime + Act3Interval;
        if (_state != State.Playing || _act3Failed == _session || !IsCharacterActive || _saveManager.IsDown() ||
            _takesPartInEnding() || PlayerData.instance is not { blackThreadWorld: true } pd ||
            Act3Personal.IsMarked(pd)) {
            return;
        }

        // In the middle of play: not in a menu, a room change, a talk or a cutscene
        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        if (gameManager == null || hero == null || gameManager.GameState != GameState.PLAYING ||
            gameManager.IsInSceneTransition || hero.controlReqlinquished ||
            global::GameManager.IsMemoryScene(pd.mapZone)) {
            return;
        }

        if (!Act3Personal.Apply(gameManager, pd)) {
            _act3Failed = _session;
            return;
        }

        UiManager.InternalChatBox.AddMessage(
            "This world is in Act 3. Your wishes, items and tools changed as they do at its start."
        );
    }
}
