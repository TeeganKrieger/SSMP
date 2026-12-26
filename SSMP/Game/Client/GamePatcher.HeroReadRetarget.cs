// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Fsm;
using SSMP.Game.Client.Entity.Action;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Makes FSM actions that only READ the position or direction of the hero use the approved multiplayer target of
/// the enemy instead of the scene host's own hero. The targeted actions of <see cref="ActionRegistry"/> replace
/// their fields permanently; the actions here are handled by a temporary substitution of the field during the call
/// of <c>OnEnter</c>/<c>OnUpdate</c>/<c>OnFixedUpdate</c>, so FSM variables such as <c>Hero</c> stay untouched.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// Read-only actions and the fields that are read as a position/direction of an object. A field is only
    /// substituted when it currently resolves to the local hero. Actions that act ON the hero (mesh renderer,
    /// velocity, messages, events, method calls, position setting of the hero, parenting, silk, audio, animation) are
    /// deliberately not in this table, and neither are spawn actions (<c>spawnPoint</c> is the hero in grab states).
    /// </summary>
    private static readonly (string Action, string[] Fields)[] HeroReadActions = [
        ("GetXDistance", ["target", "gameObject"]),
        ("GetYDistance", ["target", "gameObject"]),
        ("GetPosition", ["gameObject"]),
        ("GetPosition2d", ["gameObject"]),
        ("GetPosition2D", ["gameObject"]),
        ("ChaseObjectVertical", ["target"]),
        ("ChaseObjectSpread", ["target"]),
        ("ChaseObjectV3", ["target"]),
        ("ChaseObjectWisp", ["target"]),
        ("CheckFacingTarget", ["target"]),
        ("CheckXPosition", ["gameObject"]),
        ("CheckPassedTarget", ["Target"]),
        ("FindClosest", ["gameObject"]),
        ("MatchScaleSign", ["MatchTo"]),
        ("SetPositionToObject2D", ["targetObject"]),
        ("SetPositionToObject", ["targetObject"]),
        ("Tk2DAnimationByDirection", ["objectToFace"]),
        ("FaceObjectV3", ["ObjectB"]),
        ("FaceObjectV4", ["ObjectB"]),
        ("DistanceFlyHorizontal", ["target"]),
        ("DistanceFlyV3", ["target"]),
        ("DistanceWalk", ["target"]),
        ("DistanceWalkServitor", ["target"]),
        ("DistanceWalkServitorV", ["target"]),
        ("DistanceWalkV2", ["target"]),
        ("DistanceWalkVertical", ["target"]),
        ("RunAway", ["target"]),
        ("CheckYPosition", ["gameObject"]),
        ("CheckYPositionV2", ["gameObject"]),
        ("GetDistanceV2", ["target"]),
        ("GetDistanceXYZ", ["target"]),
        ("GetMidPoint", ["target"]),
        ("GetDirection2D", ["From", "To"]),
        ("GetTrackTriggerClosestObject", ["ClosestTo"]),
        ("MovedPastTargetEvent", ["Target"]),
        ("LineCast2d", ["fromGameObject", "toGameObject"]),
        ("RayCast2d", ["fromGameObject"]),
        ("RayCast2dV2", ["fromGameObject"]),
        ("RayCast2dV3", ["FromGameObject"]),
        ("FaceObjectAnim", ["target"]),
        ("FaceObjectTk2dSpriteScale", ["ObjectB"]),
        ("FaceObjectV5", ["ObjectB"]),
        ("LookAt2dGameObject", ["targetObject"]),
        ("SmoothFollowTarget2D", ["targetObject"]),
        // The hero kept as the target of the attack that follows ("Current Target", "Target")
        ("SetGameObject", ["gameObject"])
    ];

    /// <summary>
    /// Action type name prefixes of actions that do not make a state "act on the hero" (audio at the hero).
    /// </summary>
    private static readonly string[] BenignHeroActionPrefixes = ["Audio", "PlayAudio"];

    /// <summary>
    /// Number of entries into the state <c>Retry Frame</c> by the same FSM in one frame after which the retry loop of
    /// Groal (<c>Dive Up Antic</c>) is cut short.
    /// </summary>
    private const int RetryClampThreshold = 12;

    /// <summary>
    /// The largest <c>X Shift</c> Groal's <c>Dive Up Antic</c> adds to the hero's X position (RandomFloat 3 to 10).
    /// </summary>
    private const float GroalMaxXShift = 10.5f;

    /// <summary>
    /// Minimum seconds between two <c>enemy_hero_read_redirected</c> events of the same action in the same state.
    /// </summary>
    private const float RedirectEventIntervalSeconds = 10f;

    private sealed record HeroReadField(FieldInfo Info, bool IsOwnerDefault);

    /// <summary>
    /// Fields per hooked action type.
    /// </summary>
    private static readonly Dictionary<Type, HeroReadField[]> HeroReadFields = new();

    /// <summary>
    /// Per state whether it contains an action that acts on the hero.
    /// </summary>
    private static readonly Dictionary<FsmState, bool> StateActsOnHeroCache = new();

    /// <summary>
    /// Last event time and the number of redirects since then per action/state key.
    /// </summary>
    private static readonly Dictionary<string, (float Time, int Count)> RedirectEventState = new();

    private readonly List<Hook> _heroReadHooks = [];

    /// <summary>
    /// Hooks the read-only actions.
    /// </summary>
    private void RegisterHeroReadHooks() {
        DisposeHeroReadHooks();

        foreach (var (actionName, fieldNames) in HeroReadActions) {
            var actionType = GetFsmActionTypeByName(actionName);
            if (actionType == null || ActionRegistry.TargetedFsmActionTypes.Contains(actionName)) {
                continue;
            }

            var fields = new List<HeroReadField>();
            foreach (var fieldName in fieldNames) {
                var field = actionType.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public);
                if (field == null) continue;

                if (field.FieldType == typeof(FsmGameObject)) {
                    fields.Add(new HeroReadField(field, false));
                } else if (field.FieldType == typeof(FsmOwnerDefault)) {
                    fields.Add(new HeroReadField(field, true));
                }
            }

            if (fields.Count == 0) continue;

            HeroReadFields[actionType] = fields.ToArray();

            foreach (var methodName in new[] { "OnEnter", "OnUpdate", "OnFixedUpdate" }) {
                var method = actionType.GetMethod(methodName, InstancePublicFlags | InstanceNonPublicFlags);
                if (method == null || method.DeclaringType != actionType) continue;

                try {
                    _heroReadHooks.Add(new Hook(method, OnHeroReadAction));
                } catch (Exception e) {
                    Logger.Debug($"Could not hook {actionType.Name}.{methodName} for hero reads: {e.Message}");
                }
            }
        }
    }

    private void DisposeHeroReadHooks() {
        foreach (var hook in _heroReadHooks) {
            hook.Dispose();
        }

        _heroReadHooks.Clear();
        HeroReadFields.Clear();
        StateActsOnHeroCache.Clear();
        RedirectEventState.Clear();
    }

    /// <summary>
    /// The substituted fields of one call (at most two fields per action are substituted).
    /// </summary>
    private struct HeroReadSwap {
        public FsmStateAction Action;
        public FieldInfo? Field0;
        public FieldInfo? Field1;
        public FsmOwnerDefault? Owner0;
        public FsmOwnerDefault? Owner1;
        public FsmGameObject? Original0;
        public FsmGameObject? Original1;

        public void Restore() {
            Put(Field0, Owner0, Original0);
            Put(Field1, Owner1, Original1);
        }

        private readonly void Put(FieldInfo? field, FsmOwnerDefault? owner, FsmGameObject? original) {
            if (field == null) return;

            if (owner != null) {
                owner.gameObject = original;
            } else {
                field.SetValue(Action, original);
            }
        }
    }

    /// <summary>
    /// Runs a read-only action with the hero fields substituted by the approved target of the enemy, if any.
    /// </summary>
    private static void OnHeroReadAction(Action<FsmStateAction> orig, FsmStateAction self) {
        var swap = default(HeroReadSwap);
        var substituted = (EnemyApprovedTargets.Count > 0 || PlayerTargetRegistry.AnySittingOut?.Invoke() == true ||
                           Arena.ArenaSync.AnyShutOut) && TrySubstituteHeroRead(self, ref swap);
        var reach = default(HeroReadSwap);
        var reached = TrySubstituteOutOfReach(self, ref reach);

        try {
            orig(self);
        } finally {
            if (reached) reach.Restore();
            if (substituted) swap.Restore();
        }

        ClampGroalRetryLoop(self);
    }

    /// <summary>
    /// Substitutes the fields of the action that currently resolve to the local hero by the approved target of the
    /// owning enemy.
    /// </summary>
    /// <returns>Whether at least one field was substituted (the caller must then restore).</returns>
    private static bool TrySubstituteHeroRead(FsmStateAction action, ref HeroReadSwap swap) {
        var fsm = action.Fsm;
        var enemy = fsm?.GameObject;
        var hero = HeroController.instance;
        if (enemy == null || hero == null || !HeroReadFields.TryGetValue(action.GetType(), out var fields)) {
            return false;
        }

        if (!IsAggroSceneHost() || PlayerTargetRegistry.GetTrackedPlayerRoot(enemy) != null) {
            return false;
        }

        var target = GetApprovedEnemyTarget(enemy);
        var heroObject = hero.gameObject;
        var sitting = PlayerTargetRegistry.AnySittingOut?.Invoke() == true;
        // A variable may still hold a player who has lost since: the fighting local hero is read instead
        if (target == null && sitting && !PlayerTargetRegistry.SitsOut(heroObject)) target = heroObject;
        // While the local hero is under the control of a sequence (grab, bind, cutscene) the action may belong to
        // that sequence: keep it on the local hero. Not for a local hero outside the enemy's arena (sitting on a
        // bench there also counts as such control)
        var restricted = Arena.ArenaSync.Restricts(enemy);
        var localOutside = restricted && Arena.ArenaSync.ShutsOut(enemy, heroObject);
        if (target == null || target == heroObject && !sitting && !restricted ||
            hero.controlReqlinquished && !localOutside) {
            return false;
        }

        // First field that is the local hero decides cheaply; the state check is only needed for a real substitution
        var count = 0;
        foreach (var field in fields) {
            var read = ReadTarget(action, field);
            if (read == null || read == target || read != heroObject && !PlayerTargetRegistry.SitsOut(read) &&
                !(restricted && PlayerTargetRegistry.GetTrackedPlayerRoot(read) == read &&
                  Arena.ArenaSync.ShutsOut(enemy, read))) continue;

            if (count == 0 && ActsOnHeroInState(action.State, heroObject)) {
                return false;
            }

            var replacement = new FsmGameObject { Value = target };
            if (count == 0) {
                swap.Action = action;
                swap.Field0 = field.Info;
                if (field.IsOwnerDefault) {
                    swap.Owner0 = (FsmOwnerDefault) field.Info.GetValue(action);
                    swap.Original0 = swap.Owner0.gameObject;
                    swap.Owner0.gameObject = replacement;
                } else {
                    swap.Original0 = (FsmGameObject) field.Info.GetValue(action);
                    field.Info.SetValue(action, replacement);
                }
            } else if (count == 1) {
                swap.Field1 = field.Info;
                if (field.IsOwnerDefault) {
                    swap.Owner1 = (FsmOwnerDefault) field.Info.GetValue(action);
                    swap.Original1 = swap.Owner1.gameObject;
                    swap.Owner1.gameObject = replacement;
                } else {
                    swap.Original1 = (FsmGameObject) field.Info.GetValue(action);
                    field.Info.SetValue(action, replacement);
                }
            }

            count++;
        }

        if (count > 0) {
            NoteHeroReadRedirected(action, target);
        }

        return count > 0;
    }

    private static GameObject? ReadTarget(FsmStateAction action, HeroReadField field) {
        var value = field.Info.GetValue(action);
        if (value == null) return null;

        if (field.IsOwnerDefault) {
            var owner = (FsmOwnerDefault) value;
            return owner.OwnerOption == OwnerDefaultOption.SpecifyGameObject ? owner.gameObject?.Value : null;
        }

        return ((FsmGameObject) value).Value;
    }

    /// <summary>
    /// Whether the state of an action contains another action that acts ON the hero (moves, hides, messages or
    /// positions it, ...), which means that the state is part of a grab/bind/cutscene sequence. Cached per state.
    /// </summary>
    private static bool ActsOnHeroInState(FsmState? state, GameObject heroObject) {
        if (state == null) return false;
        if (StateActsOnHeroCache.TryGetValue(state, out var cached)) return cached;

        var result = false;
        foreach (var other in state.Actions) {
            if (other == null || !other.Enabled) continue;

            var type = other.GetType();
            var name = type.Name;
            if (HeroReadFields.ContainsKey(type) || ActionRegistry.TargetedFsmActionTypes.Contains(name) ||
                IsBenignHeroAction(name)) {
                continue;
            }

            if (ReferencesLocalHero(other, heroObject)) {
                result = true;
                break;
            }
        }

        StateActsOnHeroCache[state] = result;
        return result;
    }

    private static bool IsBenignHeroAction(string typeName) {
        foreach (var prefix in BenignHeroActionPrefixes) {
            if (typeName.StartsWith(prefix, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    private static bool ReferencesLocalHero(FsmStateAction action, GameObject heroObject) {
        foreach (var field in action.GetType().GetFields(
                     BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                 )) {
            if (field.FieldType == typeof(FsmGameObject)) {
                if (field.GetValue(action) is FsmGameObject fsmGameObject && IsHeroReference(fsmGameObject, heroObject)) {
                    return true;
                }
            } else if (field.FieldType == typeof(FsmOwnerDefault)) {
                if (field.GetValue(action) is FsmOwnerDefault { OwnerOption: OwnerDefaultOption.SpecifyGameObject } owner &&
                    owner.gameObject != null && IsHeroReference(owner.gameObject, heroObject)) {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsHeroReference(FsmGameObject fsmGameObject, GameObject heroObject) {
        return fsmGameObject.Value == heroObject ||
               !string.IsNullOrEmpty(fsmGameObject.Name) && IsTargetVariableName(fsmGameObject.Name);
    }

    /// <summary>
    /// Writes the rate-limited <c>enemy_hero_read_redirected</c> test event.
    /// </summary>
    private static void NoteHeroReadRedirected(FsmStateAction action, GameObject target) {
        var fsm = action.Fsm;
        var actionName = action.GetType().Name;
        var stateName = action.State?.Name ?? "";
        var key = $"{fsm?.GameObject?.GetInstanceID()}|{fsm?.Name}|{stateName}|{actionName}";

        RedirectEventState.TryGetValue(key, out var previous);
        var now = Time.unscaledTime;
        if (previous.Time > 0f && now - previous.Time < RedirectEventIntervalSeconds) {
            RedirectEventState[key] = (previous.Time, previous.Count + 1);
            return;
        }

        if (RedirectEventState.Count > 200) RedirectEventState.Clear();
        RedirectEventState[key] = (now, 0);

        PlayerTargetRegistry.TryGetRemotePlayerInfo(target, out var playerId, out var playerName);
        TestEventLog.Log(
            "enemy_hero_read_redirected",
            ("action", actionName),
            ("state", stateName),
            ("fsm", fsm?.Name),
            ("object", fsm?.GameObject?.name),
            ("target", target.name),
            ("targetPlayerId", playerId == ushort.MaxValue ? null : playerId),
            ("targetPlayer", string.IsNullOrEmpty(playerName) ? null : playerName),
            ("suppressed", previous.Count)
        );
    }

    /// <summary>
    /// Safety net for Groal's <c>Dive Up Antic</c> / <c>Retry Frame</c> loop. <c>Dive Up Antic</c> stores the
    /// target's X plus a random shift of at most 10 in <c>Entry X</c> and retries through the action-less state
    /// <c>Retry Frame</c> (which does not wait a frame) until the result is within <c>X Min</c>..<c>X Max</c>. With
    /// a target farther than the shift from the arena, this never ends and PlayMaker disables the FSM for good.
    /// After <see cref="RetryClampThreshold"/> retries in the same frame the stored X is clamped so that the shift
    /// cannot leave the range. Normal retries (a few per dive) are untouched.
    /// </summary>
    private static void ClampGroalRetryLoop(FsmStateAction action) {
        if (action is not GetPosition2d { x: { } x } || x.Name != "Entry X" ||
            FsmLoopDiagnostics.RetryFrameCount(action.Fsm) < RetryClampThreshold) {
            return;
        }

        var min = action.Fsm.Variables.FindFsmFloat("X Min");
        var max = action.Fsm.Variables.FindFsmFloat("X Max");
        if (min == null || max == null) return;

        var low = min.Value + GroalMaxXShift;
        var high = max.Value - GroalMaxXShift;
        var clamped = low <= high ? Mathf.Clamp(x.Value, low, high) : (min.Value + max.Value) / 2f;
        if (Mathf.Approximately(clamped, x.Value)) return;

        TestEventLog.Log(
            "fsm_retry_clamped",
            ("fsm", action.Fsm.Name),
            ("object", action.Fsm.GameObject?.name),
            ("state", action.State?.Name),
            ("retries", FsmLoopDiagnostics.RetryFrameCount(action.Fsm)),
            ("from", x.Value),
            ("to", clamped)
        );
        x.Value = clamped;
    }
}
