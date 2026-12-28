// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Holds the local hero while an enemy of the scene host roars nearby, with the hero's own roar lock, as the game
/// does for the player who is alone with it. The hold always ends: with the roar, after a time limit, and as soon as
/// the player dies, leaves, spectates, teleports or opens a menu.
/// </summary>
internal static class RoarStun {
    /// <summary>
    /// Switch for the whole feature.
    /// </summary>
    private const bool Enabled = true;

    /// <summary>
    /// The longest a hero is held, in case nothing ends the roar.
    /// </summary>
    private const float MaxSeconds = 5f;

    /// <summary>
    /// How far from the roaring enemy a player is still held, about a screen's width.
    /// </summary>
    private const float Range = 30f;

    /// <summary>
    /// Whether the local player is teleporting or spectating.
    /// </summary>
    public static Func<bool>? IsAway;

    /// <summary>
    /// Whether another player is in the room, so that a boss can fight far away from the local one.
    /// </summary>
    public static Func<bool>? HasOthers;

    private static readonly List<Hook> Hooks = [];

    private static bool _held;
    private static int _serial;

    /// <summary>A roar of an enemy of the scene host is over, whether it held the local hero or not.</summary>
    public static event System.Action? Ended;

    public static void NotifyEnded() => Ended?.Invoke();

    /// <summary>Whether the local hero is held for a roar right now.</summary>
    public static bool IsHeld => _held;

    /// <summary>
    /// The scene host's own bosses roar through the game itself, which holds the hero wherever they are: alone, the
    /// player is always at the boss. With others in the room the same limits count as for a replayed roar.
    /// </summary>
    public static void RegisterHooks() {
        Limit<StartRoarEmitter>(a => a.spawnPoint, a => a.stunHero, (a, stun) => a.stunHero = stun);
        Limit<StartRoarEmitterV2>(a => a.spawnPoint, a => a.stunHero, (a, stun) => a.stunHero = stun);
    }

    public static void DeregisterHooks() {
        foreach (var hook in Hooks) hook.Dispose();
        Hooks.Clear();
    }

    private static void Limit<T>(
        Func<T, FsmOwnerDefault> source, Func<T, FsmBool> read, Action<T, FsmBool> write
    ) where T : FsmStateAction {
        void OnStartRoar(Action<T> orig, T self) {
            var stun = read(self);
            var reason = stun is { Value: true } ? WhyFar(self.Fsm.GetOwnerDefaultTarget(source(self))) : null;
            if (reason == null) {
                orig(self);
                return;
            }

            TestEventLog.Log("roar_stun_skipped", ("reason", reason), ("own", true));
            // Not the value: it can be a variable that the FSM uses elsewhere
            write(self, new FsmBool { Value = false });
            try {
                orig(self);
            } finally {
                write(self, stun);
            }
        }

        try {
            Hooks.Add(new Hook(
                typeof(T).GetMethod(
                    "StartRoar", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                ),
                (Action<Action<T>, T>) OnStartRoar
            ));
        } catch (Exception e) {
            Logging.Logger.Warn($"Could not hook the roar of {typeof(T).Name}: {e.Message}");
        }
    }

    private static string? WhyFar(GameObject? source) {
        var hero = HeroController.SilentInstance;
        if (hero == null || source == null || HasOthers?.Invoke() != true) return null;
        if (IsSinging(hero)) return null;
        if (hero.cState.swimming) return "swimming";
        return Vector2.Distance(hero.transform.position, source.transform.position) > Range ? "out_of_range" : null;
    }

    /// <summary>
    /// Whether the hero plays the needolin. A gate that opens to it (Last Judge) locks the hero in the song, and only
    /// the roar of the boss ends that: whoever sings hears it, wherever they stand.
    /// </summary>
    private static bool IsSinging(HeroController hero) {
        var fsm = PlayMakerFSM.FindFsmOnGameObject(hero.gameObject, "Silk Specials");
        return fsm != null && fsm.ActiveStateName == "Needolin Sub";
    }

    /// <summary>
    /// Whether the hero is held until this roar anyway: she started the fight at its shrine, and only the end of the
    /// boss's roar lets her go again.
    /// </summary>
    public static Func<bool>? HeldForRoar;

    /// <summary>
    /// Hold the local hero for a roar from the given position, if they are in range and free to be held.
    /// </summary>
    public static void Start(Vector3 source, bool burst, bool noRecoil) {
        if (!Enabled || _held) {
            return;
        }

        var hero = HeroController.SilentInstance;
        var reason = WhyNot(hero);
        var singing = hero != null && IsSinging(hero);
        if (singing) {
            // An open menu only ends the hold at once, which frees the hero as well
            if (reason == "menu") reason = null;
        } else if (reason == null && Vector2.Distance(hero!.transform.position, source) > Range) {
            reason = "out_of_range";
        } else if (reason == null && hero!.cState.swimming) {
            // The hero would not get back into the water's own states
            reason = "swimming";
        } else if (reason == null && hero!.controlReqlinquished && HeldForRoar?.Invoke() != true) {
            reason = "hero_busy";
        }

        if (reason != null) {
            TestEventLog.Log("roar_stun_skipped", ("reason", reason));
            return;
        }

        var gameObject = hero!.gameObject;
        FSMUtility.SendEventToGameObject(gameObject, "ROAR WOUND CANCEL");
        if (noRecoil) {
            var fsm = PlayMakerFSM.FindFsmOnGameObject(gameObject, "Roar and Wound States");
            var push = fsm == null ? null : fsm.FsmVariables.FindFsmFloat("Push Strength");
            if (push != null) {
                push.Value = 0f;
            }
        }

        _held = true;
        FSMUtility.SendEventToGameObject(gameObject, burst ? "ROAR BURST ENTER" : "ROAR ENTER");
        TestEventLog.Log("roar_stun_started", ("burst", burst), ("singing", singing));
        MonoBehaviourUtil.Instance.StartCoroutine(Watch(++_serial));
    }

    /// <summary>
    /// End the hold, if there is one.
    /// </summary>
    public static void Release(string reason) {
        if (!_held) {
            return;
        }

        _held = false;
        var hero = HeroController.SilentInstance;
        if (hero != null) {
            FSMUtility.SendEventToGameObject(hero.gameObject, "ROAR EXIT");
        }

        TestEventLog.Log("roar_stun_ended", ("reason", reason));
    }

    private static IEnumerator Watch(int serial) {
        var deadline = Time.unscaledTime + MaxSeconds;
        while (_held && serial == _serial) {
            var reason = Time.unscaledTime > deadline ? "timeout" : WhyNot(HeroController.SilentInstance);
            if (reason != null) {
                Release(reason);
                yield break;
            }

            yield return null;
        }
    }

    /// <summary>
    /// Why the hero must not be held right now, or null.
    /// </summary>
    internal static string? WhyNot(HeroController? hero) {
        var gameManager = global::GameManager.instance;
        var playerData = PlayerData.instance;
        if (hero == null || gameManager == null || playerData == null) return "no_hero";
        if (hero.cState.dead || hero.cState.hazardDeath || hero.cState.hazardRespawning) return "dead";
        if (hero.cState.transitioning || gameManager.IsInSceneTransition) return "transition";
        if (gameManager.GameState != GameState.PLAYING) return "not_playing";
        // The multiplayer pause menu leaves the game running, so the game state does not show it
        if (playerData.isInventoryOpen || PauseManager.IsMultiplayerPauseMenuOpen) return "menu";
        if (playerData.atBench) return "bench";
        return IsAway?.Invoke() == true ? "away" : null;
    }
}
