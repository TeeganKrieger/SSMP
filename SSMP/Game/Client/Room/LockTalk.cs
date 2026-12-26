// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Another player opened a lock while the local player reads its message or is asked to use the key. The message is
/// ended as if read to its end and the question is answered with no, so that the lock's own script gives the control
/// back, once, and nothing is taken. Objects whose script asks nothing are left alone.
/// </summary>
internal class LockTalk {
    /// <summary>The question that was answered: closing takes some frames and must not be started again.</summary>
    private string _answered = "";

    public void Clear() => _answered = "";

    /// <summary>Close what is open of this object's own talk. True as long as its box or question is there.</summary>
    public bool Close(PersistentBoolItem item) {
        try {
            var fsm = FSMUtility.FindFSMWithPersistentBool(item.GetComponents<PlayMakerFSM>());
            if (!fsm || !fsm.isActiveAndEnabled ||
                !fsm.FsmStates.Any(s => s.Actions.Any(a => a is YesNoAction))) return false;

            var box = StaticField(typeof(DialogueBox)) as DialogueBox;
            if (box && RoomLiveState.Get(box!, "isDialogueRunning") is true &&
                RoomLiveState.Get(box!, "instigator") is NPCControlBase npc && npc && IsOf(npc, item)) {
                // Its script then goes on as after the last line
                if (RoomLiveState.Get(box!, "conversationEnded") is false) {
                    RoomLiveState.Set(box!, "conversationEnded", true);
                    Log("box", item.name);
                }

                return true;
            }

            if (fsm.Fsm.ActiveState?.Actions.Any(a => a is YesNoAction) != true) {
                if (_answered == item.name) _answered = "";
                return false;
            }

            var choice = StaticField(typeof(DialogueYesNoBox)) as DialogueYesNoBox;
            if (_answered != item.name && choice &&
                RoomLiveState.Get(choice!, "pane") is InventoryPaneStandalone { IsPaneActive: true }) {
                _answered = item.name;
                // The text may still be typing itself out
                choice!.StopAllCoroutines();
                choice.SelectNo();
                Log("prompt", item.name);
            }

            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not close the talk of '{item.name}':\n{e}");
            return false;
        }
    }

    private static bool IsOf(NPCControlBase npc, PersistentBoolItem item) =>
        npc.transform.IsChildOf(item.transform) ||
        npc is PlayMakerNPC { CustomEventTarget: var target } && target && target.gameObject == item.gameObject;

    private static object? StaticField(Type type) => type.GetField(
        "_instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic
    )?.GetValue(null);

    private static void Log(string what, string name) => TestEventLog.Log(
        "lock_talk_closed", ("scene", SceneUtil.GetCurrentSceneName()), ("what", what), ("object", name)
    );
}
