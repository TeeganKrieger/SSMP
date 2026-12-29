// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The toll benches of the Understore save nothing: each game's own comes up when that player pays, and goes down again
/// after some seconds. Here one payment brings it up for all in the room, and it stays up while the room lasts.
/// </summary>
internal class TollBenches {
    /// <summary>The message of the room's state for a bench that is paid for ("tollbench|path|1").</summary>
    public const string StateType = "tollbench";

    private const string KeyStart = "bench:";
    private const string FsmName = "Behaviour (special)";
    private const string Down = "Inert";
    private const string Raise = "Flip to Bench";

    /// <summary>The states that lower the bench again once their time is over.</summary>
    private static readonly string[] Timed = ["Wait For Sit", "Timer"];

    private readonly HashSet<PlayMakerFSM> _paid = [];

    public static bool Is(PlayMakerFSM fsm) =>
        fsm.FsmName == FsmName && fsm.FsmStates.Any(s => s.Name == Raise) && fsm.FsmStates.Any(s => s.Name == Timed[0]);

    /// <summary>What <see cref="PayGuard"/> knows the bench by.</summary>
    public static string Key(Transform bench) => KeyStart + RoomSync.PathOf(bench);

    public static bool TryPath(string key, out string path) {
        path = key.StartsWith(KeyStart) ? key.Substring(KeyStart.Length) : "";
        return path.Length > 0;
    }

    public void Clear() => _paid.Clear();

    /// <summary>Somebody in the room paid for this bench.</summary>
    public string Paid(string path) {
        var bench = RoomSync.FindByPath<Transform>(path);
        var fsm = bench ? bench!.GetComponents<PlayMakerFSM>().FirstOrDefault(Is) : null;
        if (!fsm) return "not_found";
        if (!_paid.Add(fsm!)) return "not_needed";

        foreach (var state in fsm!.FsmStates.Where(s => Timed.Contains(s.Name))) {
            state.Transitions = state.Transitions.Where(t => t.EventName != FsmEvent.Finished.Name).ToArray();
        }

        TestEventLog.Log("room_toll_bench", ("scene", SceneUtil.GetCurrentSceneName()), ("object", path),
            ("state", fsm.ActiveStateName));
        return "played";
    }

    /// <summary>
    /// Bring up a paid bench that is down, also one whose player stood at its prompt: that one closes first.
    /// </summary>
    public void Update() {
        foreach (var fsm in _paid) {
            if (fsm && fsm.isActiveAndEnabled && fsm.ActiveStateName == Down) fsm.SetState(Raise);
        }
    }

    public IEnumerable<string> Answers() =>
        _paid.Where(f => f).Select(f => $"{StateType}|{RoomSync.PathOf(f.transform)}|1");
}
