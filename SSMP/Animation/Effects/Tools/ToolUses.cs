using System;
using System.Reflection;
using GlobalSettings;
using MonoMod.RuntimeDetour;
using SSMP.Util;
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
    }

    /// <summary>
    /// Whether this report of a used tool is to be shown to the other players. A report from the ammo count belongs
    /// to the press before it; only a further one is another shot (the second rod of Quickswing, the next rosaries of
    /// the cannon).
    /// </summary>
    public static bool IsNewUse(ToolItem tool) {
        if (!_counting) {
            _pressed = tool.IsCustomUsage ? tool.name : null;
            return true;
        }

        var follows = _pressed == tool.name || tool.name == Drill;
        _pressed = null;
        if (follows) {
            TestEventLog.Log("tool_use_counted", ("tool", tool.name));
        }

        return !follows;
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
