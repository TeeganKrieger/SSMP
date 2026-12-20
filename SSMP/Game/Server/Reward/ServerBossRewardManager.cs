using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Server.Save;
using SSMP.Game.Settings;
using SSMP.Logging;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;
using SSMP.Util;

namespace SSMP.Game.Server.Reward;

/// <summary>
/// Server-side part of the shared boss rewards: stores the direct rewards that a scene host reports, relays them to
/// every other player and sends the stored rewards to players that join later (catch-up). Contains no Unity or game
/// code, so it works for the in-game host and the standalone server. See docs/design/boss-rewards.md.
/// </summary>
internal class ServerBossRewardManager {
    private readonly ServerManager _serverManager;
    private readonly NetServer _netServer;
    private readonly ServerSettings _serverSettings;
    private readonly ServerSaveData _saveData;

    /// <summary>
    /// Players that were sent the catch-up since they connected.
    /// </summary>
    private readonly ConcurrentDictionary<ushort, bool> _catchupSent = new();

    public ServerBossRewardManager(
        ServerManager serverManager,
        NetServer netServer,
        ServerSettings serverSettings,
        ServerSaveData saveData
    ) {
        _serverManager = serverManager;
        _netServer = netServer;
        _serverSettings = serverSettings;
        _saveData = saveData;

        _serverManager.PlayerDisconnectEvent += player => _catchupSent.TryRemove(player.Id, out _);
        _serverManager.PlayerEnterSceneEvent += OnPlayerEnterScene;
        _serverManager.ServerShutdownEvent += () => _catchupSent.Clear();
    }

    /// <summary>
    /// Register the packet handler.
    /// </summary>
    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterServerUpdatePacketHandler<BossRewardData>(ServerUpdatePacketId.BossReward, OnBossReward);
    }

    /// <summary>
    /// Deregister the packet handler.
    /// </summary>
    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.BossReward);
    }

    /// <summary>
    /// Forget the stored rewards (a new world).
    /// </summary>
    public void Reset() {
        lock (_saveData.BossRewards) {
            _saveData.BossRewards.Clear();
        }
    }

    private void OnBossReward(ushort id, BossRewardData data) {
        if (!_serverSettings.ShareBossRewards || string.IsNullOrEmpty(data.Flag) || data.Rewards.Count == 0) {
            return;
        }

        var sender = _serverManager.Players.FirstOrDefault(p => p.Id == id);
        var senderName = sender?.Username ?? id.ToString();

        List<string> added;
        lock (_saveData.BossRewards) {
            if (!_saveData.BossRewards.TryGetValue(data.Flag, out var stored)) {
                stored = [];
                _saveData.BossRewards[data.Flag] = stored;
            }

            added = data.Rewards.Where(r => !stored.Contains(r)).ToList();
            stored.AddRange(added);
        }

        // A reward that is already stored was relayed before (e.g. a second report after a host transfer)
        if (added.Count == 0) {
            return;
        }

        var recipients = new List<ushort>();
        foreach (var player in _serverManager.Players) {
            if (player.Id == id) {
                continue;
            }

            recipients.Add(player.Id);
            _netServer.GetUpdateManagerForClient(player.Id)?.AddBossReward(
                new BossRewardData {
                    Flag = data.Flag, Rewards = added, Reason = BossRewardData.ReasonLive, Player = senderName
                }
            );
        }

        Logger.Info($"Boss reward from {senderName}: {data.Flag} -> {string.Join(", ", added)}");
        TestEventLog.Log(
            "boss_reward_relayed",
            ("flag", data.Flag),
            ("rewards", added),
            ("from", senderName),
            ("to", recipients)
        );
    }

    private void OnPlayerEnterScene(Api.Server.IServerPlayer player) {
        if (!_serverSettings.ShareBossRewards || !_catchupSent.TryAdd(player.Id, true)) {
            return;
        }

        List<KeyValuePair<string, List<string>>> snapshot;
        lock (_saveData.BossRewards) {
            snapshot = _saveData.BossRewards.Select(kv => new KeyValuePair<string, List<string>>(kv.Key, [..kv.Value]))
                                .ToList();
        }

        if (snapshot.Count == 0) {
            return;
        }

        var manager = _netServer.GetUpdateManagerForClient(player.Id);
        foreach (var (flag, rewards) in snapshot) {
            manager?.AddBossReward(
                new BossRewardData { Flag = flag, Rewards = rewards, Reason = BossRewardData.ReasonCatchup }
            );
        }

        TestEventLog.Log("boss_reward_catchup_sent", ("player", player.Username), ("flags", snapshot.Count));
    }
}
