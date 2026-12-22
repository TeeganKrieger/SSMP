using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The gates of the Cogwork Dancers stay shut after the fight until the lectern gives the player a quest. In another
/// player's world the fight can come up for somebody who has that quest already: the lectern does nothing for them and
/// they would be locked in for good.
/// </summary>
internal class CogworkGates {
    private const string Scene = "Cog_Dancers";
    private const float Interval = 0.5f;

    private PlayMakerFSM? _room;
    private float _nextTick;

    public void Clear() => _room = null;

    public void Update() {
        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + Interval;
        if (SceneUtil.GetCurrentSceneName() != Scene) return;

        if (_room == null) {
            _room = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Exclude, FindObjectsSortMode.None)
                          .FirstOrDefault(f => f.FsmName == "Sequence" && f.name == "Boss Scene");
        }

        // The state in which the lectern can be read
        if (_room == null || _room.ActiveStateName != "Lock Inspect Idle") return;

        if (_room.FsmVariables.FindFsmObject("Melody Quest")?.Value is not FullQuestBase quest ||
            !QuestManager.GetAcceptedQuests().Contains(quest)) return;

        var gates = _room.FsmVariables.FindFsmGameObject("Battle Gates")?.Value;
        if (gates == null) return;

        // Those that the lectern has just told are on their way already
        var closed = gates.GetComponentsInChildren<PlayMakerFSM>()
                          .Where(f => f.ActiveStateName is "Close 2" or "Quick Close" or "Closed").ToList();
        if (closed.Count == 0) return;

        foreach (var gate in closed) gate.SendEvent("BG OPEN");
        TestEventLog.Log(
            "cogwork_gates_opened", ("scene", Scene), ("gates", closed.Count), ("quest_completed", quest.IsCompleted)
        );
    }
}
