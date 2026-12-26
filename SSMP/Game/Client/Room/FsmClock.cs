// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;

namespace SSMP.Game.Client.Room;

/// <summary>
/// An FSM that only goes round by waiting (e.g. a hazard that comes and goes): every state of the circle waits and then
/// has one way on. Its place in the circle is the whole state, and it can be brought in step by letting it wait once
/// longer: nothing jumps and no state is entered out of order.
/// </summary>
internal static class FsmClock {
    private const int MaxStates = 8;

    public class Clock {
        /// <summary>Seconds since the start of the circle, counted from the state first by name.</summary>
        public float Phase;

        public float Period;
        public Wait Current = null!;
    }

    /// <summary>The clock of the FSM in its active state, or null if it is not such a clock.</summary>
    public static Clock? Read(PlayMakerFSM fsm) {
        if (string.IsNullOrEmpty(fsm.ActiveStateName) || fsm.FsmGlobalTransitions.Length > 0) return null;

        var states = fsm.FsmStates;
        var circle = new List<(FsmState State, Wait Wait)>();
        var state = states.FirstOrDefault(s => s.Name == fsm.ActiveStateName);
        while (state != null && circle.Count < MaxStates) {
            if (circle.Count > 0 && state == circle[0].State) break;

            if (state.Transitions.Length != 1 || !state.ActionsLoaded) return null;

            var waits = state.Actions.OfType<Wait>().Where(w => w.Enabled).ToArray();
            if (waits.Length != 1 || waits[0].realTime || waits[0].finishEvent == null ||
                waits[0].finishEvent.Name != state.Transitions[0].EventName) return null;

            circle.Add((state, waits[0]));
            var next = state.Transitions[0].ToState;
            state = states.FirstOrDefault(s => s.Name == next);
        }

        // Not closed
        if (circle.Count == 0 || state != circle[0].State) return null;

        var first = circle.Select(c => c.State.Name).OrderBy(n => n, System.StringComparer.Ordinal).First();
        var start = circle.FindIndex(c => c.State.Name == first);
        var clock = new Clock { Current = circle[0].Wait };
        for (var i = 0; i < circle.Count; i++) {
            var index = (start + i) % circle.Count;
            var duration = circle[index].Wait.time.Value;
            // The active state is the first of the list
            if (index == 0) clock.Phase = clock.Period + Timer(circle[0].Wait);
            clock.Period += duration;
        }

        return clock.Period > 0.2f ? clock : null;
    }

    /// <summary>Let the FSM wait until it is where the host's one is. False if nothing was done.</summary>
    public static bool Delay(PlayMakerFSM fsm, float hostPhase) {
        if (Read(fsm) is not { } clock) return false;

        var ahead = UnityEngine.Mathf.Repeat(hostPhase - clock.Phase, clock.Period);
        if (ahead < 0.15f || clock.Period - ahead < 0.15f) return false;

        RoomLiveState.Set(clock.Current, "timer", Timer(clock.Current) - (clock.Period - ahead));
        return true;
    }

    private static float Timer(Wait wait) => RoomLiveState.Get(wait, "timer") is float timer ? timer : 0f;
}
