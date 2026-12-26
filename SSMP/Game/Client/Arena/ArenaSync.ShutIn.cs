// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Doors that only this game has shut. A player who entered alone has them shut by the room's own script, while the
/// others keep theirs open and the scene host reports none. The server has to know it, so that somebody outside counts
/// as no fighter of who is shut in.
/// </summary>
internal partial class ArenaSync {
    private Rect? _shutArea;

    /// <summary>
    /// The area behind the doors if a fight shut them on this player and they are behind them, else null. A door that
    /// is shut ever since the room loaded shuts nobody in, and a running battle has its own membership.
    /// </summary>
    public Rect? ShutInArea() {
        var shut = _gates.Values.Any(g =>
                       g.Fsm != null && g.Closed && (g.LocalClose || g.WasClosed) &&
                       _gateWatches.Exists(w => w.Fsm == g.Fsm && w.SeenOpen)) &&
                   !_arenas.Values.Any(a => a.Scene != null && a.Phase is ArenaPhase.Locked or ArenaPhase.Started) &&
                   !IsBeatenAndQuiet();
        if (!shut) {
            _shutArea = null;
            return null;
        }

        var hero = HeroController.SilentInstance;
        // Kept: the side of a single door is told by where the boss was, and it moves
        _shutArea ??= MemberArea();
        return hero != null && _shutArea is { } area && area.Contains(hero.transform.position) ? area : null;
    }
}
