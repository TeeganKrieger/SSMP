// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using PmFsm = HutongGames.PlayMaker.Fsm;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The pillars of falling lava. Each set runs in a circle of its own from the moment the room is loaded, so every game
/// has them at another point. The scene host tells at each new round that it begins, and the others begin theirs
/// if they are not about there.
/// </summary>
internal static class LavaFalls {
    /// <summary>The first part of the pulse.</summary>
    public const string PulseType = "lavafall";

    /// <summary>The state that begins a round.</summary>
    private const string Start = "Lava 1";

    /// <summary>A game this close to the start of a round is left as it is.</summary>
    private const float Tolerance = 0.25f;

    /// <returns>Whether this is a set of lava pillars that is not at the start of its round.</returns>
    public static bool IsBeforeStart(PmFsm fsm) =>
        fsm.ActiveStateName is { } state && state.StartsWith("Lava ", System.StringComparison.Ordinal) &&
        state != Start && fsm.GameObjectName.Contains("Lava");

    public static bool HasStarted(PmFsm fsm) => fsm.ActiveStateName == Start;

    /// <returns>Whether the set here was put to the start of a round.</returns>
    public static bool Play(string path) {
        var owner = RoomSync.FindByPath<Transform>(path);
        var component = owner
            ? owner!.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmStates.Any(s => s.Name == Start))
            : null;
        if (!component || !component!.isActiveAndEnabled) return false;

        var fsm = component.Fsm;
        var active = fsm.ActiveState;
        // Not started yet, or ended for good
        if (active == null || !active.Name.StartsWith("Lava ", System.StringComparison.Ordinal) ||
            active.Transitions.Length == 0) return false;

        var elapsed = active.Name == Start && active.StateTime < Tolerance;
        if (elapsed || Remaining(fsm, active) < Tolerance) return false;

        component.SetState(Start);
        return true;
    }

    /// <summary>The time until the round starts again.</summary>
    private static float Remaining(PmFsm fsm, FsmState state) {
        var time = -state.StateTime;
        for (var i = 0; i < fsm.States.Length; i++) {
            time += state.Actions.OfType<Wait>().Select(w => w.time.Value).FirstOrDefault();
            var next = state.Transitions.FirstOrDefault()?.ToState;
            if (next == null || next == Start) return time;

            state = fsm.GetState(next);
            if (state == null) break;
        }

        return float.MaxValue;
    }
}
