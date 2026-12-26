// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Reflection;
using GlobalSettings;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// Tells which reports of the game that an attack tool was used are a use of their own. A tool that counts its ammo
/// in the hero's tool FSM (Lightning Rod, Rosary Cannon, Delver's Drill, Silk Snare) is reported twice: when the
/// button is pressed, and again when the FSM takes the ammo. Passing both on gave the others two of everything.
/// </summary>
internal static class ToolUses {
    /// <summary>Delver's Drill: each of its two impacts counts ammo, neither is a use of its own.</summary>
    private const string Drill = "Screw Attack";

    private static Hook? _hook;

    /// <summary>Whether the report being made comes from the ammo count.</summary>
    private static bool _counting;

    /// <summary>The counting tool that was last pressed and has not counted yet.</summary>
    private static string? _pressed;

    /// <summary>The tool whose count was sent because no press was waiting for it, and the frame of that.</summary>
    private static (string Tool, int Frame) _countedFirst;

    public static void Hook() {
        Unhook();
        try {
            var method = typeof(ToolItem).GetMethod(
                nameof(ToolItem.CustomUsage), BindingFlags.Public | BindingFlags.Instance
            );
            _hook = new Hook(method!, OnCustomUsage);
        } catch (Exception e) {
            Logger.Warn($"Could not watch the ammo count of tools: {e.Message}");
        }
    }

    public static void Unhook() {
        _hook?.Dispose();
        _hook = null;
        _counting = false;
        _pressed = null;
        _countedFirst = default;
    }

    /// <summary>
    /// Whether this report of a used tool is to be shown to the other players. A report from the ammo count belongs
    /// to the press before it; only a further one is another shot (the second rod of Quickswing, the next rosaries of
    /// the cannon). The Silk Snare counts before the game reports the press, within the same frame.
    /// </summary>
    public static bool IsNewUse(ToolItem tool) {
        bool repeat;
        if (_counting) {
            repeat = _pressed == tool.name || tool.name == Drill;
            _pressed = null;
            if (!repeat) _countedFirst = (tool.name, Time.frameCount);
        } else {
            repeat = _countedFirst == (tool.name, Time.frameCount);
            _countedFirst = default;
            _pressed = !repeat && tool.IsCustomUsage ? tool.name : null;
        }

        if (repeat) {
            TestEventLog.Log("tool_use_counted", ("tool", tool.name));
        }

        return !repeat;
    }

    private static void OnCustomUsage(Action<ToolItem, int> orig, ToolItem self, int amount) {
        _counting = true;
        try {
            orig(self, amount);
        } finally {
            _counting = false;
        }
    }
}
