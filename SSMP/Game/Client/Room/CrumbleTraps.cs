// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using UnityEngine;
using PmFsm = HutongGames.PlayMaker.Fsm;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Crumbling platforms and traps that are run by an FSM: the collapsing platforms, the sinking lava ones, the hunters'
/// trap plates and the pilgrims' trip wires. They are told apart by their states, so that all of one kind behave alike.
/// Whether what one player sets off is set off for the others is the world's setting (see RoomSync).
/// </summary>
internal class CrumbleTraps {
    /// <summary>The first part of the pulse that sets one off.</summary>
    public const string PulseType = "crumble";

    /// <summary>The hero sets one off from at most this far.</summary>
    private const float SetOffDistance = 10f;

    /// <param name="Marks">The states that tell the kind.</param>
    /// <param name="Resting">States in which it has not been set off yet.</param>
    /// <param name="Fire">The states another player's game can begin it with, the first if none of them is passed.</param>
    private sealed record Kind(string[] Marks, string[] Resting, string[] Fire);

    private static readonly Kind[] Kinds = [
        // Crumbling platforms that grow back
        new(["Idle", "Crumble Antic"], ["Idle", "Check Collision", "Check Collision 2", "Try H Crumble"],
            ["Crumble Antic", "Break"]),
        // Collapsing floors
        new(["Idle", "Antic Type"], ["Idle"], ["Antic Type"]),
        // Platforms that sink into lava
        new(["Idle", "Drop Antic", "Drop"], ["Idle"], ["Drop Antic"]),
        // Trap plates
        new(["Idle", "Step", "Activate Device"], ["Idle", "Cam Check"], ["Step"]),
        // Trip wires
        new(["Idle", "Snap", "Cog Audio"], ["Idle", "Cam Check", "Cam Check 2"], ["Touch", "Snap"])
    ];

    /// <summary>States that are not the trap going off.</summary>
    private static readonly HashSet<string> Other = ["", "Init", "Pause", "Activate", "Activated"];

    /// <summary>The kind of every FSM that had an event in this room, null for all that are none.</summary>
    private readonly Dictionary<PmFsm, Kind?> _kinds = new();

    public void Clear() => _kinds.Clear();

    /// <summary>A state is about to change. Every change is looked at, however its event came.</summary>
    /// <returns>
    /// The state to tell the others, or null if it is not going off by the local player, and whether it does not wait
    /// again.
    /// </returns>
    public (string? State, bool Once) OnSwitch(PmFsm fsm, FsmState to) {
        if (!_kinds.TryGetValue(fsm, out var kind)) {
            // States are there once the FSM has run, which it has when it changes its state
            var states = fsm.States;
            if (states == null || states.Length == 0) return (null, false);

            kind = Kinds.FirstOrDefault(k => k.Marks.All(m => states.Any(s => s.Name == m)));
            if (kind != null && !IsRoomObject(fsm.FsmComponent)) kind = null;
            _kinds[fsm] = kind;
        }

        if (kind == null || Array.IndexOf(kind.Resting, fsm.ActiveStateName) < 0 ||
            Array.IndexOf(kind.Resting, to.Name) >= 0 || Other.Contains(to.Name)) return (null, false);

        var component = fsm.FsmComponent;
        var hero = HeroController.instance;
        if (!component || !hero || !IsNear(component, hero.transform.position)) return (null, false);

        var state = kind.Fire.Contains(to.Name) ? to.Name : kind.Fire[0];
        return (state, !CanRest(component, kind, state));
    }

    /// <summary>Another player set it off.</summary>
    /// <returns>Whether it is set off here now, and whether it does not wait again (a trip wire, a floor).</returns>
    public (bool Played, bool Once) Play(string path, string fsmName, string state) {
        var owner = RoomSync.FindByPath<Transform>(path);
        var fsm = owner ? owner!.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == fsmName) : null;
        if (!fsm || !fsm!.isActiveAndEnabled || !IsRoomObject(fsm)) return (false, false);

        var kind = Kinds.FirstOrDefault(k => k.Marks.All(m => fsm.FsmStates.Any(s => s.Name == m)));
        if (kind == null || Array.IndexOf(kind.Resting, fsm.ActiveStateName) < 0 || !kind.Fire.Contains(state) ||
            fsm.FsmStates.All(s => s.Name != state)) return (false, false);

        fsm.SetState(state);
        return (true, !CanRest(fsm, kind, state));
    }

    /// <summary>Whether it can wait to be set off again, from the state it went off with.</summary>
    private static bool CanRest(PlayMakerFSM fsm, Kind kind, string from) {
        var states = fsm.FsmStates.ToDictionary(s => s.Name);
        var seen = new HashSet<string>();
        var open = new Stack<string>();
        open.Push(from);
        while (open.Count > 0) {
            var name = open.Pop();
            if (!seen.Add(name) || !states.TryGetValue(name, out var state)) continue;
            if (name == "Idle") return true;

            foreach (var transition in state.Transitions) open.Push(transition.ToState);
        }

        return false;
    }

    private static bool IsRoomObject(PlayMakerFSM fsm) =>
        fsm && fsm.gameObject.scene.name != "DontDestroyOnLoad" &&
        !fsm.GetComponentInParent<HealthManager>(true) &&
        RegisterRelay.IsSyncedEntity?.Invoke(fsm.gameObject) != true;

    private static bool IsNear(Component component, Vector3 position) =>
        Vector2.Distance(component.transform.position, position) < SetOffDistance ||
        component.GetComponentsInChildren<Collider2D>().Any(c =>
            c.enabled && Vector2.Distance(c.bounds.ClosestPoint(position), position) < SetOffDistance / 2f);
}
