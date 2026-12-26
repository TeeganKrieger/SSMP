// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;

namespace SSMP.Game.Server;

/// <summary>
/// Whose random rolls count on a server without a hosting player (see SaveDataMapping.SharedRolls): of the connected
/// players the one who is there the longest.
/// </summary>
internal class RollOwner {
    private readonly List<ushort> _order = [];

    /// <summary>A player joined.</summary>
    /// <returns>Whether this player is the one whose rolls count.</returns>
    public bool Join(ushort id) {
        lock (_order) {
            _order.Remove(id);
            _order.Add(id);
            return _order[0] == id;
        }
    }

    /// <summary>A player left.</summary>
    /// <returns>The player whose rolls count from now on, if that changed and somebody is left.</returns>
    public ushort? Leave(ushort id) {
        lock (_order) {
            var was = _order.Count > 0 && _order[0] == id;
            if (!_order.Remove(id) || !was || _order.Count == 0) return null;

            return _order[0];
        }
    }

    public bool Is(ushort id) {
        lock (_order) return _order.Count > 0 && _order[0] == id;
    }

    public void Clear() {
        lock (_order) _order.Clear();
    }
}
