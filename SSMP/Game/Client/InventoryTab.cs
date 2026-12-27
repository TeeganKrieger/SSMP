// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Reflection;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

/// <summary>
/// Tab goes to the next pane of the open inventory and Shift+Tab to the previous one, as the pane buttons of the
/// controller do. The key itself is meant: in the game it is only the quick map key, which does nothing in the
/// inventory.
/// </summary>
internal class InventoryTab : MonoBehaviour {
    private static readonly FieldInfo? ListInstance =
        typeof(InventoryPaneList).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static);

    private static readonly RateLimitedEventLog Failed = new("inventory_tab_failed", 20);

    /// <summary>A press that was asked for by a call, 0 for none.</summary>
    private static int _requested;

    private InventoryPaneList? _list;
    private PlayMakerFSM? _control;

    /// <summary>Whether the inventory was at rest at the end of the last frame.</summary>
    private bool _wasResting;

    /// <summary>The quick map action that is switched off until Tab is let go.</summary>
    private InControl.PlayerAction? _muted;

    public static void Create() {
        var holder = new GameObject("SSMP_InventoryTab");
        Object.DontDestroyOnLoad(holder);
        holder.AddComponent<InventoryTab>();
    }

    /// <summary>A press as if by the keys, for the test harness, which cannot press keys.</summary>
    public static void Request(int direction) => _requested = System.Math.Sign(direction);

    // After the FSMs: the map takes the same key to zoom out, and what counts is how things were when it was pressed
    private void LateUpdate() {
        try {
            Step();
        } catch (Exception e) {
            Failed.Log(("error", e.ToString()));
        }
    }

    private void Step() {
        // Held on through a closing inventory it would bring up the quick map
        if (_muted != null && !Input.GetKey(KeyCode.Tab)) Unmute();

        var requested = _requested;
        _requested = 0;

        var direction = requested;
        if (direction == 0 && Input.GetKeyDown(KeyCode.Tab) && !Input.GetKey(KeyCode.LeftAlt) &&
            !Input.GetKey(KeyCode.RightAlt) && !Input.GetKey(KeyCode.LeftControl) &&
            !Input.GetKey(KeyCode.RightControl)) {
            direction = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? -1 : 1;
        }

        var list = ListInstance?.GetValue(null) as InventoryPaneList;
        if (list != _list) {
            _list = list;
            _control = null;
        }

        if (list != null && _control == null) {
            _control = PlayMakerFSM.FindFsmOnGameObject(list.gameObject, "Inventory Control");
        }

        var open = _control != null && _control.ActiveStateName != "Closed";
        var resting = _control != null && Resting(_control);
        var wasResting = _wasResting;
        _wasResting = resting;
        if (direction == 0 || !open) return;

        var input = InputHandler.Instance == null ? null : InputHandler.Instance.inputActions;
        if (input == null) return;

        var sent = resting && wasResting &&
                   // Tab bound to one of the inventory's own buttons must not count twice
                   !input.PaneLeft.WasPressed && !input.PaneRight.WasPressed &&
                   InventoryPaneInput.GetInventoryButtonPressed(input) == InventoryPaneList.PaneTypes.None;
        TestEventLog.Log(
            "inventory_tab", ("direction", direction), ("sent", sent), ("state", _control!.ActiveStateName),
            ("via", requested != 0 ? "call" : "key")
        );

        if (_muted == null && input.QuickMap.Enabled) {
            _muted = input.QuickMap;
            _muted.Enabled = false;
        }

        if (sent) _control.SendEvent(direction > 0 ? "MOVE PANE R QUICK" : "MOVE PANE L QUICK");
    }

    /// <summary>Open with nothing in the way: no zoomed map or marker menu, no message, no chat.</summary>
    // The variables of the FSM, not the list's properties: those only find them once something was written, and
    // answer "may not close" until then
    private static bool Resting(PlayMakerFSM control) =>
        control.ActiveStateName == "Opened" && control.FsmVariables.FindFsmBool("Allow Pane Swapping")?.Value != false &&
        control.FsmVariables.FindFsmBool("Do Not Close")?.Value != true &&
        !InventoryPaneInput.IsInputBlocked && !CheatManager.IsOpen && !UiManager.ChatOpen;

    private void Unmute() {
        _muted!.Enabled = true;
        _muted = null;
    }

    private void OnDestroy() {
        if (_muted != null) Unmute();
    }
}
