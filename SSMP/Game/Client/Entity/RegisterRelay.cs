// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Delivers a register event of the scene host's enemy to the listeners in this client's room. A register event is
/// global: it also reaches the hero, the HUD, the camera and scripts that save things, so it is never simply sent
/// again. A listener gets it only if it is part of the room (not under DontDestroyOnLoad, so not the hero, the HUD,
/// the camera or a pooled object), is not synced otherwise (entity, health manager, batch kill, battle gate), has no
/// script behind it (but a responder that only moves or sounds the listener itself), and every state it can reach with the event only contains actions that are known to stage
/// something: nothing that gives an item, sets a flag, loads a scene or touches the hero.
/// </summary>
internal static class RegisterRelay {
    /// <summary>Whether the object is a synced enemy (either copy), which gets its state on its own.</summary>
    public static Func<GameObject, bool>? IsSyncedEntity;

    /// <summary>Events about the local hero or their own progress, whoever listens. "BG " is the arena sync's.</summary>
    private static readonly string[] DeniedEvents = [
        "HERO DAMAGED", "DID PARRY", "FSM CANCEL", "HEART COLLECTED", "REAPER ORB COLLECT", "LAST HP ADDED",
        "HEALTH CURSE HEALTH BROKEN"
    ];

    private static readonly string[] DeniedEventPrefixes = ["BG ", "HERO "];

    /// <summary>Starts of the action type names that only read, calculate, animate, or are seen and heard.</summary>
    private static readonly string[] StagingPrefixes = [
        "Wait", "NextFrameEvent", "Get", "Find", "Check", "Float", "Int", "Bool", "Vector", "Random", "Select",
        "Compare", "PlayerDataBool", "GameObjectCompare", "GameObjectIsNull", "StringCompare", "StringSwitch",
        "Tk2d", "Audio", "PlayAudio", "PlayRandomAudio", "SetAudio", "FadeAudio", "TransitionToAudioSnapshot",
        "ApplyMusicCue", "PlayParticle", "StopParticle", "DoCameraShake", "CancelCameraShake", "SendCameraShake",
        "PlayVibration", "StopVibration", "Animate", "Animator", "iTween", "Collision2d", "Trigger2d", "Ease",
        "Decelerate", "Accelerate", "SetParticle", "CameraRumble", "StopPlayParticle"
    ];

    /// <summary>Further staging actions, by their whole name.</summary>
    private static readonly HashSet<string> StagingTypes = [
        "ActivateGameObject", "ActivateGameObjectDelay", "ActivateAllChildren", "SetPosition", "SetPositionToObject2D", "SetRotation",
        "SetRandomRotation", "SetScale", "SetVelocity2d", "SetAngularVelocity2d", "SetVelocityByScale", "SetCollider",
        "SetCircleCollider", "SetPolygonCollider", "SetBoxCollider2D", "SetBoxCollider2DSizeVector", "SetMeshRenderer", "SetSpriteRenderer",
        "SetGravity2dScale", "SetIsKinematic2d", "SetRigidbody2DConstraints", "SetParent", "SetTag", "SetFloatValue",
        "SetIntValue", "SetBoolValue", "SetBoolValueV2", "SetStringValue", "SetGameObject", "SetVector3XYZ",
        "Translate", "TranslateRandom", "RotateTo", "FlipScale", "ObjectJitter", "FlingObject", "FlingObjects", "ChaseObjectGround",
        "ClampSpeed", "FadeGroupDown", "FaceObjectV2", "FaceObjectV4", "MatchScaleSign", "CreateNoise",
        "TiltBySpeed", "DistanceBetweenPoints", "ReceivedDamage", "SilkBossIdleBuzz",
        "SpawnObjectFromGlobalPool", "CreateObject",
        // Only seen or heard
        "ScreenFlash", "TriggerWorldRumble", "SetSpriteColor", "SetSpriteRendererSprite", "FadeNestedFadeGroup"
    ];

    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

    private static readonly FieldInfo? RegisterField =
        typeof(EventRegister).GetField("_eventRegister", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly FieldInfo? TargetFsmField = typeof(EventRegister).GetField("targetFsm", Fields);
    private static readonly FieldInfo? SetBoolField = typeof(EventRegister).GetField("setFsmBool", Fields);
    private static readonly FieldInfo? AliasField = typeof(EventRegister).GetField("aliasEvent", Fields);
    private static readonly FieldInfo? AliasModeField = typeof(EventRegister).GetField("aliasEventMode", Fields);
    private static readonly FieldInfo? ReceivedField = typeof(EventBase).GetField("ReceivedEvent", Fields);
    private static readonly FieldInfo? ResponderRegisterField =
        typeof(EventResponder).GetField("sendEventRegister", Fields);
    private static readonly FieldInfo? ResponderFsmsField =
        typeof(EventResponder).GetField("playmakerEventTargets", Fields);

    /// <summary>What a responder may call on its own object: it only moves, or is seen and heard.</summary>
    private static readonly HashSet<string> ResponderCalls = [
        "FlingSelf.DoFling", "FlingSelf.SetSpeedMin", "FlingSelf.SetSpeedMax", "SpinSelf.ReSpin",
        "ObjectBounce.StartBounce", "ObjectBounce.StopBounce", "ParticleSystem.Play", "ParticleSystem.Stop", "AudioSource.Play",
        "AudioSource.Stop", "PlayRandomAudioEvent.Play", "JitterSelf.StartJitter", "JitterSelf.StopJitter",
        "JitterSelf.StopJitterWithDecay", "CurveRotationAnimation.StartAnimationRandomFlip"
    ];

    private static bool IsDeniedEvent(string eventName) =>
        DeniedEvents.Contains(eventName) ||
        DeniedEventPrefixes.Any(p => eventName.StartsWith(p, StringComparison.Ordinal));

    /// <summary>Whether a signal of a room object is about the hero, so never for the others.</summary>
    public static bool IsDeniedSignal(string eventName) =>
        IsDeniedEvent(eventName) || eventName.Contains("HERO") || eventName.Contains("GRAB");

    /// <summary>Send the event to the listeners that may get it.</summary>
    public static void Deliver(string eventName) {
        var scene = SceneUtil.GetCurrentSceneName();
        if (IsDeniedEvent(eventName)) {
            TestEventLog.Log("register_denied", ("scene", scene), ("event", eventName));
            return;
        }

        // Without these fields no listener could be checked
        if (RegisterField?.GetValue(null) is not Dictionary<int, List<EventRegister>> registers ||
            TargetFsmField == null || SetBoolField == null || AliasField == null || AliasModeField == null ||
            ReceivedField == null) {
            Logger.Warn($"Cannot inspect the event registers, not delivering '{eventName}'");
            return;
        }

        var delivered = 0;
        if (registers.TryGetValue(EventRegister.GetEventHashCode(eventName), out var listeners)) {
            // A copy: receiving can add or remove listeners
            foreach (var register in listeners.ToArray()) {
                if (register == null) continue;

                try {
                    var reason = WhyNot(register);
                    if (reason == null) {
                        register.ReceiveEvent();
                        delivered++;
                    }

                    // Inactive objects are most of the listeners (other world states, disabled originals)
                    if (reason == "inactive") continue;

                    TestEventLog.Log(
                        reason == null ? "register_delivered" : "register_skipped",
                        ("scene", scene), ("event", eventName), ("object", register.name), ("reason", reason)
                    );
                } catch (Exception e) {
                    Logger.Warn($"Could not deliver '{eventName}' to '{register.name}': {e.Message}");
                }
            }
        }

        TestEventLog.Log("register_relayed", ("scene", scene), ("event", eventName), ("delivered", delivered));
    }

    /// <summary>
    /// Whether an event that the enemy sends to one object may be sent here too: only to an object of the room that is
    /// no synced enemy, and nothing about the hero (a grab of the scene host's hero must not grab the local one).
    /// </summary>
    public static bool MaySendTo(FsmEventTarget eventTarget, GameObject? target, string eventName) =>
        eventTarget.target is FsmEventTarget.EventTarget.GameObject or FsmEventTarget.EventTarget.GameObjectFSM &&
        target != null && IsRoomObject(target) && IsSyncedEntity?.Invoke(target) != true &&
        !IsDeniedEvent(eventName) && !eventName.Contains("HERO") && !eventName.Contains("GRAB");

    /// <summary>
    /// Whether entering the state only stages something, also in the states that follow it, so that a player who
    /// enters later may be put into it.
    /// </summary>
    public static bool MayShowState(PlayMakerFSM fsm, string stateName) {
        var open = new Stack<string>([stateName]);
        var seen = new HashSet<string>();
        var visited = new HashSet<(PlayMakerFSM, string)>();
        while (open.Count > 0) {
            var name = open.Pop();
            if (!seen.Add(name)) continue;

            var state = fsm.FsmStates.FirstOrDefault(s => s.Name == name);
            if (state == null) continue;

            foreach (var transition in state.Transitions) open.Push(transition.ToState);
            if (state.Actions.Any(a => a.Enabled && CheckAction(fsm, a, visited) != null)) return false;
        }

        return true;
    }

    /// <returns>Why the listener must not get its event here, or null if it may.</returns>
    public static string? WhyNot(EventRegister register) {
        var gameObject = register.gameObject;
        if (!gameObject.activeInHierarchy) return "inactive";
        // The jingle of a victory hangs under the game's own objects, and only plays
        if (register.SubscribedEvent.StartsWith("FANFARE ", StringComparison.Ordinal) &&
            gameObject.name.StartsWith("Fanfare", StringComparison.Ordinal)) {
            return null;
        }

        // A shot of an enemy lies in the pool of the game, and not in the room
        if (!IsRoomObject(gameObject) && !IsEnemyShot(gameObject)) return "not_room";
        if (IsSyncedEntity?.Invoke(gameObject) == true) return "entity";
        if (gameObject.GetComponent<HealthManager>() != null || gameObject.GetComponent<BatchKillEvent>() != null) {
            return "death_synced";
        }

        // A script behind the register can do anything
        var responds = false;
        if (ReceivedField!.GetValue(register) is Delegate received) {
            // Only puts itself out
            if (gameObject.GetComponent<WispFireballLight>() != null) return null;

            // The loose debris of a floor (the crow parts in Crawfather's room) hops through a responder
            foreach (var subscriber in received.GetInvocationList()) {
                var reason = subscriber.Target is EventResponder responder
                    ? CheckResponder(gameObject, responder)
                    : "script:" + subscriber.Method.DeclaringType?.Name;
                if (reason != null) return reason;
            }

            responds = true;
        }

        var eventName = register.SubscribedEvent;
        if (Convert.ToInt32(AliasModeField!.GetValue(register)) != 0 &&
            AliasField!.GetValue(register) is string { Length: > 0 } alias) {
            if (IsDeniedEvent(alias)) return "denied_alias";
            eventName = alias;
        }

        var target = TargetFsmField!.GetValue(register) as PlayMakerFSM;
        var fsms = target != null ? [target] : gameObject.GetComponents<PlayMakerFSM>();
        var setsBool = target != null && SetBoolField!.GetValue(register) is string { Length: > 0 };

        var visited = new HashSet<(PlayMakerFSM, string)>();
        var reacts = setsBool || responds;
        foreach (var fsm in fsms) {
            var reason = CheckFsm(fsm, eventName, setsBool, visited, out var listens);
            if (reason != null) return reason;
            reacts |= listens;
        }

        return reacts ? null : "no_reaction";
    }

    /// <returns>Why the responses of the responder must not run here, or null.</returns>
    private static string? CheckResponder(GameObject listener, EventResponder responder) {
        // It can pass the event on to everyone, or to any FSM
        if (ResponderRegisterField == null || ResponderFsmsField?.GetValue(responder) is not IEnumerable targets) {
            return "responder:unknown";
        }

        if (!string.IsNullOrEmpty(ResponderRegisterField.GetValue(responder) as string)) return "responder:register";

        // The game stops at the first empty entry
        var first = targets.Cast<object>().FirstOrDefault();
        if (first?.GetType().GetField("EventTarget")?.GetValue(first) is PlayMakerFSM fsm && fsm != null) {
            return "responder:fsm";
        }

        var responses = responder.OnRespond;
        var count = responses?.GetPersistentEventCount() ?? 0;
        if (count == 0) return "responder:nothing";

        for (var i = 0; i < count; i++) {
            var target = responses!.GetPersistentTarget(i) as UnityEngine.Component;
            var call = $"{responses.GetPersistentTarget(i)?.GetType().Name}.{responses.GetPersistentMethodName(i)}";
            if (target == null || !target.transform.IsChildOf(listener.transform) || !ResponderCalls.Contains(call)) {
                return "responder:" + call;
            }

            if (Continues(target)) return "responder:continues:" + call;
        }

        return null;
    }

    /// <summary>
    /// Whether the movement calls something itself when it starts or ends, which can be anything.
    /// </summary>
    private static bool Continues(UnityEngine.Component target) =>
        target.GetType()
            .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Any(field => field.GetValue(target) is UnityEngine.Events.UnityEventBase next &&
                          next.GetPersistentEventCount() > 0);

    private static bool IsEnemyShot(GameObject gameObject) =>
        gameObject.GetComponent<DamageHero>() != null && !ClientHeroGuard.IsLocalHero(gameObject);

    private static bool IsRoomObject(GameObject gameObject) {
        var scene = gameObject.scene;
        return scene.IsValid() && scene.name != "DontDestroyOnLoad" && !ClientHeroGuard.IsLocalHero(gameObject);
    }

    /// <summary>
    /// Check all states that the FSM can reach from the transitions on the event (all states if the register also
    /// sets one of its variables, which any state may read).
    /// </summary>
    private static string? CheckFsm(
        PlayMakerFSM fsm, string eventName, bool all, HashSet<(PlayMakerFSM, string)> visited, out bool listens
    ) {
        listens = false;
        if (!visited.Add((fsm, eventName))) return null;

        // The arena sync runs the battle gates
        if (fsm.FsmStates.Any(s => s.Transitions.Any(t => t.EventName.StartsWith("BG ", StringComparison.Ordinal))) ||
            fsm.FsmGlobalTransitions.Any(t => t.EventName.StartsWith("BG ", StringComparison.Ordinal))) {
            return "battle_gate";
        }

        EntityInitializer.CheckPreProcessFsm(fsm);

        var open = new Stack<string>(
            fsm.FsmStates.SelectMany(s => s.Transitions).Concat(fsm.FsmGlobalTransitions)
                .Where(t => t.EventName == eventName).Select(t => t.ToState)
        );
        listens = open.Count > 0;
        if (all) {
            foreach (var state in fsm.FsmStates) open.Push(state.Name);
        }

        var seen = new HashSet<string>();
        while (open.Count > 0) {
            var name = open.Pop();
            if (!seen.Add(name)) continue;

            var state = fsm.FsmStates.FirstOrDefault(s => s.Name == name);
            if (state == null) continue;

            foreach (var transition in state.Transitions) open.Push(transition.ToState);

            foreach (var action in state.Actions) {
                if (!action.Enabled) continue;

                var reason = CheckAction(fsm, action, visited);
                if (reason != null) return reason;
            }
        }

        return null;
    }

    /// <returns>Why the action is not safe to run here, or null.</returns>
    private static string? CheckAction(
        PlayMakerFSM fsm, FsmStateAction action, HashSet<(PlayMakerFSM, string)> visited
    ) {
        var type = action.GetType().Name;
        switch (action) {
            case SendEventByName send:
                return CheckSend(fsm, send.eventTarget, send.sendEvent.Value, visited);
            case SendEventByNameV2 send:
                return CheckSend(fsm, send.eventTarget, send.sendEvent.Value, visited);
            case SendEventToRegister send:
                return CheckNested(send.eventName);
            case SendEventToRegisterV2 send:
                return CheckNested(send.EventName);
            case SendMessage message:
                var function = message.functionCall?.FunctionName ?? "";
                if (!function.StartsWith("Flash", StringComparison.OrdinalIgnoreCase) &&
                    function is not ("StartBounce" or "StopBounce")) {
                    return "action:SendMessage " + function;
                }

                break;
            // An updraft lifts whoever stands in it, on their own machine, and lets go of them when it ends
            case CallMethodProper {
                behaviour.Value: nameof(HeroController), methodName.Value: "EnterUpdraft" or "ExitUpdraft"
            }:
                return null;
            // What the listener made itself, e.g. the lift of an updraft, which goes when the updraft ends
            case DestroyObject destroy:
                var gone = destroy.gameObject?.Value;
                return gone == null || IsOwnObject(fsm, gone) ? null : "action:DestroyObject";
            case SetFsmBool setBool:
                if (setBool.fsmName?.Value != "CameraShake" &&
                    !IsOwnObject(fsm, fsm.Fsm.GetOwnerDefaultTarget(setBool.gameObject))) {
                    return "action:SetFsmBool";
                }

                return null;
            default:
                if (!StagingTypes.Contains(type) &&
                    !StagingPrefixes.Any(p => type.StartsWith(p, StringComparison.Ordinal))) {
                    return "action:" + type;
                }

                break;
        }

        // Reading the hero is fine, changing them or anything that outlives the room is not
        if (type.StartsWith("Get", StringComparison.Ordinal) || type.StartsWith("Find", StringComparison.Ordinal) ||
            type.StartsWith("Check", StringComparison.Ordinal)) {
            return null;
        }

        foreach (var field in action.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public)) {
            var target = field.GetValue(action) switch {
                FsmOwnerDefault ownerDefault => fsm.Fsm.GetOwnerDefaultTarget(ownerDefault),
                FsmGameObject value when field.Name is "gameObject" or "parent" or "Parent" => value.Value,
                _ => null
            };
            if (target == null) continue;

            // Prefabs are in no scene; only the objects that are switched on can carry something to pick up
            if (target.scene.IsValid() && !IsRoomObject(target)) return "target_outside_room:" + type;
            // Switching off hands out nothing, e.g. a pilgrim one can talk to that makes way for its corpse
            if (action is ActivateGameObject { activate.Value: false }
                or HutongGames.PlayMaker.Actions.ActivateGameObjectDelay { activate.Value: false }) continue;

            if (action is ActivateGameObject or HutongGames.PlayMaker.Actions.ActivateGameObjectDelay
                    or HutongGames.PlayMaker.Actions.ActivateAllChildren or CreateObject
                    or SpawnObjectFromGlobalPool && CorpseFsmCheck.HasPickup(target)) {
                return "pickup:" + type;
            }
        }

        var prefab = action switch {
            SpawnObjectFromGlobalPool spawn => spawn.gameObject?.Value,
            CreateObject create => create.gameObject?.Value,
            _ => null
        };
        return CorpseFsmCheck.HasPickup(prefab) ? "pickup:" + type : null;
    }

    private static string? CheckNested(FsmString eventName) =>
        eventName.UsesVariable || IsDeniedEvent(eventName.Value)
            ? "action:SendEventToRegister " + eventName.Value
            : null;

    /// <summary>A listener may only talk to itself, its children (checked too) and the camera.</summary>
    private static string? CheckSend(
        PlayMakerFSM fsm, FsmEventTarget eventTarget, string eventName, HashSet<(PlayMakerFSM, string)> visited
    ) {
        if (eventTarget.sendToChildren.Value) return "action:send to children " + eventName;
        if (eventTarget.target == FsmEventTarget.EventTarget.Self) {
            // Its global transitions are not covered by following the states
            return CheckFsm(fsm, eventName, false, visited, out _);
        }

        if (eventTarget.target is not (FsmEventTarget.EventTarget.GameObject
            or FsmEventTarget.EventTarget.GameObjectFSM)) {
            return "action:send " + eventTarget.target;
        }

        var target = fsm.Fsm.GetOwnerDefaultTarget(eventTarget.gameObject);
        if (target == null || target.name == "CameraParent") return null;
        if (!IsOwnObject(fsm, target)) return "action:send " + eventName;
        // A disabled copy of a synced enemy does nothing with it
        if (IsSyncedEntity?.Invoke(target) == true) return null;

        foreach (var other in target.GetComponents<PlayMakerFSM>()) {
            var reason = CheckFsm(other, eventName, false, visited, out _);
            if (reason != null) return reason;
        }

        return null;
    }

    private static bool IsOwnObject(PlayMakerFSM fsm, GameObject? target) =>
        target != null && target.transform.IsChildOf(fsm.transform);
}
