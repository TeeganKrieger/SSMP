// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using UnityEngine;

namespace SSMP.Game.Client.Hunt;

/// <summary>
/// What the own game knows of the lobby or match of a Manhunt world. The one place where the menus, the fights and the
/// players' part of Manhunt meet; only used on Unity's main thread.
/// </summary>
internal class HuntLink {
    /// <summary>The one of this game, filled and answered by the players' part.</summary>
    public static readonly HuntLink Current = new();

    private float _receivedAt;

    /// <summary>The last state of the server, null outside of a Manhunt world.</summary>
    public HuntStatus? Status { get; private set; }

    /// <summary>The number of the own player.</summary>
    public ushort OwnId { get; private set; }

    /// <summary>The last recap that arrived, null before the first match.</summary>
    public HuntRecap? Recap { get; private set; }

    /// <summary>Every change of <see cref="Status"/>, also to null.</summary>
    public event Action? Changed;

    /// <summary>A notice arrived.</summary>
    public event Action<HuntNotice>? Noticed;

    /// <summary>Send something to the server. Set by the players' part.</summary>
    public Action<HuntAction>? Send;

    public HuntPlayer? Own => Status?.Players.FirstOrDefault(p => p.Id == OwnId);
    public HuntTeam OwnTeam => Own?.Team ?? HuntTeam.None;
    public WorldRules Rules => Status?.Rules ?? new WorldRules();

    /// <summary>Whether a match has started: also while it loads or is paused.</summary>
    public bool InMatch => Status is { Phase: not HuntPhase.Lobby };

    /// <summary>The clock of the match now.</summary>
    public double Clock => Status == null ? 0
        : Status.Clock + (Status.Phase == HuntPhase.Running ? Time.unscaledTime - _receivedAt : 0);

    public HuntTeam TeamOf(ushort id) =>
        InMatch ? Status!.Players.FirstOrDefault(p => p.Id == id)?.Team ?? HuntTeam.None : HuntTeam.None;

    public bool IsPlaying(ushort id) =>
        InMatch && Status!.Players.Any(p => p.Id == id && p.Role == HuntRole.Playing);

    /// <summary>Whether nothing of this player is to be seen: they wait to spawn, or are dead.</summary>
    public bool IsHidden(ushort id) => InMatch && Status!.Players.Any(
        p => p.Id == id && p.Role is HuntRole.Waiting or HuntRole.Bound or HuntRole.Out
    );

    /// <summary>Whether the own player is a hunter in a match: the world is not theirs to change.</summary>
    public bool IsHunter => InMatch && OwnTeam == HuntTeam.Hunter;

    /// <summary>Whether the arena of this room is shut for the own player.</summary>
    public bool ArenaClosed(string scene) => IsHunter && Status!.ClosedArenas.Contains(scene);

    /// <summary>Take over a state of the server; an older one is ignored.</summary>
    public void Receive(HuntStatus status, ushort ownId) {
        if (Status != null && status.Number < Status.Number) return;

        Status = status;
        OwnId = ownId;
        _receivedAt = Time.unscaledTime;
        if (status.Recap != null) Recap = status.Recap;
        Changed?.Invoke();
    }

    public void Receive(HuntNotice notice) => Noticed?.Invoke(notice);

    /// <summary>The session is over.</summary>
    public void Clear() {
        if (Status == null) return;

        Status = null;
        Recap = null;
        Changed?.Invoke();
    }
}
