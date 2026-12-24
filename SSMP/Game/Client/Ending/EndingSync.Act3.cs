using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Game.Client.Save;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Ending;

/// <summary>
/// Act 3 begun by others: a player who was not in the Snare ending gets <c>blackThreadWorld</c> with the world and is
/// told so. With <see cref="StoryWake.OpeningAtBench"/> they also get the game's opening of Act 3, once they stand up
/// from their next bench rest.
/// </summary>
internal partial class EndingSync {
    /// <summary>Seconds that the message waits for who took part.</summary>
    private const float ActNewsWait = 3f;

    /// <summary>The players who said that they snared her.</summary>
    private readonly SortedSet<string> _snarers = new(StringComparer.OrdinalIgnoreCase);

    private bool _actThreeTold;
    private float? _actThreeNewsAt;
    private bool _openingDue;
    private bool _openingSat;

    /// <summary>Whether a flag was set in this player's own save when they joined.</summary>
    public Func<string, bool>? WasOwnFlag;

    /// <summary>Note for the History page that Act 3 began, with who brought it on (may be empty).</summary>
    public Action<string>? ActThreeNews;

    /// <summary>The world of the session went into Act 3 just now, not by joining it.</summary>
    public void OnActThreeArrived() {
        // The players of the ending see it happen
        if (_actThreeTold || _role != Role.None || _recorded) return;

        _actThreeTold = true;
        _actThreeNewsAt = Time.unscaledTime + ActNewsWait;
        // Who has been through it in their own save does not get it a second time
        _openingDue = StoryWake.OpeningAtBench && PlayerData.instance is { act3_wokeUp: false } &&
                      WasOwnFlag?.Invoke(StoryWake.WokeUp) != true;
        // Another player's wake-up must not count as this player's
        StoryWake.KeepOwnWakeUp = _openingDue;
        TestEventLog.Log("act3_elsewhere", ("scene", CurrentScene), ("openingAtBench", _openingDue));
    }

    private void ResetActThree() {
        _snarers.Clear();
        _actThreeTold = _openingDue = _openingSat = false;
        _actThreeNewsAt = null;
        StoryWake.KeepOwnWakeUp = false;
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
            if (_openingDue) line += " It starts for you after your next rest at a bench.";
            UiManager.InternalChatBox.AddMessage(line);
            ActThreeNews?.Invoke(players);
            TestEventLog.Log("act3_message", ("text", line));
        }

        if (!_openingDue || PlayerData.instance is not { } playerData) return;

        if (playerData.atBench) {
            _openingSat = true;
            return;
        }

        // Once they stand again: a load from the bench itself would leave the bench half used
        if (!_openingSat || !InvulnerabilityWatch.HasFullControl(hero)) return;

        _openingDue = _openingSat = false;
        if (!playerData.IsAct3IntroQueued) return;

        TestEventLog.Log("act3_opening_at_bench", ("scene", CurrentScene));
        StartActThree(gameManager, true);
    }
}
