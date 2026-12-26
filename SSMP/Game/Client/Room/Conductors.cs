// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;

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
/// <param name="AlsoShown">More action types of the shown states that are replayed, for this fight only.</param>
/// <param name="Prepare">For a new scene host: fill in what the conductor set in the states before the one it
/// continues in.</param>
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
    StartTalk? Talk = null,
    string[]? AlsoShown = null,
    Action<PlayMakerFSM, string>? Prepare = null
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
            ResumeDancers,
            Prepare: PrepareDancers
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
            ),
            Prepare: PrepareDancers
        ),
        // Bell Eater: the body walls, the camera and the Bell Beast of the end are told by the room
        new(
            "Bellway_Centipede_Arena", "Centipede Control", "Control", "Dormant",
            [],
            ["TENSION END", "ARENA START", "SEGMENTS THRASH"],
            [
                "Body R Up", "Intro Cam", "Body L Down", "Roar Head Up", "Intro Roar", "Intro Roar End",
                "Start Pause", "To P2 Pause", "To P2", "Set Wide", "Death Head Antic", "Death Head Up", "Death Head Roar",
                "Bellbeast Jumps In", "Bell Beast Connect", "Yank Wall L", "Shake Sequence", "Spit Head Out",
                "Bell Best Appear"
            ],
            ResumeCentipede,
            AlsoShown: [
                "Tk2dPlayAnimation", "Tk2dPlayAnimationWithEvents", "SetMeshRenderer", "DisplayBossTitle",
                "AudioPlaySimple", "PlayParticleEmitter", "StopParticleEmitter", "PlayParticleEmitterInState",
                "StartRoarEmitter", "FreezeMoment", "SendMessage", "SpawnObjectFromGlobalPool", "Translate",
                "RecordJournalKill"
            ],
            Prepare: PrepareCentipede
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

    private static string? ResumeCentipede(string state, int phase) => state switch {
        "Init" or "Briefly Activate Bell Beast NPC" or "Dormant" => null,
        "Bell Best Appear" => "End",
        // The intro from its start
        "Set HP" or "Body R Up" or "Intro Cam" or "Body L Down" or "Roar Head Up" or "Intro Roar" or
            "Intro Roar End" or "Start Pause" or "Battle Start" => "Set HP",
        "To P2 Pause" or "To P2" => "To P2",
        // Sets the two parts free again
        "Set Wide" or "P2" => "Set Wide",
        _ => state
    };

    /// <summary>The states of the Bell Eater while the arena is still narrow.</summary>
    private static readonly HashSet<string> CentipedeNarrow = ["Set HP", "P1", "Wait For Clear", "To P2"];

    /// <summary>
    /// The phase limits are computed at the start of the intro, from the full HP of both parts. In the wide arena the
    /// two parts look for places far from each other, which the narrow one does not have: they would search forever.
    /// </summary>
    private static void PrepareCentipede(PlayMakerFSM conductor, string state) {
        if (!CentipedeNarrow.Contains(state) && conductor.FsmVariables.FindFsmString("Arena Size") is { } size) {
            size.Value = "Wide";
        }

        var total = 0;
        var left = 0;
        foreach (var name in new[] { "Head", "Butt" }) {
            var part = conductor.FsmVariables.FindFsmGameObject(name)?.Value;
            var health = part == null ? null : part.GetComponent<HealthManager>();
            if (health == null) return;

            total += EnemyHealthScaler.UnscaledMaxHp(health);

            // Read in the intro. The phases read it only from their second frame on: a zero would end them at once
            var hp = EnemyHealthScaler.UnscaledHp(health);
            left += hp;
            if (conductor.FsmVariables.FindFsmInt(name + " HP") is { } current) current.Value = hp;
        }

        if (conductor.FsmVariables.FindFsmInt("Total HP") is { } sum) sum.Value = left;

        if (conductor.FsmVariables.FindFsmInt("P1 HP") is { } first) first.Value = (int) (total * 0.75f);
        if (conductor.FsmVariables.FindFsmInt("P2 HP") is { } second) second.Value = (int) (total * 0.4f);
    }

    /// <summary>
    /// The stunned dancer writes itself into the conductor, which only happened on the previous scene host. The death
    /// is ordered from there: without it nobody dies and the fight stays in "Dancer Death" for good. The one that is
    /// already dying or stunned by its stagger comes first, else "Dancer A", who in Verdania leaves the body that ends
    /// the fight.
    /// </summary>
    private static void PrepareDancers(PlayMakerFSM conductor, string state) {
        CountDeadDancer(conductor, state);

        var stunned = conductor.FsmVariables.FindFsmGameObject("Stunned Dancer");
        if (stunned == null || stunned.Value != null) return;

        var dancers = conductor.GetComponentsInChildren<HealthManager>(true)
                               .Where(h => h.name.StartsWith("Dancer ", StringComparison.Ordinal))
                               .ToList();
        // In Verdania the first death is the end: whoever is left fades away and must not be killed too
        if (conductor.gameObject.scene.name.StartsWith("Clover", StringComparison.Ordinal) &&
            dancers.Any(h => h.isDead || h.hp <= 0)) return;

        var dancer = dancers.Where(h => !h.isDead && h.hp > 0 && h.gameObject.activeInHierarchy &&
                                        !InState(h, "Fade Away"))
                            .OrderBy(h => InState(h, "Death Stagger", "Death Steam", "Death Blow") ? 0 :
                                InState(h, "Stun Stagger", "Die Ready") ? 1 : 2)
                            .ThenBy(h => h.name, StringComparer.Ordinal)
                            .FirstOrDefault();
        if (dancer == null) return;

        stunned.Value = dancer.gameObject;
        TestEventLog.Log("conductor_stunned_dancer_filled", ("dancer", dancer.name), ("state", state));
    }

    /// <summary>
    /// The Cogwork Dancers die one after the other, and "Check Killed" counts them. The first death was only counted on
    /// the previous scene host: without it the second would pass for the first, and a last phase without dancers would
    /// start behind closed gates.
    /// </summary>
    private static void CountDeadDancer(PlayMakerFSM conductor, string state) {
        if (conductor.gameObject.scene.name.StartsWith("Clover", StringComparison.Ordinal) ||
            conductor.FsmVariables.FindFsmInt("Dancers Killed") is not { } killed) return;

        // The last phase begins after the first death; the two states before it still belong to the third
        var last = conductor.FsmVariables.FindFsmInt("Phase") is { Value: >= 4 };
        var count = last || state is "Death Pause" or "Set Final Phase" ? 1 : 0;
        if (killed.Value == count) return;

        TestEventLog.Log("conductor_dead_counted", ("from", killed.Value), ("to", count), ("state", state));
        killed.Value = count;
    }

    private static bool InState(HealthManager dancer, params string[] states) =>
        dancer.GetComponents<PlayMakerFSM>().Any(f => Array.IndexOf(states, f.ActiveStateName) >= 0);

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
