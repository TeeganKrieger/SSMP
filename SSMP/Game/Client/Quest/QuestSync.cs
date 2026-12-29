// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.History;
using SSMP.Game.Client.Save;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Quest;

/// <summary>
/// Keeps the shared quests of the own character equal to the world's. The own quest log stays complete in the own
/// save: what the world knows is laid over it (only upwards), and what the own game gets ahead with is sent. There are
/// no hooks in the dialogues; the quests are compared a few times a second and at every save.
/// </summary>
internal partial class QuestSync {
    /// <summary>Seconds between two comparisons.</summary>
    private const float Interval = 0.25f;

    /// <summary>Seconds after entering the game before anything is sent, if the server has sent nothing.</summary>
    private const float MaxWait = 5f;

    /// <summary>Seconds after a donation in which its completion counts as paid.</summary>
    private const float PaidSeconds = 30f;

    private const string Huntress = "Huntress Quest";

    /// <summary>The wish the game starts for whoever walks into the Citadel's gate room first.</summary>
    private const string CitadelWish = "Citadel Investigate";

    private const string CitadelGateRoom = "Coral_10";

    private const byte CompletedBits = QuestFlags.Completed | QuestFlags.EverCompleted;

    private static readonly FieldInfo? TargetsField =
        typeof(FullQuestBase).GetField("targets", BindingFlags.Instance | BindingFlags.NonPublic);

    private readonly NetClient _netClient;
    private readonly ServerSettings _serverSettings;
    private readonly SaveManager _saveManager;
    private readonly HistoryManager _history;
    private readonly Func<bool> _isDown;

    /// <summary>The last state of each quest that the server sent.</summary>
    private readonly Dictionary<string, QuestStateData> _world = new();

    /// <summary>The flags that were sent and may not be answered yet.</summary>
    private readonly Dictionary<string, byte> _sent = new();

    /// <summary>The flags of the world that were laid over the own quest once.</summary>
    private readonly Dictionary<string, byte> _applied = new();

    /// <summary>The part of the own counter that the world knows about.</summary>
    private readonly Dictionary<string, int> _base = new();

    /// <summary>Quests with a state that was not laid over the own one yet.</summary>
    private readonly HashSet<string> _toApply = [];

    /// <summary>Donations that the server has not answered yet, and when the last one was made.</summary>
    private readonly Dictionary<string, (int Amount, float At)> _donated = new();

    private readonly List<QuestRefundData> _refunds = [];

    /// <summary>Refunds that are in the data of the game, to be confirmed once a save holds them.</summary>
    private readonly HashSet<string> _toConfirm = [];

    /// <summary>A refund is marked in the save as a quest entry of its own, so that it is given once.</summary>
    private const string RefundMark = "ssmp refund ";

    /// <summary>When the own game last took the currency of each donation quest.</summary>
    private readonly Dictionary<string, float> _paidAt = new();

    /// <summary>The prices of the game, to put back when the session ends.</summary>
    private readonly Dictionary<FullQuestBase, int[]> _gamePrices = new();

    private Dictionary<string, FullQuestBase>? _quests;

    private readonly List<Hook> _hooks = [];
    private float _next;
    private float _readyAt = -1f;

    public QuestSync(
        NetClient netClient,
        ServerSettings serverSettings,
        SaveManager saveManager,
        HistoryManager history,
        Func<bool> isDown
    ) {
        _netClient = netClient;
        _serverSettings = serverSettings;
        _saveManager = saveManager;
        _history = history;
        _isDown = isDown;
    }

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterClientUpdatePacketHandler<QuestStateData>(ClientUpdatePacketId.QuestState, OnState);
        packetManager.RegisterClientUpdatePacketHandler<QuestRefundData>(ClientUpdatePacketId.QuestRefund, OnRefund);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.QuestState);
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.QuestRefund);
    }

    public void RegisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
        _saveManager.Saving += OnSaving;
        RegisterBoardHooks();

        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try {
            _hooks.Add(new Hook(
                typeof(FullQuestBase).GetMethod(nameof(FullQuestBase.ConsumeTarget), any)!,
                (Func<Func<FullQuestBase, bool>, FullQuestBase, bool>) OnConsumeTarget
            ));
            _hooks.Add(new Hook(
                typeof(FullQuestBase).GetMethod(nameof(FullQuestBase.TryEndQuest), any)!,
                (Func<Func<FullQuestBase, Action, bool, bool, bool, bool>, FullQuestBase, Action, bool, bool, bool,
                    bool>) OnTryEndQuest
            ));
            _hooks.Add(new Hook(
                typeof(global::GameManager).GetMethod("TimePasses", any)!,
                (Action<Action<global::GameManager>, global::GameManager>) OnTimePasses
            ));
            UnheldWish.RegisterHooks(_hooks);
        } catch (Exception e) {
            Logger.Error($"Could not hook the quests:\n{e}");
        }
    }

    public void DeregisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
        _saveManager.Saving -= OnSaving;
        DeregisterBoardHooks();
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();

        // Not confirmed, so the server sends them again at the next joining
        var pd = PlayerData.instance;
        if (pd != null) FlushRefunds(pd);
        _toConfirm.Clear();
        _paidAt.Clear();

        foreach (var (quest, prices) in _gamePrices) SetCounts(quest, prices);
        _gamePrices.Clear();

        _world.Clear();
        _sent.Clear();
        _applied.Clear();
        _base.Clear();
        _toApply.Clear();
        _donated.Clear();
        _refunds.Clear();
        _quests = null;
        _readyAt = -1f;
    }

    private void OnState(QuestStateData data) {
        if (!QuestTable.ByName.TryGetValue(data.Name, out var quest)) return;

        _world.TryGetValue(data.Name, out var before);
        _world[data.Name] = data;
        _toApply.Add(data.Name);

        if (quest.Pooled == null) return;

        _donated.Remove(data.Name);
        if ((data.Flags & CompletedBits) == 0 && data.Count > 0 && data.Count != (before?.Count ?? 0)) {
            UiManager.InternalChatBox.AddMessage(Texts.Get("quests.given", ("title", quest.Title), ("count", data.Count), ("price", PriceOf(quest))));
        }
    }

    private void OnRefund(QuestRefundData data) {
        if (_refunds.All(r => r.Id != data.Id)) _refunds.Add(data);
    }

    private int PriceOf(QuestTable.Quest quest) =>
        QuestTable.Price(quest, _serverSettings.DonationPriceMultiplier);

    private bool IsActive(out PlayerData pd) {
        pd = PlayerData.instance;
        var gameManager = global::GameManager.SilentInstance;
        return _netClient.IsConnected && _saveManager.HasSessionCharacter && gameManager != null &&
               gameManager.GameState == GameState.PLAYING && !gameManager.IsInSceneTransition &&
               HeroController.SilentInstance != null;
    }

    /// <summary>A memory has quests of its own.</summary>
    private static bool InMemory() => SceneManager.GetActiveScene().name.StartsWith("Memory", StringComparison.Ordinal);

    private void OnUpdate() {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + Interval;

        try {
            // A spectator's quests do not move and nothing of them is told
            if (Spectate.WorldSpectator.IsSpectating || !IsActive(out var pd)) return;

            if (_readyAt < 0f) _readyAt = Time.unscaledTime;

            if (InMemory()) return;

            RefreshPoolLines();
            KeepQuestBoard(pd);

            // A dialogue, a board and a cutscene take the control away; a bench does too, but nothing is open there
            var hero = HeroController.SilentInstance;
            if (!_isDown() && !hero.cState.dead && (!hero.controlReqlinquished || pd.atBench)) {
                Apply(pd);
                KeepHuntress(pd);
                KeepCitadelVisit(pd);
                GiveRefunds(pd);
                UpdatePrices();
            }

            if (_world.Count > 0 || Time.unscaledTime - _readyAt > MaxWait) Send(pd);
        } catch (Exception e) {
            Logger.Warn($"Quest sync error: {e.Message}");
        }
    }

    private void OnSaving(PlayerData pd) {
        if (InMemory()) return;

        FlushRefunds(pd);
        // This save holds them
        foreach (var id in _toConfirm) _netClient.UpdateManager.AddQuestRefundAck(id);
        _toConfirm.Clear();
        if (_readyAt >= 0f && (_world.Count > 0 || Time.unscaledTime - _readyAt > MaxWait)) Send(pd);
    }

    private FullQuestBase? Find(string name) {
        if (_quests == null || _quests.Count == 0) {
            _quests = new Dictionary<string, FullQuestBase>();
            foreach (var quest in QuestManager.GetAllQuests().OfType<FullQuestBase>()) {
                if (quest != null) _quests[quest.name] = quest;
            }
        }

        return _quests.TryGetValue(name, out var found) ? found : null;
    }

    /// <summary>A delivery: only its completion is shared, so that others can take it too.</summary>
    private bool IsDelivery(string name) {
        var quest = Find(name);
        return quest != null && quest.Targets.Any(t => t.Counter is DeliveryQuestItem);
    }

    private static byte FlagsOf(QuestCompletionData.Completion own) =>
        (byte) ((own.HasBeenSeen ? QuestFlags.Seen : 0) |
                (own.IsAccepted ? QuestFlags.Accepted : 0) |
                (own.IsCompleted ? QuestFlags.Completed : 0) |
                (own.WasEverCompleted ? QuestFlags.EverCompleted : 0));

    /// <summary>
    /// Lay the world over the own quests. Completions are kept (the game takes some back when Act 3 starts); the other
    /// flags are set once, as the game may take them away again on its own.
    /// </summary>
    private void Apply(PlayerData pd) {
        var changed = false;
        foreach (var (name, state) in _world) {
            if (!QuestTable.ByName.TryGetValue(name, out var quest) || !quest.IsShared) continue;

            var first = _toApply.Remove(name);
            var own = pd.QuestCompletionData.GetData(name);
            var next = own;

            if (quest.Pooled == null) {
                if (!_base.TryGetValue(name, out var known)) {
                    next.CompletedCount = System.Math.Max(own.CompletedCount, state.Count);
                    _base[name] = state.Count;
                } else if (first) {
                    next.CompletedCount = System.Math.Max(own.CompletedCount, state.Count + own.CompletedCount - known);
                    _base[name] = System.Math.Max(known, state.Count);
                }
            }

            _applied.TryGetValue(name, out var applied);
            var add = (byte) (state.Flags & (~applied | CompletedBits));
            _applied[name] = (byte) (applied | state.Flags);
            // Accepting a donation would let the board take money by itself
            if (quest.Pooled != null || IsDelivery(name)) add &= unchecked((byte) ~QuestFlags.Accepted);

            if ((add & QuestFlags.Seen) != 0) next.HasBeenSeen = true;
            if ((add & QuestFlags.Accepted) != 0) next.IsAccepted = true;
            if ((add & QuestFlags.EverCompleted) != 0) next.WasEverCompleted = true;
            var completedByOthers = (add & QuestFlags.Completed) != 0 && !own.IsCompleted;
            if (completedByOthers) {
                next.IsCompleted = true;
                next.IsAccepted = true;
            }

            if (FlagsOf(next) == FlagsOf(own) && next.CompletedCount == own.CompletedCount) continue;

            // What is carried for it is handed over with it
            if (completedByOthers && own.IsAccepted && IsDelivery(name)) Find(name)?.ConsumeTarget();

            pd.QuestCompletionData.SetData(name, next);
            changed = true;
            // As the game does when it starts this wish: the steps before it are done. It may have been started by the
            // server, for a character who never finished them
            if (name == PaleMonarch.Quest && (add & QuestFlags.Accepted) != 0) Find(name)?.SilentlyCompletePrevious();
            if (completedByOthers) {
                _history.NoteSharedWish(name, state.By.Length == 0 ? "Everyone" : state.By);
            }

            TestEventLog.Log(
                "quest_applied", ("quest", name), ("flags", (int) FlagsOf(next)), ("count", next.CompletedCount),
                ("by", state.By)
            );
        }

        if (changed) QuestManager.IncrementVersion();
    }

    /// <summary>Send what the own game is ahead with.</summary>
    private void Send(PlayerData pd) {
        foreach (var (name, quest) in QuestTable.ByName) {
            if (!quest.IsShared && !quest.IsMixed) continue;

            var own = pd.QuestCompletionData.GetData(name);
            var flags = FlagsOf(own);
            if (quest.IsMixed) {
                flags &= CompletedBits;
            } else if (quest.Pooled != null) {
                // Only the donations count
                flags &= QuestFlags.Seen;
            } else if (IsDelivery(name)) {
                flags &= unchecked((byte) ~QuestFlags.Accepted);
            }

            byte known = 0;
            if (_world.TryGetValue(name, out var state)) {
                // Not before the join's state is laid over, which tells what the counter already contains
                if (quest.IsShared && quest.Pooled == null && !_base.ContainsKey(name)) continue;

                known = quest.IsMixed && (state.Flags & QuestFlags.WorldDone) != 0 ? CompletedBits : state.Flags;
            }

            _sent.TryGetValue(name, out var sent);
            var added = 0;
            if (quest.IsShared && quest.Pooled == null) {
                _base.TryGetValue(name, out var counted);
                added = System.Math.Max(0, own.CompletedCount - counted);
            }

            if ((flags & ~(known | sent)) == 0 && added == 0) continue;

            _sent[name] = (byte) (sent | flags);
            if (added > 0) _base[name] = own.CompletedCount;
            _netClient.UpdateManager.AddQuestChange(new QuestChangeData { Name = name, Flags = flags, CountAdded = added });
            TestEventLog.Log("quest_sent", ("quest", name), ("flags", (int) flags), ("added", added));
        }
    }

    /// <summary>
    /// The Huntress lives for everybody if anybody fed her; the game only knows whether the own player did.
    /// </summary>
    private void KeepHuntress(PlayerData pd) {
        if (!pd.HuntressRuntAppeared || !_world.TryGetValue(Huntress, out var state) ||
            (state.Flags & QuestFlags.WorldDone) == 0) {
            return;
        }

        pd.HuntressRuntAppeared = false;
        TestEventLog.Log("quest_huntress_kept", ("by", state.By));
    }

    /// <summary>
    /// The gate room's starter (FSM "Start Citadel Investigate Quest") does nothing once the wish is there, and the
    /// wish is there for everybody as soon as one player has been in. Besides the wish it marks the player's own visit
    /// to the Citadel (read by Shakra's map, shops and residents) and unlocks a menu style: whoever walks in after gets
    /// those here.
    /// </summary>
    private void KeepCitadelVisit(PlayerData pd) {
        if (pd.visitedCitadel || !pd.act2Started || SceneManager.GetActiveScene().name != CitadelGateRoom ||
            Find(CitadelWish) is not { IsAccepted: true }) {
            return;
        }

        pd.visitedCitadel = true;
        MenuStyleUnlock.Unlock("ENDING_B", false);
        TestEventLog.Log("quest_citadel_visit_marked");
    }

    /// <summary>
    /// The Bell Beast's end also repairs the quest board of Bone Bottom, but only in the save of the player whose game
    /// ran that end. The beast is beaten for everybody, so the board is whole for everybody.
    /// </summary>
    private static void KeepQuestBoard(PlayerData pd) {
        if (!pd.defeatedBellBeast || pd.bonebottomQuestBoardFixed) return;

        pd.bonebottomQuestBoardFixed = true;
        TestEventLog.Log("quest_board_kept");
    }

    private void OnTimePasses(Action<global::GameManager> orig, global::GameManager self) {
        orig(self);
        if (_netClient.IsConnected && _saveManager.HasSessionCharacter && !_isDown() && !InMemory()) {
            KeepHuntress(PlayerData.instance);
        }
    }

    private void GiveRefunds(PlayerData pd) {
        foreach (var refund in _refunds) {
            if (!Mark(pd, refund)) continue;

            var type = refund.Currency == "Shard" ? CurrencyType.Shard : CurrencyType.Money;
            CurrencyManager.AddCurrency(refund.Amount, type);
            LogRefund(refund);
        }

        _refunds.Clear();
    }

    /// <summary>Put refunds that still wait straight into the data, so that a save holds them.</summary>
    private void FlushRefunds(PlayerData pd) {
        if (_isDown() || !_saveManager.HasSessionCharacter) return;

        foreach (var refund in _refunds) {
            if (!Mark(pd, refund)) continue;

            if (refund.Currency == "Shard") pd.AddShards(refund.Amount);
            else pd.AddGeo(refund.Amount);
            LogRefund(refund);
        }

        _refunds.Clear();
    }

    /// <summary>Note the refund in the data. False if the save has it already.</summary>
    private bool Mark(PlayerData pd, QuestRefundData refund) {
        _toConfirm.Add(refund.Id);
        if (pd.QuestCompletionData.GetData(RefundMark + refund.Id).HasBeenSeen) return false;

        pd.QuestCompletionData.SetData(
            RefundMark + refund.Id, new QuestCompletionData.Completion { HasBeenSeen = true }
        );
        return true;
    }

    private static void LogRefund(QuestRefundData refund) {
        UiManager.InternalChatBox.AddMessage(
            refund.Currency == "Shard"
                ? Texts.Get("quests.shards_returned", ("amount", refund.Amount))
                : Texts.Get("quests.rosaries_returned", ("amount", refund.Amount))
        );
        TestEventLog.Log("quest_refund_applied", ("quest", refund.Name), ("amount", refund.Amount));
    }

    #region Donations

    /// <summary>What the pool of a donation quest still needs.</summary>
    private int Missing(string name, QuestTable.Quest quest) {
        var given = _world.TryGetValue(name, out var state) ? state.Count : 0;
        if (_donated.TryGetValue(name, out var own)) given += own.Amount;
        return PriceOf(quest) - given;
    }

    /// <summary>
    /// The board asks the game what a donation costs: what the pool still needs, or all that the player has if that is
    /// less.
    /// </summary>
    private void UpdatePrices() {
        if (TargetsField == null) return;

        foreach (var (name, quest) in QuestTable.ByName) {
            if (quest.Pooled == null || Find(name) is not { } game || game.IsCompleted ||
                TargetsField.GetValue(game) is not FullQuestBase.QuestTarget[] targets) {
                continue;
            }

            if (!_gamePrices.ContainsKey(game)) _gamePrices[game] = targets.Select(t => t.Count).ToArray();

            var missing = System.Math.Max(1, Missing(name, quest));
            for (var i = 0; i < targets.Length; i++) {
                if (targets[i].Counter is not QuestTargetCurrency currency) continue;

                var held = CurrencyManager.GetCurrencyAmount(currency.CurrencyType);
                targets[i].Count = held > 0 ? System.Math.Min(missing, held) : missing;
            }
        }
    }

    private static void SetCounts(FullQuestBase quest, int[] counts) {
        if (TargetsField?.GetValue(quest) is not FullQuestBase.QuestTarget[] targets) return;

        for (var i = 0; i < targets.Length && i < counts.Length; i++) targets[i].Count = counts[i];
    }

    private bool IsPooled(FullQuestBase quest, out QuestTable.Quest data) =>
        QuestTable.ByName.TryGetValue(quest.name, out data!) && data.Pooled != null && _netClient.IsConnected &&
        _saveManager.HasSessionCharacter;

    /// <summary>The one place where the game takes the currency of a donation.</summary>
    private bool OnConsumeTarget(Func<FullQuestBase, bool> orig, FullQuestBase self) {
        if (!IsPooled(self, out _)) return orig(self);

        var amount = self.Targets.Where(t => t.Counter is QuestTargetCurrency).Sum(t => t.Count);
        var taken = orig(self);
        if (!taken || amount <= 0) return taken;

        _donated.TryGetValue(self.name, out var before);
        _donated[self.name] = (before.Amount + amount, Time.unscaledTime);
        _paidAt[self.name] = Time.unscaledTime;
        _netClient.UpdateManager.AddQuestChange(
            new QuestChangeData { Name = self.name, Flags = QuestFlags.Seen, CountAdded = amount }
        );
        TestEventLog.Log("quest_donated", ("quest", self.name), ("amount", amount));
        return true;
    }

    /// <summary>The game ends a donation quest with the donation; here only the one that fills the pool does.</summary>
    private bool OnTryEndQuest(
        Func<FullQuestBase, Action, bool, bool, bool, bool> orig,
        FullQuestBase self,
        Action afterPrompt,
        bool consumeCurrency,
        bool forceEnd,
        bool showPrompt
    ) {
        if (!IsPooled(self, out var quest) || self.IsCompleted) {
            return orig(self, afterPrompt, consumeCurrency, forceEnd, showPrompt);
        }

        // Kept apart from the unanswered amounts: the server's answer is often there before the game's script ends the
        // quest, and the own donation must not be counted twice
        var paid = _paidAt.TryGetValue(self.name, out var at) && Time.unscaledTime - at < PaidSeconds;
        var missing = Missing(self.name, quest);
        if (!paid) missing -= self.Targets.Where(t => t.Counter is QuestTargetCurrency).Sum(t => t.Count);
        if (missing <= 0) return orig(self, afterPrompt, consumeCurrency, forceEnd, showPrompt);

        if (consumeCurrency) self.ConsumeTarget();
        TestEventLog.Log("quest_completion_held", ("quest", self.name), ("missing", missing));
        afterPrompt?.Invoke();
        return false;
    }

    #endregion
}
