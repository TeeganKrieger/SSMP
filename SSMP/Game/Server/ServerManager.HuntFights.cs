// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;

namespace SSMP.Game.Server;

/// <summary>Manhunt: who counts for fights.</summary>
internal abstract partial class ServerManager {
    // STUB until the server part of Manhunt is merged: it writes HuntTeamOf, remove this one then
    internal HuntTeam HuntTeamOf(ushort id) => HuntTeam.None;

    private bool IsHunter(ushort id) => HuntTeamOf(id) == HuntTeam.Hunter;

    /// <summary>Who counts for a fight, its rewards and a join: living, and no hunter.</summary>
    private IEnumerable<ServerPlayerData> FightingPlayers() => LivingPlayers().Where(p => !IsHunter(p.Id));
}
