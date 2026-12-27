// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01: Restored hooks on the current API with safe creation; added enemy retargeting and crash guards
// 2026-12-18: Rewrote the tink effect IL patch for the new game version, leaving it unpatched on a mismatch
// 2026-12-20 to 2026-12-22: Note local hits for enemy aggro and block clients' interaction with a dying boss
// 2026-12-22: Touch pickups ignore other players, fixed local recoil filter, added hero death and speed hooks
// 2026-12-23: Count Father of the Flame hits once, guard one-shot sounds, watch stuck invulnerability and tools
// 2026-12-24: Parry and invulnerability watch registers its own hooks; added guard for a hero left hidden
// 2026-12-27: Another player's strikes do not move the platforms of a memory

using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker.Actions;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Registers and owns standalone multiplayer patches for player-only interactions, enemy target actions,
/// camera locks, damage feedback, and transition filtering.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// Binding flags used to access private instance members through reflection.
    /// </summary>
    private const BindingFlags InstanceNonPublicFlags = BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>
    /// Binding flags used to access public instance members through reflection.
    /// </summary>
    private const BindingFlags InstancePublicFlags = BindingFlags.Public | BindingFlags.Instance;

    /// <summary>
    /// Binding flags used to access private, public, and static members through reflection.
    /// </summary>
    private const BindingFlags StaticNonPublicPublicFlags =
        BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;

    /// <summary>
    /// Hook for retargeting <see cref="ChaseObject"/> movement before the original buzz chase logic runs.
    /// </summary>
    private Hook? _chaseObjectDoBuzzHook;

    /// <summary>
    /// Hook for retargeting <see cref="ChaseObjectV2"/> movement before the original chase logic runs.
    /// </summary>
    private Hook? _chaseObjectV2DoChaseHook;

    /// <summary>
    /// IL hook for suppressing local-only tink feedback and correcting remote-hit tink effects.
    /// </summary>
    private ILHook? _tinkEffectTryDoTinkReactionNoDamagerHook;

    /// <summary>
    /// IL hook for suppressing local-only invincibility feedback caused by remote player hits.
    /// </summary>
    private ILHook? _healthManagerInvincibleHook;

    /// <summary>
    /// IL hook for preventing remote player hits from granting local-only rewards or side effects.
    /// </summary>
    private ILHook? _healthManagerTakeDamageHook;

    /// <summary>
    /// Hook for filtering local-only PlayMaker method calls such as hero recoil and bounce feedback.
    /// </summary>
    private Hook? _audioOneShotHook;
    private Hook? _callMethodProperDoMethodCallHook;

    /// <summary>
    /// Hook for allowing camera lock checks to remain valid while connected and paused.
    /// </summary>
    private Hook? _cameraLockAreaIsInApplicableGameStateHook;

    /// <summary>
    /// Hook for guarding <see cref="Crawler.StopCrawling"/> against destruction-time null reference errors.
    /// </summary>
    private Hook? _crawlerStopCrawlingHook;

    /// <summary>
    /// Hook that repairs SetParticleScale's cached parent state when a death effect is reparented or detached.
    /// </summary>
    private Hook? _setParticleScaleParentChangedHook;

    /// <summary>
    /// Hook for guarding <see cref="WalkerV2.StopWalking"/> against destruction-time null reference errors.
    /// </summary>
    private Hook? _walkerV2StopWalkingHook;

    /// <summary>
    /// Hook for guarding <see cref="Walker.Stop"/> against destruction-time null reference errors.
    /// </summary>
    private Hook? _walkerStopHook;

    /// <summary>
    /// The NetClient instance to check if we are connected to a server.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The static EntityManager instance used by enemy targeting to avoid scene-wide object scans.
    /// </summary>
    private static EntityManager? _entityManagerInstance;

    /// <summary>
    /// The hooks that are registered while connected to a server.
    /// </summary>
    private readonly List<Hook> _hooks = [];

    /// <summary>
    /// Whether knockback of the local player is currently suppressed because a remote player's attack is being
    /// processed. See <see cref="DamageEnemiesOnLateFixedUpdate"/>.
    /// </summary>
    private bool _suppressHeroKnockback;

    public GamePatcher(NetClient netClient, EntityManager entityManager) {
        _netClient = netClient;
        _entityManagerInstance = entityManager;
    }

    /// <summary>
    /// Registers all gameplay hooks owned by this patcher.
    /// </summary>
    public void RegisterHooks() {
        InvulnerabilityWatch.RegisterHooks();
        ToolsStateGuard.RegisterHooks();
        HeroShownGuard.Register();
        _tinkEffectTryDoTinkReactionNoDamagerHook = TryCreateILHook(
            typeof(TinkEffect),
            "TryDoTinkReactionNoDamager",
            TinkEffectOnTryDoTinkReactionNoDamager,
            parameterTypes: [
                typeof(GameObject), typeof(bool), typeof(bool), typeof(bool), typeof(Vector2).MakeByRefType()
            ]
        );

        _healthManagerInvincibleHook = TryCreateILHook(
            typeof(HealthManager), "Invincible", HealthManagerOnInvincible
        );

        _healthManagerTakeDamageHook = TryCreateILHook(
            typeof(HealthManager), "TakeDamage", HealthManagerOnTakeDamage
        );

        _callMethodProperDoMethodCallHook = TryCreateHook(
            typeof(CallMethodProper), "DoMethodCall", CallMethodProperOnDoMethodCall
        );

        _audioOneShotHook = TryCreateHook(
            typeof(AudioPlayerOneShot), "DoPlayRandomClip", AudioPlayerOneShotOnDoPlayRandomClip
        );

        _cameraLockAreaIsInApplicableGameStateHook = TryCreateHook(
            typeof(CameraLockArea),
            "IsInApplicableGameState",
            CameraLockAreaOnIsInApplicableGameState,
            StaticNonPublicPublicFlags
        );

        EventHooks.InteractableBaseAddInsideIL += ILInteractableBaseAddInside;
        EventHooks.InteractableBaseLocalAddInsideIL += ILInteractableBaseAddInside;

        EventHooks.TransitionPointOnTriggerEnter2DIL += ILTransitionPointOnTrigger2D;
        EventHooks.TransitionPointOnTriggerStay2DIL += ILTransitionPointOnTrigger2D;

        EventHooks.CameraLockAreaAwake += OnCameraLockAreaAwake;

        _chaseObjectDoBuzzHook = TryCreateHook(
            typeof(ChaseObject), "DoBuzz", OnChaseObjectDoBuzz, InstanceNonPublicFlags
        );

        _chaseObjectV2DoChaseHook = TryCreateHook(
            typeof(ChaseObjectV2), "DoChase", OnChaseObjectV2DoChase, InstanceNonPublicFlags
        );

        RegisterDetectionHooks();

        _crawlerStopCrawlingHook = TryCreateHook(
            typeof(Crawler),
            "StopCrawling",
            OnCrawlerStopCrawling
        );

        _setParticleScaleParentChangedHook = TryCreateHook(
            typeof(EnemyDeathEffects).Assembly.GetType("SetParticleScale"),
            "OnTransformParentChanged",
            OnSetParticleScaleParentChanged
        );

        _walkerV2StopWalkingHook = TryCreateHook(
            typeof(WalkerV2),
            "StopWalking",
            OnWalkerV2StopWalking
        );

        _walkerStopHook = TryCreateHook(
            typeof(Walker),
            "Stop",
            OnWalkerStop,
            parameterTypes: typeof(Walker.StopReasons)
        );

        RegisterAggressionHooks();
        RegisterPerformanceHooks();
        RegisterHeroDeathHooks();

        AddHook(typeof(InteractableBase), nameof(InteractableBase.Activate), InteractableBaseOnActivate);
        AddHook(typeof(CollectableItemPickup), "Awake", CollectableItemPickupOnAwake);
        AddHook(typeof(DamageEnemies), nameof(DamageEnemies.LateFixedUpdate), DamageEnemiesOnLateFixedUpdate);
        AddHook(typeof(HeroController), nameof(HeroController.CanRecoil), HeroControllerOnCanRecoil);
        AddHook(typeof(HeroController), nameof(HeroController.RecoilDown), HeroControllerOnRecoilDown);
        AddHook(typeof(BouncePod), nameof(BouncePod.Hit), IgnoreRemoteHit<BouncePod>);
        AddHook(typeof(BounceBalloon), nameof(BounceBalloon.Hit), IgnoreRemoteHit<BounceBalloon>);
        AddHook(typeof(ReceivedDamageProxy), nameof(ReceivedDamageProxy.Hit), IgnoreRemotePyreHit);
        AddHook(typeof(HitResponse), nameof(HitResponse.Hit), IgnoreRemoteMemoryPlatformHit);
        AddHook(
            typeof(NailSlashTerrainThunk),
            nameof(NailSlashTerrainThunk.OnCollisionEnter2D),
            NailSlashTerrainThunkOnCollisionEnter2D
        );
    }

    /// <summary>
    /// Creates a runtime detour for an instance or static method when that method exists in the current game version.
    /// </summary>
    /// <param name="type">The type that declares the target method.</param>
    /// <param name="methodName">The name of the target method.</param>
    /// <param name="detour">The delegate that replaces the target method.</param>
    /// <param name="flags">Binding flags used to resolve the target method.</param>
    /// <param name="parameterTypes">The target method's parameter types when overload resolution is required.</param>
    /// <returns>The registered hook, or <see langword="null"/> when registration fails.</returns>
    private static Hook? TryCreateHook(
        Type? type,
        string methodName,
        Delegate detour,
        BindingFlags flags = InstancePublicFlags | InstanceNonPublicFlags,
        params Type[] parameterTypes
    ) {
        if (type == null) {
            Logger.Error($"Could not find type for #{methodName}; hook was not registered");
            return null;
        }

        var method = parameterTypes.Length == 0
            ? type.GetMethod(methodName, flags)
            : type.GetMethod(methodName, flags, null, parameterTypes, null);

        if (method == null) {
            Logger.Error($"Could not find {type.FullName}#{methodName}; hook was not registered");
            return null;
        }

        try {
            return new Hook(method, detour);
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.FullName}#{methodName}:\n{e}");
            return null;
        }
    }

    /// <summary>
    /// Creates a runtime IL detour for an instance or static method when that method exists in the current game version.
    /// </summary>
    /// <param name="type">The type that declares the target method.</param>
    /// <param name="methodName">The name of the target method.</param>
    /// <param name="manipulator">The IL manipulator that patches the target method body.</param>
    /// <param name="flags">Binding flags used to resolve the target method.</param>
    /// <param name="parameterTypes">The target method's parameter types when overload resolution is required.</param>
    /// <returns>The registered IL hook, or <see langword="null"/> when registration fails.</returns>
    private static ILHook? TryCreateILHook(
        Type type,
        string methodName,
        ILContext.Manipulator manipulator,
        BindingFlags flags = InstancePublicFlags | InstanceNonPublicFlags,
        params Type[] parameterTypes
    ) {
        var method = parameterTypes.Length == 0
            ? type.GetMethod(methodName, flags)
            : type.GetMethod(methodName, flags, null, parameterTypes, null);

        if (method == null) {
            Logger.Error($"Could not find {type.FullName}#{methodName}; hook was not registered");
            return null;
        }

        try {
            return new ILHook(method, manipulator);
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.FullName}#{methodName}:\n{e}");
            return null;
        }
    }

    /// <summary>
    /// Deregisters and disposes all gameplay hooks owned by this patcher.
    /// </summary>
    public void DeregisterHooks() {
        InvulnerabilityWatch.DeregisterHooks();
        ToolsStateGuard.DeregisterHooks();
        HeroShownGuard.Deregister();
        BossDeathTracker.Reset();
        _tinkEffectTryDoTinkReactionNoDamagerHook?.Dispose();
        _tinkEffectTryDoTinkReactionNoDamagerHook = null;

        _healthManagerInvincibleHook?.Dispose();
        _healthManagerInvincibleHook = null;

        _healthManagerTakeDamageHook?.Dispose();
        _healthManagerTakeDamageHook = null;

        _callMethodProperDoMethodCallHook?.Dispose();
        _callMethodProperDoMethodCallHook = null;
        _audioOneShotHook?.Dispose();
        _audioOneShotHook = null;

        _cameraLockAreaIsInApplicableGameStateHook?.Dispose();
        _cameraLockAreaIsInApplicableGameStateHook = null;

        EventHooks.InteractableBaseAddInsideIL -= ILInteractableBaseAddInside;
        EventHooks.InteractableBaseLocalAddInsideIL -= ILInteractableBaseAddInside;

        EventHooks.TransitionPointOnTriggerEnter2DIL -= ILTransitionPointOnTrigger2D;
        EventHooks.TransitionPointOnTriggerStay2DIL -= ILTransitionPointOnTrigger2D;

        EventHooks.CameraLockAreaAwake -= OnCameraLockAreaAwake;

        _chaseObjectDoBuzzHook?.Dispose();
        _chaseObjectDoBuzzHook = null;

        _chaseObjectV2DoChaseHook?.Dispose();
        _chaseObjectV2DoChaseHook = null;

        DisposeDetectionHooks();
        DisposeAggressionHooks();
        DisposePerformanceHooks();
        DisposeHeroDeathHooks();

        _crawlerStopCrawlingHook?.Dispose();
        _crawlerStopCrawlingHook = null;

        _setParticleScaleParentChangedHook?.Dispose();
        _setParticleScaleParentChangedHook = null;

        _walkerV2StopWalkingHook?.Dispose();
        _walkerV2StopWalkingHook = null;

        _walkerStopHook?.Dispose();
        _walkerStopHook = null;

        foreach (var hook in _hooks) {
            hook.Dispose();
        }

        _hooks.Clear();
        _suppressHeroKnockback = false;
    }

    /// <summary>
    /// Create a hook for the method with the given name on the given type and store it, so it can be disposed when
    /// de-registering the hooks.
    /// </summary>
    /// <param name="type">The type that declares the method to hook.</param>
    /// <param name="methodName">The name of the method to hook.</param>
    /// <param name="detour">The delegate that replaces the method.</param>
    private void AddHook(Type type, string methodName, Delegate detour) {
        var method = type.GetMethod(methodName, InstanceNonPublicFlags | InstancePublicFlags);
        if (method == null) {
            Logger.Error($"Could not hook {type.Name}#{methodName}: method does not exist");
            return;
        }

        _hooks.Add(new Hook(method, detour));
    }

    /// <summary>
    /// An item that is taken by touching it: only the local player's touch counts, not that of another player.
    /// </summary>
    private static void CollectableItemPickupOnAwake(Action<CollectableItemPickup> orig, CollectableItemPickup self) {
        orig(self);

        if (Room.RoomLiveState.Get(self, "pickupTrigger") is TrackTriggerObjects trigger && trigger != null) {
            trigger.tagIncludeList ??= [];
            if (trigger.tagIncludeList.Count == 0) trigger.tagIncludeList.Add("Player");
        }
    }

    /// <summary>
    /// Only the scene host may interact with a dying boss (Widow's bind prompt): on a scene client an interaction on
    /// the boss or its corpse is not activated. See <see cref="BossDeathTracker"/>.
    /// </summary>
    private static void InteractableBaseOnActivate(Action<InteractableBase> orig, InteractableBase self) {
        if (BossDeathTracker.IsBlocked(self.transform)) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Forces <see cref="ChaseObject"/> to consume the enemy-approved multiplayer target before running chase logic.
    /// </summary>
    /// <param name="orig">The original chase method.</param>
    /// <param name="self">The chase action instance.</param>
    private static void OnChaseObjectDoBuzz(Action<ChaseObject> orig, ChaseObject self) {
        ForceApprovedTargetOnFsmAction(self);

        if (self.target?.Value == null) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Forces <see cref="ChaseObjectV2"/> to consume the enemy-approved multiplayer target before running chase logic.
    /// </summary>
    /// <param name="orig">The original chase method.</param>
    /// <param name="self">The chase action instance.</param>
    private static void OnChaseObjectV2DoChase(Action<ChaseObjectV2> orig, ChaseObjectV2 self) {
        ForceApprovedTargetOnFsmAction(self);

        if (self.target?.Value == null) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Guards <see cref="Crawler.StopCrawling"/> against null-reference failures during destruction or disable.
    /// </summary>
    /// <param name="orig">The original <see cref="Crawler.StopCrawling"/> method.</param>
    /// <param name="self">The crawler instance.</param>
    private static void OnCrawlerStopCrawling(Action<Crawler> orig, Crawler self) {
        try {
            orig(self);
        } catch (NullReferenceException) {
            Logger.Debug("Safely caught NullReferenceException in Crawler.StopCrawling");
        }
    }

    /// <summary>
    /// Clears SetParticleScale's stale body cache after a death effect is detached.
    /// The native method leaves <c>hasParentBody</c> true, so the global callback dereferences the destroyed body.
    /// </summary>
    /// <param name="orig">The original SetParticleScale parent-change method.</param>
    /// <param name="self">The SetParticleScale component instance.</param>
    private static void OnSetParticleScaleParentChanged(Action<MonoBehaviour> orig, MonoBehaviour self) {
        orig(self);

        if (self.transform.parent != null) {
            return;
        }

        SetSetParticleScaleField(self, "parent", null);
        SetSetParticleScaleField(self, "hasParent", false);
        SetSetParticleScaleField(self, "parentBody", null);
        SetSetParticleScaleField(self, "hasParentBody", false);
        SetSetParticleScaleField(self, "unparented", true);
        SetSetParticleScaleField(self, "updated", false);
    }

    /// <summary>
    /// Writes one SetParticleScale lifecycle field when it exists in the current game version.
    /// </summary>
    /// <param name="component">The SetParticleScale instance.</param>
    /// <param name="fieldName">The private field name.</param>
    /// <param name="value">The replacement field value.</param>
    private static void SetSetParticleScaleField(MonoBehaviour component, string fieldName, object? value) {
        var field = component.GetType().GetField(
            fieldName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        field?.SetValue(component, value);
    }

    /// <summary>
    /// Guards <c>WalkerV2.StopWalking</c> against null-reference failures during destruction or disable.
    /// </summary>
    /// <param name="orig">The original <c>WalkerV2.StopWalking</c> method.</param>
    /// <param name="self">The walker instance.</param>
    private static void OnWalkerV2StopWalking(Action<WalkerV2> orig, WalkerV2 self) {
        try {
            orig(self);
        } catch (NullReferenceException) {
            Logger.Debug("Safely caught NullReferenceException in WalkerV2.StopWalking");
        }
    }

    /// <summary>
    /// Guards <see cref="Walker.Stop"/> against null-reference failures during destruction or disable.
    /// </summary>
    /// <param name="orig">The original <see cref="Walker.Stop"/> method.</param>
    /// <param name="self">The walker instance.</param>
    /// <param name="reason">The reason movement is being stopped.</param>
    private static void OnWalkerStop(
        Action<Walker, Walker.StopReasons> orig,
        Walker self,
        Walker.StopReasons reason
    ) {
        try {
            orig(self, reason);
        } catch (NullReferenceException) {
            Logger.Debug("Safely caught NullReferenceException in Walker.Stop");
        }
    }

    /// <summary>
    /// Determines whether a hit source belongs to the local player.
    /// </summary>
    /// <param name="source">The source object stored on a hit or attack object.</param>
    /// <returns>True when the source is local or unknown; otherwise false.</returns>
    private static bool IsLocalHitSource(GameObject? source) {
        var root = source.GetHitSourceRoot();
        if (root == null) {
            return true;
        }

        var rootObject = root.gameObject;
        return rootObject.CompareTag("Player") || rootObject.name == "Knight";
    }

    /// <summary>
    /// Determines whether the provided hit instance belongs to the local player.
    /// </summary>
    /// <param name="hitInstance">The hit instance to inspect.</param>
    /// <returns>True when the hit is local or unknown; otherwise false.</returns>
    internal static bool IsLocalHitSource(HitInstance hitInstance) {
        return IsLocalHitSource(hitInstance.Source);
    }

    /// <summary>
    /// Gets the best available world position for a hit source.
    /// </summary>
    /// <param name="source">The source object stored on a hit or attack object.</param>
    /// <returns>The root transform position when available, otherwise the source position or zero.</returns>
    private static Vector3 GetHitSourcePosition(GameObject? source) {
        var root = source.GetHitSourceRoot();
        if (root != null) {
            return root.position;
        }

        return source != null ? source.transform.position : Vector3.zero;
    }

    /// <summary>
    /// IL hook to change the behaviour of the <see cref="InteractableBase"/> to add a check for whether it is dealing
    /// with the local player.
    /// </summary>
    private void ILInteractableBaseAddInside(ILContext il) {
        try {
            // Create a cursor for this context
            var c = new ILCursor(il);

            var beforeFirstReturnLabel = c.DefineLabel();

            c.GotoNext(
                MoveType.Before,
                i => i.MatchLdarg(1),
                i => i.MatchCallvirt(typeof(Component), "get_gameObject"),
                i => i.MatchCallvirt(typeof(GameObject), "get_layer"),
                i => i.MatchLdcI4(9),
                i => i.MatchBeq(out _)
            );

            c.Emit(OpCodes.Ldarg_1);
            // Emit a delegate that pops the collider argument off the stack and pushes a boolean onto the stack
            // that indicates whether the collider's game object has the tag "Player"
            c.EmitDelegate<Func<Collider2D, bool>>(col => col.gameObject.tag == "Player");

            // Branch if the tag is not "Player" to the pre-defined label, which is before the return
            // In other words, we return if it is not the local player
            c.Emit(OpCodes.Brfalse, beforeFirstReturnLabel);

            // Goto before the next return to mark our label there, so we can branch to it
            c.GotoNext(
                MoveType.Before,
                i => i.MatchRet()
            );

            c.MarkLabel(beforeFirstReturnLabel);
        } catch (Exception e) {
            Logger.Error($"Could not change InteractableBase#AddInside IL:\n{e}");
        }
    }

    /// <summary>
    /// IL hook to change the behaviour of the <see cref="TransitionPoint"/> to add a check for whether it is dealing
    /// with the local player.
    /// </summary>
    private void ILTransitionPointOnTrigger2D(ILContext il) {
        try {
            // Create a cursor for this context
            var c = new ILCursor(il);

            ILLabel? returnLabel = null;

            c.GotoNext(
                MoveType.After,
                i => i.MatchLdarg(1),
                i => i.MatchCallvirt(typeof(Component), "get_gameObject"),
                i => i.MatchCallvirt(typeof(GameObject), "get_layer"),
                i => i.MatchLdcI4(9),
                i => i.MatchBneUn(out returnLabel)
            );

            if (returnLabel == null) {
                Logger.Error($"Could not change TransitionPoint#OnTrigger{{Enter,Stay}}2D IL:\nCould not find label");
                return;
            }

            c.Emit(OpCodes.Ldarg_1);
            // Emit a delegate that pops the collider argument off the stack and pushes a boolean onto the stack
            // that indicates whether the collider's game object has the tag "Player"
            c.EmitDelegate<Func<Collider2D, bool>>(movingObj => movingObj.gameObject.tag == "Player");

            // Branch if the tag is not "Player" to the pre-defined label, which is before the return
            // In other words, we return if it is not the local player
            c.Emit(OpCodes.Brfalse, returnLabel);
        } catch (Exception e) {
            Logger.Error($"Could not change TransitionPoint#OnTrigger{{Enter,Stay}}2D IL:\n{e}");
        }
    }

    /// <summary>
    /// IL hook for <c>TinkEffect.TryDoTinkReactionNoDamager</c> so that remote player hits on tink surfaces do not
    /// trigger local-only feedback: the tink effect is spawned at the remote player instead of the local hero, and
    /// the camera shake, the local hero recoil, the spikes damage to the local hero and the optional FSM event are
    /// skipped for remote hits.
    /// <para>
    /// All anchors are located before anything is emitted, and locals are found by pattern instead of by index, so
    /// a game update that changes the method fails with a clear log and leaves the method unpatched instead of
    /// producing invalid IL.
    /// </para>
    /// </summary>
    private void TinkEffectOnTryDoTinkReactionNoDamager(ILContext il) {
        const string name = "TinkEffect#TryDoTinkReactionNoDamager";

        try {
            var c = new ILCursor(il);

            // Phase 1: locate all anchors without modifying the method

            // HeroController instance = HeroController.instance;
            var heroLocal = -1;
            if (!c.TryGotoNext(
                    i => i.MatchCall(typeof(HeroController), "get_instance"),
                    i => i.MatchStloc(out heroLocal)
                )) {
                throw new InvalidOperationException("could not find the HeroController.instance local");
            }

            // Vector3 val = isNailAttack && ... ? instance.transform.position : position;
            var heroPositionLocal = -1;
            if (!c.TryGotoNext(
                    MoveType.After,
                    i => i.MatchLdloc(heroLocal),
                    i => i.MatchCallvirt(typeof(Component), "get_transform"),
                    i => i.MatchCallvirt(typeof(Transform), "get_position"),
                    i => i.MatchStloc(out heroPositionLocal)
                )) {
                throw new InvalidOperationException("could not find the hero position local");
            }

            if (il.Body.Variables[heroPositionLocal].VariableType.FullName != typeof(Vector3).FullName) {
                throw new InvalidOperationException(
                    $"hero position local {heroPositionLocal} is not a Vector3 but " +
                    il.Body.Variables[heroPositionLocal].VariableType.FullName
                );
            }

            var heroPositionStore = c.Prev;

            // Optional (newer game versions): instance.TakeDamage(heroDamager, ..., HazardType.SPIKES, ...); return false;
            Instruction? spikesDamageStart = null;
            Instruction? afterSpikesDamage = null;
            var spikesCursor = c.Clone();
            if (spikesCursor.TryGotoNext(i => i.MatchCallvirt(typeof(HeroController), "TakeDamage"))) {
                afterSpikesDamage = spikesCursor.Next;
                // Walk back to the load of the hero instance that starts the call
                var instr = spikesCursor.Prev;
                while (instr != null && !instr.MatchLdloc(heroLocal)) {
                    instr = instr.Previous;
                }

                spikesDamageStart = instr;
            }

            // if (doCamShake & flag2 && ...) { camera shake }
            ILLabel? afterCameraShake = null;
            if (!c.TryGotoNext(
                    MoveType.After,
                    i => i.MatchLdarg(2),
                    i => i.MatchLdloc(out _),
                    i => i.MatchAnd(),
                    i => i.MatchBrfalse(out afterCameraShake)
                )) {
                throw new InvalidOperationException("could not find the camera shake condition");
            }

            var cameraShakeStart = c.Next;

            // instance.RecoilLeft/RecoilDown/RecoilRight()
            var recoilCalls = new List<(Instruction Load, Instruction Call)>();
            foreach (var recoilMethod in new[] { "RecoilLeft", "RecoilDown", "RecoilRight" }) {
                var recoilCursor = c.Clone();
                if (!recoilCursor.TryGotoNext(
                        i => i.MatchLdloc(heroLocal),
                        i => i.MatchCallvirt(typeof(HeroController), recoilMethod)
                    )) {
                    throw new InvalidOperationException($"could not find the {recoilMethod} call");
                }

                recoilCalls.Add((recoilCursor.Next, recoilCursor.Next.Next));
            }

            // if (sendFSMEvent && fsm) { fsm.SendEvent(FSMEvent); }
            ILLabel? afterSendEvent = null;
            if (!c.TryGotoNext(
                    i => i.MatchLdarg(0),
                    i => i.MatchLdfld(typeof(TinkEffect), "sendFSMEvent"),
                    i => i.MatchBrfalse(out afterSendEvent)
                )) {
                throw new InvalidOperationException("could not find the sendFSMEvent condition");
            }

            var sendEventStart = c.Next;

            // Phase 2: emit

            var isLocalVariable = new VariableDefinition(il.Module.TypeSystem.Boolean);
            il.Body.Variables.Add(isLocalVariable);

            // bool isLocal = IsLocalHitSource(obj);
            c.Goto(0);
            c.Emit(OpCodes.Ldarg_1);
            c.EmitDelegate<Func<GameObject, bool>>(source => IsLocalHitSource(source));
            c.Emit(OpCodes.Stloc, isLocalVariable);

            // if (!isLocal) val = GetHitSourcePosition(obj);
            c.Goto(heroPositionStore, MoveType.After);
            var afterRemotePosition = c.DefineLabel();
            afterRemotePosition.Target = heroPositionStore.Next;
            c.Emit(OpCodes.Ldloc, isLocalVariable);
            c.Emit(OpCodes.Brtrue, afterRemotePosition);
            c.Emit(OpCodes.Ldarg_1);
            c.EmitDelegate<Func<GameObject, Vector3>>(source => GetHitSourcePosition(source));
            c.Emit(OpCodes.Stloc, heroPositionLocal);

            EmitSkipIfRemote(c, isLocalVariable, cameraShakeStart, afterCameraShake!);

            foreach (var (load, call) in recoilCalls) {
                var afterRecoil = c.DefineLabel();
                afterRecoil.Target = call.Next;
                EmitSkipIfRemote(c, isLocalVariable, load, afterRecoil);
            }

            if (spikesDamageStart != null && afterSpikesDamage != null) {
                var afterSpikes = c.DefineLabel();
                afterSpikes.Target = afterSpikesDamage;
                EmitSkipIfRemote(c, isLocalVariable, spikesDamageStart, afterSpikes);
            } else {
                Logger.Debug($"{name}: no spikes damage call found, not patching it");
            }

            EmitSkipIfRemote(c, isLocalVariable, sendEventStart, afterSendEvent!);
        } catch (Exception e) {
            // Rethrow so that MonoMod does not apply a partially modified body; TryCreateILHook logs the failure and
            // the method stays unpatched
            Logger.Error($"Could not change {name} IL, remote tinks will behave like local ones: {e.Message}");
            throw;
        }
    }

    /// <summary>
    /// Emit a branch to <paramref name="skipTarget"/> before <paramref name="before"/> that is taken if the hit is
    /// not from the local player. Branches that targeted <paramref name="before"/> are redirected to the check.
    /// </summary>
    private static void EmitSkipIfRemote(
        ILCursor c,
        VariableDefinition isLocalVariable,
        Instruction before,
        ILLabel skipTarget
    ) {
        c.Goto(before, MoveType.AfterLabel);
        c.Emit(OpCodes.Ldloc, isLocalVariable);
        c.Emit(OpCodes.Brfalse, skipTarget);
    }

    private void HealthManagerOnInvincible(ILContext il) {
        try {
            var c = new ILCursor(il);
            c.Emit(OpCodes.Ldarg_1);

            var isLocalPlayer = true;
            c.EmitDelegate<Action<HitInstance>>(hitInstance => { isLocalPlayer = IsLocalHitSource(hitInstance); });

            // Skip the local recoil and blocked-hit shake for remote hits.
            c.GotoNext(
                MoveType.Before,
                i => i.MatchLdarg(0),
                i => i.MatchLdfld(typeof(HealthManager), "preventInvincibleShake"),
                i => i.MatchBrtrue(out _)
            );

            var afterLocalFeedbackLabel = c.DefineLabel();
            c.EmitDelegate(() => isLocalPlayer);
            c.Emit(OpCodes.Brfalse, afterLocalFeedbackLabel);

            c.GotoNext(
                MoveType.Before,
                i => i.MatchLdarg(0),
                i => i.MatchLdfld(typeof(HealthManager), "boxCollider"),
                i => i.MatchStloc(6)
            );

            c.MarkLabel(afterLocalFeedbackLabel);
        } catch (Exception e) {
            Logger.Error($"Could not change HealthManager#OnInvincible IL:\n{e}");
        }
    }

    /// <summary>
    /// IL Hook to modify the behaviour of the TakeDamage method in HealthManager. This modification adds a
    /// conditional branch in case the nail swing from the HitInstance was from a remote player to ensure that
    /// soul is not gained for remote hits.
    /// </summary>
    private void HealthManagerOnTakeDamage(ILContext il) {
        try {
            var c = new ILCursor(il);

            // Remote hits must not grant the local player silk or reaper payouts.
            ILLabel? targetLabel = null;
            c.GotoNext(
                MoveType.Before,
                i => i.MatchLdarg(0),
                i => i.MatchLdfld(typeof(HealthManager), "enemyType"),
                i => i.MatchLdcI4(3),
                i => i.MatchBeq(out targetLabel)
            );

            c.Emit(OpCodes.Ldarg_1);
            c.EmitDelegate<Func<HitInstance, bool>>(hitInstance => !IsLocalHitSource(hitInstance));
            c.Emit(OpCodes.Brtrue, targetLabel);

            // Remember local hits for the enemy aggro logic
            c.Index = 0;
            c.Emit(OpCodes.Ldarg_0);
            c.Emit(OpCodes.Ldarg_1);
            c.EmitDelegate<Action<HealthManager, HitInstance>>(NoteLocalEnemyHit);
        } catch (Exception e) {
            Logger.Error($"Could not change HealthManager#TakeDamage IL:\n{e}");
        }
    }

    /// <summary>
    /// A sound placed at an object that is gone (a boss body that was removed) throws every frame, as the action never
    /// finishes: it plays nothing instead.
    /// </summary>
    private static void AudioPlayerOneShotOnDoPlayRandomClip(
        Action<AudioPlayerOneShot> orig,
        AudioPlayerOneShot self
    ) {
        if (self.spawnPoint.Value == null || self.audioPlayer.Value == null) return;

        orig(self);
    }

    /// <summary>
    /// Hook for the 'DoMethodCall' method in the 'CallMethodProper' FSM action. This is used for the Crystal Shot
    /// game object to ensure that knockback is not applied to the local player if a remote player hits the crystal.
    /// </summary>
    private void CallMethodProperOnDoMethodCall(
        Action<CallMethodProper> orig,
        CallMethodProper self
    ) {
        // If the 'behaviour' and 'methodName' strings do not match, we execute the original method and return
        if (self.behaviour.Value != "HeroController" ||
            self.methodName.Value != "RecoilLeft" &&
            self.methodName.Value != "RecoilRight" &&
            self.methodName.Value != "RecoilDown" &&
            self.methodName.Value != "Bounce"
           ) {
            orig(self);
            return;
        }

        // If the state does not match, we return as well
        if (!self.State.Name.StartsWith("No Box ") && !self.State.Name.StartsWith("Blocked ")) {
            orig(self);
            return;
        }

        // The recoil belongs to the player whose slash it was. Find the 'Damager' or 'Collider' of the FSM and skip
        // the call only for the slash of another player
        var damager = self.Fsm.Variables.FindFsmGameObject("Damager")?.Value;
        var slash = damager != null ? damager : self.Fsm.Variables.FindFsmGameObject("Collider")?.Value;
        if (slash != null && RemoteAttackComponent.IsRemoteAttack(slash)) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Hook for the 'IsInApplicableGameState' method in 'CameraLockArea'. This is used to add a check
    /// for being in the pause menu and connected to a server. Otherwise, the camera will sometimes not lock while
    /// in the pause menu during host transfers.
    /// </summary>
    private bool CameraLockAreaOnIsInApplicableGameState(Func<bool> orig) {
        try {
            if (_netClient.IsConnected && PauseManager.IsMultiplayerPauseMenuOpen) {
                return true;
            }

            return orig();
        } catch (Exception e) {
            Logger.Error($"Could not change CameraLockArea#IsInApplicableGameState hook: \n{e}");
            return orig();
        }
    }

    /// <summary>
    /// Hook to add a tag include to the <see cref="TrackTriggerObjects"/> of <see cref="CameraLockArea"/> to ensure
    /// that it only triggers on the local player.
    /// </summary>
    private void OnCameraLockAreaAwake(CameraLockArea cameraLockArea) {
        cameraLockArea.tagIncludeList ??= [];
        cameraLockArea.tagIncludeList.Add("Player");
    }

    /// <summary>
    /// Hook for <see cref="DamageEnemies"/>.<see cref="DamageEnemies.LateFixedUpdate"/>, which is where a damager
    /// evaluates its collisions and calls <see cref="IHitResponder.Hit"/> on everything it hit.
    /// <para>
    /// Interactable objects that knock the player back when hit (such as the bounce pods in Greymoor, levers and
    /// anything with a <see cref="TinkEffect"/>) do so by calling into <see cref="HeroController.instance"/>
    /// directly, because in a single player game the only thing that can hit them is the local player. Remote
    /// players' attacks are replicated locally, so without this patch a remote player hitting such an object knocks
    /// the local player back as well. While a remote player's damager is being processed, we therefore suppress the
    /// knockback that would be applied to the local player.
    /// </para>
    /// </summary>
    private void DamageEnemiesOnLateFixedUpdate(Action<DamageEnemies> orig, DamageEnemies self) {
        if (!RemoteAttackComponent.IsRemoteAttack(self.gameObject)) {
            orig(self);
            return;
        }

        // Store the previous value instead of resetting to false, since damagers can be processed nested
        var lastSuppress = _suppressHeroKnockback;
        _suppressHeroKnockback = true;

        try {
            orig(self);
        } finally {
            _suppressHeroKnockback = lastSuppress;
        }
    }

    /// <summary>
    /// Hook for <see cref="HeroController"/>.<see cref="HeroController.CanRecoil"/> to prevent the local player from
    /// recoiling horizontally while a remote player's attack is being processed. This is the single check that all
    /// horizontal recoil methods of <see cref="HeroController"/> go through, so patching it here also prevents the
    /// side effects of those methods, such as cancelling the local player's attack.
    /// </summary>
    private bool HeroControllerOnCanRecoil(Func<HeroController, bool> orig, HeroController self) {
        if (_suppressHeroKnockback) {
            return false;
        }

        return orig(self);
    }

    /// <summary>
    /// Hook for <see cref="HeroController"/>.<see cref="HeroController.RecoilDown"/> to prevent the local player from
    /// being pushed down while a remote player's attack is being processed. Downwards recoil does not go through
    /// <see cref="HeroController.CanRecoil"/>, so it needs its own patch.
    /// </summary>
    private void HeroControllerOnRecoilDown(Action<HeroController> orig, HeroController self) {
        if (_suppressHeroKnockback) {
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Hook for the <see cref="IHitResponder.Hit"/> implementation of <see cref="BouncePod"/> and
    /// <see cref="BounceBalloon"/> to ignore hits from remote players entirely. Both of these fling the local player
    /// away from a downwards hit after a delay: the pod through a static queue that is handled in a later frame and
    /// the balloon through a coroutine. That happens outside the scope in which
    /// <see cref="DamageEnemiesOnLateFixedUpdate"/> suppresses knockback, so it has to be prevented here instead.
    /// </summary>
    private IHitResponder.HitResponse IgnoreRemoteHit<T>(
        Func<T, HitInstance, IHitResponder.HitResponse> orig,
        T self,
        HitInstance damageInstance
    ) where T : IHitResponder {
        if (RemoteAttackComponent.IsRemoteAttack(damageInstance.Source)) {
            return IHitResponder.Response.None;
        }

        return orig(self, damageInstance);
    }

    /// <summary>
    /// The parts of Father of the Flame count the hits in FSMs of their own, and <see cref="Room.PyreSync"/> carries
    /// every player's hits to the scene host. The replica of a remote player's attack would count the same hit a second
    /// time, with the damage of the local needle.
    /// </summary>
    private IHitResponder.HitResponse IgnoreRemotePyreHit(
        Func<ReceivedDamageProxy, HitInstance, IHitResponder.HitResponse> orig,
        ReceivedDamageProxy self,
        HitInstance damageInstance
    ) {
        if (RemoteAttackComponent.IsRemoteAttack(damageInstance.Source) && Room.PyreSync.IsPart(self.transform)) {
            TestEventLog.Log("pyre_remote_hit_ignored", ("part", self.name));
            return IHitResponder.Response.None;
        }

        return orig(self, damageInstance);
    }

    /// <summary>
    /// The platforms of a memory are struck to raise them. Each player climbs alone there: a remote player's strike
    /// would pull the platform from under the others, who are elsewhere on the way up.
    /// </summary>
    private IHitResponder.HitResponse IgnoreRemoteMemoryPlatformHit(
        Func<HitResponse, HitInstance, IHitResponder.HitResponse> orig,
        HitResponse self,
        HitInstance damageInstance
    ) {
        if (RemoteAttackComponent.IsRemoteAttack(damageInstance.Source) &&
            Teleport.ClientTeleportManager.IsMemoryScene(self.gameObject.scene.name) &&
            self.GetComponentInParent<CrankPlat>()) {
            TestEventLog.Log("memory_platform_hit_ignored", ("platform", self.transform.parent?.name ?? self.name));
            return IHitResponder.Response.None;
        }

        return orig(self, damageInstance);
    }

    /// <summary>
    /// Hook for <see cref="NailSlashTerrainThunk"/>.<see cref="NailSlashTerrainThunk.OnCollisionEnter2D"/> to ignore
    /// terrain collisions of remote players' nail slashes. The terrain thunk recoils the local player when a slash
    /// hits a wall with a <see cref="TinkEffect"/>. It also dereferences the <see cref="HeroController"/> of the
    /// player that the slash belongs to, which does not exist for a remote player.
    /// </summary>
    private void NailSlashTerrainThunkOnCollisionEnter2D(
        Action<NailSlashTerrainThunk, Collision2D> orig,
        NailSlashTerrainThunk self,
        Collision2D collision
    ) {
        if (RemoteAttackComponent.IsRemoteAttack(self.gameObject)) {
            return;
        }

        orig(self, collision);
    }
}
