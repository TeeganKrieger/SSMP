// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using HutongGames.PlayMaker;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// A talk that is a state of the boss itself (Lace, Tormented Trobbio, Seth) belongs to the scene host. Their successor
/// resumes the state without the box, which nobody then closes: the boss would wait for its end for good.
/// </summary>
internal static class BrokenTalk {
    /// <summary>What leads on from a line of the talk, the most telling first. "NO": nobody answers for a player.</summary>
    private static readonly string[] OnwardEvents = ["CONVO_END", "LINE_END", "NO", "FINISHED"];

    private const int MaxSteps = 12;

    /// <summary>
    /// The state that the game goes to after the last line of the talk that the given state is in: from there on it
    /// starts the fight, or takes the boss back to waiting after a question. Null if that state is no line of a talk.
    /// </summary>
    public static string? StateAfter(PlayMakerFSM fsm, string current) {
        var state = fsm.FsmStates.FirstOrDefault(s => s.Name == current);
        if (state == null || !IsLine(state)) return null;

        string? after = null;
        for (var step = 0; step < MaxSteps && state != null; step++) {
            var transitions = state.Transitions;
            var next = OnwardEvents
                .Select(e => transitions.FirstOrDefault(t => t.EventName == e))
                .FirstOrDefault(t => t != null)?.ToState;
            if (next == null) break;

            if (IsLine(state)) after = next;
            state = fsm.FsmStates.FirstOrDefault(s => s.Name == next);
        }

        return after;
    }

    private static bool IsLine(FsmState state) => state.Actions.Any(a => {
        var type = a.GetType().Name;
        return a.Enabled && (type.StartsWith("RunDialogue", StringComparison.Ordinal) ||
                             type.StartsWith("DialogueYesNo", StringComparison.Ordinal));
    });
}
