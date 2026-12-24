using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Util;

namespace SSMP.Game.Server.BossJoin;

/// <summary>
/// Who was there when a boss was beaten. A defeat flag can be saved long after that (the Unravelled's after its Silk
/// Heart memory), when some of the fighters are not in the room of who saves it.
/// </summary>
internal partial class ServerFightTracker {
    /// <summary>How long after a win its defeat flag may follow.</summary>
    private const double FlagMinutes = 30;

    /// <summary>Seconds in which the further flags of one win arrive.</summary>
    private const double SameWinSeconds = 60;

    private class Win {
        public DateTime At;
        public DateTime? UsedElsewhere;
        public readonly Dictionary<ushort, string> Players = new();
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
        foreach (var player in _getPlayers().Where(p => p.CurrentScene == scene)) {
            if (!win.Players.ContainsKey(player.Id)) {
                win.Players[player.Id] = player.Username;
                TestEventLog.Log("boss_win_member", ("scene", scene), ("player", player.Username));
            }
        }
    }

    /// <summary>
    /// The players who were at the win that a defeat flag belongs to, empty if none is known. That is the win of the
    /// scene the flag is saved in, or else one in a memory, from which the flag can be saved anywhere.
    /// </summary>
    /// <param name="scene">The scene of the player who saved the flag.</param>
    /// <param name="sender">That player, who has to be one of them.</param>
    public List<(ushort Id, string Name)> Winners(string scene, ushort sender) {
        lock (_lock) {
            var now = DateTime.UtcNow;
            bool Fits(Win w) => (now - w.At).TotalMinutes < FlagMinutes && w.Players.ContainsKey(sender);

            if (!(_wins.TryGetValue(scene, out var win) && Fits(win))) {
                win = _wins.Where(w => w.Key.StartsWith("Memory_", StringComparison.OrdinalIgnoreCase))
                           .Select(w => w.Value)
                           .Where(w => Fits(w) &&
                                       !((now - w.UsedElsewhere)?.TotalSeconds >= SameWinSeconds))
                           .OrderByDescending(w => w.At)
                           .FirstOrDefault();
                if (win != null) win.UsedElsewhere ??= now;
            }

            return win?.Players.Select(p => (p.Key, p.Value)).ToList() ?? [];
        }
    }
}
