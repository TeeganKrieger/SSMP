using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Fights that a room object started (see <see cref="BossDeath.BossStarterGuard"/>): the server keeps the record while
/// the scene is occupied, so late entrants and a new scene host know it.
/// </summary>
internal partial class ArenaSync {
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
