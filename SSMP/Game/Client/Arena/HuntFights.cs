// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Hunt;
using SSMP.Game.World;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// What fights, bosses and enemies ask about a Manhunt match. Everything here says no outside of one.
/// </summary>
internal static class HuntFights {
    /// <summary>The entities of the room, set by the arenas.</summary>
    public static Func<IEnumerable<Entity.Entity>>? ActiveEntities;

    private static HuntLink? Match => HuntLink.Current is { InMatch: true } link ? link : null;

    public static bool InMatch => Match != null;

    public static bool LocalIsHunter => Match?.IsHunter == true;

    public static bool LocalIsRunner => Match is { OwnTeam: HuntTeam.Runner };

    public static bool IsHunter(ushort id) => Match?.TeamOf(id) == HuntTeam.Hunter;

    /// <summary>Whether this tracked player root is a hunter's.</summary>
    public static bool IsHunterObject(GameObject player) {
        if (Match == null) return false;

        var hero = HeroController.SilentInstance;
        if (hero != null && hero.gameObject == player) return LocalIsHunter;

        return PlayerTargetRegistry.TryGetRemotePlayerInfo(player, out var id, out _) && IsHunter(id);
    }

    /// <summary>Whether the object is a boss or part of one, the original or the copy.</summary>
    public static bool IsBoss(GameObject gameObject) {
        if (ActiveEntities == null) return false;

        var transform = gameObject.transform;
        foreach (var entity in ActiveEntities()) {
            if (!BossRegistry.IsFoughtAsBoss(entity.Type)) continue;

            if (entity.Object.Host != null && transform.IsChildOf(entity.Object.Host.transform) ||
                entity.Object.Client != null && transform.IsChildOf(entity.Object.Client.transform)) return true;
        }

        return false;
    }

    /// <summary>Whether a boss is to be seen in the room.</summary>
    public static bool AnyBossHere() =>
        ActiveEntities?.Invoke().Any(
            e => BossRegistry.IsFoughtAsBoss(e.Type) && (e.Object.Host != null && e.Object.Host.activeInHierarchy ||
                                                 e.Object.Client != null && e.Object.Client.activeInHierarchy)
        ) == true;

    /// <summary>Whether the rules keep this enemy from being after hunters.</summary>
    public static bool IgnoresHunters(GameObject enemy) =>
        Match is { } match && (match.Rules.HuntEnemiesIgnoreHunters ||
                               !match.Rules.HuntBossesAimAtHunters && IsBoss(enemy));

    /// <summary>Whether this player is no target of this enemy because they hunt.</summary>
    public static bool Unaimed(GameObject enemy, GameObject player) => IsHunterObject(player) && IgnoresHunters(enemy);

    /// <summary>Whether there is a hunter in the room whom some enemy may have to leave alone.</summary>
    public static bool AnyUnaimed =>
        // Not by the tracked players: who asks may be going through that very list
        Match is { } match && (match.Rules.HuntEnemiesIgnoreHunters || !match.Rules.HuntBossesAimAtHunters) &&
        match.Status!.Players.Any(p => p.Team == HuntTeam.Hunter);
}
