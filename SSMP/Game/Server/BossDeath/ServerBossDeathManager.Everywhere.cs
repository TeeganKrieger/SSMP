// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Server.BossDeath;

/// <summary>
/// Going down outside boss fights (setting GoDownEverywhere, docs/design/downed.md). Who lies there is kept apart from
/// the fights: no fight, no timer. They lie until a Bind gets them up, they give up, or nobody is up any more.
/// </summary>
internal partial class ServerBossDeathManager {
    /// <summary>Who lies outside a fight, and in which room.</summary>
    private readonly Dictionary<ushort, string> _out = new();

    /// <summary>
    /// Whether this player is in the game and neither down nor watching after a death. Called inside the lock.
    /// </summary>
    private bool IsUp(ServerPlayerData player) =>
        !string.IsNullOrEmpty(player.CurrentScene) && !player.IsSpectating && !_isDead(player.Id) &&
        !_out.ContainsKey(player.Id) && !_spectators.Contains(player.Id) &&
        !_fights.Values.Any(f => f.Phase == BossFightPhase.Running && f.Downed.Contains(player.Id));

    /// <summary>Called inside the lock.</summary>
    private bool GoDownOutside(ServerPlayerData player, string scene) {
        if (!_getPlayers().Any(p => p.Id != player.Id && IsUp(p))) {
            TestEventLog.Log("downed_refused", ("scene", scene), ("player", player.Username), ("reason", "nobody_up"));
            Refuse(player.Id, scene);
            WipeOutside();
            return false;
        }

        _out[player.Id] = scene;
        TestEventLog.Log("downed_outside", ("scene", scene), ("player", player.Username));
        TellOutside(player.Id, scene, true, false);
        return true;
    }

    /// <summary>A player died the game's way because their game knew of nobody who could help.</summary>
    private void OnFellForGood(ushort id) {
        lock (_lock) {
            if (!_settings.GoDownEverywhere || _getPlayers().Any(p => p.Id != id && IsUp(p))) return;

            WipeOutside();
        }
    }

    /// <summary>A player left the server: with nobody up any more, who lies dies.</summary>
    public void OnPlayerGone(ushort id) {
        lock (_lock) {
            _out.Remove(id);
            if (_out.Count > 0 && !_getPlayers().Any(p => p.Id != id && IsUp(p))) WipeOutside();
        }
    }

    /// <summary>Everybody who lies outside dies. Called inside the lock.</summary>
    private void WipeOutside() {
        foreach (var (id, scene) in _out.ToList()) {
            _out.Remove(id);
            TestEventLog.Log("downed_outside_wiped", ("scene", scene), ("player", id));
            Refuse(id, scene);
            TellOutside(id, scene, false, false);
        }
    }

    /// <summary>The setting was turned off: their games get them up. Called inside the lock.</summary>
    private void DropOutside() {
        if (_settings.GoDownEverywhere) return;

        foreach (var (id, scene) in _out.ToList()) {
            _out.Remove(id);
            TellOutside(id, scene, false, true);
        }
    }

    /// <summary>A Bind next to somebody who lies outside a fight; false if the target does not.</summary>
    private bool ReviveOutside(ushort id, string scene, ushort targetId, byte health) {
        // A rule of the world, whatever the Bind would have healed
        var masks = System.Math.Max((byte) 1, _settings.ReviveMasks);
        string? why;
        lock (_lock) {
            if (!_out.ContainsKey(targetId)) return false;

            var players = _getPlayers().ToList();
            var player = players.FirstOrDefault(p => p.Id == id);
            var target = players.FirstOrDefault(p => p.Id == targetId);
            if (player == null) return true;

            why = !_settings.GoDownEverywhere ? "off"
                : target == null || player.CurrentScene != scene || target.CurrentScene != scene ? "other_scene"
                : !IsUp(player) ? "not_up"
                : !IsNextTo(player, target) ? "too_far"
                : null;
            TestEventLog.Log(
                "downed_revive", ("scene", scene), ("by", player.Username), ("player", target?.Username ?? ""),
                ("masks", masks), ("refused", why ?? ""), ("outside", true)
            );

            if (why == null) {
                _out.Remove(targetId);
                SendRevive(targetId, BossDeathKind.Revive, scene, targetId, masks, true);
                TellOutside(targetId, scene, false, true);
            }

            SendRevive(id, BossDeathKind.ReviveAnswer, scene, targetId, health, why == null);
        }

        // Outside the lock: calls into the fight tracker
        if (why == null) GotUp?.Invoke(targetId);
        return true;
    }

    /// <summary>Called inside the lock.</summary>
    private void TellOutside(ushort target, string scene, bool down, bool up) {
        foreach (var player in _getPlayers()) {
            SendOutside(player.Id, target, scene, down, up);
        }
    }

    /// <summary>For somebody who enters a room: who lies anywhere. Called inside the lock.</summary>
    private void SendOutside(ServerPlayerData player) {
        foreach (var (target, scene) in _out) {
            SendOutside(player.Id, target, scene, true, false);
        }
    }

    private void SendOutside(ushort to, ushort target, string scene, bool down, bool up) {
        _netServer.GetUpdateManagerForClient(to)?.AddBossDeathData(
            new BossDeathData {
                Kind = BossDeathKind.Everywhere, Scene = scene, Target = target, Spectating = down,
                Health = up ? (byte) 1 : (byte) 0, Down = to == target, Sequence = ++_sequence
            }
        );
    }
}
