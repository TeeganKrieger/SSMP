// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Server.History;
using SSMP.Game.Server.Save;
using SSMP.Game.World;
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

    /// <summary>The name under which the end of the Pinstress duel is reported.</summary>
    public const string PinstressDuelFlag = "pinstressDuel";

    private const string FleaFlag = "tamedGiantFlea";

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

    /// <summary>Players who take and get no rewards: the hunters of a match.</summary>
    public Func<ushort, bool> IsOutsider = _ => false;

    /// <summary>
    /// Forget the stored rewards (a new world).
    /// </summary>
    public void Reset() {
        lock (_saveData.BossRewards) {
            _saveData.BossRewards.Clear();
        }
    }

    /// <summary>
    /// A defeat was announced: flag, journal record, the names of the fighters and their IDs.
    /// </summary>
    public event System.Action<string, string, string, ICollection<ushort>>? DefeatAnnounced;

    /// <summary>
    /// Tell every player that a boss is defeated: who was in the room (they get no message, but keep what the room
    /// shows for a reward) and the names to put into the message of the others.
    /// </summary>
    /// <param name="flag">The defeat flag of the boss, or <c>boss:EntityType</c> for one without a flag.</param>
    /// <param name="room">The players that were in the room at the moment of the defeat.</param>
    /// <param name="record">The journal record of the boss, or empty.</param>
    /// <param name="noticed">Whether the hunters of a match have a notice of this win: then no line beside it.</param>
    /// <param name="fighters">
    /// Who was at the win, wherever they are now. They are named along with the room; who gets the message and what the
    /// room shows for a reward still go by the room.
    /// </param>
    public void AnnounceDefeat(
        string flag, IReadOnlyList<(ushort Id, string Name)> room, string record = "",
        IReadOnlyList<(ushort Id, string Name)>? fighters = null, bool noticed = false
    ) {
        if (room.Count == 0) {
            return;
        }

        // In a match only the runners are named, also where hunters were in the room
        var named = room.Concat((fighters ?? []).Where(f => room.All(p => p.Id != f.Id)))
                        .Where(p => !IsOutsider(p.Id)).ToList();
        if (named.Count == 0) {
            return;
        }

        var names = JoinNames(named.Select(p => p.Name).ToList());
        var present = room.Select(p => p.Id).ToHashSet();
        // Hunters of a match get nothing from it, and are told only where the match tells of bosses and no notice does
        foreach (var player in _serverManager.Players.Where(
                     p => HuntNotices.BossLineGoesTo(IsOutsider(p.Id), _serverSettings.NotifyBosses, noticed)
                 )) {
            _netServer.GetUpdateManagerForClient(player.Id)?.AddBossReward(
                new BossRewardData {
                    Flag = flag, Reason = BossRewardData.ReasonDefeat,
                    // Without names no game says who did it; what it receives it says all the same
                    Player = _serverSettings.NotifyBosses ? names : "",
                    Present = present.Contains(player.Id) && !IsOutsider(player.Id), Record = record
                }
            );
        }

        DefeatAnnounced?.Invoke(flag, record, names, named.Select(p => p.Id).ToHashSet());

        TestEventLog.Log(
            "boss_defeat_announced",
            ("flag", flag), ("names", names), ("present", present.ToList()), ("record", record), ("said", _serverSettings.NotifyBosses)
        );
    }

    /// <summary>
    /// Announce the defeat of a boss that has no defeat flag, as the scene host saw it.
    /// </summary>
    public void AnnounceWin(ushort id, string boss, string record) => AnnounceDefeat("boss:" + boss, RoomOf(id), record);

    private static string JoinNames(List<string> names) =>
        names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];

    /// <summary>
    /// The players that are in the same scene as the given player, with that player.
    /// </summary>
    private List<(ushort Id, string Name)> RoomOf(ushort id) {
        var scene = _serverManager.Players.OfType<ServerPlayerData>().FirstOrDefault(p => p.Id == id)?.CurrentScene;
        return _serverManager.Players.OfType<ServerPlayerData>()
                             .Where(p => p.Id == id || (!string.IsNullOrEmpty(scene) && p.CurrentScene == scene))
                             .Select(p => (p.Id, p.Username))
                             .ToList();
    }

    private void OnBossReward(ushort id, BossRewardData data) {
        if (IsOutsider(id)) return;

        // A duel without a defeat flag: the players who saw it end report it
        if (data.Flag == PinstressDuelFlag) {
            AnnounceDefeat(data.Flag, RoomOf(id));
            return;
        }

        if (string.IsNullOrEmpty(data.Flag) || data.Rewards.Count == 0 ||
            !_serverSettings.ShareBossRewards && !StoryItems.IsStory(data.Flag)) {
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
            if (added.Count > 0) _saveData.Touch();
        }

        // A reward that is already stored was relayed before (e.g. a second report after a host transfer)
        if (added.Count == 0) {
            return;
        }

        var room = RoomOf(id);
        // A win without a death has no shared world flag: the reward report of the scene host is the only word of it
        if (added.Contains("pd:" + FleaFlag)) {
            AnnounceDefeat(data.Flag, room);
        }

        var recipients = new List<ushort>();
        foreach (var player in _serverManager.Players) {
            if (player.Id == id || IsOutsider(player.Id)) {
                continue;
            }

            recipients.Add(player.Id);
            _netServer.GetUpdateManagerForClient(player.Id)?.AddBossReward(
                new BossRewardData {
                    Flag = data.Flag, Rewards = added, Reason = BossRewardData.ReasonLive, Player = senderName,
                    Present = room.Any(p => p.Id == player.Id)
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
        if (_catchupSent.TryAdd(player.Id, true)) SendCatchup(player);
    }

    /// <summary>The stored rewards are others now: whoever has got them gets them once more, the game knows what is new.</summary>
    public void SendAgain() {
        foreach (var player in _serverManager.Players.Where(p => _catchupSent.ContainsKey(p.Id))) SendCatchup(player);
    }

    private void SendCatchup(Api.Server.IServerPlayer player) {
        if (IsOutsider(player.Id)) return;

        List<KeyValuePair<string, List<string>>> snapshot;
        lock (_saveData.BossRewards) {
            snapshot = _saveData.BossRewards
                                .Where(kv => _serverSettings.ShareBossRewards || StoryItems.IsStory(kv.Key))
                                .Select(kv => new KeyValuePair<string, List<string>>(kv.Key, [..kv.Value]))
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
