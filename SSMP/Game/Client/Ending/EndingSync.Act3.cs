// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Ending;

/// <summary>
/// Act 3 begun by others: a player who was not in the Snare ending gets <c>blackThreadWorld</c> with the world and is
/// told so. The opening is not replayed for them; what it changes in their own data is applied by the world session.
/// </summary>
internal partial class EndingSync {
    /// <summary>Seconds that the message waits for who took part.</summary>
    private const float ActNewsWait = 3f;

    /// <summary>The players who said that they snared her.</summary>
    private readonly SortedSet<string> _snarers = new(StringComparer.OrdinalIgnoreCase);

    private bool _actThreeTold;
    private float? _actThreeNewsAt;

    /// <summary>Note for the History page that Act 3 began, with who brought it on (may be empty).</summary>
    public Action<string>? ActThreeNews;

    /// <summary>The world of the session went into Act 3 just now, not by joining it.</summary>
    public void OnActThreeArrived() {
        // The players of the ending see it happen
        if (_actThreeTold || _role != Role.None || _recorded) return;

        _actThreeTold = true;
        _actThreeNewsAt = Time.unscaledTime + ActNewsWait;
        TestEventLog.Log("act3_elsewhere", ("scene", CurrentScene));
    }

    /// <summary>Whether this player sees the ending, and with it gets the start of Act 3 from the game.</summary>
    public bool TakesPart => _role != Role.None || _recorded;

    private void ResetActThree() {
        _snarers.Clear();
        _actThreeTold = false;
        _actThreeNewsAt = null;
    }

    private void UpdateActThree() {
        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        if (gameManager == null || hero == null || gameManager.GameState != GameState.PLAYING ||
            gameManager.IsInSceneTransition || _role != Role.None) return;

        if (_actThreeNewsAt is { } due && Time.unscaledTime >= due) {
            _actThreeNewsAt = null;
            var names = _snarers.ToArray();
            var players = names.Length == 0 ? "" :
                names.Length == 1 ? names[0] :
                string.Join(", ", names.Take(names.Length - 1)) + " and " + names[^1];

            var line = players.Length == 0
                ? "Mother Silk is snared. Act 3 has begun."
                : $"{players} snared Mother Silk. Act 3 has begun.";
            UiManager.InternalChatBox.AddMessage(line);
            ActThreeNews?.Invoke(players);
            TestEventLog.Log("act3_message", ("text", line));
        }
    }
}
