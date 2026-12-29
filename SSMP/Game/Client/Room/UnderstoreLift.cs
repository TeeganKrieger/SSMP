// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The lever lift of the Understore (Under_01) is a script of the room, run by each game for itself: it moves a step for
/// each strike of its lever by whoever stands in it, and breaks at the fifth. The steps are shared among those aboard,
/// and who boarded later takes the missing ones one after the other. A lift nobody of this game boarded stays put.
/// </summary>
internal class UnderstoreLift {
    /// <summary>A step was reached ("liftstep|path|step"), as a pulse and as part of the room's state.</summary>
    public const string Type = "liftstep";

    private const string FsmName = "Control";
    private const string LeverPath = "lever/normal/lever";
    private const string LeverEvent = "LEFT";

    /// <summary>Between two strikes made for the local player.</summary>
    private const float StrikeInterval = 0.5f;

    /// <summary>The states that wait for a strike, in the order of the steps.</summary>
    private static readonly string[] Waiting = ["Ready 1", "Ready 2", "Ready 3", "Break Wait 1", "Break Wait 3"];

    private readonly Action<string> _announce;

    private PlayMakerFSM? _lift;
    private int _reached;
    private float _struck;

    public UnderstoreLift(Action<string> announce) => _announce = announce;

    public void Clear() {
        _lift = null;
        _reached = 0;
    }

    /// <summary>A script took a new state.</summary>
    public void OnState(PlayMakerFSM fsm, string from, string to) {
        var step = Array.IndexOf(Waiting, from) + 1;
        if (step <= _reached || from == to || !fsm || !IsLift(fsm)) return;

        _lift = fsm;
        _reached = step;
        _announce($"{Type}|{RoomSync.PathOf(fsm.transform)}|{step}");
    }

    /// <summary>Another player's lift reached a step.</summary>
    public string OnStep(string path, int step) {
        var owner = RoomSync.FindByPath<Transform>(path);
        var lift = owner ? owner!.GetComponents<PlayMakerFSM>().FirstOrDefault(IsLift) : null;
        if (!lift) return "not_found";

        _lift = lift;
        if (step <= _reached) return "not_needed";

        _reached = step;
        return "played";
    }

    /// <summary>Strike the lever for the local lift while it waits for a step that was reached already.</summary>
    public void Update() {
        if (!_lift || !_lift!.isActiveAndEnabled || Time.unscaledTime - _struck < StrikeInterval) return;

        var step = Array.IndexOf(Waiting, _lift.ActiveStateName) + 1;
        if (step == 0 || step > _reached) return;

        var lever = _lift.transform.Find(LeverPath);
        var fsm = lever ? lever!.GetComponent<PlayMakerFSM>() : null;
        if (!fsm || !fsm!.isActiveAndEnabled || fsm.ActiveStateName is not ("Idle" or "Hit Rebound")) return;

        _struck = Time.unscaledTime;
        TestEventLog.Log("room_lift_step", ("scene", SceneUtil.GetCurrentSceneName()), ("step", step));
        fsm.SendEvent(LeverEvent);
    }

    public IEnumerable<string> Answers() {
        if (_lift && _reached > 0) yield return $"{Type}|{RoomSync.PathOf(_lift!.transform)}|{_reached}";
    }

    private static bool IsLift(PlayMakerFSM fsm) =>
        fsm.FsmName == FsmName && Waiting.All(name => fsm.FsmStates.Any(s => s.Name == name));
}
