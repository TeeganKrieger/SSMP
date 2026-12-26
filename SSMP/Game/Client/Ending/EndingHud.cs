// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using GlobalEnums;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Ending;

/// <summary>
/// The sequence that ends Grand Mother Silk changes the hero's silk and the HUD, and the game never undoes it: it goes
/// to the main menu and makes new ones. The way back into the game keeps them, so it is done here.
///
/// The sequence sets <see cref="PlayerData.UnlockSilkFinalCutscene"/> (the silk maximum is then whatever she has) and
/// its binds tell the HUD to "evolve": the bind orb's FSM switches off the health, the tool icons and more, and shows
/// the look of the ending instead.
///
/// Already before the first choice, also on the way to the Soul Snare, the sequence makes the bind orb listen for the
/// binds only (SILK DEATH BIND SETUP): from then on it keeps the look it had, lit or not, whatever the silk does.
/// </summary>
internal static class EndingHud {
    /// <summary>The state of the bind orb's FSM that changes the HUD to the look of the ending.</summary>
    private const string EvolveState = "Begin Evolve";

    /// <summary>The states of the bind orb's FSM in which it only listens to the sequence.</summary>
    private static readonly string[] SequenceStates =
        ["Add Event Registers", EvolveState, "Evolve", "Start Auto", "Auto Wait", "Increment Health"];

    /// <summary>The event with which the HUD's parts start over, appearing as after a load.</summary>
    private const string ReappearEvent = "HUD APPEAR RESET";

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    /// <summary>The silk that is left of the sequence's (up to many times the spool), at most the real maximum.</summary>
    internal static int SilkWithin(int silk, int max) => System.Math.Max(0, System.Math.Min(silk, max));

    /// <summary>Whether the sequence still has the bind orb, with or without the look of the ending.</summary>
    internal static bool HeldBySequence(string orbState, bool evolved) => evolved || SequenceStates.Contains(orbState);

    /// <summary>
    /// End the sequence's silk. Before the save after an ending: the silk is the only thing here that a save holds.
    /// </summary>
    public static void ResetSilk() {
        var playerData = PlayerData.instance;
        if (playerData == null || !playerData.UnlockSilkFinalCutscene) return;

        playerData.UnlockSilkFinalCutscene = false;
        var before = playerData.silk;
        playerData.silk = SilkWithin(before, playerData.CurrentSilkMax);
        TestEventLog.Log("ending_silk_reset", ("before", before), ("silk", playerData.silk));
    }

    /// <summary>Put the HUD back as it is in the game, if an ending changed it. Never stops the way back.</summary>
    public static void Restore() {
        try {
            ResetSilk();
            var cameras = GameCameras.SilentInstance;
            if (cameras == null) return;

            var spool = cameras.silkSpool;
            var redrawn = spool != null && RedrawSpool(spool);
            var fsms = cameras.GetComponentsInChildren<PlayMakerFSM>(true);
            var orb = fsms.FirstOrDefault(f => f.FsmName == "Display" && f.name == "Bind Orb");
            var look = orb != null ? orb!.FsmVariables.FindFsmGameObject("Evolved")?.Value : null;
            var evolved = look != null && look!.activeSelf;
            var held = orb != null && HeldBySequence(orb!.ActiveStateName, evolved);
            if (evolved) UndoEvolve(orb!);
            if (redrawn || held) TestEventLog.Log("ending_hud_restored", ("spool", redrawn), ("hud", evolved));
            if (held) global::GameManager.instance.StartCoroutine(Reappear(orb!, fsms));
        } catch (Exception e) {
            Logger.Error($"Could not put the HUD back after the ending:\n{e}");
        }
    }

    /// <summary>The spool's pieces keep the look they were made with, so they are all made anew.</summary>
    private static bool RedrawSpool(SilkSpool spool) {
        var changed = false;
        // The bar of Lost Lace's ending and the burst of Grand Mother Silk's: a new HUD has neither
        foreach (var name in new[] { "act3EndingParent", "silkFinalCutsceneBurst" }) {
            if (Field(spool, name)?.GetValue(spool) is not GameObject part || !part || !part.activeSelf) continue;

            part.SetActive(false);
            changed = true;
        }

        if (Field(spool, "wasInSilkFinalCutscene")?.GetValue(spool) is not true && !changed) return false;

        var playerData = PlayerData.instance;
        var (silk, parts) = (playerData.silk, playerData.silkParts);
        (playerData.silk, playerData.silkParts) = (0, 0);
        spool.RefreshSilk();
        (playerData.silk, playerData.silkParts) = (silk, parts);
        spool.RefreshSilk();
        spool.DrawSpool();
        return true;
    }

    /// <summary>Take the look of the ending off the HUD.</summary>
    private static void UndoEvolve(PlayMakerFSM orb) {
        var state = orb.FsmStates.FirstOrDefault(s => s.Name == EvolveState);
        if (state == null) return;

        foreach (var action in state.Actions) {
            switch (action) {
                // What it switched off goes on again, what it switched on off
                case ActivateGameObject switches:
                    var target = orb.Fsm.GetOwnerDefaultTarget(switches.gameObject);
                    if (target != null) target.SetActive(!switches.activate.Value);
                    break;
                // The ends of the spool
                case Tk2dPlayAnimationWithEvents play:
                    var end = orb.Fsm.GetOwnerDefaultTarget(play.gameObject);
                    var animator = end != null ? end.GetComponent<tk2dSpriteAnimator>() : null;
                    if (animator != null && animator!.DefaultClip != null) animator.Play(animator.DefaultClip);
                    break;
            }
        }
    }

    /// <summary>
    /// The bind orb, masks, spool and tool icons appear again, as after a load. Events to parts that are not shown are
    /// lost: then as soon as the player is in the game again.
    /// </summary>
    private static IEnumerator Reappear(PlayMakerFSM orb, PlayMakerFSM[] fsms) {
        var deadline = Time.unscaledTime + 900f;
        while (orb && !orb.gameObject.activeInHierarchy) {
            if (Time.unscaledTime > deadline) yield break;

            // Until the intro's first bind the HUD waits to be shown, which would not happen a second time
            while (orb && !InControl()) {
                if (Time.unscaledTime > deadline) yield break;
                yield return null;
            }

            yield return null;
        }

        // Started over meanwhile (by way of the main menu)
        if (!orb || !HeldBySequence(orb.ActiveStateName, false)) yield break;

        // Taken for the same crest, its frame would not start its own parts (meters, pips) again
        var frame = orb.GetComponent<BindOrbHudFrame>();
        if (frame != null) {
            foreach (var name in new[] { "currentFrameCrest", "currentFrameAnims", "onEndFrameAnim" }) {
                Field(frame, name)?.SetValue(frame, null);
            }
        }

        // The spool extender stays hidden as long as it believes the sequence runs
        foreach (var fsm in fsms) {
            var hidden = fsm.FsmVariables.FindFsmBool("Silk Death Active");
            if (hidden is not { Value: true }) continue;

            hidden.Value = false;
            fsm.enabled = true;
            fsm.SendEvent("TOOL EQUIPS CHANGED");
        }

        var parts = 0;
        foreach (var fsm in fsms) {
            if (!fsm || !fsm.gameObject.activeInHierarchy ||
                fsm.FsmGlobalTransitions.All(t => t.EventName != ReappearEvent)) continue;

            // Most of them switch themselves off when done, and would not hear it
            fsm.enabled = true;
            fsm.SendEvent(ReappearEvent);
            parts++;
        }

        TestEventLog.Log("ending_hud_reappeared", ("parts", parts));
    }

    private static bool InControl() {
        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        return gameManager != null && gameManager.GameState == GameState.PLAYING && !gameManager.IsInSceneTransition &&
               hero != null && hero.acceptingInput && PlayerData.instance.bindCutscenePlayed;
    }

    private static FieldInfo? Field(object owner, string name) => owner.GetType().GetField(name, Members);
}
