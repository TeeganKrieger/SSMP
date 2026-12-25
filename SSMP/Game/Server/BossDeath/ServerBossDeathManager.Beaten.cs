using System;
using System.Linq;
using System.Threading.Tasks;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Server.BossDeath;

/// <summary>
/// When the boss of a fight counts as beaten (docs/design/downed.md: nothing is lost from then on).
/// </summary>
internal partial class ServerBossDeathManager {
    /// <summary>
    /// Nobody lies longer than this after the defeat flag or the end of the fight's script, whatever holds up the end
    /// of the fight. By then nothing is left that could take the win back, and no step that waits for an input comes
    /// after either. Not for a boss that is only seen dead: another may follow it.
    /// </summary>
    internal static double BeatenLimitSeconds = 15;

    /// <summary>Called inside the lock.</summary>
    private void ArmBeatenLimit(string scene, Fight fight) {
        if (fight.LimitDue || !(fight.FlagSet || fight.Decided) || fight.Downed.Count == 0) return;

        fight.LimitDue = true;
        Task.Delay(TimeSpan.FromSeconds(BeatenLimitSeconds)).ContinueWith(_ => EndBeaten(scene, fight));
    }

    private void EndBeaten(string scene, Fight fight) {
        lock (_lock) {
            fight.LimitDue = false;
            if (!_fights.TryGetValue(scene, out var current) || current != fight ||
                fight.Phase != BossFightPhase.Running || fight.Downed.Count == 0) {
                return;
            }

            TestEventLog.Log("boss_beaten_limit", ("scene", scene), ("seconds", BeatenLimitSeconds));
        }

        // A fight without doors ends for the others too. Outside the lock: it calls back here
        _fightSource.EndBeaten(scene);

        lock (_lock) {
            if (!_fights.TryGetValue(scene, out var current) || current != fight ||
                fight.Phase != BossFightPhase.Running) {
                return;
            }

            // Doors that stay shut
            fight.Phase = BossFightPhase.Won;
            TestEventLog.Log("boss_fight_over", ("scene", scene), ("result", fight.Phase.ToString()));
            Broadcast(scene, fight);
        }
    }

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
                ArmBeatenLimit(scene, fight);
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
            ArmBeatenLimit(scene, fight);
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
