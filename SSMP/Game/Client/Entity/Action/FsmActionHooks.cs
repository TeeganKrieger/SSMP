// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-20: Tolerates a missing OnEnter or action and catches exceptions from hook callbacks
// 2026-12-21: Hooks a shared OnEnter method only once and uses the mod's own scene change event

using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Logging;
using UnityEngine.SceneManagement;
// ReSharper disable ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

namespace SSMP.Game.Client.Entity.Action; 

/// <summary>
/// Static class for registering callbacks on the "OnEnter" method of an <see cref="FsmStateAction"/> class.
/// </summary>
internal static class FsmActionHooks {
    /// <summary>
    /// Dictionary mapping types (subtypes of <see cref="FsmStateAction"/>) to an hook class.
    /// </summary>
    private static readonly Dictionary<Type, FsmActionHook> TypeEvents;

    /// <summary>
    /// The OnEnter method that each registered type runs. Types that share one (PlayAudioEvent and
    /// PlayAudioEventRandom inherit theirs) must not hook it twice, or each entry is reported twice.
    /// </summary>
    private static readonly Dictionary<Type, RuntimeMethodHandle> TypeMethods = new();

    /// <summary>
    /// The OnEnter methods that are hooked.
    /// </summary>
    private static readonly HashSet<RuntimeMethodHandle> HookedMethods = [];

    /// <summary>
    /// List of all registered hooks. Used to loop over and remove all.
    /// </summary>
    // ReSharper disable once CollectionNeverQueried.Local
    private static readonly List<Hook> Hooks;

    static FsmActionHooks() {
        TypeEvents = new Dictionary<Type, FsmActionHook>();
        Hooks = new List<Hook>();
    }

    /// <summary>
    /// Register hooks for the FSM actions.
    /// </summary>
    public static void RegisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnSceneChanged;
    }

    /// <summary>
    /// Deregister hooks for the FSM actions. This will also clear the registered hooks for the type events.
    /// </summary>
    public static void DeregisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnSceneChanged;
        
        ResetHooks();
    }

    /// <summary>
    /// Register an action as callback on the "OnEnter" method of an <see cref="FsmStateAction"/> class.
    /// </summary>
    /// <param name="type">The subtype of <see cref="FsmStateAction"/> to register the callback for.</param>
    /// <param name="action">The action that will be called when the "OnEnter" method executes with the instance
    /// as the parameter to the action.</param>
    public static void RegisterFsmStateActionType(Type type, Action<FsmStateAction> action) {
        if (!TypeEvents.TryGetValue(type, out var fsmActionHook)) {
            fsmActionHook = new FsmActionHook();

            var onEnterMethodInfo = type.GetMethod("OnEnter");
            if (onEnterMethodInfo == null) {
                Logger.Warn($"Could not find OnEnter method on FSM action type {type.FullName}");
                return;
            }

            var handle = onEnterMethodInfo.MethodHandle;
            TypeMethods[type] = handle;
            if (HookedMethods.Add(handle)) {
                Hooks.Add(new Hook(
                    onEnterMethodInfo,
                    (Action<Action<FsmStateAction>, FsmStateAction>) ((orig, self) =>
                        OnActionEntered(orig, self, handle))
                ));
            }

            TypeEvents.Add(type, fsmActionHook);
        }

        fsmActionHook.HookEvent += action;
    }

    /// <summary>
    /// Callback method on the "OnEnter" method for a specific <see cref="FsmStateAction"/> class.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The instance on which it was called.</param>
    private static void OnActionEntered(
        Action<FsmStateAction> orig,
        FsmStateAction self,
        RuntimeMethodHandle method
    ) {
        orig(self);

        // Unregistered types share the method, and an override that calls its base reports through its own hook
        if (self == null || !TypeEvents.TryGetValue(self.GetType(), out var fsmActionHook) ||
            TypeMethods[self.GetType()] != method) {
            return;
        }

        // A failing callback must not surface as an exception of the game's own action
        try {
            fsmActionHook.InvokeEvent(self);
        } catch (Exception e) {
            Logger.Error($"Exception in FSM action hook callback for {self.GetType().FullName}:\n{e}");
        }
    }

    /// <summary>
    /// Callback method for when the scene changes, used to reset all hooks.
    /// </summary>
    private static void OnSceneChanged(Scene oldScene, Scene newScene) {
        ResetHooks();
    }

    /// <summary>
    /// Reset all hooks for the type events.
    /// </summary>
    private static void ResetHooks() {
        foreach (var actionHook in TypeEvents.Values) {
            actionHook.Clear();
        }
    }

    /// <summary>
    /// A wrapper class containing an event for all callbacks of a hook.
    /// </summary>
    private class FsmActionHook {
        /// <summary>
        /// Event for the callbacks on the hook.
        /// </summary>
        public event Action<FsmStateAction> HookEvent;

        /// <summary>
        /// Invokes all (if any) callbacks to this hook.
        /// </summary>
        /// <param name="fsmStateAction">The instance on which the hook triggered.</param>
        public void InvokeEvent(FsmStateAction fsmStateAction) {
            HookEvent?.Invoke(fsmStateAction);
        }

        /// <summary>
        /// Clear all subscriptions to the hook event.
        /// </summary>
        public void Clear() {
            HookEvent = null;
        }
    }
}
