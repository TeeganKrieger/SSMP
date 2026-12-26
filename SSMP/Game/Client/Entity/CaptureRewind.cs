// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity.Component;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// The Slab jailers carry their victim off: only the captured player leaves, but the jailer stays for the others. Taken
/// over in the middle of that capture, it waits for a hero it does not hold, invincible and with the black wipe up. It
/// is put back into the fight instead.
/// </summary>
internal class CaptureRewind {
    private const string FirstState = "Catch Start";
    private const string LastState = "Start Caged Sequence";

    /// <summary>
    /// A raise of HP this large only serves to make the captor unkillable. No captor has this much HP of its own.
    /// </summary>
    private const int UnkillableRaise = 1000;

    /// <summary>The HP of a captor about which nothing is known: little enough to be killed.</summary>
    private const int UnknownHp = 100;

    /// <summary>What the capture switches on, should it not be found through its actions.</summary>
    private static readonly string[] CaptureObjects = ["Capture Cage", "Cage Rune", "Capture Glow 2", "Black Wipe"];

    /// <summary>
    /// Set while the captor holds somebody. Its death lets go of them and ends there: left on, the kill of those who
    /// stayed is never saved and the captor hangs dying.
    /// </summary>
    private const string HoldsVariable = "Catching Hero";

    private readonly ushort _id;
    private readonly GameObject _host;
    private readonly PlayMakerFSM _fsm;

    /// <summary>The body as the original had it, before the state of the previous host is put on it.</summary>
    private readonly RigidbodyType2D _bodyType;
    private readonly float _gravity;

    private CaptureRewind(ushort id, GameObject host, PlayMakerFSM fsm) {
        _id = id;
        _host = host;
        _fsm = fsm;
        var body = host.GetComponent<Rigidbody2D>();
        _bodyType = body != null ? body.bodyType : RigidbodyType2D.Dynamic;
        _gravity = body != null ? body.gravityScale : 1f;
    }

    /// <summary>For an entity that can capture a player, else null.</summary>
    public static CaptureRewind? For(ushort id, GameObject host, List<PlayMakerFSM> fsms) {
        var fsm = fsms.FirstOrDefault(f => f != null && f.FsmStates.Any(s => s.Name == LastState));
        return fsm == null ? null : new CaptureRewind(id, host, fsm);
    }

    /// <summary>After the takeover: end a capture that was under way.</summary>
    /// <param name="hpBeforeRaise">The HP seen before it jumped up, if this client saw that.</param>
    /// <param name="setupFields">The component that carries the special death of the captor.</param>
    public void Apply(int? hpBeforeRaise, SetupFieldsComponent? setupFields) {
        try {
            var state = _fsm.ActiveStateName;
            var capture = CaptureStates();
            if (!capture.Any(s => s.Name == state)) return;

            var target = StateBefore();
            SwitchOff(capture);

            // Not as the original had them: the previous host's capture was already put on it by the sync
            var health = _host.GetComponent<HealthManager>();
            var wasInvincible = health != null && health.IsInvincible;
            if (health != null) health.IsInvincible = false;
            var collider = _host.GetComponent<Collider2D>();
            if (collider != null) collider.enabled = true;
            var body = _host.GetComponent<Rigidbody2D>();
            if (body != null) {
                body.bodyType = _bodyType;
                body.gravityScale = _gravity;
                body.linearVelocity = Vector2.zero;
            }

            var renderer = _host.GetComponent<Renderer>();
            if (renderer != null) renderer.enabled = true;

            var hp = health != null ? health.hp : 0;
            var source = health != null ? RestoreHp(health, hpBeforeRaise) : "none";

            // On every FSM of the captor: the variables of the previous host were put on all of them
            var held = false;
            foreach (var fsm in _host.GetComponents<PlayMakerFSM>()) {
                if (fsm.FsmVariables.FindFsmBool(HoldsVariable) is not { Value: true } holds) continue;

                holds.Value = false;
                held = true;
            }

            // The catch also gives it a special death, which only letting go of the victim would turn into a real one
            var specialDeath = capture.SelectMany(s => s.Actions).OfType<SetSpecialDeath>()
                                   .Any(a => a.hasSpecialDeath is { IsNone: false, Value: true }) &&
                               setupFields != null && setupFields.EndSpecialDeath();

            _fsm.SetState(target);
            TestEventLog.Log(
                "promoted_capture_rewound",
                ("ssmpId", _id), ("object", _host.name), ("from", state), ("to", target),
                ("now", _fsm.ActiveStateName), ("hpFrom", hp), ("hp", health != null ? health.hp : 0),
                ("hpSource", source), ("hpSeen", hpBeforeRaise), ("initHp", health != null ? health.initHp : 0),
                ("wasInvincible", wasInvincible), ("held", held), ("specialDeath", specialDeath)
            );
        } catch (Exception e) {
            Logger.Warn($"Could not end the capture of entity {_id}: {e}");
        }
    }

    /// <summary>
    /// The capture raises the captor's HP far out of reach and the game leaves it there, as its only victim is carried
    /// off with the room. For those who stay it goes back: by the amount of the FSM's own action, else to what was seen
    /// before the raise. <c>initHp</c> is no measure: a host object that first wakes at the takeover takes the raised HP
    /// as its full HP.
    /// </summary>
    /// <returns>Which of these it was, "none" if the HP was not raised.</returns>
    private string RestoreHp(HealthManager health, int? hpBeforeRaise) {
        if (health.hp <= UnkillableRaise) return "none";

        var raise = _host.GetComponents<PlayMakerFSM>()
            .SelectMany(f => f.FsmStates)
            .SelectMany(s => s.Actions)
            .OfType<AddHP>()
            .Where(a => a.amount is { IsNone: false } && a.amount.Value >= UnkillableRaise &&
                        _fsm.Fsm.GetOwnerDefaultTarget(a.target) == _host)
            .Select(a => EnemyHealthScaler.RealHp(health, a.amount.Value))
            .DefaultIfEmpty(0)
            .Max();

        var hp = health.hp;
        // Caught more than once without a way back in between
        while (raise > 0 && hp > UnkillableRaise && hp > raise) hp -= raise;

        var full = health.initHp;
        string source;
        if (raise > 0 && hp <= UnkillableRaise) {
            source = "action";
        } else if (hpBeforeRaise is { } seen && seen <= UnkillableRaise) {
            hp = seen;
            source = "seen";
        } else {
            hp = full > 0 && full <= UnkillableRaise ? full : UnknownHp;
            source = "full";
        }

        health.hp = hp;
        if (full > UnkillableRaise) health.initHp = hp;
        return source;
    }

    /// <summary>The states from the catch to the end of the capture.</summary>
    private List<FsmState> CaptureStates() {
        var found = new List<FsmState>();
        var queue = new Queue<string>();
        queue.Enqueue(FirstState);
        while (queue.Count > 0) {
            var state = _fsm.GetStateOrNull(queue.Dequeue());
            if (state == null || found.Contains(state) || IsResting(state.Name)) continue;

            found.Add(state);
            foreach (var transition in state.Transitions) queue.Enqueue(transition.ToState);
        }

        if (_fsm.GetStateOrNull(LastState) is { } last && !found.Contains(last)) found.Add(last);

        return found;
    }

    /// <summary>The nearest resting state that leads to the catch, else the start.</summary>
    private string StateBefore() {
        var seen = new HashSet<string> { FirstState };
        var queue = new Queue<string>();
        queue.Enqueue(FirstState);
        while (queue.Count > 0) {
            var name = queue.Dequeue();
            foreach (var state in _fsm.FsmStates) {
                if (!state.Transitions.Any(t => t.ToState == name) || !seen.Add(state.Name)) continue;
                if (IsResting(state.Name)) return state.Name;

                queue.Enqueue(state.Name);
            }
        }

        return _fsm.Fsm.StartState;
    }

    private static bool IsResting(string name) => name.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0;

    private void SwitchOff(List<FsmState> capture) {
        foreach (var action in capture.SelectMany(s => s.Actions).OfType<ActivateGameObject>()) {
            if (action.activate is not { Value: true }) continue;

            var target = _fsm.Fsm.GetOwnerDefaultTarget(action.gameObject);
            if (target != null && target != _host) target.SetActive(false);
        }

        foreach (var child in _host.GetComponentsInChildren<Transform>(true)) {
            if (CaptureObjects.Contains(child.name)) child.gameObject.SetActive(false);
            // The catch switches it off and only the way back to fighting on again
            if (child.name == "Idle Collider") child.gameObject.SetActive(true);
            if (child.name == "Audio Loop RuneWave" && child.GetComponent<AudioSource>() is { } audio) audio.Stop();
        }
    }
}
