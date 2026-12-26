// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Reflection;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <summary>
/// A FlockFlyer (Brushflit) picks its appearance, and with it its body (short or tall), at random in Awake: in each game
/// and again on a client copy. The scene host's choice goes with the death, so the copy leaves the same body.
/// </summary>
internal static class FlockVariant {
    /// <summary>What is sent for everything that has no variant.</summary>
    private const byte None = byte.MaxValue;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    /// <summary>Scene host: the index of the appearance that the body belongs to.</summary>
    public static byte Of(HealthManager? host, EnemyDeathEffects? effects) {
        if (host == null || effects == null || !host.TryGetComponent<FlockFlyer>(out var flyer)) return None;

        var bodies = Bodies(flyer);
        var index = Array.IndexOf(bodies, effects.CorpsePrefab);
        return index is >= 0 and < None ? (byte) index : None;
    }

    /// <summary>Scene client, before the copy dies.</summary>
    public static void Take(HealthManager client, EnemyDeathEffects? effects, byte variant, ushort entityId) {
        if (variant == None || effects == null || !client.TryGetComponent<FlockFlyer>(out var flyer)) return;

        var bodies = Bodies(flyer);
        if (variant >= bodies.Length || bodies[variant] == null || effects.CorpsePrefab == bodies[variant]) return;

        effects.CorpsePrefab = bodies[variant]!;
        TestEventLog.Log(
            "flock_variant_taken",
            ("ssmpId", entityId), ("object", client.gameObject.name), ("variant", variant),
            ("corpse", bodies[variant]!.name)
        );
    }

    /// <summary>The body of each appearance, in their order.</summary>
    private static GameObject?[] Bodies(FlockFlyer flyer) {
        var entries = typeof(FlockFlyer).GetField("appearances", Members)?.GetValue(flyer) as Array;
        var bodies = new GameObject?[entries?.Length ?? 0];
        for (var i = 0; i < bodies.Length; i++) {
            var entry = entries!.GetValue(i);
            var appearance = entry?.GetType().GetField("Appearance", Members)?.GetValue(entry);
            bodies[i] = appearance?.GetType().GetField("CorpsePrefab", Members)?.GetValue(appearance) as GameObject;
        }

        return bodies;
    }
}
