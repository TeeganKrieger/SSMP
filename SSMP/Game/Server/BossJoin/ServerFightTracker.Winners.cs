// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Reward;
using SSMP.Util;

namespace SSMP.Game.Server.BossJoin;

/// <summary>
/// Who was there when a boss was beaten. A defeat flag can be saved long after that and from another scene (the
/// Unravelled's from inside its Silk Heart memory, Karmelita's outside hers), when some of the fighters are not in the
/// room of who saves it.
/// </summary>
internal partial class ServerFightTracker {
    /// <summary>How long after a win its defeat flag may follow.</summary>
    private const double FlagMinutes = 30;

    /// <summary>Seconds in which the further flags of one win arrive.</summary>
    private const double SameWinSeconds = 60;

    private class Win {
        public DateTime At;
        /// <summary>When a defeat flag first took its names.</summary>
        public DateTime? Used;
        public readonly Dictionary<ushort, string> Players = new();
        public readonly HashSet<string> Bosses = [];
    }

    private readonly Dictionary<string, Win> _wins = new();

    /// <summary>Called inside the lock.</summary>
    private void NoteWinners(string scene) {
        var now = DateTime.UtcNow;
        // Every game reports the same death within moments; a later one is another fight
        if (!_wins.TryGetValue(scene, out var win) || (now - win.At).TotalSeconds >= SameWinSeconds) {
            _wins[scene] = win = new Win();
        }

        win.At = now;
        if (_rooms.TryGetValue(scene, out var room)) win.Bosses.UnionWith(room.Bosses);
        foreach (var player in _getPlayers().Where(p => p.CurrentScene == scene)) {
            if (!win.Players.ContainsKey(player.Id)) {
                win.Players[player.Id] = player.Username;
                TestEventLog.Log("boss_win_member", ("scene", scene), ("player", player.Username));
            }
        }
    }

    /// <summary>A win that is certain before any report of a dead boss: note who was there.</summary>
    public void NoteFinish(string scene) {
        lock (_lock) NoteWinners(scene);
    }

    /// <summary>
    /// The players who were at the win that a defeat flag belongs to, empty if none is known. That is the last win of
    /// the flag's boss that the sender was at and that no flag has taken yet, in their scene if there is one. Flags are
    /// also set for other reasons (catch-up, merges), so one whose boss cannot be told only fits a win in its own scene.
    /// </summary>
    /// <param name="scene">The scene of the player who saved the flag.</param>
    /// <param name="sender">That player, who has to be one of them.</param>
    /// <param name="flag">The defeat flag.</param>
    public List<(ushort Id, string Name)> Winners(string scene, ushort sender, string flag) {
        lock (_lock) {
            var now = DateTime.UtcNow;
            var win = _wins
                      .Where(w => (now - w.Value.At).TotalMinutes < FlagMinutes && w.Value.Players.ContainsKey(sender) &&
                                  !((now - w.Value.Used)?.TotalSeconds >= SameWinSeconds) &&
                                  (BossNames.CanBe(w.Value.Bosses, flag) ?? w.Key == scene))
                      .OrderByDescending(w => w.Key == scene)
                      .ThenByDescending(w => w.Value.At)
                      .Select(w => w.Value)
                      .FirstOrDefault();
            if (win != null) win.Used ??= now;

            return win?.Players.Select(p => (p.Key, p.Value)).ToList() ?? [];
        }
    }
}
