// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Boss grabs on scene clients. The strands of Grand Mother Silk run on every machine, but the catch itself is played
/// by the boss, which only the scene host runs: a client that walked into one was never caught. It now gets a catch of
/// its own that only concerns its own hero and always ends.
///
/// The other direction: the host's catch is replayed on clients, and objects it activates carry timed damage meant for
/// the caught hero. That damage is switched off here.
/// </summary>
internal static class ClientGrab {
    /// <summary>
    /// Whether a strand can catch the player of a scene client.
    /// </summary>
    private const bool Enabled = true;

    private const string StrandName = "Silk Boss WebStrand";
    private const string CatchState = "Catch Hero";
    private const string CatchEvent = "HORNET CAUGHT";
    private const string SlashSequence = "beast_slash_sequence";

    /// <summary>
    /// When the masks are taken, in seconds since the catch, as in the host's slash sequence.
    /// </summary>
    private static readonly float[] HitTimes = [0.95f, 1.35f, 2.75f];

    private const float HoldTime = 3f;

    private static readonly List<(PlayMakerFSM Fsm, FsmStateAction Action)> Defused = [];
    private static Func<bool>? _isSceneClient;
    private static Hook? _catchHook;
    private static bool _grabbing;
    private static bool _release;

    public static void Register(Func<bool> isSceneClient) {
        _isSceneClient = isSceneClient;
        _catchHook ??= new Hook(
            typeof(SendEventToRegister).GetMethod(nameof(SendEventToRegister.OnEnter))!,
            OnSendToRegister
        );
    }

    public static void Deregister() {
        _catchHook?.Dispose();
        _catchHook = null;
        _isSceneClient = null;
        Stop();
    }

    /// <summary>
    /// End a catch and give timed damage back: this player runs the bosses now or is leaving.
    /// </summary>
    public static void Stop() {
        _release = true;

        foreach (var (_, action) in Defused) {
            action.Enabled = true;
        }

        Defused.Clear();
    }

    /// <summary>
    /// Let go of the actions of copies that are gone with their room: each of them keeps its whole FSM in memory, and a
    /// guest may not stop for hours.
    /// </summary>
    public static void Forget() => Defused.RemoveAll(d => d.Fsm == null);

    /// <summary>
    /// Switch off damage to the hero that runs on a timer under the given object. FSMs that test a collision or a
    /// trigger are hitboxes: those hit whoever touches them and stay.
    /// </summary>
    public static void Defuse(GameObject obj, List<FsmStateAction>? defused = null) {
        Forget();
        foreach (var fsm in obj.GetComponentsInChildren<PlayMakerFSM>(true)) {
            if (fsm == null || fsm.Fsm == null) continue;

            try {
                if (defused != null) {
                    DefuseFsm(fsm, defused);
                    continue;
                }

                var found = new List<FsmStateAction>();
                DefuseFsm(fsm, found);
                foreach (var action in found) Defused.Add((fsm, action));
            } catch (Exception e) {
                Logger.Warn($"Could not check '{fsm.gameObject.name}' for timed damage: {e.Message}");
            }
        }
    }

    private static void DefuseFsm(PlayMakerFSM fsm, List<FsmStateAction> defused) {
        var damage = new List<FsmStateAction>();
        var isHitbox = false;
        // Children that the object activates later have not loaded their actions yet
        EntityInitializer.CheckPreProcessFsm(fsm);

        foreach (var state in fsm.FsmStates) {
            foreach (var action in state.Actions) {
                var name = action.GetType().Name;
                if (name.StartsWith("Trigger", StringComparison.Ordinal) ||
                    name.StartsWith("Collision", StringComparison.Ordinal)) {
                    isHitbox = true;
                } else if (IsHeroDamage(action)) {
                    damage.Add(action);
                }
            }
        }

        if (isHitbox) return;

        foreach (var action in damage) {
            if (!action.Enabled) continue;

            action.Enabled = false;
            defused.Add(action);
            TestEventLog.Log(
                "client_timed_damage_disabled", ("object", fsm.gameObject.name), ("state", action.State?.Name)
            );
        }
    }

    private static bool IsHeroDamage(FsmStateAction action) =>
        action is CallMethodProper call && call.behaviour.Value == nameof(HeroController) &&
        call.methodName.Value.StartsWith("Take", StringComparison.Ordinal) &&
        call.methodName.Value.Contains("Damage") ||
        action.GetType().Name == "DamageHeroDirectly";

    private static void OnSendToRegister(Action<SendEventToRegister> orig, SendEventToRegister self) {
        orig(self);

        if (!Enabled || _grabbing || self.State?.Name != CatchState || self.eventName.Value != CatchEvent) return;

        try {
            var strand = self.Fsm.GameObject;
            var hero = HeroController.instance;
            if (strand == null || hero == null || hero.cState.dead || !strand.name.StartsWith(StrandName, StringComparison.Ordinal) ||
                _isSceneClient?.Invoke() != true) {
                return;
            }

            var slash = strand.transform.root.Find(SlashSequence);
            _release = false;
            MonoBehaviourUtil.Instance.StartCoroutine(Grab(hero, slash == null ? null : slash.gameObject));
        } catch (Exception e) {
            Logger.Error($"Could not catch the hero:\n{e}");
        }
    }

    private static IEnumerator Grab(HeroController hero, GameObject? slash) {
        var scene = SceneManager.GetActiveScene().name;
        var renderer = hero.GetComponent<MeshRenderer>();
        var body = hero.GetComponent<Rigidbody2D>();
        GameObject? copy = null;
        // Cleared in the finally block, which may run before this coroutine ever waits
        _grabbing = true;
        TestEventLog.Log("client_grab_started", ("scene", scene), ("slash", slash != null));

        try {
            hero.RelinquishControl();
            hero.StopAnimationControl();
            hero.AffectedByGravity(false);
            if (renderer != null) renderer.enabled = false;

            if (slash != null) {
                // Its own copy: the scene's object belongs to the catch of the host
                copy = UnityEngine.Object.Instantiate(slash);
                var position = hero.transform.position;
                position.z = slash.transform.position.z;
                copy.transform.position = position;
                Defuse(copy, []);
                copy.SetActive(true);
                Defuse(copy, []);
            }

            var start = Time.time;
            var hits = 0;
            while (Time.time - start < HoldTime && !_release && hero != null && !hero.cState.dead &&
                   SceneManager.GetActiveScene().name == scene) {
                if (body != null) body.linearVelocity = Vector2.zero;

                if (hits < HitTimes.Length && Time.time - start >= HitTimes[hits]) {
                    hits++;
                    hero.TakeQuickDamage(1, true);
                }

                yield return null;
            }
        } finally {
            if (hero != null) {
                if (renderer != null) renderer.enabled = true;
                hero.AffectedByGravity(true);
                hero.StartAnimationControl();
                // A death that happened meanwhile ends with its own respawn, which gives control back
                if (!hero.cState.dead) hero.RegainControl();
            }

            if (copy != null) UnityEngine.Object.Destroy(copy);
            _grabbing = false;
            TestEventLog.Log("client_grab_ended", ("scene", scene), ("released", _release));
        }
    }
}
