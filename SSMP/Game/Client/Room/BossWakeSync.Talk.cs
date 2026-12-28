// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using Logger = SSMP.Logging.Logger;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A boss that another player woke while the scene host is not at it would open its talk on the scene host, take their
/// hero and wait for them to press through. For such a wake the parts of its script that act on the hero are left out,
/// and the events they would have ended with are sent instead. The player inside gets no talk.
/// </summary>
internal partial class BossWakeSync {
    /// <summary>Farther from the boss than this, the player is not at the fight.</summary>
    private const float PresentX = 30f, PresentY = 15f;

    /// <summary>After this the script is put back as it was.</summary>
    private const float SkipSeconds = 40f;

    /// <summary>How long a state whose talk is left out has to be active before its end is sent.</summary>
    private const float SkipDelaySeconds = 0.5f;

    private sealed class SkippedTalk {
        public PlayMakerFSM Fsm = null!;
        public readonly List<FsmStateAction> Off = [];
        public string State = "";
        public float Since;
        public float Until;
    }

    private readonly List<SkippedTalk> _skippedTalks = [];

    /// <summary>
    /// Bodies that talk by themselves after their fight, in every game that has the room loaded: the room, and how the
    /// name of the body begins.
    /// </summary>
    private static readonly (string Scene, string Body)[] DefeatTalks = [
        ("Library_13", "Corpse Tormented Trobbio")
    ];

    private const float BodySearchSeconds = 0.5f;

    /// <summary>In a wake: the event is that of a talk with the boss itself.</summary>
    private const string TalkMark = "talk:";

    /// <summary>
    /// A boss that is talked to itself (the Second Sentinel) hears it in the script of the original only: on the copy
    /// of anybody else nothing would answer.
    /// </summary>
    private void HookBossTalks() {
        try {
            var method = typeof(PlayMakerNPC).GetMethod("OnStartDialogue", Members);
            _hooks.Add(new Hook(method, (Action<Action<PlayMakerNPC>, PlayMakerNPC>) ((orig, self) => {
                PlayMakerFSM? copy = null;
                try {
                    copy = AskTalk(self);
                } catch (Exception e) {
                    Logger.Debug($"Could not check a talk with '{self.name}': {e.Message}");
                }

                orig(self);
                // The game switches on the script it tells, which a copy must not run
                if (copy != null) copy.enabled = false;
            })));
        } catch (Exception e) {
            Logger.Warn($"Could not hook the talks with bosses: {e.Message}");
        }
    }

    /// <summary>Ask the scene host if the talk is one with this player's copy of a boss.</summary>
    /// <returns>The copy's script that the talk would tell.</returns>
    private PlayMakerFSM? AskTalk(PlayMakerNPC npc) {
        if (!_connected() || !_entityManager.IsSceneRoleDetermined || _entityManager.IsSceneHost) return null;

        var target = npc.CustomEventTarget
            ? npc.CustomEventTarget
            : typeof(PlayMakerNPC).GetField("dialogueFsm", Members)?.GetValue(npc) as PlayMakerFSM;
        var name = typeof(PlayMakerNPC).GetField("interactEvent", Members)?.GetValue(npc) as string;
        if (!target || string.IsNullOrEmpty(name)) return null;

        if (EntityOf(target!.gameObject) is not { } boss || boss.Object.Client != target.gameObject ||
            !BossRegistry.IsBoss(boss.Type)) {
            return null;
        }

        Ask(boss.Id, target.FsmName, TalkMark + name, 0f);
        return target.enabled ? null : target;
    }

    private PlayMakerFSM? _talkingBody;
    private float _nextBodySearch;

    /// <summary>Leave this player out of the last words of a boss whom they are not at.</summary>
    private void CheckDefeatTalks() {
        if (Time.unscaledTime < _nextBodySearch || !_othersInScene()) return;

        _nextBodySearch = Time.unscaledTime + BodySearchSeconds;
        var scene = CurrentScene;
        var talk = DefeatTalks.FirstOrDefault(t => t.Scene == scene);
        if (talk.Body == null) return;

        // Only found once it is switched on, which is at the death
        var body = UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None).FirstOrDefault(
            f => f.FsmName == "Control" && f.gameObject.name.StartsWith(talk.Body, StringComparison.Ordinal)
        );
        // Decided once, when the body appears
        if (body == null || body == _talkingBody) return;

        _talkingBody = body;
        if (!HostPresent(body.gameObject)) SkipTalk(body);
    }

    private static bool HostPresent(GameObject boss) {
        var hero = HeroController.SilentInstance;
        if (hero == null) return false;

        var offset = hero.transform.position - boss.transform.position;
        return Mathf.Abs(offset.x) <= PresentX && Mathf.Abs(offset.y) <= PresentY;
    }

    /// <summary>
    /// Leave the hero out of this script. Not where it asks a question: an answer is a choice that nobody made.
    /// </summary>
    private bool SkipTalk(PlayMakerFSM fsm) {
        var skip = _skippedTalks.FirstOrDefault(s => s.Fsm == fsm);
        if (skip != null) {
            skip.Until = Time.unscaledTime + SkipSeconds;
            return true;
        }

        skip = new SkippedTalk { Fsm = fsm, Until = Time.unscaledTime + SkipSeconds };
        foreach (var action in fsm.FsmStates.SelectMany(s => s.Actions)) {
            if (action.GetType().Name.StartsWith("DialogueYesNo")) return false;

            if (action.Enabled && (TakesHero(action) || PausesNot(action) || AnimatesHero(fsm, action))) {
                skip.Off.Add(action);
            }
        }

        if (skip.Off.Count == 0) return false;

        foreach (var action in skip.Off) action.Enabled = false;
        _skippedTalks.Add(skip);
        TestEventLog.Log(
            "boss_talk_skipped", ("scene", CurrentScene), ("object", fsm.name), ("actions", skip.Off.Count)
        );
        return true;
    }

    /// <summary>The intro forbidding the pause menu, which only its own end allows again.</summary>
    private static bool PausesNot(FsmStateAction action) =>
        action is HutongGames.PlayMaker.Actions.SetPlayerDataBool set && set.boolName?.Value == "disablePause" &&
        set.value?.Value == true;

    /// <summary>
    /// An animation of the hero. Nobody has taken this hero's animator from them, so one that the script waits for
    /// (Lace's "Challenge Talk End") never ends.
    /// </summary>
    private static bool AnimatesHero(PlayMakerFSM fsm, FsmStateAction action) {
        var type = action.GetType();
        if (!type.Name.StartsWith("Tk2dPlay", StringComparison.Ordinal) &&
            !type.Name.StartsWith("Tk2dWatch", StringComparison.Ordinal)) return false;

        var field = type.GetField("gameObject") ?? type.GetField("Target");
        if (field?.GetValue(action) is not FsmOwnerDefault target) return false;

        var hero = HeroController.SilentInstance;
        return hero != null && fsm.Fsm.GetOwnerDefaultTarget(target) == hero.gameObject;
    }

    private void UpdateSkippedTalks() {
        for (var i = _skippedTalks.Count - 1; i >= 0; i--) {
            var skip = _skippedTalks[i];
            var fsm = skip.Fsm;
            var state = fsm == null ? null : fsm.Fsm.ActiveState;
            // Fighting, out of time or gone: as it was, for a next meeting
            if (state == null || Time.unscaledTime > skip.Until ||
                state.Transitions.Any(t => t.EventName == "TOOK DAMAGE") && state.Actions.All(a => !skip.Off.Contains(a))) {
                Restore(skip);
                _skippedTalks.RemoveAt(i);
                continue;
            }

            if (skip.State != state.Name) {
                skip.State = state.Name;
                skip.Since = Time.unscaledTime;
                continue;
            }

            if (Time.unscaledTime - skip.Since < SkipDelaySeconds) continue;

            foreach (var action in state.Actions) {
                if (!skip.Off.Contains(action)) continue;

                var end = EndOf(action);
                if (end == null || state.Transitions.All(t => t.EventName != end)) continue;

                TestEventLog.Log(
                    "boss_talk_passed", ("scene", CurrentScene), ("object", fsm!.name), ("state", state.Name),
                    ("event", end)
                );
                fsm.SendEvent(end);
                break;
            }
        }
    }

    /// <summary>The event that the left out action would have gone on with.</summary>
    private static string? EndOf(FsmStateAction action) {
        if (action.GetType().Name.StartsWith("RunDialogue")) return "CONVO_END";

        var type = action.GetType();
        var field = type.GetField("finishEvent") ?? type.GetField("animationCompleteEvent") ??
                    type.GetField("AnimationCompleteEvent");
        return (field?.GetValue(action) as FsmEvent)?.Name;
    }

    private static void Restore(SkippedTalk skip) {
        foreach (var action in skip.Off) action.Enabled = true;
    }

    private void ClearSkippedTalks() {
        foreach (var skip in _skippedTalks) Restore(skip);
        _skippedTalks.Clear();
    }
}
