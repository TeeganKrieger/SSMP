// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Gauntlet rooms: a battle with waves of enemies behind doors that shut. They count as boss fights (going down, joining,
/// health by the boss factor). Small battles that shut no doors are none.
/// </summary>
internal static class GauntletRooms {
    private const string GateFsm = "BG Control";

    private static readonly ConditionalWeakTable<BattleScene, object> Known = new();

    /// <summary>Whether the battle has waves of enemies and doors of its own.</summary>
    public static bool Is(BattleScene? scene) {
        if (scene == null) return false;

        return (bool) Known.GetValue(scene, s =>
            s.waves != null &&
            s.waves.Any(w => w != null && w.GetComponentInChildren<HealthManager>(true) != null) &&
            (HasDoor(s.gates) || HasDoor(s.gameObject))
        );
    }

    /// <summary>Whether the object is an enemy of a wave of a gauntlet.</summary>
    public static bool IsWaveEnemy(GameObject? enemy) {
        if (enemy == null) return false;

        var wave = enemy.GetComponentInParent<BattleWave>(true);
        return wave != null && Is(wave.GetComponentInParent<BattleScene>(true));
    }

    private static bool HasDoor(GameObject? root) =>
        root != null && root.GetComponentsInChildren<PlayMakerFSM>(true)
                            // Some doors are something else than the usual gates, like the steam vents of the Underworks
                            .Any(f => f.FsmName == GateFsm || ArenaSync.IsGateFsm(f.Fsm));
}
