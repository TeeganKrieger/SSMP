// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Save;
using SSMP.Game.History;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.History;

/// <summary>
/// The History page: keeps the book up to date, notes what the player gets while connected and adds the pane to the
/// inventory. The pane is shown while connected or when the loaded save slot has entries.
/// </summary>
internal class HistoryManager {
    private const float PollInterval = 0.5f;

    /// <summary>Number of panes of the game. An index from here on must not reach the save.</summary>
    private const int GamePanes = (int) InventoryPaneList.PaneTypes.Map + 1;

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private readonly NetClient _netClient;
    private readonly HistoryBook _book = new();
    private readonly PersonalTracker _tracker = new();

    private InventoryPaneList? _list;
    private HistoryPane? _pane;
    private int _shownVersion;
    private bool _failed;

    private PlayerData? _loadedData;
    private int _loadedProfile;
    private bool _loadedMultiplayer;

    private float _nextPoll;
    private int _lastGamePane;

    // ReSharper disable once CollectionNeverQueried.Local
    private readonly System.Collections.Generic.List<Hook> _hooks = [];

    /// <summary>Something of the player's own that the others may be told of.</summary>
    public Action<NewsKind, string>? Gained { get; set; }

    /// <summary>Wishes that the mod ended for this player: no turn-in of their own.</summary>
    private readonly System.Collections.Generic.HashSet<string> _credited = [];

    /// <summary>The mod ends this wish for the player.</summary>
    public void NoteCredited(string quest) => _credited.Add(quest);

    public HistoryManager(NetClient netClient) {
        _netClient = netClient;

        // Without the protection of the save there is no pane
        try {
            AddHook(typeof(PlayerData), nameof(PlayerData.OnBeforeSave), OnBeforeSave);
            AddHook(typeof(InventoryPaneList), "UpdateDisplay", OnUpdateDisplay);
        } catch (Exception e) {
            Fail("hooks", e);
        }

        try {
            AddHook(typeof(global::GameManager), nameof(global::GameManager.ClearSaveFile), OnClearSaveFile);
            AddHook(typeof(global::GameManager), nameof(global::GameManager.StartNewGame), OnStartNewGame);
        } catch (Exception e) {
            Logger.Warn($"History cannot see save slots being cleared: {e.Message}");
        }

        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
    }

    private void AddHook(Type type, string method, Delegate handler) =>
        _hooks.Add(new Hook(type.GetMethod(method, Any)!, handler));

    /// <summary>A session starts.</summary>
    public void Connect() {
        _credited.Clear();
        _tracker.Reset();
        _book.ClearShared();
    }

    /// <summary>The session ends.</summary>
    public void Disconnect() {
        _tracker.Reset();
        _book.ClearShared();
    }

    /// <summary>
    /// The mod changed the character (catch-up, admin command): none of it is this player's own gain.
    /// </summary>
    /// <param name="caughtUp">The line about the catch-up for the page, or null.</param>
    public void Absorb(string? caughtUp) {
        _tracker.Reset();
        var gameManager = global::GameManager.SilentInstance;
        if (caughtUp == null || gameManager == null) return;

        _book.Add(HistoryKind.CaughtUp, caughtUp, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), gameManager.PlayTime);
    }

    /// <summary>Act 3 began while the player was elsewhere. Noted once per save slot.</summary>
    public void NoteActThree(string players) {
        var gameManager = global::GameManager.SilentInstance;
        if (gameManager == null) return;

        _book.Add(
            HistoryKind.World, World.Act3Personal.ActFlag, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), gameManager.PlayTime,
            players
        );
    }

    /// <summary>A wish of the world was completed by somebody else.</summary>
    public void NoteSharedWish(string quest, string by) {
        var gameManager = global::GameManager.SilentInstance;
        if (gameManager == null || Game.World.ActThreeSetup.EndsWish(quest, PlayerData.instance.blackThreadWorld)) return;

        _book.Add(HistoryKind.Wish, quest, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), gameManager.PlayTime, by);
    }

    public void OnHistory(HistoryData data) {
        _book.OnShared(data);
    }

    private void OnUpdate() {
        try {
            var pd = PlayerData.instance;
            ClampPane(pd);

            if (_pane != null && _pane.IsPaneActive && _pane.gameObject.activeInHierarchy &&
                _shownVersion != _book.Version) {
                _pane.Refresh();
                _shownVersion = _book.Version;
            }

            if (Time.unscaledTime < _nextPoll) return;
            _nextPoll = Time.unscaledTime + PollInterval;

            var gameManager = global::GameManager.SilentInstance;
            if (pd == null || gameManager == null || gameManager.GameState != GameState.PLAYING ||
                HeroController.SilentInstance == null || pd.profileID <= 0) return;

            var multiplayer = MultiplayerSaveLocation.IsMultiplayerActive;
            if (_loadedData != pd || _loadedProfile != pd.profileID || _loadedMultiplayer != multiplayer) {
                _loadedData = pd;
                _loadedProfile = pd.profileID;
                _loadedMultiplayer = multiplayer;
                _tracker.Reset();
                // The larger of the two: the game's session clock may not have started yet
                _book.Load(HistoryPaths.Personal(pd.profileID), Mathf.Max(pd.playTime, gameManager.PlayTime));
            }

            if (_netClient.IsConnected) {
                var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                foreach (var (kind, subject) in _tracker.Poll(pd, Time.unscaledTime)) {
                    // Ended by the game's Act 3 setup: nobody did that
                    if (kind == HistoryKind.Wish && Game.World.ActThreeSetup.EndsWish(subject, pd.blackThreadWorld)) {
                        continue;
                    }

                    _book.Add(kind, subject, time, gameManager.PlayTime);
                    NewsKind? news = kind switch {
                        HistoryKind.Wish when !_credited.Contains(subject) => NewsKind.Wish,
                        HistoryKind.Ability => NewsKind.Ability,
                        HistoryKind.Crest => NewsKind.Crest,
                        HistoryKind.Upgrade => NewsKind.Upgrade,
                        HistoryKind.Tool => NewsKind.Tool,
                        _ => null
                    };
                    if (news is { } what) Gained?.Invoke(what, subject);
                }

                foreach (var act in _tracker.NewActs) Gained?.Invoke(NewsKind.Act, act);
            }

            Attach();
        } catch (Exception e) {
            Logger.Warn($"History error: {e.Message}");
        }
    }

    /// <summary>
    /// Add the pane to the inventory of the game, while it is closed. The pane list only ever grows: a pane that is not
    /// wanted is unavailable.
    /// </summary>
    private void Attach() {
        if (_failed || (!_netClient.IsConnected && !_book.HasEntries)) return;

        var list = InventoryPaneList._instance;
        // Not before the list has set its own panes up
        if (list == null || list == _list || !list.panesDeactivated) return;

        var panes = list.panes;
        if (panes.Length != GamePanes || panes.Any(p => p == null || p.gameObject.activeSelf)) return;

        try {
            var pane = HistoryPane.Create(list);
            pane.HasSomething = () => _netClient.IsConnected || _book.HasEntries;
            pane.Lines = () => HistoryText.Build(_book.All, DateTime.Now);
            list.panes = [.. panes, pane];
            _list = list;
            _pane = pane;
            TestEventLog.Log("history_pane_attached", ("panes", list.panes.Length));
        } catch (Exception e) {
            Fail("attach", e);
        }
    }

    private void Fail(string stage, Exception e) {
        _failed = true;
        Logger.Warn($"History page is switched off ({stage}): {e}");
        TestEventLog.Log("history_pane_failed", ("stage", stage), ("message", e.Message));
    }

    /// <summary>
    /// The inventory notes the open pane in the save. The game without the mod has no pane of this number, so the save
    /// keeps one of the game's own.
    /// </summary>
    private void ClampPane(PlayerData? pd) {
        if (pd == null) return;

        if (pd.currentInvPane < GamePanes) {
            _lastGamePane = pd.currentInvPane;
            return;
        }

        TestEventLog.Log("history_inv_pane_clamped", ("from", pd.currentInvPane), ("to", _lastGamePane));
        pd.currentInvPane = _lastGamePane;
    }

    private void OnBeforeSave(Action<PlayerData> orig, PlayerData self) {
        if (self.currentInvPane >= GamePanes) self.currentInvPane = 0;
        orig(self);
    }

    private delegate void UpdateDisplayOrig(
        InventoryPaneList self, InventoryPane displayPane, InventoryPane rootPane, int cycleDirection
    );

    private void OnUpdateDisplay(
        UpdateDisplayOrig orig, InventoryPaneList self, InventoryPane displayPane, InventoryPane rootPane,
        int cycleDirection
    ) {
        orig(self, displayPane, rootPane, cycleDirection);

        // The game's pane names come from its language sheets
        if (displayPane is HistoryPane && self.currentPaneText != null) self.currentPaneText.text = HistoryPane.Title;
    }

    private delegate void ClearSaveFileOrig(global::GameManager self, int saveSlot, Action<bool> callback);

    private void OnClearSaveFile(
        ClearSaveFileOrig orig, global::GameManager self, int saveSlot, Action<bool> callback
    ) {
        ForgetSlot(saveSlot);
        orig(self, saveSlot, callback);
    }

    private delegate void StartNewGameOrig(global::GameManager self, bool permadeathMode, bool bossRushMode);

    private void OnStartNewGame(
        StartNewGameOrig orig, global::GameManager self, bool permadeathMode, bool bossRushMode
    ) {
        ForgetSlot(self.profileID);
        orig(self, permadeathMode, bossRushMode);
    }

    private void ForgetSlot(int slot) {
        try {
            HistoryPaths.Clear(slot);
            _book.Unload();
            _loadedData = null;
        } catch (Exception e) {
            Logger.Warn($"Could not clear the history of slot {slot}: {e.Message}");
        }
    }
}
