// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// The parts an enemy leaves behind in the room when it starts: its home, its alert ranges and the like, which it takes
/// off itself (<c>SetParent</c> to nothing) before it moves. An original that takes over as scene host may never have
/// run those states, so they would be let go of where it is now, or go along with it: Rock Roller then walks towards a
/// home beyond the edge of its ledge. Remembers where they belong while the original still stands where the room put it
/// and puts them there at a takeover.
/// </summary>
internal class DetachedParts {
    private readonly record struct Part(PlayMakerFSM Fsm, string Variable, GameObject Object, Vector3 Home, bool Moves);

    private readonly record struct Range(PlayMakerFSM Fsm, string Variable, AlertRange Component);

    private readonly ushort _id;
    private readonly GameObject _host;
    private readonly List<Part> _parts = [];
    private readonly List<Range> _ranges = [];

    public DetachedParts(ushort id, GameObject host, IEnumerable<PlayMakerFSM> fsms) {
        _id = id;
        _host = host;

        foreach (var fsm in fsms) {
            try {
                Remember(fsm);
            } catch (Exception e) {
                Logging.Logger.Warn($"Could not look for the detached parts of '{host.name}': {e.Message}");
            }
        }
    }

    private void Remember(PlayMakerFSM fsm) {
        // Children that the states themselves look up, before anything lets go of them
        var children = new Dictionary<string, GameObject>();

        foreach (var action in SetupStates(fsm).SelectMany(s => s.Actions)) {
            if (!action.Enabled) continue;

            switch (action) {
                case FindNamedChild find:
                    var child = Target(fsm, find.gameObject)?.transform.Find(find.storeResult.Name);
                    if (child != null) children[find.storeResult.Name] = child.gameObject;
                    break;
                case FindAlertRange find:
                    var parent = Target(fsm, find.target);
                    var range = parent == null ? null : AlertRange.Find(parent, find.childName);
                    range ??= fsm.FsmVariables.FindFsmObject(find.storeResult.Name)?.Value as AlertRange;
                    if (range != null) _ranges.Add(new Range(fsm, find.storeResult.Name, range));
                    break;
                case SetParent detach when detach.parent == null || detach.parent.Value == null:
                    if (detach.gameObject.OwnerOption == OwnerDefaultOption.UseOwner) break;

                    var name = detach.gameObject.GameObject.Name;
                    var part = fsm.FsmVariables.FindFsmGameObject(name)?.Value;
                    if (part == null) children.TryGetValue(name, out part);
                    // Its own child, or let go of already
                    if (part == null || part == _host ||
                        part.transform.parent != null && !part.transform.IsChildOf(_host.transform)) {
                        break;
                    }

                    _parts.Add(new Part(fsm, name, part, part.transform.position, IsMoved(fsm, name)));
                    break;
            }
        }
    }

    /// <summary>
    /// The states the enemy runs when it comes into the room: those from the start state for as long as there is only
    /// one way on, and the ones a takeover runs again (<see cref="EntityInitializer.InitializeFsm"/>).
    /// </summary>
    private static IEnumerable<FsmState> SetupStates(PlayMakerFSM fsm) {
        var states = new HashSet<FsmState>();
        var state = fsm.GetStateOrNull(fsm.Fsm.StartState);
        while (state != null && states.Add(state)) {
            state = state.Transitions.Length == 1 ? fsm.GetStateOrNull(state.Transitions[0].ToState) : null;
        }

        states.UnionWith(fsm.FsmStates.Where(s => EntityInitializer.IsInitState(s.Name)));
        return states;
    }

    private static GameObject? Target(PlayMakerFSM fsm, FsmOwnerDefault target) =>
        target.OwnerOption == OwnerDefaultOption.UseOwner
            ? fsm.gameObject
            : fsm.FsmVariables.FindFsmGameObject(target.GameObject.Name)?.Value;

    /// <summary>Whether the FSM moves the part about later, so that where it is now is where it should be.</summary>
    private static bool IsMoved(PlayMakerFSM fsm, string variable) =>
        fsm.FsmStates.SelectMany(s => s.Actions).Any(action => {
            var type = action.GetType();
            if (!type.Name.StartsWith("SetPosition", StringComparison.Ordinal) &&
                !type.Name.StartsWith("Translate", StringComparison.Ordinal) &&
                !type.Name.StartsWith("FollowObject", StringComparison.Ordinal)) {
                return false;
            }

            return type.GetField("gameObject")?.GetValue(action) is FsmOwnerDefault {
                OwnerOption: OwnerDefaultOption.SpecifyGameObject
            } moved && moved.GameObject.Name == variable;
        });

    /// <summary>Puts the parts where they belong and gives the FSMs back what they found there.</summary>
    public void Restore() {
        foreach (var part in _parts) {
            if (part.Object == null || part.Fsm == null) continue;

            var transform = part.Object.transform;
            var attached = transform.parent != null && transform.IsChildOf(_host.transform);
            var from = transform.position;
            if (attached) transform.SetParent(null, true);
            if (attached || !part.Moves) transform.position = part.Home;

            var variable = part.Fsm.FsmVariables.FindFsmGameObject(part.Variable);
            if (variable != null) variable.Value = part.Object;

            if (!attached && (from - transform.position).sqrMagnitude < 0.01f) continue;

            TestEventLog.Log(
                "promoted_part_placed",
                ("ssmpId", _id), ("object", _host.name), ("part", part.Object.name), ("attached", attached),
                ("from", from.ToString()), ("to", transform.position.ToString())
            );
        }

        foreach (var range in _ranges) {
            if (range.Component == null || range.Fsm == null) continue;

            var variable = range.Fsm.FsmVariables.FindFsmObject(range.Variable);
            if (variable != null) variable.Value = range.Component;
        }
    }
}
