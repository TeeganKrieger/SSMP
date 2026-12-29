// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using MonoMod.RuntimeDetour;
using SSMP.Game.World;
using SSMP.Ui;
using SSMP.Util;
using TMProOld;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Quest;

/// <summary>
/// The quest board with shared donations. The game knows only donations that complete their wish, so a wish that is
/// held open would leave the board, and the board has no place for what is in the pool.
/// </summary>
internal partial class QuestSync {
    /// <summary>What the board remembers of its wishes for a few rooms, as the game writes it.</summary>
    [Serializable]
    private class BoardState {
        // ReSharper disable once InconsistentNaming
        public List<string> QuestNames = [];
    }

    /// <summary>A line under a price of the board.</summary>
    private class PoolLine {
        public TMP_Text Text = null!;
        public SpriteRenderer? Icon;
        public string Quest = "";

        /// <summary>
        /// The word above the price in the details of a wish ("Donation"), which takes the pool's numbers. Null in the
        /// confirm view, where the line under the price has them.
        /// </summary>
        public TMP_Text? Label;

        /// <summary>The word as the game has it, and as it was written last.</summary>
        public string Word = "";

        public string Written = "";

        /// <summary>"120 of 200 given".</summary>
        public string Pool = "";

        public bool Details;
    }

    /// <summary>The lines by the price text of the game that they belong to.</summary>
    private readonly Dictionary<TMP_Text, PoolLine> _poolLines = new();

    /// <summary>The board of the room, as it last asked for its wishes.</summary>
    private QuestBoardInteractable? _boardNpc;

    private void RegisterBoardHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent += PlacePoolLines;
        MonoBehaviourUtil.Instance.OnUpdateEvent += DropCompleted;
        try {
            _hooks.Add(new Hook(
                typeof(QuestBoardInteractable).GetMethod(
                    nameof(QuestBoardInteractable.GetDisplayedQuests), BoardFlags
                )!,
                (Func<Func<QuestBoardInteractable, IReadOnlyCollection<QuestGroupBase>>, QuestBoardInteractable,
                    IReadOnlyCollection<QuestGroupBase>>) OnGetDisplayedQuests
            ));
            _hooks.Add(new Hook(
                typeof(QuestBoardInteractable).GetMethod(
                    nameof(QuestBoardInteractable.OnDonationSequenceComplete), BoardFlags
                )!,
                (Action<Action<QuestBoardInteractable>, QuestBoardInteractable>) OnDonationSequenceComplete
            ));
            _hooks.Add(new Hook(
                typeof(QuestBoardInteractable).GetMethod("OpenBoard", BoardFlags)!,
                (Action<Action<QuestBoardInteractable>, QuestBoardInteractable>) OnOpenBoard
            ));
            _hooks.Add(new Hook(
                typeof(QuestItemDescription).GetMethod(nameof(QuestItemDescription.SetDisplay), BoardFlags)!,
                (Action<Action<QuestItemDescription, BasicQuestBase>, QuestItemDescription, BasicQuestBase>)
                OnDescribeQuest
            ));
            _hooks.Add(new Hook(
                typeof(QuestIconDisplay).GetMethod(nameof(QuestIconDisplay.SetQuest), BoardFlags)!,
                (Action<Action<QuestIconDisplay, FullQuestBase>, QuestIconDisplay, FullQuestBase>) OnShowDonation
            ));
            _hooks.Add(new Hook(
                typeof(QuestItemBoard).GetMethod(nameof(QuestItemBoard.AcceptDonation), BoardFlags)!,
                (Action<Action<QuestItemBoard>, QuestItemBoard>) OnAcceptDonation
            ));
        } catch (Exception e) {
            Logger.Error($"Could not hook the quest board:\n{e}");
        }
    }

    private void DeregisterBoardHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= PlacePoolLines;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= DropCompleted;
        _boardNpc = null;
        foreach (var line in _poolLines.Values) {
            RestoreLabel(line);
            if (line.Text != null) Object.Destroy(line.Text.gameObject);
        }

        _poolLines.Clear();
    }

    private const System.Reflection.BindingFlags BoardFlags = System.Reflection.BindingFlags.Instance |
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

    /// <summary>A donation wish that has something in its pool and still needs more.</summary>
    private bool IsHeldOpen(BasicQuestBase quest) {
        if (quest is not FullQuestBase full || !IsPooled(full, out var data) || full.IsCompleted) return false;

        var missing = Missing(full.name, data);
        return missing > 0 && missing < PriceOf(data);
    }

    /// <summary>
    /// The game leaves out the wish that is being donated to, and remembers that list for three rooms and on every
    /// entry again. A wish that is held open is put back into what is remembered.
    /// </summary>
    private IReadOnlyCollection<QuestGroupBase> OnGetDisplayedQuests(
        Func<QuestBoardInteractable, IReadOnlyCollection<QuestGroupBase>> orig,
        QuestBoardInteractable self
    ) {
        _boardNpc = self;
        try {
            KeepOnBoard(self);
        } catch (Exception e) {
            Logger.Warn($"Could not keep a donation on the board: {e.Message}");
        }

        var quests = orig(self);
        // Filled by others and not told to the own game yet, which waits while a board is used
        return quests.Any(q => q is BasicQuestBase quest && IsDoneInWorld(quest))
            ? quests.Where(q => q is not BasicQuestBase quest || !IsDoneInWorld(quest)).ToList()
            : quests;
    }

    /// <summary>
    /// The board keeps the list it first showed in this room and only ever takes wishes out of it, so one that was
    /// taken out for a donation would stay away until the room is loaded again. Each opening makes the list anew.
    /// </summary>
    private void OnOpenBoard(Action<QuestBoardInteractable> orig, QuestBoardInteractable self) {
        try {
            if (_netClient.IsConnected && _saveManager.HasSessionCharacter && self.questBoard != null) {
                self.questBoard.availableQuests = null;
                UpdatePrices();
            }
        } catch (Exception e) {
            Logger.Warn($"Could not make the board's list anew: {e.Message}");
        }

        orig(self);
    }

    private void KeepOnBoard(QuestBoardInteractable board) {
        var key = $"QuestBoardState_{board.gameObject.name}_{board.gameObject.scene.name}";
        var value = StaticVariableList.GetValue<string>(key, null!);
        if (string.IsNullOrEmpty(value)) return;

        var state = JsonUtility.FromJson<BoardState>(value);
        var added = false;
        foreach (var entry in board.Quests) {
            foreach (var quest in entry.GetQuests()) {
                if (!IsHeldOpen(quest) || state.QuestNames.Contains(quest.name)) continue;

                // The game filters the board's entries by these names, and an entry may be a group
                state.QuestNames.Add(quest.name);
                if (!state.QuestNames.Contains(entry.name)) state.QuestNames.Add(entry.name);
                added = true;
                TestEventLog.Log("quest_board_kept", ("quest", quest.name), ("board", board.gameObject.scene.name));
            }
        }

        if (added) StaticVariableList.SetValue(key, JsonUtility.ToJson(state), 3);
    }

    /// <summary>The board opens again after a donation: with the wish still on it, and with its badge.</summary>
    private void OnDonationSequenceComplete(Action<QuestBoardInteractable> orig, QuestBoardInteractable self) {
        var quest = self.donateQuest;
        var held = false;
        try {
            held = quest != null && IsHeldOpen(quest);
            if (held) {
                // The open board only ever takes wishes out of its list
                if (self.questBoard != null) self.questBoard.availableQuests = null;
                // The button and the price are about what is missing now
                UpdatePrices();
            }
        } catch (Exception e) {
            Logger.Warn($"Could not keep a donation on the board: {e.Message}");
        }

        orig(self);

        if (!held) return;

        try {
            foreach (var shown in self.boardQuests) {
                if (shown.Quest == quest && shown.Display.Fade != null) {
                    shown.Display.Fade.FadeTo(1f, self.questDisplayFadeTime);
                }
            }
        } catch (Exception e) {
            Logger.Warn($"Could not show the donation's note again: {e.Message}");
        }
    }

    /// <summary>Whether the pool of this wish was filled: the own quest may not have been told yet.</summary>
    private bool IsDoneInWorld(BasicQuestBase? quest) =>
        quest is FullQuestBase full && _world.TryGetValue(full.name, out var state) &&
        (state.Flags & CompletedBits) != 0 && IsPooled(full, out _);

    /// <summary>
    /// Another player completes a wish while the board is open: it leaves the board. The game updates neither the list
    /// nor the confirm view by itself, and the own quest is only told after the board is closed.
    /// </summary>
    private void DropCompleted() {
        if (_world.Count == 0 || _boardNpc == null) return;

        try {
            var board = _boardNpc.questBoard;
            // Not on show, or in the middle of opening, changing or closing: nothing can be pressed then
            if (board == null || !board.gameObject.activeInHierarchy || board.IsActionsBlocked ||
                board.availableQuests == null) {
                return;
            }

            if (board.currentState == QuestItemBoard.States.YesNo) {
                if (IsDoneInWorld(board.yesNoQuest)) CloseForCompleted(board, board.yesNoQuest);
                return;
            }

            if (board.currentState != QuestItemBoard.States.DisplayQuests ||
                board.availableQuests.FirstOrDefault(IsDoneInWorld) is not { } done) {
                return;
            }

            var selected = board.CurrentSelected is InventoryItemQuest item ? item.Quest : null;
            // Moving the frame to another wish under the player's finger would let the next press take that one
            if (selected == null || selected == done) {
                CloseForCompleted(board, done);
                return;
            }

            board.availableQuests.Remove(done);
            board.UpdateList();
            // The list fills its places anew: the frame goes where the same wish is now
            var same = board.GetComponentsInChildren<InventoryItemQuest>().FirstOrDefault(i => i.Quest == selected);
            if (same != null) board.SetSelected(same, null);
            TestEventLog.Log("quest_board_done", ("quest", done.name), ("action", "removed"));
        } catch (Exception e) {
            Logger.Warn($"Could not take a completed wish off the board: {e.Message}");
            _boardNpc = null;
        }
    }

    /// <summary>Close the board, and the confirm view with it, without anything taken or accepted.</summary>
    private void CloseForCompleted(QuestItemBoard board, BasicQuestBase quest) {
        var confirming = board.currentState == QuestItemBoard.States.YesNo;
        if (confirming) {
            board.yesNoList.SetActive(false);
            board.HideCurrencyCounters(board.yesNoQuest);
        }

        // So that its note on the board in the room fades too
        board.availableQuests?.Remove(quest);
        board.CloseBoard();

        if (_world.TryGetValue(quest.name, out var state) && QuestTable.ByName.TryGetValue(quest.name, out var data)) {
            var completed = state.By.Length == 0
                ? Texts.Get("quests.completed", ("quest", data.Title))
                : Texts.Get("quests.completed_by", ("quest", data.Title), ("player", state.By));
            UiManager.InternalChatBox.AddMessage(
                confirming ? Texts.Get("quests.nothing_taken", ("sentence", completed)) : completed
            );
        }

        TestEventLog.Log(
            "quest_board_done", ("quest", quest.name), ("action", confirming ? "closed_confirm" : "closed")
        );
    }

    /// <summary>The last guard: the other's donation arrived between two frames of the confirm view.</summary>
    private void OnAcceptDonation(Action<QuestItemBoard> orig, QuestItemBoard self) {
        if (IsDoneInWorld(self.yesNoQuest)) {
            CloseForCompleted(self, self.yesNoQuest);
            return;
        }

        orig(self);
    }

    private void OnDescribeQuest(
        Action<QuestItemDescription, BasicQuestBase> orig,
        QuestItemDescription self,
        BasicQuestBase quest
    ) {
        orig(self, quest);
        try {
            ShowPool(
                self.donateCostText, self.donateCostIcon, quest as FullQuestBase,
                self.donateCostGroup != null ? self.donateCostGroup.transform : null
            );
        } catch (Exception e) {
            Logger.Warn($"Could not show the pool: {e.Message}");
        }
    }

    private void OnShowDonation(
        Action<QuestIconDisplay, FullQuestBase> orig,
        QuestIconDisplay self,
        FullQuestBase quest
    ) {
        orig(self, quest);
        try {
            ShowPool(self.targetCountText, self.targetCounterIcon, quest, null);
        } catch (Exception e) {
            Logger.Warn($"Could not show the pool: {e.Message}");
        }
    }

    /// <summary>Put the line under a price text of the game, or hide it for a wish without a pool.</summary>
    private void ShowPool(TMP_Text? price, SpriteRenderer? icon, FullQuestBase? quest, Transform? group) {
        if (price == null) return;

        _poolLines.TryGetValue(price, out var line);
        if (quest == null || !IsPooled(quest, out _) || quest.IsCompleted) {
            if (line != null) RestoreLabel(line);
            if (line?.Text != null) line.Text.gameObject.SetActive(false);
            return;
        }

        if (line == null || line.Text == null) {
            // A copy of the price, for the game's font and colour. Under the price itself: it shows and hides with it,
            // and nothing that arranges the price and its icon moves them for it
            var copy = Object.Instantiate(price.gameObject, price.transform);
            copy.name = "SSMP donation pool";
            copy.transform.localScale = Vector3.one;
            foreach (Transform child in copy.transform) child.gameObject.SetActive(false);
            var text = copy.GetComponent<TMP_Text>();
            // Small in the details: there the panel ends shortly below the price
            text.fontSize = price.fontSize * (group != null ? 0.65f : 0.8f);
            text.enableWordWrapping = false;
            text.OverflowMode = TextOverflowModes.Overflow;
            text.alignment = TextAlignmentOptions.Top;
            text.rectTransform.pivot = new Vector2(0.5f, 1f);
            text.text = "";
            _poolLines[price] = line = new PoolLine { Text = text, Details = group != null };
            if (group != null) {
                line.Label = group.GetComponentsInChildren<TMP_Text>(true)
                    .FirstOrDefault(t => !t.transform.IsChildOf(price.transform));
            }
        }

        line.Icon = icon;
        line.Quest = quest.name;
        line.Text.gameObject.SetActive(true);
        UpdatePrices();
        WritePool(price, line);
    }

    /// <summary>The numbers of the lines that are on screen: others give while the board is open.</summary>
    private void RefreshPoolLines() {
        var shown = _poolLines.Where(p => p.Key != null && p.Value.Text != null &&
                                          p.Value.Text.gameObject.activeInHierarchy).ToList();
        if (shown.Count == 0) return;

        UpdatePrices();
        foreach (var (price, line) in shown) WritePool(price, line);
    }

    private void WritePool(TMP_Text price, PoolLine line) {
        if (Find(line.Quest) is not { } quest || !IsPooled(quest, out var data) || quest.IsCompleted) return;

        var target = quest.Targets.FirstOrDefault(t => t.Counter is QuestTargetCurrency);
        if (target.Counter is not QuestTargetCurrency currency) return;

        var full = PriceOf(data);
        var given = System.Math.Max(0, System.Math.Min(full, full - Missing(line.Quest, data)));
        var held = CurrencyManager.GetCurrencyAmount(currency.CurrencyType);
        var amount = target.Count.ToString();
        if (price.text != amount) price.text = amount;

        var pool = Texts.Get("quests.pool", ("given", given), ("full", full));
        // Without the word of the game the line under the price can only say one of the two
        var text = !line.Details || line.Label == null ? pool
            : held > 0 ? Texts.Get("quests.you_give", ("amount", amount))
            : Texts.Get("quests.nothing_to_give");
        var changed = line.Text.text != text || (line.Label != null && line.Pool != pool);
        line.Text.text = text;
        line.Pool = pool;
        WriteLabel(line);
        if (!changed) return;

        TestEventLog.Log(
            "quest_board_pool", ("quest", line.Quest), ("given", given), ("price", full),
            ("give", System.Math.Min(held, target.Count)), ("label", line.Label != null)
        );
    }

    /// <summary>"Donation: 120 of 200 given". Again every frame: the game's translation writes its word anew.</summary>
    private static void WriteLabel(PoolLine line) {
        if (line.Label == null || line.Pool.Length == 0) return;

        if (line.Label.text != line.Written) line.Word = line.Label.text;
        var written = $"{line.Word}: {line.Pool}";
        if (line.Label.text == written) return;

        line.Label.enableWordWrapping = false;
        line.Label.OverflowMode = TextOverflowModes.Overflow;
        line.Label.text = line.Written = written;
    }

    private static void RestoreLabel(PoolLine line) {
        if (line.Label != null && line.Written.Length > 0 && line.Label.text == line.Written) {
            line.Label.text = line.Word;
        }

        line.Written = line.Pool = "";
    }

    /// <summary>Hang each line under its price and the currency icon, wherever the game has put those.</summary>
    private void PlacePoolLines() {
        foreach (var (price, line) in _poolLines) {
            if (price == null || line.Text == null || !line.Text.gameObject.activeInHierarchy ||
                price.GetComponent<Renderer>() is not { } renderer) {
                continue;
            }

            WriteLabel(line);
            var bounds = renderer.bounds;
            if (line.Icon != null) bounds.Encapsulate(line.Icon.bounds);
            var position = new Vector3(
                bounds.center.x, bounds.min.y - (line.Details ? 0f : bounds.size.y * 0.1f), price.transform.position.z
            );
            if (line.Text.transform.position != position) line.Text.transform.position = position;
        }
    }
}
