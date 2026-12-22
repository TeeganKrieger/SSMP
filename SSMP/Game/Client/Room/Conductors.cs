using System;
using System.Collections.Generic;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A room object that runs a fight but is no synced entity. It runs on the scene host only (on the others it stays
/// idle, two of them would both give orders), so what it tells the room is sent to the others.
/// </summary>
/// <param name="Scene">The room.</param>
/// <param name="Object">The name of the object.</param>
/// <param name="Fsm">The name of its FSM.</param>
/// <param name="Idle">The state it waits in until the fight starts.</param>
/// <param name="Rolled">Events that make the receiver roll: sent with a seed, and never repeated for a late entrant.
/// </param>
/// <param name="Registers">Register events of the conductor that the others need.</param>
/// <param name="ShownStates">States whose sights and sounds the others replay.</param>
/// <param name="Resume">For a new scene host: the state to continue in (null: none) after the last state of the old
/// host and its phase.</param>
internal sealed record Conductor(
    string Scene,
    string Object,
    string Fsm,
    string Idle,
    string[] Rolled,
    string[] Registers,
    string[] ShownStates,
    Func<string, int, string?> Resume
);

/// <summary>The fights that are known to have a conductor.</summary>
internal static class Conductors {
    public static readonly Conductor[] All = [
        new(
            "Cog_Dancers", "Dancer Control", "Control", "Dormant",
            ["ATTACK"],
            ["DANCER STUNNED"],
            ["Light Open", "Beat Start Pause", "Death Pause", "Final Kill", "Combo Look"],
            ResumeDancers
        )
    ];

    private static readonly HashSet<string> DancerIntro = [
        "Gate Close", "Light Open", "Beat Start Pause", "Pendulum Prepare", "Beat Start"
    ];

    /// <summary>Between two phases and in the deaths the next step is in the state itself.</summary>
    private static readonly HashSet<string> DancerBetween = [
        "Dancers Stunned", "Return Dancers", "Phase Check", "Set Phase 2", "Set Phase 3", "Dancer Death",
        "Check Killed", "Death Pause", "Set Final Phase"
    ];

    private static string? ResumeDancers(string state, int phase) {
        if (state is "Init" or "Deactivate Positions" or "Encountered?" or "Wait" or "Dormant") return null;
        if (state is "Final Kill" or "End") return "End";
        if (DancerIntro.Contains(state)) return "Gate Close";
        if (DancerBetween.Contains(state)) return state;
        // In the middle of a pattern: the phase from its start
        return "Start Phase " + System.Math.Max(1, System.Math.Min(phase, 4));
    }
}
