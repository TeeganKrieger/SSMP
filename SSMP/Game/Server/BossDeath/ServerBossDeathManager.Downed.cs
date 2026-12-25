using System;
using System.Linq;
using System.Threading.Tasks;
using SSMP.Game.Settings;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Server.BossDeath;

/// <summary>
/// Who may lie down instead of dying. Asked one after the other under the lock: of two who fall at the same moment
/// the second finds nobody left and both die, never do two lie there for good.
/// </summary>
internal partial class ServerBossDeathManager {
    /// <summary>The hit that starts a fight can arrive after the fall it caused.</summary>
    private const double FightWaitSeconds = 1.2;

    /// <summary>A player lies down now.</summary>
    public event Action<ushort>? WentDown;

    /// <summary>A downed player is up again.</summary>
    public event Action<ushort>? GotUp;

    private void GoDown(ushort id, string scene, bool mayWait) {
        var accepted = false;
        var lost = false;
        lock (_lock) {
            var player = _getPlayers().FirstOrDefault(p => p.Id == id);
            if (player == null || player.CurrentScene != scene) return;

            var fight = _fights.TryGetValue(scene, out var found) && found.Phase == BossFightPhase.Running
                ? found
                : null;
            if (Mode == BossDeathMode.Downed && fight == null && mayWait) {
                Task.Delay(TimeSpan.FromSeconds(FightWaitSeconds)).ContinueWith(_ => GoDown(id, scene, false));
                return;
            }

            if (Mode != BossDeathMode.Downed || fight == null) {
                TestEventLog.Log("downed_refused", ("scene", scene), ("player", player.Username), ("reason", "no_fight"));
                Refuse(id, scene);
                return;
            }

            if (!fight.Members.TryGetValue(id, out var member)) {
                fight.Members[id] = member = new Member();
                fight.Names[id] = player.Username;
            }

            accepted = fight.Members.Any(p => p.Key != id && p.Value.Alive);
            Die(fight, id, member);
            member.DeathPending = true;
            if (accepted) {
                fight.Downed.Add(id);
                TestEventLog.Log("downed_accepted", ("scene", scene), ("player", player.Username));
                Broadcast(scene, fight);
                // Down after the win, to what was still flying
                ArmBeatenLimit(scene, fight);
                ArmQuietLimit(scene, fight);
            } else {
                lost = true;
                TestEventLog.Log(
                    "downed_refused", ("scene", scene), ("player", player.Username), ("reason", "nobody_left")
                );
                Refuse(id, scene);
            }
        }

        // Outside the lock: both call into the fight tracker
        if (accepted) WentDown?.Invoke(id);
        if (lost) Evaluate(scene);
    }

    private void GetUp(ushort id) {
        lock (_lock) {
            var player = _getPlayers().FirstOrDefault(p => p.Id == id);
            if (player == null) return;

            foreach (var pair in _fights) {
                if (!pair.Value.Downed.Remove(id)) continue;

                if (pair.Value.Members.TryGetValue(id, out var member)) {
                    member.Died = false;
                    member.DeathPending = false;
                }

                ArmQuietLimit(pair.Key, pair.Value);
                Broadcast(pair.Key, pair.Value);
            }

            TestEventLog.Log("downed_got_up", ("player", player.Username));
        }

        GotUp?.Invoke(id);
    }

    private void Refuse(ushort id, string scene) {
        _netServer.GetUpdateManagerForClient(id)?.AddBossDeathData(
            new BossDeathData { Kind = BossDeathKind.Refused, Scene = scene, Sequence = ++_sequence }
        );
    }
}
