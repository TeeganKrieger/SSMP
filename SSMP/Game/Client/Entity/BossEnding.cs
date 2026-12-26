// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Room;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// What of a boss's own ending is lost if it is killed without its FSM. Some bosses only store their defeat after the
/// kill, in a later state of their own: Phantom after the parry, Widow after the bind, Trobbio in "Death Hit". The
/// safety net that forces a death (<c>boss_special_death_forced</c>) skips that state.
/// </summary>
internal static class BossEnding {
    /// <summary>One state of the boss's FSMs: whether it runs a heart ending, and the bools of the player it sets.</summary>
    public record State(bool HeartEnding, IReadOnlyList<string> SetsTrue);

    /// <summary>
    /// What a forced death has to do. <paramref name="Wait"/>: nothing yet, the ending takes the player along (a heart,
    /// a new ability). <paramref name="Flags"/>: defeat flags to set after it. With both, the wait has an end: the
    /// flags bring the ability as the boss's reward. A heart has no flag here and is always waited for.
    /// </summary>
    public record Plan(bool Wait, IReadOnlyList<string> Flags);

    public static Plan Decide(IEnumerable<State> states, Func<string, bool> isSet) {
        var flags = new List<string>();
        foreach (var state in states) {
            if (state.HeartEnding) return new Plan(true, []);

            var defeats = state.SetsTrue.Where(name => IsDefeat(name) && !isSet(name)).ToList();
            if (defeats.Count == 0) continue;

            // "hasParry", "hasNeedolin": given together with the defeat, by nothing else
            if (state.SetsTrue.Any(name => name.StartsWith("has", StringComparison.Ordinal))) return new Plan(true, defeats);

            flags.AddRange(defeats);
        }

        return new Plan(false, flags.Distinct().ToList());
    }

    private static bool IsDefeat(string name) => name.IndexOf("defeated", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>The states of the FSMs that sit on the boss itself; its corpse and its room run by themselves.</summary>
    public static IEnumerable<State> Read(UnityEngine.GameObject boss) =>
        boss.GetComponents<PlayMakerFSM>().SelectMany(fsm => fsm.FsmStates).Select(
            state => new State(
                state.Actions.Any(HeartEndingSync.IsHeartEnding),
                state.Actions.OfType<HutongGames.PlayMaker.Actions.SetPlayerDataBool>()
                    .Where(set => set.value.UseVariable || set.value.Value)
                    .Select(set => set.boolName.Value).Where(name => !string.IsNullOrEmpty(name)).ToList()
            )
        );
}
