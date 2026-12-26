// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The gates of the Cogwork Dancers stay shut after the fight until the lectern gives the player a quest. In another
/// player's world the fight can come up for somebody who has that quest already: the lectern does nothing for them and
/// they would be locked in for good. The cage behind them is also only set up when the room loads: when another player
/// plays it open, it changes here too, without the scene that opened it.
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

        if (_room.FsmVariables.FindFsmObject("Melody Quest")?.Value is not FullQuestBase quest) return;

        // The test with which the room itself chooses the open cage when it loads
        if (PlayerData.instance.UnlockedMelodyLift || quest.IsCompleted) {
            OpenCage(_room);
            return;
        }

        if (!QuestManager.GetAcceptedQuests().Contains(quest)) return;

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

    /// <summary>
    /// The room's own states for a cage that is open already: "Gates Opened" sets the cage, the statues and the gates,
    /// and leads on to the prompt to get in. It does not expect the locked lectern that is still there, so that is
    /// taken away first. None of these states writes anything into the player's save.
    /// </summary>
    private static void OpenCage(PlayMakerFSM room) {
        var prompt = room.FsmVariables.FindFsmGameObject("Lift Inspect Locked")?.Value;
        if (prompt != null) prompt.SetActive(false);

        var lectern = room.FsmVariables.FindFsmGameObject("Lectern")?.Value;
        if (lectern != null && lectern.GetComponent<Animator>() is { } animator && animator) {
            animator.Play("Disappear", 0, 0f);
        }

        room.SetState("Gates Opened");
        TestEventLog.Log("cogwork_cage_opened", ("scene", Scene));
    }
}
