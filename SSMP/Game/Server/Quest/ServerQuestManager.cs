// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using SSMP.Api.Server;
using SSMP.Game.Client.Save;
using SSMP.Game.Server.Save;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Logging;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;
using SSMP.Util;

namespace SSMP.Game.Server.Quest;

/// <summary>
/// The shared quests: the server holds their state, merges what the games report (flags only go up, counts are
/// added) and tells everybody. Donation quests are pooled here.
/// </summary>
internal class ServerQuestManager {
    /// <summary>More than any counter of the game, so that a broken client cannot overflow one.</summary>
    private const int MaxCount = 100000;

    private readonly ServerManager _serverManager;
    private readonly NetServer _netServer;
    private readonly ServerSettings _serverSettings;
    private readonly ServerSaveData _saveData;

    /// <summary>The character a player holds, which is what donations belong to.</summary>
    private readonly Func<ushort, string?> _characterOf;

    private readonly ConcurrentDictionary<ushort, bool> _catchupSent = new();
    private readonly ConcurrentDictionary<string, bool> _unknownLogged = new();

    public ServerQuestManager(
        ServerManager serverManager,
        NetServer netServer,
        ServerSettings serverSettings,
        ServerSaveData saveData,
        Func<ushort, string?> characterOf
    ) {
        _serverManager = serverManager;
        _netServer = netServer;
        _serverSettings = serverSettings;
        _saveData = saveData;
        _characterOf = characterOf;

        _serverManager.PlayerDisconnectEvent += player => {
            _catchupSent.TryRemove(player.Id, out _);
            CheckPaleMonarch(player.Id);
        };
        _serverManager.PlayerEnterSceneEvent += OnPlayerEnterScene;
        _serverManager.ServerShutdownEvent += () => _catchupSent.Clear();
    }

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterServerUpdatePacketHandler<QuestChangeData>(ServerUpdatePacketId.QuestChange, OnChange);
        packetManager.RegisterServerUpdatePacketHandler<QuestRefundAckData>(
            ServerUpdatePacketId.QuestRefundAck, OnRefundAck
        );
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.QuestChange);
        packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.QuestRefundAck);
    }

    /// <summary>Players whose wishes count for nobody: the hunters of a match.</summary>
    public Func<ushort, bool> IsOutsider = _ => false;

    public void Reset() {
        lock (_saveData.Quests) {
            _saveData.Quests.Clear();
        }
    }

    /// <summary>A wish was completed: its name, who finished it, and the names of those who did it.</summary>
    public event Action<string, ushort, IReadOnlyList<string>>? Completed;

    /// <summary>
    /// Merge what a player's game reports about a quest into the world.
    /// </summary>
    internal void OnChange(ushort id, QuestChangeData change) {
        if (IsOutsider(id)) return;

        if (!QuestTable.ByName.TryGetValue(change.Name, out var quest) || !quest.IsShared && !quest.IsMixed) {
            if (_unknownLogged.TryAdd(change.Name, true)) {
                Logger.Warn($"Ignored progress of a quest that is not shared: {change.Name}");
            }

            return;
        }

        var sender = _serverManager.Players.FirstOrDefault(p => p.Id == id);
        if (sender == null) return;
        // Asked before the lock: the world manager copies the quests while it holds its own
        var key = _characterOf(id) ?? sender.Username;

        var added = System.Math.Max(0, System.Math.Min(change.CountAdded, MaxCount));
        var refund = 0;
        bool changed;
        bool completedNow;
        bool newsNow;
        var givers = new HashSet<string>();
        QuestStateData state;
        QuestRefundData? back = null;

        lock (_saveData.Quests) {
            if (!_saveData.Quests.TryGetValue(change.Name, out var stored)) {
                stored = new WorldQuest();
            }

            var before = (stored.Seen, stored.Accepted, stored.Completed, stored.EverCompleted, stored.Count,
                stored.WorldDone);
            var wasDone = stored.Completed || stored.EverCompleted;

            if (quest.IsMixed) {
                if ((change.Flags & (QuestFlags.Completed | QuestFlags.EverCompleted)) != 0) {
                    stored.WorldDone = true;
                    if (stored.By == "") stored.By = sender.Username;
                }
            } else {
                stored.Seen |= (change.Flags & QuestFlags.Seen) != 0;
                stored.Accepted |= (change.Flags & QuestFlags.Accepted) != 0;

                if (quest.Pooled == null) {
                    stored.Completed |= (change.Flags & QuestFlags.Completed) != 0;
                    stored.EverCompleted |= (change.Flags & QuestFlags.EverCompleted) != 0;
                    stored.Count = System.Math.Min(MaxCount, stored.Count + added);
                } else if (added > 0) {
                    // Only the pool completes a donation quest, whatever the flags of the client say
                    var price = QuestTable.Price(quest, _serverSettings.DonationPriceMultiplier);
                    var taken = stored.Completed ? 0 : System.Math.Max(0, System.Math.Min(added, price - stored.Count));
                    refund = added - taken;
                    if (taken > 0) {
                        stored.Count += taken;
                        stored.Gifts.Add(new WorldQuest.Gift { Player = key, Amount = taken });
                        if (stored.Count >= price) {
                            // Read before the pool is closed: that empties the list of gifts
                            givers.UnionWith(stored.Gifts.Select(g => g.Player));
                            Fill(stored, sender.Username);
                        }
                    }
                }
            }

            completedNow = !quest.IsMixed && !wasDone && (stored.Completed || stored.EverCompleted);
            if (completedNow && stored.By == "") stored.By = sender.Username;
            // A mixed wish is turned in by each player: their own games tell of that
            newsNow = completedNow;
            changed = before != (stored.Seen, stored.Accepted, stored.Completed, stored.EverCompleted, stored.Count,
                stored.WorldDone);
            if (refund > 0) {
                back = AddRefund(stored, quest, key, refund);
            }

            if (changed || back != null) {
                _saveData.Quests[change.Name] = stored;
                _saveData.Touch();
            }

            state = StateOf(change.Name, stored);
        }

        if (changed) {
            ApplyStorySteps();
            foreach (var player in _serverManager.Players) {
                _netServer.GetUpdateManagerForClient(player.Id)?.AddQuestState(state);
            }

            if (completedNow) {
                // Who turned it in gets it by hand from the giver; what is missing then comes at the next joining
                SendRewards(quest, sender.Username, id);
            }

            TestEventLog.Log(
                "quest_merged",
                ("quest", change.Name), ("from", sender.Username), ("flags", (int) state.Flags),
                ("count", state.Count), ("added", added), ("completedNow", completedNow)
            );
        } else {
            // Its game believes the server knows less than it does
            _netServer.GetUpdateManagerForClient(id)?.AddQuestState(state);
        }

        if (newsNow) {
            // Who finished it first, then the others who gave towards it and are here
            var names = new List<string> { sender.Username };
            names.AddRange(_serverManager.Players
                                         .Where(p => p.Id != id && givers.Contains(_characterOf(p.Id) ?? p.Username))
                                         .Select(p => p.Username));
            Completed?.Invoke(change.Name, id, names);
        }

        if (back != null) {
            SendRefund(sender, back);
        }
    }

    /// <summary>
    /// Note a refund in the world; it stays until it is confirmed. Call with the lock on the quests held.
    /// </summary>
    private static QuestRefundData AddRefund(WorldQuest stored, QuestTable.Quest quest, string key, int amount) {
        var refund = new WorldQuest.Refund { Id = Guid.NewGuid().ToString("N"), Player = key, Amount = amount };
        stored.Refunds.Add(refund);
        return RefundOf(quest, refund);
    }

    private static QuestRefundData RefundOf(QuestTable.Quest quest, WorldQuest.Refund refund) => new() {
        Id = refund.Id, Name = quest.Name, Currency = quest.Pooled!.Currency, Amount = refund.Amount
    };

    private void SendRefund(IServerPlayer player, QuestRefundData refund) {
        _netServer.GetUpdateManagerForClient(player.Id)?.AddQuestRefund(refund);
        TestEventLog.Log(
            "quest_refund", ("quest", refund.Name), ("player", player.Username), ("amount", refund.Amount),
            ("refund", refund.Id)
        );
    }

    private void OnRefundAck(ushort id, QuestRefundAckData data) {
        var player = _serverManager.Players.FirstOrDefault(p => p.Id == id);
        if (player == null) return;

        var key = _characterOf(id) ?? player.Username;
        lock (_saveData.Quests) {
            foreach (var stored in _saveData.Quests.Values) {
                if (stored.Refunds.RemoveAll(r => r.Id == data.Id && r.Player == key) == 0) continue;

                _saveData.Touch();
                TestEventLog.Log("quest_refund_confirmed", ("player", player.Username), ("refund", data.Id));
            }
        }
    }

    /// <summary>
    /// A lower price multiplier can fill pools that are running. What is over the new price goes back to who gave
    /// last.
    /// </summary>
    public void OnSettingsChanged() {
        var filled = new List<QuestStateData>();
        lock (_saveData.Quests) {
            foreach (var (name, stored) in _saveData.Quests.Select(q => (q.Key, q.Value))) {
                if (stored.Completed || !QuestTable.ByName.TryGetValue(name, out var quest) || quest.Pooled == null) {
                    continue;
                }

                var over = stored.Count - QuestTable.Price(quest, _serverSettings.DonationPriceMultiplier);
                if (over < 0) continue;

                for (var i = stored.Gifts.Count - 1; i >= 0 && over > 0; i--) {
                    var gift = stored.Gifts[i];
                    var back = System.Math.Min(over, gift.Amount);
                    if (back > 0) AddRefund(stored, quest, gift.Player, back);
                    stored.Count -= back;
                    over -= back;
                }

                // Nobody turned it in, so nobody is left out when the rewards go round
                Fill(stored, "");
                filled.Add(StateOf(name, stored));
            }

            if (filled.Count > 0) _saveData.Touch();
        }

        if (filled.Count == 0) return;

        foreach (var player in _serverManager.Players) {
            var manager = _netServer.GetUpdateManagerForClient(player.Id);
            foreach (var state in filled) manager?.AddQuestState(state);
            SendOwed(player);
        }

        foreach (var state in filled) SendRewards(QuestTable.ByName[state.Name], "", null);
    }

    /// <summary>
    /// What everybody gets for a completed shared quest goes the way of the boss rewards: the game adds only what
    /// the character does not have.
    /// </summary>
    /// <param name="quest">The completed quest.</param>
    /// <param name="by">The name of who completed it.</param>
    /// <param name="except">A player that is left out, or null.</param>
    private void SendRewards(QuestTable.Quest quest, string by, ushort? except) {
        var rewards = RewardsOf(quest);
        if (rewards.Count == 0) return;

        var recipients = _serverManager.Players.Where(p => p.Id != except).ToList();
        foreach (var player in recipients) {
            SendReward(player.Id, quest.Name, rewards, by, BossRewardData.ReasonLive);
        }

        TestEventLog.Log(
            "quest_reward_sent",
            ("quest", quest.Name), ("rewards", rewards), ("to", recipients.Select(p => p.Id).ToList())
        );
    }

    private static List<string> RewardsOf(QuestTable.Quest quest) =>
        quest.Rewards.Where(r => r.Enabled).Select(r => r.Id).ToList();

    private void SendReward(ushort id, string quest, List<string> rewards, string by, byte reason) {
        _netServer.GetUpdateManagerForClient(id)?.AddBossReward(
            new BossRewardData { Flag = QuestTable.RewardFlagPrefix + quest, Rewards = rewards, Reason = reason, Player = by }
        );
    }

    private static void Fill(WorldQuest stored, string by) {
        stored.Seen = true;
        stored.Accepted = true;
        stored.Completed = true;
        stored.EverCompleted = true;
        stored.By = by;
        stored.Gifts.Clear();
    }

    private static QuestStateData StateOf(string name, WorldQuest quest) => new() {
        Name = name,
        Flags = (byte) ((quest.Seen ? QuestFlags.Seen : 0) |
                        (quest.Accepted ? QuestFlags.Accepted : 0) |
                        (quest.Completed ? QuestFlags.Completed : 0) |
                        (quest.EverCompleted ? QuestFlags.EverCompleted : 0) |
                        (quest.WorldDone ? QuestFlags.WorldDone : 0)),
        Count = quest.Count,
        By = quest.By
    };

    /// <summary>
    /// Start the wish for the end of the story if nobody is left who could get it from the game, see
    /// <see cref="PaleMonarch"/>. Looked at whenever a player changes rooms or leaves.
    /// </summary>
    /// <param name="gone">A player who is leaving and does not count, or null.</param>
    private void CheckPaleMonarch(ushort? gone = null) {
        var scenes = _serverManager.Players.Where(p => p.Id != gone).Select(p => p.CurrentScene).ToList();
        var beaten = IsWorldSet(PaleMonarch.BossFlag);
        var further = IsWorldSet("blackThreadWorld");

        QuestStateData state;
        lock (_saveData.Quests) {
            _saveData.Quests.TryGetValue(PaleMonarch.Quest, out var stored);
            if (!PaleMonarch.Due(beaten, further, stored, scenes)) return;

            stored ??= new WorldQuest();
            stored.Accepted = true;
            _saveData.Quests[PaleMonarch.Quest] = stored;
            _saveData.Touch();
            state = StateOf(PaleMonarch.Quest, stored);
        }

        foreach (var player in _serverManager.Players.Where(p => p.Id != gone)) {
            _netServer.GetUpdateManagerForClient(player.Id)?.AddQuestState(state);
        }

        TestEventLog.Log("quest_started_by_world", ("quest", PaleMonarch.Quest));
    }

    /// <summary>
    /// Set the world flags that go with the state of the shared wishes and are not set, see <see cref="StorySteps"/>.
    /// Those who are connected are told.
    /// </summary>
    internal void ApplyStorySteps() {
        List<string> due;
        lock (_saveData.Quests) {
            due = StorySteps.FlagsDue(_saveData.Quests).ToList();
        }

        foreach (var name in due) {
            if (IsWorldSet(name) || !SaveDataMapping.Instance.PlayerDataIndices.TryGetValue(name, out var index)) {
                continue;
            }

            var value = new byte[] { 1 };
            lock (_saveData.Lock) {
                _saveData.GlobalSaveData[index] = value;
                _saveData.Touch();
            }

            foreach (var player in _serverManager.Players) {
                _netServer.GetUpdateManagerForClient(player.Id)?.SetSaveUpdate(index, value);
            }

            TestEventLog.Log("story_step_set", ("name", name));
        }
    }

    private bool IsWorldSet(string name) {
        if (!SaveDataMapping.Instance.PlayerDataIndices.TryGetValue(name, out var index)) return false;

        lock (_saveData.Lock) {
            return _saveData.GlobalSaveData.TryGetValue(index, out var value) && value is [1];
        }
    }

    private void OnPlayerEnterScene(IServerPlayer player) {
        CheckPaleMonarch();
        if (_catchupSent.TryAdd(player.Id, true)) SendCatchup(player);
    }

    /// <summary>The stored quests are others now: whoever has got them gets them once more.</summary>
    public void SendAgain() {
        ApplyStorySteps();
        foreach (var player in _serverManager.Players.Where(p => _catchupSent.ContainsKey(p.Id))) SendCatchup(player);
    }

    private void SendCatchup(IServerPlayer player) {
        List<QuestStateData> states;
        lock (_saveData.Quests) {
            states = _saveData.Quests.Select(q => StateOf(q.Key, q.Value)).ToList();
        }

        var manager = _netServer.GetUpdateManagerForClient(player.Id);
        foreach (var state in states) manager?.AddQuestState(state);
        SendOwed(player);

        // From the state and the table as they are now, so a reward enabled later is made up for
        foreach (var state in states) {
            if ((state.Flags & (QuestFlags.Completed | QuestFlags.EverCompleted)) == 0 ||
                !QuestTable.ByName.TryGetValue(state.Name, out var quest) || !quest.IsShared) {
                continue;
            }

            var rewards = RewardsOf(quest);
            if (rewards.Count > 0) {
                SendReward(player.Id, quest.Name, rewards, state.By, BossRewardData.ReasonCatchup);
            }
        }

        if (states.Count > 0) {
            TestEventLog.Log("quest_catchup_sent", ("player", player.Username), ("quests", states.Count));
        }
    }

    /// <summary>
    /// Send the character this player holds every refund that is not confirmed.
    /// </summary>
    private void SendOwed(IServerPlayer player) {
        var key = _characterOf(player.Id) ?? player.Username;
        List<QuestRefundData> refunds;
        lock (_saveData.Quests) {
            refunds = _saveData.Quests.SelectMany(
                q => QuestTable.ByName.TryGetValue(q.Key, out var quest) && quest.Pooled != null
                    ? q.Value.Refunds.Where(r => r.Player == key).Select(r => RefundOf(quest, r))
                    : []
            ).ToList();
        }

        foreach (var refund in refunds) SendRefund(player, refund);
    }
}
