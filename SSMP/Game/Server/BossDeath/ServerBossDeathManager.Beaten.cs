using System;
using System.Linq;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Server.BossDeath;

/// <summary>
/// When the boss of a fight counts as beaten (docs/design/downed.md: nothing is lost from then on).
/// </summary>
internal partial class ServerBossDeathManager {
    /// <summary>
    /// The boss dies before the fight is called won (a last message, a heart, a long death, doors that wait): from then
    /// on those who lie down lose nothing, and their games are told so at once.
    /// </summary>
    private void NoteBeaten(string scene) {
        lock (_lock) {
            if (_fights.TryGetValue(scene, out var fight) && fight.Phase == BossFightPhase.Running &&
                UpdateBeaten(scene, fight)) {
                Broadcast(scene, fight);
            }
        }
    }

    /// <summary>The scene host says that the fight of its scene can no longer be lost.</summary>
    public event Action<ushort, string>? Decided;

    private void OnDecidedReport(ushort id, string scene) {
        lock (_lock) {
            var player = _getPlayers().FirstOrDefault(p => p.Id == id);
            if (player == null || player.CurrentScene != scene || !player.IsSceneHost) return;

            if (_fights.TryGetValue(scene, out var fight) && fight.Phase == BossFightPhase.Running && !fight.Decided) {
                fight.Decided = true;
                TestEventLog.Log("boss_fight_beaten", ("scene", scene), ("by", "finisher"));
                Broadcast(scene, fight);
            }
        }

        // Also without a fight: the win is to be kept in any mode
        Decided?.Invoke(id, scene);
    }

    /// <summary>The defeat flag of a boss was newly set by a player of the scene.</summary>
    public void OnBossDefeated(string scene, string flag) {
        lock (_lock) {
            if (!_fights.TryGetValue(scene, out var fight) || fight.Phase != BossFightPhase.Running ||
                fight.FlagSet || !_fightSource.FlagFits(scene, flag)) {
                return;
            }

            fight.FlagSet = true;
            TestEventLog.Log("boss_fight_beaten", ("scene", scene), ("by", flag));
            Broadcast(scene, fight);
        }
    }

    /// <summary>
    /// Called inside the lock. Only while a living member is there: what the players who are left see of the boss says
    /// nothing about what the fighters saw last. A boss that follows the first one takes it back.
    /// </summary>
    /// <returns>Whether it changed.</returns>
    private bool UpdateBeaten(string scene, Fight fight) {
        var there = _getPlayers().Where(p => p.CurrentScene == scene).Select(p => p.Id).ToList();
        if (!fight.Members.Any(p => p.Value.Alive && there.Contains(p.Key))) return false;

        var dead = _fightSource.IsBossDefeated(scene) && !_fightSource.HasBoss(scene);
        if (dead == fight.BossDead) return false;

        fight.BossDead = dead;
        if (dead) TestEventLog.Log("boss_fight_beaten", ("scene", scene), ("by", "boss_dead"));
        return true;
    }
}
