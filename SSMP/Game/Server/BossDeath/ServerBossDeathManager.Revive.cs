// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Server.BossDeath;

/// <summary>
/// A downed player is got up by the Bind of another (setting ReviveInBossFights).
/// </summary>
internal partial class ServerBossDeathManager {
    /// <summary>
    /// Further apart than this it is no Bind next to them. Wider than what the game asks for: the positions the server
    /// has lag behind.
    /// </summary>
    private const float ReviveReach = 7f;

    /// <summary>For this long their game may still report them dead without that counting.</summary>
    private const double RisingSeconds = 10;

    private static bool IsRising(Member member) =>
        member.RevivedAt is { } at && (DateTime.UtcNow - at).TotalSeconds < RisingSeconds;

    /// <summary>
    /// Decided and done in one step under the lock: from here on the revived player counts as alive, so that the fight
    /// cannot be found lost while their game gets them up, and a second Bind on the same body finds nobody lying.
    /// </summary>
    private void Revive(ushort id, string scene, ushort targetId, byte health) {
        if (ReviveOutside(id, scene, targetId, health)) return;

        string? why;
        // A rule of the world, whatever the Bind would have healed
        var masks = System.Math.Max((byte) 1, _settings.ReviveMasks);
        lock (_lock) {
            var players = _getPlayers().ToList();
            var player = players.FirstOrDefault(p => p.Id == id);
            var target = players.FirstOrDefault(p => p.Id == targetId);
            _fights.TryGetValue(scene, out var fight);

            if (player == null) return;

            why = !_settings.ReviveInBossFights ? "off"
                : Mode != BossDeathMode.Downed ? "mode"
                : fight is not { Phase: BossFightPhase.Running } ? "no_fight"
                : target == null || player.CurrentScene != scene || target.CurrentScene != scene ? "other_scene"
                : !fight.Members.TryGetValue(id, out var own) || !own.Alive || fight.Downed.Contains(id) ||
                  _isDead(id) ? "not_fighting"
                : !fight.Downed.Contains(targetId) || _isDead(targetId) ? "not_downed"
                : !IsNextTo(player, target) ? "too_far"
                : null;

            TestEventLog.Log(
                "downed_revive", ("scene", scene), ("by", player.Username), ("player", target?.Username ?? ""),
                ("masks", masks), ("refused", why ?? "")
            );

            if (why == null) {
                var member = fight!.Members[targetId];
                fight.Downed.Remove(targetId);
                _lying.Remove(targetId);
                member.Alive = true;
                member.Died = member.DeathPending = false;
                member.OutsideSince = null;
                member.RevivedAt = DateTime.UtcNow;
                ArmQuietLimit(scene, fight);
                SendRevive(targetId, BossDeathKind.Revive, scene, targetId, masks, true);
                Broadcast(scene, fight);
            }

            SendRevive(id, BossDeathKind.ReviveAnswer, scene, targetId, health, why == null);
        }

        // Outside the lock, as when they get up by themselves: alive again for the fight tracker and the host
        if (why == null) GotUp?.Invoke(targetId);
    }

    private static bool IsNextTo(ServerPlayerData player, ServerPlayerData target) {
        if (player.Position is not { } a || target.Position is not { } b) return true;

        var (x, y) = (a.X - b.X, a.Y - b.Y);
        return x * x + y * y <= ReviveReach * ReviveReach;
    }

    private void SendRevive(ushort to, BossDeathKind kind, string scene, ushort target, byte health, bool accepted) {
        _netServer.GetUpdateManagerForClient(to)?.AddBossDeathData(
            new BossDeathData {
                Kind = kind, Scene = scene, Target = target, Health = health, Spectating = accepted,
                Sequence = ++_sequence
            }
        );
    }
}
