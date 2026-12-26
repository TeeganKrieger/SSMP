// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// What the states before the current one have done to the body: kinematic, gravity and collider. A new scene host's
/// original never ran them, and the body state handed over by the previous one can be older than its FSM state (Trobbio
/// taken over under the stage was dynamic and fell through the floor, where his move never arrives). A value counts only
/// if every way that leads to the state agrees on it.
/// </summary>
internal static class StateBodySetup {
    /// <returns>The properties that were set on the body and its collider, described.</returns>
    public static List<string> Apply(GameObject host, IEnumerable<PlayMakerFSM> fsms) {
        var changed = new List<string>();
        var body = host.GetComponent<Rigidbody2D>();
        var fsm = fsms.FirstOrDefault(f => f != null && f.FsmName == "Control");
        if (body == null || fsm == null || fsm.Fsm.ActiveState is not { } current) return changed;

        if (Find(fsm, current, host, Kinematic) is { } kinematic && body.bodyType != RigidbodyType2D.Static) {
            var type = kinematic > 0f ? RigidbodyType2D.Kinematic : RigidbodyType2D.Dynamic;
            if (body.bodyType != type) {
                body.bodyType = type;
                changed.Add($"type={type}");
            }
        }

        if (Find(fsm, current, host, Gravity) is { } gravity && !Mathf.Approximately(body.gravityScale, gravity)) {
            body.gravityScale = gravity;
            changed.Add($"gravity={gravity}");
        }

        if (Find(fsm, current, host, Collider) is { } collider) {
            var enabled = collider > 0f;
            foreach (var one in host.GetComponents<Collider2D>()) {
                if (one.enabled == enabled) continue;

                one.enabled = enabled;
                changed.Add($"collider={enabled}");
            }
        }

        if (body.bodyType != RigidbodyType2D.Static) Stop(fsm, current, host, body, changed);

        return changed;
    }

    /// <summary>Action types (by name part) that may give a body a speed.</summary>
    private static readonly string[] SpeedActionParts = [
        "Velocity", "Accelerate", "Decelerate", "Chase", "AddForce", "Jump", "Fling", "Tween", "Translate",
        "FlyTo", "MoveTowards", "MoveBy", "Buzz", "Walk"
    ];

    /// <summary>
    /// A speed that the states before have stopped: the handed-over one can be older than the FSM state, and a state
    /// that only waits does not stop it again. Trobbio, taken over as he was about to come up from under the stage, slid
    /// on at the speed of the move before and came up behind a gate.
    /// </summary>
    private static void Stop(
        PlayMakerFSM fsm, FsmState current, GameObject host, Rigidbody2D body, List<string> changed
    ) {
        var speed = body.linearVelocity;
        if (speed.x != 0f && IsStopped(fsm, current, host, false)) {
            speed.x = 0f;
            changed.Add("speed_x=0");
        }

        // A body under gravity has gathered a falling speed of its own since
        var falls = body.bodyType == RigidbodyType2D.Dynamic && body.gravityScale != 0f;
        if (speed.y != 0f && !falls && IsStopped(fsm, current, host, true)) {
            speed.y = 0f;
            changed.Add("speed_y=0");
        }

        body.linearVelocity = speed;
    }

    /// <summary>
    /// Whether every way that leads to the state has stopped the body along this axis, with nothing after the stop that
    /// could have moved it again.
    /// </summary>
    private static bool IsStopped(PlayMakerFSM fsm, FsmState current, GameObject host, bool vertical) {
        var seen = new HashSet<string> { current.Name };
        var queue = new Queue<FsmState>();
        queue.Enqueue(current);
        while (queue.Count > 0) {
            var state = queue.Dequeue();
            var stops = false;
            foreach (var action in state.Actions) {
                if (!action.Enabled) continue;

                if (action is SetVelocity2d set && IsOn(fsm, set.gameObject, host)) {
                    var axis = vertical ? set.y : set.x;
                    if (!axis.IsNone) {
                        if (axis.UsesVariable || axis.Value != 0f || set.everyFrame) return false;
                        stops = true;
                    } else if (!set.vector.IsNone) {
                        if (set.vector.UsesVariable || set.vector.Value != Vector2.zero || set.everyFrame) return false;
                        stops = true;
                    }
                } else if (SpeedActionParts.Any(action.GetType().Name.Contains)) {
                    return false;
                }
            }

            if (stops) continue;

            // Entered from anywhere, or a way that begins here: nothing is known
            if (state.Name == fsm.Fsm.StartState ||
                fsm.Fsm.GlobalTransitions.Any(t => t.ToState == state.Name)) return false;

            var before = fsm.Fsm.States.Where(s => s.Transitions.Any(t => t.ToState == state.Name)).ToList();
            if (before.Count == 0) return false;

            foreach (var previous in before) {
                if (seen.Add(previous.Name)) queue.Enqueue(previous);
            }
        }

        return true;
    }

    /// <summary>The value an action gives the property, if it is one that sets it on this object.</summary>
    private delegate float? Setter(PlayMakerFSM fsm, FsmStateAction action, GameObject host, bool left);

    private static float? Kinematic(PlayMakerFSM fsm, FsmStateAction action, GameObject host, bool left) =>
        action is SetIsKinematic2d set && IsOn(fsm, set.gameObject, host) && !set.isKinematic.UsesVariable
            ? set.isKinematic.Value ? 1f : 0f
            : null;

    private static float? Gravity(PlayMakerFSM fsm, FsmStateAction action, GameObject host, bool left) =>
        action is SetGravity2dScale set && IsOn(fsm, set.gameObject, host) && !set.gravityScale.UsesVariable
            ? set.gravityScale.Value
            : null;

    private static float? Collider(PlayMakerFSM fsm, FsmStateAction action, GameObject host, bool left) {
        if (action is not SetCollider set || !IsOn(fsm, set.gameObject, host) || set.active.UsesVariable) return null;

        // Leaving its state has undone it
        return set.active.Value != (left && set.resetOnExit) ? 1f : 0f;
    }

    private static bool IsOn(PlayMakerFSM fsm, FsmOwnerDefault target, GameObject host) =>
        target != null && fsm.Fsm.GetOwnerDefaultTarget(target) == host;

    /// <summary>Back along the transitions from the state, on every way up to the nearest state that sets it.</summary>
    private static float? Find(PlayMakerFSM fsm, FsmState current, GameObject host, Setter setter) {
        // Only a property that the FSM itself switches to and fro: with one value alone, something else (a component,
        // another action) undoes it, and applying it again would leave a boss without its collider
        var values = fsm.Fsm.States
            .SelectMany(s => s.Actions.Where(a => a.Enabled).Select(a => setter(fsm, a, host, false)))
            .Where(v => v != null)
            .Distinct()
            .Count();
        if (values < 2) return null;

        float? found = null;
        var seen = new HashSet<string> { current.Name };
        var queue = new Queue<FsmState>();
        queue.Enqueue(current);
        while (queue.Count > 0) {
            var state = queue.Dequeue();
            float? value = null;
            foreach (var action in state.Actions) {
                if (action.Enabled) value = setter(fsm, action, host, state != current) ?? value;
            }

            if (value != null) {
                if (found != null && !Mathf.Approximately(found.Value, value.Value)) return null;

                found = value;
                continue;
            }

            var before = fsm.Fsm.States.Where(s => s.Transitions.Any(t => t.ToState == state.Name)).ToList();
            // A way that begins here has set nothing: the value is not known
            if (before.Count == 0 || state.Name == fsm.Fsm.StartState) return null;

            foreach (var previous in before) {
                if (seen.Add(previous.Name)) queue.Enqueue(previous);
            }
        }

        return found;
    }
}
