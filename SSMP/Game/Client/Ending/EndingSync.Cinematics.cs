// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using HutongGames.PlayMaker.Actions;
using SSMP.Hooks;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Ending;

/// <summary>
/// The cutscene and the credits of the ending run together: each player waits for the others before the next of these
/// scenes, never longer than a time limit, and the leader's skip counts for all. The way back after them is in
/// EndingSync.WayBack.cs.
/// </summary>
internal partial class EndingSync {
    /// <summary>How long the others are waited for before the next scene.</summary>
    private const float BarrierSeconds = 20f;

    /// <summary>The same, while one of them is still in the extra cutscene that only their save shows.</summary>
    private const float LongBarrierSeconds = 240f;

    /// <summary>
    /// The completion screen waits for a key press without end, and a follower's press takes only themselves. A player
    /// who does not press comes back by themselves after this long.
    /// </summary>
    private const float CompletionSeconds = 60f;

    private const int CutsceneRank = 1;
    private const int ExtraRank = 2;
    private const int CompletionRank = 4;

    /// <summary>The own save has the ending recorded, the main menu is still to come.</summary>
    private bool _recorded;

    /// <summary>Which ending that was.</summary>
    private SaveSlotCompletionIcons.CompletionState _endingType;

    /// <summary>On the way back into the game.</summary>
    private bool _returning;

    private readonly Dictionary<string, int> _reached = new();

    private bool _holdingAtCrash;
    private bool _crashReleased;
    private float _crashDeadline;
    private float _crashSince;

    private int _skips;
    private int _skipRank;
    private bool _skipping;
    private float _sceneSince;
    private float _nextSkip;

    /// <summary>The place of the scenes of the ending in their order, 0 for every other scene.</summary>
    private static int RankOf(string scene) => scene switch {
        "Cinematic_Ending_A" or "Cinematic_Ending_B" or "Cinematic_Ending_C" or "Cinematic_Ending_D" or
            "Cinematic_Ending_E" => CutsceneRank,
        "Cinematic_MrMushroom" => ExtraRank,
        "End_Credits_Scroll" or "End_Credits" => 3,
        "End_Game_Completion" or "PermaDeath_Unlock" => CompletionRank,
        _ => 0
    };

    private void RegisterCinematicHooks() {
        Add(typeof(SetEndingCompleted).GetMethod(nameof(SetEndingCompleted.OnEnter), Members),
            (Action<Action<SetEndingCompleted>, SetEndingCompleted>) OnEndingCompleted);
        Add(typeof(global::GameManager).GetMethod(nameof(global::GameManager.LoadScene), Members, null,
                [typeof(string)], null),
            (Action<Action<global::GameManager, string>, global::GameManager, string>) OnLoadScene);
        Add(typeof(global::GameManager).GetMethod(nameof(global::GameManager.SkipCutscene), Members),
            (Action<Action<global::GameManager>, global::GameManager>) OnSkipCutscene);
        EventHooks.ReturnToMenuInstead = ReturnInstead;
    }

    private void DeregisterCinematicHooks() {
        EventHooks.ReturnToMenuInstead = null;
    }

    private void ResetCinematics() {
        _recorded = false;
        _returning = false;
        _reached.Clear();
        _holdingAtCrash = false;
        _crashReleased = false;
        _skips = 0;
    }

    private void OnEndingCompleted(Action<SetEndingCompleted> orig, SetEndingCompleted self) {
        orig(self);
        if (!_netClient.IsConnected ||
            self.EndingType.Value is not SaveSlotCompletionIcons.CompletionState type ||
            type == SaveSlotCompletionIcons.CompletionState.None) return;

        _recorded = true;
        _endingType = type;
        // For the message to who is elsewhere
        if (type == SaveSlotCompletionIcons.CompletionState.Act2SoulSnare) Send("snared");
        TestEventLog.Log(
            "ending_recorded", ("scene", CurrentScene), ("type", type.ToString()),
            ("object", self.Fsm.GameObject != null ? self.Fsm.GameObject.name : ""), ("fsm", self.Fsm.Name),
            ("state", self.State?.Name ?? "")
        );
    }

    private void OnCinematicScene(string scene) {
        _sceneSince = Time.unscaledTime;
        if (_recorded && RankOf(scene) > 0) {
            TestEventLog.Log("ending_cutscene_started", ("scene", scene), ("players", _participants.Count));
        }
    }

    #region Waiting for each other

    private void OnReached(string sender, int rank) {
        if (!_reached.TryGetValue(sender, out var known) || rank > known) _reached[sender] = rank;
    }

    /// <summary>Whether all others who take part are as far as this, or gone.</summary>
    private bool AllReached(int rank) => _participants.All(name =>
        name == _username() || !IsConnected(name) || _reached.TryGetValue(name, out var at) && at >= rank);

    private bool SomeoneInExtraScene => _reached.Any(p => p.Value == ExtraRank && _participants.Contains(p.Key));

    /// <summary>
    /// The black screen before the first cutscene: hold the sequence until everybody is there.
    /// </summary>
    private bool HoldsAtCrash() {
        if (_crashReleased || !OthersTakePart) return false;
        if (_holdingAtCrash) return true;

        _holdingAtCrash = true;
        _crashSince = Time.unscaledTime;
        _crashDeadline = _crashSince + BarrierSeconds;
        Send("at", Number(CutsceneRank));
        return true;
    }

    private void UpdateCinematics() {
        if (_holdingAtCrash) {
            var all = AllReached(CutsceneRank);
            if (all || Time.unscaledTime > _crashDeadline) {
                _holdingAtCrash = false;
                _crashReleased = true;
                LogTogether(CutsceneRank, _crashSince, !all);
                if (_sequence && _sequence!.ActiveStateName == "Crash") _sequence.SetState("Transition To Ending");
            }
        }

        UpdateSkips();
        LeaveCompletionScreen();
    }

    private void LeaveCompletionScreen() {
        if (_returning || !_recorded || RankOf(CurrentScene) != CompletionRank ||
            Time.unscaledTime - _sceneSince < CompletionSeconds) return;

        var gameManager = global::GameManager.SilentInstance;
        // The same as the screen does when it is closed
        if (gameManager == null || ReturnInstead(true, null) is not { } wayBack) return;

        TestEventLog.Log("ending_completion_timeout", ("scene", CurrentScene));
        gameManager.StartCoroutine(wayBack);
    }

    private static void LogTogether(int rank, float since, bool timeout) {
        TestEventLog.Log(
            "ending_together", ("rank", rank), ("waited", Time.unscaledTime - since), ("timeout", timeout)
        );
    }

    private void OnLoadScene(
        Action<global::GameManager, string> orig, global::GameManager self, string scene
    ) {
        var rank = RankOf(scene);
        if (rank <= CutsceneRank || !_recorded || _role == Role.None || !_netClient.IsConnected || !OthersTakePart) {
            orig(self, scene);
            return;
        }

        Send("at", Number(rank));
        MonoBehaviourUtil.Instance.StartCoroutine(LoadTogether(orig, self, scene, rank));
    }

    private IEnumerator LoadTogether(
        Action<global::GameManager, string> orig, global::GameManager self, string scene, int rank
    ) {
        var since = Time.unscaledTime;
        var timeout = false;
        while (_netClient.IsConnected && !AllReached(rank)) {
            var limit = rank > ExtraRank && SomeoneInExtraScene ? LongBarrierSeconds : BarrierSeconds;
            if (Time.unscaledTime - since > limit) {
                timeout = true;
                break;
            }

            yield return null;
        }

        LogTogether(rank, since, timeout);
        if (self) orig(self, scene);
    }

    #endregion

    #region Skip

    private void OnSkipCutscene(Action<global::GameManager> orig, global::GameManager self) {
        var rank = RankOf(CurrentScene);
        if (_skipping || rank == 0 || _role == Role.None || !_netClient.IsConnected || !OthersTakePart) {
            orig(self);
            return;
        }

        if (_role == Role.Leader) {
            Send("skip", Number(rank));
            TestEventLog.Log("ending_skip_sent", ("scene", CurrentScene));
            orig(self);
            return;
        }

        // The completion screen ends only the own way back, and without the leader everybody is on their own
        if (rank >= CompletionRank || !IsConnected(_leader)) {
            orig(self);
            return;
        }

        self.inputHandler.skippingCutscene = false;
        TestEventLog.Log("ending_skip_ignored", ("scene", CurrentScene));
    }

    private void OnLeaderSkip(int rank) {
        if (rank != _skipRank) _skips = 0;
        _skipRank = rank;
        _skips++;
    }

    /// <summary>Skips of the leader, once the own game is at the same scene and can take them.</summary>
    private void UpdateSkips() {
        if (_skips == 0) return;

        var rank = RankOf(CurrentScene);
        if (rank > _skipRank) {
            _skips = 0;
            return;
        }

        var gameManager = global::GameManager.SilentInstance;
        if (rank != _skipRank || gameManager == null || gameManager.GameState != GameState.CUTSCENE ||
            Time.unscaledTime - _sceneSince < 1f || Time.unscaledTime < _nextSkip) return;

        _skips--;
        _nextSkip = Time.unscaledTime + 1f;
        _skipping = true;
        try {
            TestEventLog.Log("ending_skip_applied", ("scene", CurrentScene));
            gameManager.SkipCutscene();
        } finally {
            _skipping = false;
        }
    }

    #endregion
}
