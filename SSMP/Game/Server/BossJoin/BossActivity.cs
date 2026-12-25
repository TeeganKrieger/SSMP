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

    private readonly Dictionary<string, double> _entered = new();
    private string _state = "";

    /// <summary>Note the state the script is in.</summary>
    /// <param name="state">Its name.</param>
    /// <param name="calm">The states of this boss that are no fighting.</param>
    /// <param name="now">The time in seconds.</param>
    public void Note(string state, ICollection<string>? calm, double now) {
        if (state == _state) return;

        var first = _state.Length == 0;
        _state = state;
        // The state it was found in says nothing about whether anything happens
        if (first || calm?.Contains(state) == true || Resting.Any(state.StartsWith)) return;

        _entered[state] = now;
    }

    public bool IsActing(double now) => _entered.Count(e => now - e.Value <= WindowSeconds) >= States;
}
