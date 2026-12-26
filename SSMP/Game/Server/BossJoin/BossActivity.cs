// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.Server.BossJoin;

/// <summary>
/// Whether a boss is acting, by the states its script went through lately. A boss that fights goes through several
/// states that are not rest in a short time; one that sleeps, patrols, talks or is stuck does not. Fed by the scene
/// host, the only one that runs the script. Contains no Unity or game code.
/// </summary>
internal class BossActivity {
    /// <summary>Seconds within which the states must have been entered.</summary>
    internal const double WindowSeconds = 20;

    /// <summary>States that are needed within that time.</summary>
    internal const int States = 3;

    /// <summary>Names of states that are rest, whatever the boss.</summary>
    private static readonly string[] Resting = [
        "Init", "Dormant", "Idle", "Sleep", "Rest", "Patrol", "Walk", "Turn", "NPC", "Talk", "Death", "Dead", "Defeat"
    ];

    /// <summary>
    /// The scripts that move a boss or start its attacks. Named, not all but some: the others are looks, sound, stun
    /// and checks, and one of those going round would keep a fight for good. Most bosses only have "Control"; Grand
    /// Mother Silk attacks in "Attack Control", Skull Tyrant runs "Behaviour", Father of the Flame "Summon Control".
    /// </summary>
    private static readonly string[] Attacking = [
        "Control", "Attack Control", "Behaviour", "Summon Control", "Cast Control", "Summon Bullets", "Spawn Bombs",
        "Spurt Bullets"
    ];

    private readonly Dictionary<(string Fsm, string State), double> _entered = new();
    private readonly Dictionary<string, string> _states = new();

    /// <summary>Whether the states of the script with this name say something about fighting.</summary>
    public static bool Counts(string fsmName) => Attacking.Contains(fsmName);

    /// <summary>Note the state a script is in.</summary>
    /// <param name="state">Its name.</param>
    /// <param name="calm">The states of this boss that are no fighting.</param>
    /// <param name="now">The time in seconds.</param>
    /// <param name="fsm">The name of the script.</param>
    public void Note(string state, ICollection<string>? calm, double now, string fsm = "Control") {
        if (!Counts(fsm)) return;

        var first = !_states.TryGetValue(fsm, out var last);
        if (state == last) return;

        _states[fsm] = state;
        // The state it was found in says nothing about whether anything happens
        if (first || calm?.Contains(state) == true || Resting.Any(state.StartsWith)) return;

        _entered[(fsm, state)] = now;
    }

    public bool IsActing(double now) => _entered.Count(e => now - e.Value <= WindowSeconds) >= States;
}
