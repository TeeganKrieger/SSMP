// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity.Component;

/// <summary>
/// The hits of this player on an enemy copy that change nothing in the copy's HP: the HP is already at the floor, or the
/// copy passes its damage on to another object (<c>sendDamageTo</c>: the second Conchfly). The HP sync carries
/// differences only, so the scene host would never hear of such a hit, while the game's own hit still tells the FSMs
/// (<c>TOOK DAMAGE</c>): a death that waits for one more hit would wait for ever.
///
/// Also keeps what last damaged each copy: the scene host is told of a death only if this player caused it (see
/// <see cref="CausedByLocalHero"/>). The damagers of the enemies themselves are live on a copy, where the game's own
/// protection is not (Garmond's stomp damager kills anything, and the copy of Garmond with it); what enemies do to each
/// other happens in the scene host's game.
/// </summary>
internal static class LocalHitForwarder {
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly FieldInfo? TargetField = typeof(HealthManager).GetField("sendDamageTo", Flags);

    /// <summary>The copies of the entities, each with what to call with the damage it passed on.</summary>
    private static readonly Dictionary<HealthManager, Action<int>> Copies = new();

    private static Hook? _hook;
    private static Hook? _extraHook;
    private static Hook? _extraAmountHook;

    /// <summary>The last damage to each copy: when, whether this player's, and from what.</summary>
    private static readonly Dictionary<HealthManager, (float At, bool Own, string Cause)> LastDamage = new();

    /// <summary>A death is found by the next update of the copy at the latest.</summary>
    private const float CauseValidSeconds = 0.5f;

    private static readonly RateLimitedEventLog EnemyDamageLog = new("entity_enemy_damage_ignored", 5);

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
            // Damage over time (tags, the areas of tools) does not go through TakeDamage
            _extraHook = new Hook(
                typeof(HealthManager).GetMethod(
                    nameof(HealthManager.ApplyExtraDamage), Flags, null, [typeof(HitInstance)], null
                ),
                OnExtraDamage
            );
            _extraAmountHook = new Hook(
                typeof(HealthManager).GetMethod(nameof(HealthManager.ApplyExtraDamage), Flags, null, [typeof(int)], null),
                OnExtraAmount
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook the damage of HealthManager:\n{e}");
        }
    }

    /// <summary>
    /// Whether the HP that a copy has just lost was taken by this player: a hit, a tool or damage over time.
    /// </summary>
    /// <param name="copy">The copy.</param>
    /// <param name="cause">What last damaged it, for the log.</param>
    public static bool CausedByLocalHero(HealthManager copy, out string cause) {
        cause = "no damage call";
        // Without the hooks nothing is known, and no death may be lost
        if (_extraAmountHook == null) return true;
        if (!LastDamage.TryGetValue(copy, out var last) || Time.unscaledTime - last.At > CauseValidSeconds) {
            return false;
        }

        cause = last.Cause;
        return last.Own;
    }

    private static void Note(HealthManager health, bool own, string cause) {
        if (Copies.ContainsKey(health)) LastDamage[health] = (Time.unscaledTime, own, cause);
    }

    private static void OnExtraDamage(Action<HealthManager, HitInstance> orig, HealthManager self, HitInstance hit) {
        // Tags of the needle's elements are not marked as the hero's; only hits put them on an enemy
        Note(self, true, "damage over time");
        orig(self, hit);
    }

    private static void OnExtraAmount(Action<HealthManager, int> orig, HealthManager self, int amount) {
        Note(self, true, "damage area");
        orig(self, amount);
    }

    public static void Unregister(HealthManager copy) {
        Copies.Remove(copy);
        LastDamage.Remove(copy);
        if (Copies.Count == 0) {
            _hook?.Dispose();
            _hook = null;
            _extraHook?.Dispose();
            _extraHook = null;
            _extraAmountHook?.Dispose();
            _extraAmountHook = null;
        }
    }

    private static void OnTakeDamage(Action<HealthManager, HitInstance> orig, HealthManager self, HitInstance hit) {
        if (!Copies.TryGetValue(self, out var onHit)) {
            orig(self, hit);
            return;
        }

        var own = IsLocalHeroHit(hit);
        var source = hit.Source;
        // A falling trap falls on the scene host's screen too, where it hurts the original: once is enough
        if (!own && Room.FallTraps.IsTrapDamager(source)) {
            EnemyDamageLog.Log(("object", self.gameObject.name), ("cause", "falling trap"), ("hp", self.hp));
            return;
        }

        var cause = $"{(source != null ? $"{source.transform.root.name}/../{source.name}" : "no source")} {hit.AttackType} {hit.DamageDealt}";
        if (!own && source != null && source.GetComponentInParent<HealthManager>(true) != null) {
            EnemyDamageLog.Log(("object", self.gameObject.name), ("cause", cause), ("hp", self.hp));
            return;
        }

        Note(self, own, cause);
        if (TargetOf(self) is { } passedTo) Note(passedTo, own, cause);
        if (!own) {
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

        if (hit.IsHeroDamage || hit.RepresentingTool != null) {
            return true;
        }

        var hero = HeroController.SilentInstance;
        var root = hit.Source != null ? hit.Source.transform.root.gameObject : null;
        return hero != null && root == hero.gameObject;
    }
}
