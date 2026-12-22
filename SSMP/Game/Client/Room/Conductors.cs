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
/// host and its phase. "End": the fight is over.</param>
/// <param name="StartEvent">The event that makes the idle conductor start the fight.</param>
/// <param name="Talk">The talk that sends that event (null: walking into a range does).</param>
internal sealed record Conductor(
    string Scene,
    string Object,
    string Fsm,
    string Idle,
    string[] Rolled,
    string[] Registers,
    string[] ShownStates,
    Func<string, int, string?> Resume,
    string StartEvent = "ENTER",
    StartTalk? Talk = null
);

/// <summary>
/// A room NPC whose talk starts a fight. When the fight runs, the NPC of everybody who did not end the talk goes on as
/// it does in a rematch: no talk, the NPC leaves, the doors close.
/// </summary>
/// <param name="Object">The name of the NPC.</param>
/// <param name="Fsm">The name of its FSM.</param>
/// <param name="Ready">The state it waits in for a player.</param>
/// <param name="Talking">States in which this player is talking.</param>
/// <param name="Skip">The first state of the rematch path.</param>
/// <param name="Prepare">The state whose switched objects the rematch path needs.</param>
internal sealed record StartTalk(
    string Object,
    string Fsm,
    string Ready,
    string[] Talking,
    string Skip,
    string Prepare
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
        ),
        // Clover Dancers: started by the talk with the Green Prince
        new(
            "Clover_10", "Dancer Control", "Control", "Dormant",
            ["ATTACK"],
            ["DANCER STUNNED"],
            ["Music", "Dancer Death", "Death Pause", "Final Kill Pause"],
            ResumeClover,
            "BATTLE START",
            new StartTalk(
                "Green Prince Boss NPC", "Dialogue", "Wait for Enter",
                ["Take Hero Control", "Turn Hero", "Convo 1", "Turn To Hornet", "Convo 2"],
                "Encountered Start", "Encountered?"
            )
        )
    ];

    private static readonly HashSet<string> CloverIntro = [
        "Activate Dancers", "Gate Close", "Beat Start", "Windup 1", "Wait", "Music"
    ];

    private static readonly HashSet<string> DancerIntro = [
        "Gate Close", "Light Open", "Beat Start Pause", "Pendulum Prepare", "Beat Start"
    ];

    /// <summary>Between two phases and in the deaths the next step is in the state itself.</summary>
    private static readonly HashSet<string> DancerBetween = [
        "Dancers Stunned", "Return Dancers", "Phase Check", "Set Phase 2", "Set Phase 3", "Dancer Death",
        "Check Killed", "Death Pause", "Set Final Phase"
    ];

    private static string? ResumeClover(string state, int phase) {
        if (state is "Init" or "Deactivate Positions" or "Encountered?" or "Dormant") return null;
        if (state is "Final Kill Pause" or "End") return "End";
        if (CloverIntro.Contains(state)) return "Activate Dancers";
        if (DancerBetween.Contains(state)) return state;
        return "Start Phase " + System.Math.Max(1, System.Math.Min(phase, 4));
    }

    private static string? ResumeDancers(string state, int phase) {
        if (state is "Init" or "Deactivate Positions" or "Encountered?" or "Wait" or "Dormant") return null;
        if (state is "Final Kill" or "End") return "End";
        if (DancerIntro.Contains(state)) return "Gate Close";
        if (DancerBetween.Contains(state)) return state;
        // In the middle of a pattern: the phase from its start
        return "Start Phase " + System.Math.Max(1, System.Math.Min(phase, 4));
    }
}
