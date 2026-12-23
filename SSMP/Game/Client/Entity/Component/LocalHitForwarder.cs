using System;
using System.Collections.Generic;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity.Component;

/// <summary>
/// The hits of this player on an enemy copy that change nothing in the copy's HP: the HP is already at the floor, or the
/// copy passes its damage on to another object (<c>sendDamageTo</c>: the second Conchfly). The HP sync carries
/// differences only, so the scene host would never hear of such a hit, while the game's own hit still tells the FSMs
/// (<c>TOOK DAMAGE</c>): a death that waits for one more hit would wait for ever.
/// </summary>
internal static class LocalHitForwarder {
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly FieldInfo? TargetField = typeof(HealthManager).GetField("sendDamageTo", Flags);

    /// <summary>The copies of the entities, each with what to call with the damage it passed on.</summary>
    private static readonly Dictionary<HealthManager, Action<int>> Copies = new();

    private static Hook? _hook;

    /// <summary>The object that a health manager passes its damage on to, or null.</summary>
    public static HealthManager? TargetOf(HealthManager health) => TargetField?.GetValue(health) as HealthManager;

    public static void Register(HealthManager copy, Action<int> onHit) {
        Copies[copy] = onHit;
        if (_hook != null) {
            return;
        }

        try {
            _hook = new Hook(
                typeof(HealthManager).GetMethod(nameof(HealthManager.TakeDamage), Flags, null, [typeof(HitInstance)], null),
                OnTakeDamage
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook HealthManager.TakeDamage to forward hits:\n{e}");
        }
    }

    public static void Unregister(HealthManager copy) {
        Copies.Remove(copy);
        if (Copies.Count == 0) {
            _hook?.Dispose();
            _hook = null;
        }
    }

    private static void OnTakeDamage(Action<HealthManager, HitInstance> orig, HealthManager self, HitInstance hit) {
        if (!Copies.TryGetValue(self, out var onHit) || !IsLocalHeroHit(hit)) {
            orig(self, hit);
            return;
        }

        var before = self.hp;
        var target = TargetOf(self);
        var targetBefore = target != null ? target.hp : 0;

        orig(self, hit);

        if (self.hp != before || target == null && before > 0) {
            return;
        }

        // A target that is a copy itself sends its HP on its own
        onHit(target != null && !Copies.ContainsKey(target) ? System.Math.Max(targetBefore - target.hp, 0) : 0);
    }

    private static bool IsLocalHeroHit(HitInstance hit) {
        if (RemoteAttackComponent.IsRemoteAttack(hit.Source)) {
            return false;
        }

        if (hit.IsHeroDamage) {
            return true;
        }

        var hero = HeroController.SilentInstance;
        var root = hit.Source != null ? hit.Source.transform.root.gameObject : null;
        return hero != null && root == hero.gameObject;
    }
}
