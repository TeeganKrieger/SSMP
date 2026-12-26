// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Reflection;
using GlobalEnums;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Ending;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Sequences switch the tools to "Cutscene" (no health loss, binding or tools) and count on the game going on to a new
/// scene or hero. In a session they can be left mid-way, so a player who has had full control for
/// <see cref="StuckSeconds"/> gets the tools back.
///
/// Left alone: memories and in-game cutscene rooms, and "Disabled" (no tools, but health is lost as usual), which the
/// game may want for a whole area. That one is only logged.
/// </summary>
internal static class ToolsStateGuard {
    private const float StuckSeconds = 5f;

    private static Hook? _hook;
    private static float _since = -1f;
    private static float _nextCheck;

    /// <summary>What set the state last, and in which scene; empty if it was set before the hook was there.</summary>
    private static string _setBy = "";

    private static string _setScene = "";
    private static bool _leftLogged;

    public static void RegisterHooks() {
        _setBy = _setScene = "";
        _since = -1f;
        try {
            _hook = new Hook(
                typeof(ToolItemManager).GetMethod(
                    nameof(ToolItemManager.SetActiveState), BindingFlags.Static | BindingFlags.Public, null,
                    [typeof(ToolsActiveStates), typeof(bool)], null
                ),
                (Action<Action<ToolsActiveStates, bool>, ToolsActiveStates, bool>) OnSetActiveState
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook the tools state: {e.Message}");
        }

        MonoBehaviourUtil.Instance.OnUpdateEvent += Tick;
    }

    public static void DeregisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= Tick;
        _hook?.Dispose();
        _hook = null;
    }

    private static void OnSetActiveState(
        Action<ToolsActiveStates, bool> orig, ToolsActiveStates value, bool skipAnims
    ) {
        if (value != ToolItemManager.ActiveState) {
            var fsm = FsmExecutionStack.ExecutingFsm;
            _setBy = fsm?.GameObject != null ? $"{fsm.GameObject.name}/{fsm.Name}:{fsm.ActiveStateName}" : "code";
            _setScene = SceneUtil.GetCurrentSceneName();
            _leftLogged = false;
        }

        orig(value, skipAnims);
    }

    private static void Tick() {
        if (Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + 0.5f;

        var state = ToolItemManager.ActiveState;
        var hero = HeroController.SilentInstance;
        var manager = global::GameManager.SilentInstance;
        if (state == ToolsActiveStates.Active || hero == null || manager == null || manager.sm == null ||
            !InvulnerabilityWatch.HasFullControl(hero) || EndingSync.InSequence || InGameCutsceneInfo.IsInCutscene ||
            global::GameManager.IsMemoryScene(manager.sm.mapZone)) {
            _since = -1f;
            return;
        }

        var scene = SceneUtil.GetCurrentSceneName();
        if (state == ToolsActiveStates.Disabled) {
            if (!_leftLogged) {
                _leftLogged = true;
                Log("tools_state_left", scene, state);
            }

            _since = -1f;
            return;
        }

        if (_since < 0f) {
            _since = Time.unscaledTime;
            return;
        }

        if (Time.unscaledTime - _since < StuckSeconds) return;

        _since = -1f;
        Log("tools_state_restored", scene, state);
        ToolItemManager.SetActiveState(ToolsActiveStates.Active);
    }

    private static void Log(string name, string scene, ToolsActiveStates state) => TestEventLog.Log(
        name, ("scene", scene), ("state", state.ToString()), ("setBy", _setBy), ("setScene", _setScene)
    );
}
