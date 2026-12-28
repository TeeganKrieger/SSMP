// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Entity.Action;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A boss that waits in its own FSM for the hero to touch one of its ranges (Trigger2dEvent). The physics of the scene
/// host only know the own hero there, so the other players of the room are tested against the range here. An event that
/// would take the control of the hero or start a talk is left alone: it would hold a scene host who did not walk in. The
/// first meetings of <see cref="MeetsHostAnywhere"/> are the exception.
/// </summary>
internal partial class BossWakeSync {
    /// <summary>How many states are followed after a range event before it counts as harmless.</summary>
    private const int MaxFollowed = 40;

    private static readonly string[] ReleaseCalls = [
        "RelinquishControl", "RelinquishControlNotVelocity", "StopAnimationControl"
    ];

    /// <summary>
    /// First meetings that only turn the hero and talk to them, and never walk them anywhere. They are in the boss's
    /// own script, so only the scene host can have them: left alone, nobody else could ever start the fight. The scene
    /// host, who is in the room, gets the meeting where they stand.
    /// </summary>
    private static readonly HashSet<(string Scene, string Boss)> MeetsHostAnywhere = [
        ("Bone_East_12", "Lace Boss1"), ("Library_13", "Trobbio"), ("Library_13", "Tormented Trobbio")
    ];

    /// <summary>Why the scene host can not be given a meeting right now, or null.</summary>
    private static string? HostBusy() {
        var hero = HeroController.SilentInstance;
        if (RoarStun.WhyNot(hero) is { } why) return why;

        return hero!.controlReqlinquished || BossDeathManager.IsHolding || Spectate.WorldSpectator.IsSpectating
            ? "held" : null;
    }

    /// <summary>Who stood in which range, and in which state of the boss that was seen.</summary>
    private readonly Dictionary<(ushort Id, PlayMakerFSM Fsm), (string State, HashSet<(FsmStateAction, GameObject)> Inside)>
        _inRange = new();

    private readonly HashSet<(ushort, string, string)> _skippedRanges = [];

    private void ClearRanges() {
        _inRange.Clear();
        _skippedRanges.Clear();
    }

    /// <summary>
    /// Ranges of a boss that are no FSM action but a component which tells the FSM of the boss (Lace 1). For anybody
    /// but the scene host that is the switched-off FSM of their copy.
    /// </summary>
    private void HookEntryRanges() {
        try {
            _hooks.Add(new Hook(
                typeof(SendFSMEventOnEntry).GetMethod("OnTriggerEnter2D", Members),
                (Action<Action<SendFSMEventOnEntry, Collider2D>, SendFSMEventOnEntry, Collider2D>) (
                    (orig, self, collision) => {
                        orig(self, collision);
                        if (!_connected() || !self.fsm || string.IsNullOrEmpty(self.fsmEvent)) return;

                        if (EntityOf(self.fsm.gameObject) is { } boss && BossRegistry.IsBoss(boss.Type)) {
                            Ask(boss.Id, self.fsm.FsmName, self.fsmEvent, 0f);
                        }
                    })
            ));
        } catch (Exception e) {
            Logging.Logger.Warn($"Could not hook SendFSMEventOnEntry: {e.Message}");
        }
    }

    /// <summary>Whether a boss has not been harmed and is not dead: it may still wait for its fight.</summary>
    private bool IsUnharmed(ushort id, GameObject host) {
        var health = host.GetComponent<HealthManager>();
        return health == null || !health.isDead && !_harmed.Contains(id);
    }

    /// <summary>Scene host: the ranges of waiting bosses against the other players of the room.</summary>
    private void CheckBossRanges() {
        if (!_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost || !_othersInScene()) {
            _inRange.Clear();
            return;
        }

        List<GameObject>? others = null;
        // A copy: a boss that wakes can summon, which adds entities
        foreach (var boss in _entityManager.ActiveEntities.Where(e => BossRegistry.IsBoss(e.Type)).ToList()) {
            if (_dead.Contains(boss.Id)) continue;

            var host = boss.Object.Host;
            if (host == null || !host.activeInHierarchy || !IsUnharmed(boss.Id, host)) continue;

            foreach (var fsm in host.GetComponents<PlayMakerFSM>()) {
                if (!fsm.isActiveAndEnabled) continue;

                var key = (boss.Id, fsm);
                var state = fsm.Fsm.ActiveState;
                if (state == null || !state.Actions.Any(a => a is Trigger2dEvent)) {
                    // What was seen is over: who is inside on the return has not walked in
                    _inRange.Remove(key);
                    continue;
                }

                var seenBefore = _inRange.TryGetValue(key, out var seen) && seen.State == state.Name;
                if (!seenBefore) _inRange[key] = seen = (state.Name, []);

                others ??= OtherPlayers();
                CheckStateRanges(boss, fsm, state, others, seen.Inside, seenBefore);
            }
        }
    }

    /// <summary>The other players of the room who are there: spectators are hidden, dead ones do not count.</summary>
    private static List<GameObject> OtherPlayers() {
        var hero = HeroController.SilentInstance;
        return PlayerTargetRegistry.GetTrackedPlayers()
                                   .Where(p => p != null && p.activeInHierarchy &&
                                               (hero == null || p != hero.gameObject) &&
                                               !PlayerTargetRegistry.IsPlayerDead(p))
                                   .ToList();
    }

    private void CheckStateRanges(
        Entity.Entity boss, PlayMakerFSM fsm, FsmState state, List<GameObject> others,
        HashSet<(FsmStateAction, GameObject)> inside, bool seenBefore
    ) {
        foreach (var action in state.Actions) {
            if (action is not Trigger2dEvent { Enabled: true } trigger || trigger.sendEvent == null) continue;
            // Only ranges for the hero: not the one a nail attack makes a boss flinch with
            if (trigger.collideTag is { IsNone: false } tag && !string.IsNullOrEmpty(tag.Value) &&
                tag.Value != "Player") continue;

            // Enter 0, stay 1, exit 2
            var kind = (int) trigger.trigger;
            if (kind > 1) continue;

            var eventName = trigger.sendEvent.Name;
            var next = state.Transitions.FirstOrDefault(t => t.EventName == eventName)?.ToState;
            if (next == null) continue;

            var range = fsm.Fsm.GetOwnerDefaultTarget(trigger.gameObject);
            if (range == null || !range.activeInHierarchy) continue;

            var colliders = range.GetComponents<Collider2D>();
            foreach (var player in others) {
                var id = (action, player);
                if (!Touches(colliders, player)) {
                    inside.Remove(id);
                    continue;
                }

                // An enter trigger only reacts to one who walks in while the boss waits (not after a declined offer)
                var entered = inside.Add(id);
                if (kind == 0 && (!entered || !seenBefore)) continue;

                var takes = StateThatTakesHero(fsm, next);
                // Not on a scene host who is away: the talk is left out and the boss woken
                if (takes != null && !HostPresent(boss.Object.Host) && SkipTalk(fsm)) takes = null;

                if (takes != null && MeetsHostAnywhere.Contains((CurrentScene, fsm.gameObject.name))) {
                    if (HostBusy() is { } busy) {
                        // Asked again as long as the player stands there
                        inside.Remove(id);
                        if (_skippedRanges.Add((boss.Id, state.Name, busy))) {
                            TestEventLog.Log(
                                "boss_meet_waits", ("scene", CurrentScene), ("ssmpId", boss.Id), ("why", busy)
                            );
                        }

                        break;
                    }
                } else if (takes != null) {
                    if (_skippedRanges.Add((boss.Id, state.Name, eventName))) {
                        TestEventLog.Log(
                            "boss_range_skipped", ("scene", CurrentScene), ("ssmpId", boss.Id),
                            ("state", state.Name), ("fsmEvent", eventName), ("takesHeroIn", takes)
                        );
                    }

                    break;
                }

                if (_applied.TryGetValue((boss.Id, eventName), out var last) &&
                    Time.unscaledTime - last < ApplySeconds) return;

                _applied[(boss.Id, eventName)] = Time.unscaledTime;
                TestEventLog.Log(
                    "boss_range_wake", ("scene", CurrentScene), ("ssmpId", boss.Id), ("type", boss.Type.ToString()),
                    ("state", state.Name), ("fsmEvent", eventName), ("range", range.name)
                );
                fsm.SendEvent(eventName);
                return;
            }
        }
    }

    /// <summary>The collider test that the physics does for the own hero.</summary>
    private static bool Touches(Collider2D[] range, GameObject player) {
        var body = player.GetComponent<Collider2D>();
        return body != null && body.enabled &&
               range.Any(c => c.enabled && c.Distance(body) is { isValid: true, isOverlapped: true });
    }

    /// <summary>
    /// Follow the states from <paramref name="start"/> up to the fight (its music starts, or the boss can be hurt into
    /// another state) and return the first that takes the hero or talks to them, or null.
    /// </summary>
    private static string? StateThatTakesHero(PlayMakerFSM fsm, string start) {
        var open = new Queue<string>([start]);
        var seen = new HashSet<string>();
        while (open.Count > 0 && seen.Count < MaxFollowed) {
            var name = open.Dequeue();
            if (!seen.Add(name)) continue;

            var state = fsm.FsmStates.FirstOrDefault(s => s.Name == name);
            if (state == null || state.Transitions.Any(t => t.EventName == "TOOK DAMAGE")) continue;

            if (state.Actions.Any(a => a.Enabled && TakesHero(a))) return name;
            if (state.Actions.Any(a => a.Enabled && a is ApplyMusicCue)) continue;

            foreach (var transition in WaysOn(fsm, state, seen)) open.Enqueue(transition.ToState);
        }

        return null;
    }

    /// <summary>
    /// The transitions a state can take. A test of the player data, or of a variable that nothing on the way changes,
    /// goes one way only: the way it would go now.
    /// </summary>
    private static IEnumerable<FsmTransition> WaysOn(PlayMakerFSM fsm, FsmState state, HashSet<string> seen) {
        var never = new HashSet<string>();
        foreach (var action in state.Actions) {
            if (!action.Enabled) continue;

            bool value;
            FsmEvent? yes, no;
            switch (action) {
                case PlayerDataBoolTest test:
                    value = PlayerData.instance.GetBool(test.boolName.Value);
                    (yes, no) = (test.isTrue, test.isFalse);
                    break;
                case BoolTest test when test.boolVariable != null && !IsSetIn(fsm, test.boolVariable.Name, seen):
                    value = test.boolVariable.Value;
                    (yes, no) = (test.isTrue, test.isFalse);
                    break;
                default:
                    continue;
            }

            var sent = (value ? yes : no)?.Name;
            if (sent != null && state.Transitions.Any(t => t.EventName == sent)) {
                return state.Transitions.Where(t => t.EventName == sent);
            }

            if ((value ? no : yes)?.Name is { } other) never.Add(other);
        }

        return state.Transitions.Where(t => !never.Contains(t.EventName));
    }

    /// <summary>Whether an action of the given states writes the variable (any but the tests of it).</summary>
    private static bool IsSetIn(PlayMakerFSM fsm, string variable, HashSet<string> states) =>
        !string.IsNullOrEmpty(variable) && fsm.FsmStates.Where(s => states.Contains(s.Name))
            .SelectMany(s => s.Actions)
            .Any(a => a.Enabled && a is not BoolTest && a.GetType().GetFields().Any(
                f => f.GetValue(a) is FsmBool { UseVariable: true } used && used.Name == variable
            ));

    private static bool TakesHero(FsmStateAction action) {
        var type = action.GetType().Name;
        if (type.StartsWith("RunDialogue") || type.StartsWith("DialogueYesNo") || type.StartsWith("MoveHero") ||
            type.StartsWith("HeroTurn")) return true;

        return action switch {
            RunFSM run => run.fsmTemplateControl?.fsmTemplate is { } template && template != null &&
                          template.name.Contains("hero_control"),
            SendMessage message => ReleaseCalls.Contains(message.functionCall?.FunctionName),
            CallMethodProper call => ReleaseCalls.Contains(call.methodName?.Value),
            _ => false
        };
    }
}
