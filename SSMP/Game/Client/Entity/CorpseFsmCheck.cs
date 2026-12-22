using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Whether the FSMs of a corpse only stage the death (effects, sounds, shakes, chunks), so that a scene client can run
/// them for its own copy. Without them the copy never finished dying (Moss Mother: the body stayed and the explosion
/// never came). Anything not known to be harmless keeps the FSMs off: they may run a bind, give an item, set a flag or
/// take control of the hero, which only the scene host does.
/// </summary>
internal static class CorpseFsmCheck {
    /// <summary>
    /// Starts of the action type names that only affect the corpse itself, or what is seen and heard.
    /// </summary>
    private static readonly string[] HarmlessPrefixes = [
        "Wait", "NextFrameEvent", "GetOwner", "GetPosition", "Audio", "PlayAudio", "PlayRandomAudio", "SetAudio",
        "FadeAudio", "TransitionToAudioSnapshot", "ApplyMusicCue", "PlayParticle", "StopParticle", "DoCameraShake",
        "CancelCameraShake", "SendCameraShake", "CameraShake", "PlayVibration", "StopVibration", "Tk2d",
        "SetMeshRenderer", "SetSpriteRenderer", "ActivateGameObject", "ActivateAllChildren", "FlingObject",
        "ObjectJitter", "SetVelocity2d", "Decelerate", "SetPosition", "SetScale", "SetRotation", "SetCollider",
        "SetCircleCollider", "SetPolygonCollider", "SetIsKinematic2d", "SetGravity2dScale", "CorpseFsmProxyBurst",
        // Scene events (boom, fanfare): this client has not had them, its copy of the boss never ran its death
        "SendEventToRegister",
        // The white flash of the final blow (First Sinner): without it her corpse never sent the event that opens the
        // gates
        "ScreenFader", "ScreenFlash",
        // Reading only; a corpse branches on them
        "PlayerDataBoolTest", "GetPlayerData", "CheckCollisionSide", "CheckSceneName", "SetVelocityByScale"
    ];

    /// <returns>The first action that is not known to be harmless, or null when all are.</returns>
    public static string? FindUnsafeAction(PlayMakerFSM fsm) {
        var states = fsm.Fsm?.States;
        if (states == null) {
            return "no states";
        }

        EntityInitializer.CheckPreProcessFsm(fsm);

        foreach (var state in states) {
            foreach (var action in state.Actions) {
                if (action.Enabled && !IsHarmless(action)) {
                    return action.GetType().Name;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Switch off every action that is not known to be harmless, so that the rest of the corpse FSM can run: what
    /// happens in the room at the end of a death (an event to the gates, the reward objects) is often sent from here.
    /// </summary>
    /// <returns>The switched off actions.</returns>
    public static List<FsmStateAction> DisableUnsafeActions(PlayMakerFSM fsm) {
        var disabled = new List<FsmStateAction>();
        var states = fsm.Fsm?.States;
        if (states == null) {
            return disabled;
        }

        EntityInitializer.CheckPreProcessFsm(fsm);

        foreach (var state in states) {
            foreach (var action in state.Actions) {
                if (action.Enabled && !IsHarmless(action)) {
                    action.Enabled = false;
                    disabled.Add(action);
                }
            }
        }

        return disabled;
    }

    private static bool IsHarmless(FsmStateAction action) {
        switch (action) {
            // Spawned effects, but never something that can be picked up
            case SpawnObjectFromGlobalPool spawn:
                return !HasPickup(spawn.gameObject?.Value);
            case CreateObject create:
                return !HasPickup(create.gameObject?.Value);
            // Only the camera shake, not another FSM's state
            case SetFsmBool setBool:
                return setBool.fsmName?.Value == "CameraShake";
            case SendEventByName send:
                var target = send.eventTarget?.gameObject?.GameObject;
                return target?.Name == "CameraParent" || target?.Value != null &&
                    RegisterRelay.MaySendTo(send.eventTarget!, target.Value, send.sendEvent?.Value ?? "");
            case SendMessage message:
                return message.functionCall?.FunctionName.StartsWith("Flash", StringComparison.Ordinal) == true;
        }

        var name = action.GetType().Name;
        foreach (var prefix in HarmlessPrefixes) {
            if (name.StartsWith(prefix, StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    internal static bool HasPickup(GameObject? prefab) =>
        prefab != null && (prefab.GetComponentInChildren<CollectableItemPickup>(true) != null ||
                           prefab.GetComponentInChildren<InteractableBase>(true) != null);
}
