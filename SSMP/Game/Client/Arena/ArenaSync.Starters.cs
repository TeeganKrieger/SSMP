// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Fights that a room object started (see <see cref="BossDeath.BossStarterGuard"/>): the server keeps the record while
/// the scene is occupied, so late entrants and a new scene host know it.
/// </summary>
internal partial class ArenaSync {
    /// <summary>The local player started a fight: their own game began a battle, or they challenged.</summary>
    public event System.Action? StartedHere;

    public void NoteStartedHere() => StartedHere?.Invoke();

    /// <summary>
    /// Whether the local player is in a fight whose area is unknown: they took part or are at it.
    /// </summary>
    public System.Func<bool>? AtFight;

    /// <summary>Look at the membership at once: a joiner counts before the next death is judged.</summary>
    public void JudgeNow() => _nextTick = 0f;

    /// <summary>The local player has fought here: they started it, hit the boss, were hit or joined.</summary>
    private bool _fought;

    public void NoteFought() {
        if (_fought) return;

        _fought = true;
        _nextTick = 0f;
    }

    /// <summary>Seconds after a boss was woken for another player in which a battle counts as theirs.</summary>
    private const float RemoteWakeSeconds = 15f;

    /// <summary>When the scene host last woke a boss because another player walked in.</summary>
    internal static float RemoteWakeAt = float.NegativeInfinity;

    /// <summary>A start that is not this player's runs: asked for by another, or taken over.</summary>
    private bool _startingForOther;

    /// <summary>Scene host: tell the server that the fight of the given starter is on.</summary>
    public void SendFightStarted(string key) {
        if (!_netClient.IsConnected) return;

        _received[(ArenaDataKind.FightStarted, key)] =
            new ArenaData { Kind = ArenaDataKind.FightStarted, Scene = CurrentScene, Key = key };
        Send(ArenaDataKind.FightStarted, key, 0, 0);
    }

    /// <summary>Scene host: the fight of the given starter ended without a winner and can be started again.</summary>
    public void SendFightOver(string key) {
        if (!_netClient.IsConnected) return;

        _received[(ArenaDataKind.FightStarted, key)] = new ArenaData {
            Kind = ArenaDataKind.FightStarted, Scene = CurrentScene, Key = key, State = FightOver
        };
        Send(ArenaDataKind.FightStarted, key, FightOver, 0);
    }

    public bool IsFightStarted(string key) =>
        _received.TryGetValue((ArenaDataKind.FightStarted, key), out var data) && data.State != FightOver;

    public bool IsFightOver(string key) =>
        _received.TryGetValue((ArenaDataKind.FightStarted, key), out var data) && data.State == FightOver;

    private const byte FightOver = 1;
}
