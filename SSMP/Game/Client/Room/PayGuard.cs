// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Save;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Nobody pays twice for a toll or lock of the shared world. A prompt that is open when another player pays is closed
/// as if cancelled; a payment that happens anyway is given back. Objects of the player's own progress (e.g. a ration
/// toll, a donation) are left alone: they have no world value.
/// </summary>
internal class PayGuard {
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                         BindingFlags.NonPublic;

    /// <summary>Two players who both paid before they heard of each other did so within this time.</summary>
    private const float ConcurrentWindow = 10f;

    /// <summary>The money is given back after whatever takes it has taken it.</summary>
    private const float RefundDelay = 5f;

    /// <summary>Tell the others in the room that the local player paid ("key|number").</summary>
    private readonly Action<string> _announce;

    private readonly List<Hook> _hooks = [];

    /// <summary>World objects that another player paid for or opened since the local player entered the room.</summary>
    private readonly HashSet<string> _paidByOthers = [];

    /// <summary>What the local player paid in this room, to settle two payments at the same moment.</summary>
    private readonly Dictionary<string, (float Time, int Number, Cost Cost)> _own = new();

    private readonly List<(float Due, Cost Cost)> _refunds = [];

    private Prompt? _prompt;

    private class Cost {
        public CurrencyType? Currency;
        public int Amount;
        public (CollectableItem Item, int Amount)[] Items = [];
        public bool Returned;
    }

    private class Prompt {
        /// <summary>The action of an FSM prompt, or the lock that asked.</summary>
        public object Owner = null!;
        public string[] Keys = [];
        public Cost Cost = new();
        public bool Close;
    }

    public PayGuard(Action<string> announce) {
        _announce = announce;
    }

    public void RegisterHooks() {
        Add(typeof(YesNoAction), nameof(YesNoAction.OnEnter), OnPromptEnter);
        Add(typeof(YesNoAction), "SendEvent", OnPromptAnswer);
        Add(typeof(ItemReceptacle), "AcceptedPrompt", OnReceptacleAccepted);
        RoomLiveState.Opened = MarkPaid;
        RoomLiveState.PaidHere = key => _own.TryGetValue(key, out var own) &&
                                        Time.unscaledTime - own.Time < ConcurrentWindow;
    }

    public void DeregisterHooks() {
        RoomLiveState.Opened = null;
        RoomLiveState.PaidHere = null;
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        Clear();
    }

    private void Add(Type type, string name, Delegate detour) {
        try {
            _hooks.Add(new Hook(type.GetMethod(name, Members), detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {type.Name}.{name}: {e.Message}");
        }
    }

    /// <summary>The room was left: give back what is still owed and forget the room.</summary>
    public void Clear() {
        foreach (var (_, cost) in _refunds) Refund(cost);
        _refunds.Clear();
        _paidByOthers.Clear();
        _own.Clear();
        _prompt = null;
    }

    public void Update() {
        for (var i = _refunds.Count - 1; i >= 0; i--) {
            if (Time.unscaledTime < _refunds[i].Due) continue;

            Refund(_refunds[i].Cost);
            _refunds.RemoveAt(i);
        }

        if (_prompt is { Close: true }) TryClose(_prompt);
    }

    /// <summary>Another player paid: the pulse she sent, or the world value that arrived.</summary>
    private void MarkPaid(string key) {
        _paidByOthers.Add(key);
        if (_prompt != null && Array.IndexOf(_prompt.Keys, key) >= 0) _prompt.Close = true;
    }

    /// <summary>A payment of another player in the room.</summary>
    public void OnRemotePayment(string key, int number) {
        MarkPaid(key);

        // Both paid before either heard of the other: the higher number gets hers back, so exactly one player does
        if (_own.TryGetValue(key, out var own) && Time.unscaledTime - own.Time < ConcurrentWindow &&
            own.Number > number) {
            Owe(own.Cost, key, "concurrent");
        }
    }

    private void OnPromptEnter(Action<YesNoAction> orig, YesNoAction self) {
        orig(self);
        try {
            var fsm = self.Fsm.FsmComponent;
            if (fsm) Remember(self, KeysOf(fsm));
        } catch (Exception e) {
            Logger.Warn($"Could not watch a prompt:\n{e}");
        }
    }

    private void OnPromptAnswer(Action<YesNoAction, bool> orig, YesNoAction self, bool isYes) {
        var prompt = _prompt;
        if (prompt != null && ReferenceEquals(prompt.Owner, self)) {
            _prompt = null;
            // The answer must arrive whatever happens here, or the player is stuck at the prompt
            try {
                if (isYes) Pay(prompt);
            } catch (Exception e) {
                Logger.Warn($"Could not check a payment:\n{e}");
            }
        }

        orig(self, isYes);
    }

    private void OnReceptacleAccepted(Action<ItemReceptacle> orig, ItemReceptacle self) {
        try {
            var keys = KeysOf(self);
            if (keys.Any(_paidByOthers.Contains)) {
                // It takes the item only after this: nothing to give back
                _prompt = null;
                Log("cancelled", self.name);
                typeof(ItemReceptacle).GetMethod("CanceledPrompt", Members)?.Invoke(self, null);
                return;
            }

            if (keys.Length > 0) {
                var item = RoomLiveState.Get(self, "requiredItem") as CollectableItem;
                var cost = new Cost();
                if (item && RoomLiveState.Get(self, "requiredItemCount") is int count) cost.Items = [(item!, count)];
                _prompt = null;
                Pay(new Prompt { Owner = self, Keys = keys, Cost = cost });
            }
        } catch (Exception e) {
            Logger.Warn($"Could not check the payment at '{self.name}':\n{e}");
        }

        orig(self);
    }

    private void Remember(object owner, string[] keys) {
        _prompt = null;
        if (keys.Length == 0) return;

        var box = Box();
        if (!box) return;

        var cost = new Cost();
        if (RoomLiveState.Get(box!, "requiredCurrencyType") is CurrencyType type &&
            RoomLiveState.Get(box!, "requiredCurrencyAmount") is int amount and > 0) {
            cost.Currency = type;
            cost.Amount = amount;
        }

        if (RoomLiveState.Get(box!, "requiredItems") is List<SavedItem> items &&
            RoomLiveState.Get(box!, "requiredItemAmounts") is List<int> amounts) {
            cost.Items = items.Zip(amounts, (item, count) => (Item: item as CollectableItem, count))
                              .Where(p => p.Item && p.count > 0)
                              .Select(p => (p.Item!, p.count)).ToArray();
        }

        // A question that costs nothing is not a toll
        if (cost.Amount == 0 && cost.Items.Length == 0) return;

        _prompt = new Prompt { Owner = owner, Keys = keys, Cost = cost };
    }

    /// <summary>The local player said yes.</summary>
    private void Pay(Prompt prompt) {
        if (prompt.Keys.Any(_paidByOthers.Contains)) {
            Owe(prompt.Cost, prompt.Keys[0], "already_open");
            return;
        }

        var number = UnityEngine.Random.Range(0, int.MaxValue);
        foreach (var key in prompt.Keys) {
            _own[key] = (Time.unscaledTime, number, prompt.Cost);
            _announce($"{key}|{number}");
        }
    }

    private void Owe(Cost cost, string key, string why) {
        if (cost.Returned) return;

        cost.Returned = true;
        _refunds.Add((Time.unscaledTime + RefundDelay, cost));
        Log("refund_" + why, key);
    }

    private static void Refund(Cost cost) {
        try {
            if (cost.Currency is { } currency) CurrencyManager.AddCurrency(cost.Amount, currency);
            foreach (var (item, amount) in cost.Items) item.Collect(amount);
        } catch (Exception e) {
            Logger.Warn($"Could not give back a payment:\n{e}");
        }
    }

    private void TryClose(Prompt prompt) {
        // The action was left (e.g. the player was hit), the box closed by itself
        if (prompt.Owner is FsmStateAction action && action.Fsm.ActiveStateName != action.State.Name) {
            _prompt = null;
            return;
        }

        var box = Box();
        // Not before the pane opened, and a pane that is closing already has its answer
        if (!box || RoomLiveState.Get(box!, "pane") is not InventoryPaneStandalone { IsPaneActive: true }) return;

        _prompt = null;
        // The text may still be typing itself out
        box!.StopAllCoroutines();
        box.SelectNo();
        Log("closed", prompt.Keys[0]);
    }

    private static DialogueYesNoBox? Box() =>
        typeof(DialogueYesNoBox).GetField("_instance", Members)?.GetValue(null) as DialogueYesNoBox;

    #region What a prompt buys

    public static string ItemKey(Transform item) => "item:" + RoomSync.PathOf(item);

    public static string FlagKey(string name) => "flag:" + name;

    private static bool IsWorldItem(PersistentBoolItem item) =>
        SaveDataMapping.Instance.PersistentBoolVarProperties.TryGetValue(
            SceneItemKeys.Of(item), out var props
        ) && props.Class == SaveDataMapping.SaveClass.World;

    private static bool IsWorldFlag(string? name) =>
        !string.IsNullOrEmpty(name) &&
        SaveDataMapping.Instance.PlayerDataVarProperties.TryGetValue(name!, out var props) &&
        props.Class == SaveDataMapping.SaveClass.World;

    /// <summary>The saved object the FSM belongs to, and the world flags it sets.</summary>
    private static string[] KeysOf(PlayMakerFSM fsm) {
        var keys = new List<string>();
        var item = fsm.GetComponentInParent<PersistentBoolItem>(true);
        if (item && IsWorldItem(item)) keys.Add(ItemKey(item.transform));

        foreach (var action in fsm.FsmStates.SelectMany(state => state.Actions)) {
            if (action is HutongGames.PlayMaker.Actions.SetPlayerDataBool set && set.value.Value && IsWorldFlag(set.boolName.Value)) {
                keys.Add(FlagKey(set.boolName.Value));
            }
        }

        // Tolls name the flag they set in a variable
        var toll = fsm.FsmVariables.FindFsmString("Unlocked PD Bool")?.Value;
        if (IsWorldFlag(toll)) keys.Add(FlagKey(toll!));

        // Saves nothing and is shared all the same, see TollBenches
        if (TollBenches.Is(fsm)) keys.Add(TollBenches.Key(fsm.transform));

        return keys.Distinct().ToArray();
    }

    private static string[] KeysOf(ItemReceptacle receptacle) {
        var flag = RoomLiveState.Get(receptacle, "playerDataBool") as string;
        if (!string.IsNullOrEmpty(flag)) return IsWorldFlag(flag) ? [FlagKey(flag!)] : [];

        var item = RoomLiveState.Get(receptacle, "persistent") as PersistentBoolItem;
        return item && IsWorldItem(item!) ? [ItemKey(item!.transform)] : [];
    }

    #endregion

    private static void Log(string how, string name) => TestEventLog.Log(
        "room_payment", ("scene", SceneUtil.GetCurrentSceneName()), ("how", how), ("object", name)
    );
}
