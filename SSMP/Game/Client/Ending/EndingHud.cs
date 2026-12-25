using System;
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
/// </summary>
internal static class EndingHud {
    /// <summary>The state of the bind orb's FSM that changes the HUD to the look of the ending.</summary>
    private const string EvolveState = "Begin Evolve";

    /// <summary>The event with which the HUD's parts start over, appearing as after a load.</summary>
    private const string Reappear = "HUD APPEAR RESET";

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    /// <summary>The silk that is left of the sequence's (up to many times the spool), at most the real maximum.</summary>
    internal static int SilkWithin(int silk, int max) => System.Math.Max(0, System.Math.Min(silk, max));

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
            var evolved = UndoEvolve(fsms);
            var parts = evolved ? ReappearHud(fsms) : 0;
            if (redrawn || evolved) {
                TestEventLog.Log("ending_hud_restored", ("spool", redrawn), ("hud", evolved), ("parts", parts));
            }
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

    /// <returns>Whether the HUD had the look of the ending.</returns>
    private static bool UndoEvolve(PlayMakerFSM[] fsms) {
        var orb = fsms.FirstOrDefault(f => f.FsmName == "Display" && f.name == "Bind Orb");
        var look = orb != null ? orb!.FsmVariables.FindFsmGameObject("Evolved")?.Value : null;
        if (look == null || !look!.activeSelf) return false;

        var state = orb!.FsmStates.FirstOrDefault(s => s.Name == EvolveState);
        if (state == null) return false;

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

        return true;
    }

    /// <summary>The bind orb, masks, spool and tool icons appear again, as after a load.</summary>
    /// <returns>How many parts were told to.</returns>
    private static int ReappearHud(PlayMakerFSM[] fsms) {
        var parts = 0;
        foreach (var fsm in fsms) {
            if (!fsm || !fsm.gameObject.activeInHierarchy ||
                fsm.FsmGlobalTransitions.All(t => t.EventName != Reappear)) continue;

            // Most of them switch themselves off when done, and would not hear it
            fsm.enabled = true;
            fsm.SendEvent(Reappear);
            parts++;
        }

        return parts;
    }

    private static FieldInfo? Field(object owner, string name) => owner.GetType().GetField(name, Members);
}
