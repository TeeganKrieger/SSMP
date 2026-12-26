// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalSettings;
using MonoMod.RuntimeDetour;
using UnityEngine;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// Whether the thrower of a tool copy has the Poison Pouch. The game's tool objects ask the local player's equipment
/// when they come on, start and in their FSMs; while a copy does that, the thrower's answer is given instead.
/// </summary>
internal static class ThrowerState {
    private static readonly List<Hook> Hooks = [];

    /// <summary>The answer for what runs right now, null for the own equipment.</summary>
    private static bool? _poison;

    /// <summary>Kept on a copy, for what it asks after it was spawned.</summary>
    private class Marker : MonoBehaviour {
        public bool Poison;
        public bool Counts;

        // Back in the pool: the next one to throw it may be the own hero
        private void OnDisable() => Counts = false;
    }

    /// <summary>Answer with the thrower's state until disposed. Put around the spawning of a copy.</summary>
    public static Scope As(bool poison) => new(poison);

    public readonly struct Scope : IDisposable {
        private readonly bool? _before;

        public Scope(bool? poison) {
            _before = _poison;
            _poison = poison;
        }

        public void Dispose() => _poison = _before;
    }

    /// <summary>Remember the thrower's state on a spawned copy. Pooled copies get it anew with each throw.</summary>
    public static void Mark(GameObject copy, bool poison) {
        var marker = copy.GetComponent<Marker>();
        if (!marker) marker = copy.AddComponent<Marker>();
        marker.Poison = poison;
        marker.Counts = true;
    }

    public static void Register() {
        var equipped = typeof(ToolItemManager).GetMethod(
            nameof(ToolItemManager.IsToolEquipped), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            null, [typeof(ToolItem), typeof(ToolEquippedReadSource)], null);
        if (equipped == null) {
            Logging.Logger.Warn("No IsToolEquipped to hook, tool copies keep the own Poison Pouch");
            return;
        }

        Hooks.Add(new Hook(
            equipped,
            (Func<Func<ToolItem, ToolEquippedReadSource, bool>, ToolItem, ToolEquippedReadSource, bool>) (
                (orig, tool, source) => _poison is { } poison && tool == Gameplay.PoisonPouchTool
                    ? poison
                    : orig(tool, source))
        ));

        Wrap<PoisonTintBase>("UpdatePoison");
        Wrap<ToolPin>("CheckPoison");
        Wrap<ToolRing>("CheckPoison");
        Wrap<ToolBoomerang>("CheckPoison");
        Wrap<ClockworkHatchling>("RecordPoisonStatus");
        // The FSM checks of a copy, such as which burst it leaves
        Wrap<FSMUtility.CheckFsmStateAction>("OnEnter", action => action.Owner);
    }

    public static void Deregister() {
        foreach (var hook in Hooks) hook.Dispose();
        Hooks.Clear();
        _poison = null;
    }

    private static void Wrap<T>(string name, Func<T, GameObject?>? owner = null) where T : class {
        var method = typeof(T).GetMethod(
            name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        if (method == null) {
            Logging.Logger.Warn($"{typeof(T).Name} has no method '{name}', tool copies keep the own Poison Pouch there");
            return;
        }

        Hooks.Add(new Hook(method, (Action<Action<T>, T>) ((orig, self) => {
            var copy = owner != null ? owner(self) : (self as Component)?.gameObject;
            var marker = copy ? copy!.GetComponentInParent<Marker>(true) : null;
            using (new Scope(marker && marker!.Counts ? marker.Poison : _poison)) {
                orig(self);
            }
        })));
    }
}
