// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation;

/// <summary>
/// The game assumes that everything that damages an enemy belongs to the local player, so the replica of a remote
/// player's attack uses and feeds the local player's buffs (Beast rage heal, taunt bonus, Wanderer critical) and leaves
/// damage that the HP restore of <see cref="DamageAnimationEffect"/> cannot undo (lag hits, poison, zap and fire
/// ticks). The owner's client applies all of that for the real attack, so none of it may happen a second time here.
/// </summary>
internal static class RemoteHitGuard {
    /// <summary>
    /// The registered hooks.
    /// </summary>
    private static readonly List<Hook> Hooks = [];

    /// <summary>
    /// How often each kind of effect was blocked, for rate limited logging.
    /// </summary>
    private static readonly Dictionary<string, int> Blocked = new();

    /// <summary>
    /// Whether the damager of a remote attack is being processed right now.
    /// </summary>
    private static bool _processingRemote;

    /// <summary>
    /// Register the hooks.
    /// </summary>
    public static void Register() {
        Deregister();

        Add(typeof(DamageEnemies), "LateFixedUpdate",
            new Action<Action<DamageEnemies>, DamageEnemies>(OnLateFixedUpdate));
        Add(typeof(HeroController), "NailHitEnemy",
            new Action<Action<HeroController, HealthManager, HitInstance>, HeroController, HealthManager, HitInstance>(
                OnNailHitEnemy));
        Add(typeof(HeroController), "SilkTauntEffectConsume",
            new Func<Func<HeroController, bool>, HeroController, bool>(OnSilkTauntEffectConsume));
        Add(typeof(HealthManager), "DoLagHits",
            new Action<Action<HealthManager, LagHitOptions, HitInstance>, HealthManager, LagHitOptions, HitInstance>(
                OnDoLagHits));
        Add(typeof(TagDamageTaker), "AddDamageTagToStack",
            new Action<Action<TagDamageTaker, DamageTag, int>, TagDamageTaker, DamageTag, int>(OnAddDamageTag));
    }

    /// <summary>
    /// Remove the hooks.
    /// </summary>
    public static void Deregister() {
        foreach (var hook in Hooks) {
            hook.Dispose();
        }

        Hooks.Clear();
        _processingRemote = false;
    }

    private static void Add(Type type, string methodName, Delegate detour) {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var method = type.GetMethod(methodName, flags);
        if (method == null) {
            Logger.Error($"Could not hook {type.Name}#{methodName}: method does not exist");
            return;
        }

        Hooks.Add(new Hook(method, detour));
    }

    private static void OnLateFixedUpdate(Action<DamageEnemies> orig, DamageEnemies self) {
        if (!RemoteAttackComponent.IsRemoteAttack(self.gameObject)) {
            orig(self);
            return;
        }

        var previous = _processingRemote;
        _processingRemote = true;

        // The replica would use up a critical hit that is queued for the local player
        var hero = HeroController.SilentInstance;
        var criticalQueued = hero != null && hero.WandererState.QueuedNextHitCritical;

        try {
            orig(self);
        } finally {
            _processingRemote = previous;

            if (criticalQueued && !hero!.WandererState.QueuedNextHitCritical) {
                var state = hero.WandererState;
                state.QueuedNextHitCritical = true;
                hero.WandererState = state;
            }
        }
    }

    private static void OnNailHitEnemy(
        Action<HeroController, HealthManager, HitInstance> orig,
        HeroController self,
        HealthManager enemy,
        HitInstance hit
    ) {
        if (_processingRemote) {
            // Only worth reporting when it would have healed or counted for the local player
            if (hit.RageHit) {
                Log("rage_heal");
            }

            return;
        }

        orig(self, enemy, hit);
    }

    private static bool OnSilkTauntEffectConsume(Func<HeroController, bool> orig, HeroController self) =>
        !_processingRemote && orig(self);

    private static void OnDoLagHits(
        Action<HealthManager, LagHitOptions, HitInstance> orig,
        HealthManager self,
        LagHitOptions options,
        HitInstance hit
    ) {
        if (_processingRemote) {
            if (options != null) {
                Log("lag_hits");
            }

            return;
        }

        orig(self, options!, hit);
    }

    private static void OnAddDamageTag(
        Action<TagDamageTaker, DamageTag, int> orig,
        TagDamageTaker self,
        DamageTag tag,
        int hits
    ) {
        if (_processingRemote) {
            Log("damage_tag");
            return;
        }

        orig(self, tag, hits);
    }

    /// <summary>
    /// Log the first and then every 50th blocked effect of a kind.
    /// </summary>
    private static void Log(string what) {
        Blocked.TryGetValue(what, out var count);
        Blocked[what] = ++count;
        if (count == 1 || count % 50 == 0) {
            TestEventLog.Log("remote_hit_blocked", ("what", what), ("count", count));
        }
    }
}
