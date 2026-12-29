// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using SSMP.Game.Client.Entity;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Logging;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// Shares the rewards that a boss defeat gives directly (abilities, tools, crests, items granted by the defeat or
/// bind sequence, not ground pickups) with all players. On the scene host it watches the personal grants around a boss
/// defeat flag and reports table rewards to the server; on every client it applies rewards received from the server
/// and grants rewards the table lists for defeat flags the player already has (catch-up). See
/// docs/design/boss-rewards.md.
/// </summary>
internal class BossRewardManager {
    /// <summary>Seconds between two checks of the personal state.</summary>
    private const float PollInterval = 0.25f;

    /// <summary>Seconds that grants before a defeat flag still count (the grant may come first).</summary>
    private const float LookBackSeconds = 60f;

    /// <summary>Seconds after a defeat flag during which grants count.</summary>
    private const float WindowSeconds = 90f;

    /// <summary>Seconds a window is extended each time the hero is found in relinquished control (bind sequence).</summary>
    private const float RelinquishedExtendSeconds = 30f;

    /// <summary>Longest total window, whatever the hero does.</summary>
    private const float MaxWindowSeconds = 300f;

    /// <summary>Seconds between the table based catch-up checks.</summary>
    private const float CatchupInterval = 2f;

    private static readonly string[] CandidatePrefixes = ["has", "Collected", "unlocked", "Unlocked", "upgraded", "got"];

    /// <summary>Prefixes of bool fields that are not rewards (map pins, markers, stats).</summary>
    private static readonly string[] ExcludedPrefixes = [
        "hasPin", "hasMarker", "hasKilled", "hasJournal", "hasActivated", "hasSeen", "hasVisited", "hasStag",
        "hasQuest", "hasMetOr", "hasHeard", "hasOpened", "gotCharm", "hasTalked"
    ];

    /// <summary>Int fields whose increase in a boss window is reported as a candidate (never granted).</summary>
    private static readonly string[] CandidateIntFields = ["silkRegenMax", "silkMax", "heartPieces", "maxHealthBase"];

    private static readonly Dictionary<string, FieldInfo> BoolFields = typeof(PlayerData)
        .GetFields(BindingFlags.Public | BindingFlags.Instance)
        .Where(f => f.FieldType == typeof(bool))
        .ToDictionary(f => f.Name);

    private static readonly Dictionary<string, FieldInfo> IntFields = typeof(PlayerData)
        .GetFields(BindingFlags.Public | BindingFlags.Instance)
        .Where(f => f.FieldType == typeof(int) && CandidateIntFields.Contains(f.Name))
        .ToDictionary(f => f.Name);

    private readonly NetClient _netClient;
    private readonly EntityManager _entityManager;
    private readonly ServerSettings _serverSettings;
    private readonly Func<string> _username;

    private readonly SilkHearts _hearts;

    private readonly RoomItemSpawner _roomItems = new();

    private readonly AbilityScreen _screen = new();
    private readonly PinstressDuel _pinstress = new();
    private readonly WishCredit _wishes;
    private readonly CoreCredit _cores = new();

    private readonly BossNews _news = new();

    /// <summary>Where the boss lines are said, in turn with the other news.</summary>
    public History.ChatNews ChatNews { set => _news.Chat = value; }

    /// <summary>Told of each wish that is ended for this player.</summary>
    public System.Action<string> WishCredited { set => _wishes.Credited = value; }

    /// <summary>A reward that this player got from the mod, by ID: no gain of their own to tell of.</summary>
    public System.Action<string>? Granted { get; set; }

    /// <summary>The server's word that a boss fell in the room of this player, also one without a defeat flag.</summary>
    public event Action? DefeatedHere;

    /// <summary>Defeat flags of bosses whose room this player was in when they fell.</summary>
    private readonly HashSet<string> _witnessed = [];

    /// <summary>Defeat flags the server has sent its notice for.</summary>
    private readonly HashSet<string> _noticed = [];

    /// <summary>
    /// How long a reward of a boss that nobody said this player saw waits for the server's word about it, which may come
    /// after the flag: without the wait a player in the room could be taken for one elsewhere.
    /// </summary>
    private const float NoticeWaitSeconds = 3f;

    private float _nextPoll;
    private float _nextCatchup;

    private PlayerData? _baselinePlayerData;
    private int _baselineProfile;

    /// <summary>Last seen value of the candidate and defeat bool fields.</summary>
    private readonly Dictionary<string, bool> _boolBaseline = new();

    private readonly Dictionary<string, int> _intBaseline = new();
    private readonly HashSet<string> _toolBaseline = [];
    private readonly HashSet<string> _crestBaseline = [];
    private readonly Dictionary<string, int> _itemBaseline = new();

    private bool _inventoryBaselineReady;

    /// <summary>Recent personal grants (id, time), for the look-back of a defeat flag.</summary>
    private readonly List<(string Id, float Time)> _recentGrants = [];

    /// <summary>Open windows by defeat flag.</summary>
    private readonly Dictionary<string, Window> _windows = new();

    /// <summary>Rewards that arrived (or were found by the catch-up) and wait for the game to be ready.</summary>
    private readonly Queue<(string Flag, string Id, string Reason, string Player, float Since)> _pending = new();

    /// <summary>Story flags that the world has, from the server or from this client's own report.</summary>
    private readonly HashSet<string> _storyKnown = [];

    private float _nextStory;

    /// <summary>Whether the data of the game is that of the character of a session.</summary>
    public Func<bool> OwnCharacter { get; set; } = () => false;

    /// <summary>Whether the player is down in a boss fight.</summary>
    public Func<bool> IsDown { get; set; } = () => false;

    /// <summary>Reward ids that this manager applied itself, so the detection does not report them again.</summary>
    private readonly HashSet<string> _applied = [];

    private class Window {
        public float Opened;
        public float End;
        public readonly HashSet<string> Reported = [];
    }

    public BossRewardManager(
        NetClient netClient,
        EntityManager entityManager,
        ServerSettings serverSettings,
        Func<string> username
    ) {
        _hearts = new SilkHearts(flag => RewardWaitsAtHome(flag));
        _wishes = new WishCredit();
        _netClient = netClient;
        _entityManager = entityManager;
        _serverSettings = serverSettings;
        _username = username;
        _pinstress.Ended = () => _netClient.UpdateManager.AddBossReward(
            Server.Reward.ServerBossRewardManager.PinstressDuelFlag, []
        );
    }

    /// <summary>
    /// Whether the local player is in a boss fight: no reward screen then.
    /// </summary>
    public Func<bool> InBossFight {
        set => _screen.InBossFight = value;
    }

    /// <summary>
    /// Whether the reward of a defeat flag is still to come from a memory that the own save plays again.
    /// </summary>
    public Func<string, bool> RewardWaitsAtHome { get; set; } = _ => false;

    /// <summary>The mod changed the character: what it has now is no grant of this player's own fight.</summary>
    public void Rebaseline() => _baselinePlayerData = null;

    /// <summary>
    /// Start watching and applying.
    /// </summary>
    public void RegisterHooks() {
        _baselinePlayerData = null;
        _pending.Clear();
        _windows.Clear();
        _recentGrants.Clear();
        _applied.Clear();
        _witnessed.Clear();
        _noticed.Clear();
        _storyKnown.Clear();
        _news.Reset();
        _hearts.RegisterHooks();
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
    }

    /// <summary>
    /// Stop watching.
    /// </summary>
    public void DeregisterHooks() {
        _hearts.DeregisterHooks();
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
        _pending.Clear();
        _screen.Reset();
        BindSequence.Reset();
        _pinstress.Reset();
        _witnessed.Clear();
        _noticed.Clear();
        _news.Reset();
    }

    /// <summary>
    /// A reward packet from the server.
    /// </summary>
    public void OnBossReward(BossRewardData data) {
        if (data.Present) {
            _witnessed.Add(data.Flag);
        }

        if (data.Reason == BossRewardData.ReasonDefeat) {
            if (data.Present) DefeatedHere?.Invoke();

            _noticed.Add(data.Flag);
            _news.OnDefeat(data.Flag, data.Player, data.Present, data.Record);
            return;
        }

        // The world has it, so it is not reported from here
        if (StoryItems.IsStory(data.Flag)) _storyKnown.Add(data.Flag);

        if (!_serverSettings.ShareBossRewards && !StoryItems.AlwaysShared(data.Flag)) {
            return;
        }

        var reason = data.Reason == BossRewardData.ReasonCatchup ? "catchup" : "live";
        foreach (var id in data.Rewards) {
            _pending.Enqueue((data.Flag, id, reason, data.Player, Time.unscaledTime));
        }
    }

    private void OnUpdate() {
        if (Time.unscaledTime < _nextPoll) {
            return;
        }

        _nextPoll = Time.unscaledTime + PollInterval;

        try {
            BindSequence.Update();
            _screen.Update();
            _news.Update();
        } catch (Exception e) {
            Logger.Warn($"Bind sequence error: {e.Message}");
        }

        if (!_netClient.IsConnected || !IsGameReady(out var pd)) {
            return;
        }

        try {
            if (_baselinePlayerData != pd || _baselineProfile != pd.profileID) {
                ResetBaseline(pd);
            }

            _pinstress.Update(pd);
            _wishes.Update(pd);
            _cores.Update();
            ReportStory(pd);
            ApplyPending(pd);
            _roomItems.Poll(pd, IsSceneHost);

            if (_serverSettings.ShareBossRewards) {
                Detect(pd);
                Catchup(pd);
                CaravanSpool(pd);
            }
        } catch (Exception e) {
            Logger.Warn($"Boss reward manager error: {e.Message}");
        }
    }

    private static bool IsGameReady(out PlayerData pd) {
        pd = PlayerData.instance;
        var gm = global::GameManager.SilentInstance;
        return pd != null && gm != null && gm.GameState == GameState.PLAYING && HeroController.SilentInstance != null
               && pd.profileID > 0;
    }

    private static bool IsCandidateBool(string name) =>
        CandidatePrefixes.Any(name.StartsWith) && !ExcludedPrefixes.Any(name.StartsWith);

    private static bool IsDefeatFlag(string name) =>
        BoolFields.ContainsKey(name) && (name.StartsWith("defeated") || name.EndsWith("Defeated")
                                         || BossRewardTable.ByFlag.ContainsKey(name));

    private void ResetBaseline(PlayerData pd) {
        _baselinePlayerData = pd;
        _baselineProfile = pd.profileID;
        _boolBaseline.Clear();
        _intBaseline.Clear();
        _recentGrants.Clear();
        _windows.Clear();
        foreach (var (name, field) in BoolFields) {
            if (IsCandidateBool(name) || IsDefeatFlag(name)) {
                _boolBaseline[name] = (bool) field.GetValue(pd);
            }
        }

        foreach (var (name, field) in IntFields) {
            _intBaseline[name] = (int) field.GetValue(pd);
        }

        _inventoryBaselineReady = false;
    }

    private bool IsSceneHost => _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost;

    #region Detection (scene host)

    private void Detect(PlayerData pd) {
        var now = Time.unscaledTime;
        var newGrants = new List<string>();
        var newDefeats = new List<string>();

        foreach (var name in _boolBaseline.Keys.ToList()) {
            var value = (bool) BoolFields[name].GetValue(pd);
            if (value == _boolBaseline[name]) {
                continue;
            }

            _boolBaseline[name] = value;
            if (!value) {
                continue;
            }

            if (IsDefeatFlag(name)) {
                newDefeats.Add(name);
            }

            // A flag of the table can be its own reward (the tamed Giant Flea)
            if (IsCandidateBool(name) || BossRewardTable.TryGet(name, "pd:" + name, out _, out _)) {
                newGrants.Add("pd:" + name);
            }
        }

        foreach (var (name, field) in IntFields) {
            var value = (int) field.GetValue(pd);
            if (value > _intBaseline[name]) {
                newGrants.Add("pdint:" + name);
            }

            _intBaseline[name] = value;
        }

        // A save restore or the world overlay flips many flags at once; those are not boss deaths
        if (newDefeats.Count > 3) {
            newDefeats.Clear();
        }

        DetectInventory(newGrants);

        // Rewards this manager applied itself are not grants of this player's own boss fight
        newGrants.RemoveAll(id => _applied.Remove(id));

        foreach (var id in newGrants) {
            _recentGrants.Add((id, now));
        }

        _recentGrants.RemoveAll(g => now - g.Time > LookBackSeconds);

        if (!IsSceneHost) {
            return;
        }

        foreach (var flag in newDefeats) {
            var window = new Window { Opened = now, End = now + WindowSeconds };
            _windows[flag] = window;
            TestEventLog.Log("boss_reward_window", ("flag", flag), ("state", "open"));

            // The grant may have come before the defeat flag
            foreach (var (id, time) in _recentGrants.Where(g => g.Time < now).ToList()) {
                Report(flag, window, id);
            }
        }

        var hero = HeroController.SilentInstance;
        foreach (var (flag, window) in _windows.ToList()) {
            if (hero != null && hero.controlReqlinquished) {
                window.End = System.Math.Min(
                    System.Math.Max(window.End, now + RelinquishedExtendSeconds),
                    window.Opened + MaxWindowSeconds
                );
            }

            if (now > window.End) {
                _windows.Remove(flag);
                TestEventLog.Log("boss_reward_window", ("flag", flag), ("state", "closed"),
                    ("reported", window.Reported.ToList()));
                continue;
            }

            foreach (var id in newGrants) {
                Report(flag, window, id);
            }
        }
    }

    /// <summary>
    /// Report one grant that happened in the window of a defeat flag: share it if the table says so, otherwise only
    /// log it as a candidate.
    /// </summary>
    private void Report(string flag, Window window, string id) {
        if (!window.Reported.Add(id)) {
            return;
        }

        var known = BossRewardTable.TryGet(flag, id, out var boss, out var reward);
        var share = known && reward.Enabled && !id.StartsWith("pdint:");
        TestEventLog.Log(
            "boss_reward_candidate",
            ("flag", flag),
            ("reward", id),
            ("inTable", known),
            ("enabled", known && reward.Enabled),
            ("shared", share),
            ("scene", UnityEngine.SceneManagement.SceneManager.GetActiveScene().name),
            ("secondsAfterFlag", System.Math.Round(Time.unscaledTime - window.Opened, 1))
        );

        if (!share) {
            return;
        }

        _netClient.UpdateManager.AddBossReward(flag, [id]);
        TestEventLog.Log("boss_reward_sent", ("flag", flag), ("reward", id), ("boss", boss.Name));
    }

    private void DetectInventory(List<string> newGrants) {
        var tools = new HashSet<string>();
        var crests = new HashSet<string>();
        var items = new Dictionary<string, int>();
        try {
            foreach (var tool in ToolItemManager.GetAllTools()) {
                if (tool != null && tool.IsUnlocked) tools.Add(tool.name);
            }

            foreach (var crest in ToolItemManager.GetAllCrests()) {
                if (crest != null && crest.IsUnlocked) crests.Add(crest.name);
            }

            foreach (var item in CollectableItemManager.GetCollectedItems()) {
                if (item != null) items[item.name] = item.CollectedAmount;
            }
        } catch (Exception) {
            // Managers are not ready (scene transition)
            return;
        }

        if (_inventoryBaselineReady) {
            newGrants.AddRange(tools.Where(t => !_toolBaseline.Contains(t)).Select(t => "tool:" + t));
            newGrants.AddRange(crests.Where(c => !_crestBaseline.Contains(c)).Select(c => "crest:" + c));
            newGrants.AddRange(items
                               .Where(kv => !_itemBaseline.TryGetValue(kv.Key, out var old) || kv.Value > old)
                               .Select(kv => "item:" + kv.Key));
        }

        _toolBaseline.Clear();
        _toolBaseline.UnionWith(tools);
        _crestBaseline.Clear();
        _crestBaseline.UnionWith(crests);
        _itemBaseline.Clear();
        foreach (var kv in items) _itemBaseline[kv.Key] = kv.Value;
        _inventoryBaselineReady = true;
    }

    #endregion

    #region Applying (every client)

    /// <summary>
    /// Queue rewards for defeat flags that the player has but whose table rewards are missing (the boss was beaten
    /// before this player had it, e.g. in another save or while offline).
    /// </summary>
    private void Catchup(PlayerData pd) {
        if (Time.unscaledTime < _nextCatchup) {
            return;
        }

        _nextCatchup = Time.unscaledTime + CatchupInterval;

        // The flag may be set before the memory has given the ability: the player in it gets it from the game
        if (global::GameManager.instance != null && global::GameManager.instance.IsMemoryScene()) {
            return;
        }

        foreach (var (flag, boss) in BossRewardTable.ByFlag) {
            if (!BoolFields.TryGetValue(flag, out var flagField) || !(bool) flagField.GetValue(pd)) {
                continue;
            }

            // The NPC of the room still offers it
            if (BossDeath.BossStarterGuard.MayStillOffer(boss.Scene)) {
                continue;
            }

            foreach (var reward in boss.Rewards.Where(r => r.Enabled)) {
                if (reward.Id == SilkHearts.RewardId && (SilkHearts.MayStillTake() || RewardWaitsAtHome(flag))) {
                    continue;
                }

                var here = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                if (reward.Pickup && (here == boss.Scene || boss.OtherScenes.Contains(here))) {
                    continue;
                }

                if (!OwnsReward(pd, flag, reward.Id, out var supported) && supported &&
                    !_pending.Any(p => p.Id == reward.Id)) {
                    _pending.Enqueue((flag, reward.Id, "catchup", "table", Time.unscaledTime));
                }
            }
        }
    }

    /// <summary>
    /// Tell the server which story items this character has that the world does not know of yet: from a talk just now,
    /// or from before the world kept them.
    /// </summary>
    private void ReportStory(PlayerData pd) {
        if (Time.unscaledTime < _nextStory) return;
        _nextStory = Time.unscaledTime + CatchupInterval;

        // A memory lends things that are taken back, and another save than the character's says nothing about the world
        if (!OwnCharacter() || global::GameManager.instance.IsMemoryScene()) return;

        foreach (var (flag, story) in BossRewardTable.ByFlag) {
            if (!StoryItems.IsStory(flag) || _storyKnown.Contains(flag)) continue;

            var ids = story.Rewards.Where(r => r.Enabled).Select(r => r.Id).ToList();
            // Also one that was used up since: the flag of its NPC tells
            if (ids.Count == 0 || !ids.All(id => OwnsReward(pd, flag, id, out _))) continue;

            _storyKnown.Add(flag);
            foreach (var id in ids) {
                _netClient.UpdateManager.AddBossReward(flag, [id]);
                TestEventLog.Log("story_item_reported", ("flag", flag), ("reward", id));
            }
        }
    }

    /// <summary>
    /// Whether a story item or a quest reward may be written into the character now: not while down, not in a memory,
    /// not while a talk, a board or a cutscene has the control, and not in the room where the game still hands it out.
    /// </summary>
    private bool MayTake(PlayerData pd, string flag, string id) {
        if (!StoryItems.AlwaysShared(flag)) return true;

        var hero = HeroController.SilentInstance;
        if (!OwnCharacter() || IsDown() || global::GameManager.instance.IsMemoryScene() || hero == null ||
            hero.controlReqlinquished && !pd.atBench) {
            return false;
        }

        if (!flag.StartsWith(QuestTable.RewardFlagPrefix, StringComparison.Ordinal) ||
            !QuestTable.ByName.TryGetValue(flag.Substring(QuestTable.RewardFlagPrefix.Length), out var quest)) {
            return true;
        }

        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        // A piece picked up in this room is not in the scene data yet, so the count would be one short
        if (id == SpoolPiece.RewardId && SpoolPiece.Scenes.Contains(scene)) return false;

        var reward = quest.Rewards.FirstOrDefault(r => r.Id == id);
        return reward == null || reward.WaitScene != scene;
    }

    private void ApplyPending(PlayerData pd) {
        for (var left = _pending.Count; left > 0; left--) {
            var entry0 = _pending.Dequeue();
            var (flag, id, reason, player, since) = entry0;
            var present = _witnessed.Contains(flag);
            if (!present && !_noticed.Contains(flag) && Time.unscaledTime - since < NoticeWaitSeconds) {
                _pending.Enqueue(entry0);
                continue;
            }

            if (!MayTake(pd, flag, id)) {
                _pending.Enqueue(entry0);
                continue;
            }

            if (!OwnsReward(pd, flag, id, out var supported)) {
                if (!supported) {
                    TestEventLog.Log("boss_reward_unsupported", ("flag", flag), ("reward", id));
                    continue;
                }

                var ok = Grant(pd, id, present);
                if (ok) {
                    _applied.Add(id);
                    Granted?.Invoke(id);
                    var ownedFlag = OwnedFlagOf(flag, id);
                    if (BoolFields.ContainsKey(ownedFlag)) {
                        pd.SetBool(ownedFlag, true);
                        _boolBaseline[ownedFlag] = true;
                    }

                    if (_boolBaseline.ContainsKey(id.Substring(3))) {
                        _boolBaseline[id.Substring(3)] = true;
                    }

                    // Somebody who was not there gets no screen that takes over, only the message
                    if (present) {
                        _screen.OnGranted(id);
                    }

                    _news.OnReceived(flag, id);
                }

                TestEventLog.Log(
                    "boss_reward_granted",
                    ("flag", flag), ("reward", id), ("player", player), ("reason", reason), ("applied", ok),
                    ("present", present)
                );
            } else {
                TestEventLog.Log(
                    "boss_reward_granted",
                    ("flag", flag), ("reward", id), ("player", player), ("reason", reason), ("applied", false),
                    ("alreadyOwned", true)
                );
            }
        }
    }

    /// <summary>
    /// Whether the player has the reward now or received it before (<c>ownedFlag</c> of the table entry, for items that
    /// can be used up).
    /// </summary>
    private bool OwnsReward(PlayerData pd, string flag, string id, out bool supported) {
        if (HasReward(pd, id, out supported)) {
            return true;
        }

        return IsTrueField(pd, OwnedFlagOf(flag, id)) || IsTrueField(pd, UsedFlagOf(flag, id));
    }

    private static bool IsTrueField(PlayerData pd, string name) =>
        BoolFields.TryGetValue(name, out var field) && (bool) field.GetValue(pd);

    /// <summary>The flag of the game that says the reward was handed over, empty if there is none.</summary>
    private static string UsedFlagOf(string flag, string id) =>
        flag.StartsWith(QuestTable.RewardFlagPrefix, StringComparison.Ordinal) &&
        QuestTable.ByName.TryGetValue(flag.Substring(QuestTable.RewardFlagPrefix.Length), out var quest)
            ? quest.Rewards.FirstOrDefault(r => r.Id == id)?.UsedFlag ?? ""
            : "";

    /// <summary>
    /// The flea caravan is the world's. One that left the Blasted Steps arena for Fleatopia takes its leader's gift
    /// there, a spool piece, with it for a character that never met him: he gets it where he is.
    /// </summary>
    private void CaravanSpool(PlayerData pd) {
        if (pd.CaravanTroupeLocation != GlobalEnums.CaravanTroupeLocations.Aqueduct || pd.MetCaravanTroupeLeaderJudge) {
            return;
        }

        var hero = HeroController.SilentInstance;
        if (!OwnCharacter() || IsDown() || global::GameManager.instance.IsMemoryScene() || hero == null ||
            hero.controlReqlinquished && !pd.atBench) {
            return;
        }

        SpoolPiece.Give(pd);
        pd.MetCaravanTroupeLeaderJudge = true;
        _news.OnReceived("caravan", SpoolPiece.RewardId);
        TestEventLog.Log("caravan_spool_granted");
    }

    /// <summary>The flag that stays once the player received the reward, empty if there is none.</summary>
    private static string OwnedFlagOf(string flag, string id) {
        if (flag.StartsWith(QuestTable.RewardFlagPrefix, StringComparison.Ordinal)) {
            return QuestTable.ByName.TryGetValue(flag.Substring(QuestTable.RewardFlagPrefix.Length), out var quest)
                ? quest.Rewards.FirstOrDefault(r => r.Id == id)?.OwnedFlag ?? ""
                : "";
        }

        return BossRewardTable.TryGet(flag, id, out _, out var reward) ? reward.OwnedFlag : "";
    }

    /// <summary>
    /// Whether the player has the reward. <paramref name="supported"/> is false for ids that cannot be granted.
    /// </summary>
    private bool HasReward(PlayerData pd, string id, out bool supported) {
        supported = true;
        var split = id.IndexOf(':');
        var kind = split < 0 ? id : id.Substring(0, split);
        var name = split < 0 ? "" : id.Substring(split + 1);
        try {
            switch (kind) {
                case "pd":
                    if (!BoolFields.TryGetValue(name, out var field)) {
                        supported = false;
                        return false;
                    }

                    return (bool) field.GetValue(pd);
                case "tool":
                    var tool = ToolItemManager.GetToolByName(name);
                    supported = tool != null;
                    return tool != null && tool.IsUnlocked;
                case "crest":
                    var crest = ToolItemManager.GetCrestByName(name);
                    supported = crest != null;
                    return crest != null && crest.IsUnlocked;
                case "item":
                    var item = CollectableItemManager.GetItemByName(name);
                    supported = item != null;
                    // A memento that lies on the desk was received too
                    return item != null && (item.CollectedAmount > 0 ||
                                            item is CollectableItemMemento &&
                                            pd.MementosDeposited.GetData(name).IsDeposited);
                case "pdint" when id == SilkHearts.RewardId:
                    return _hearts.HasAll(pd);
                case "spool" when id == SpoolPiece.RewardId:
                    return SpoolPiece.Has(pd);
                default:
                    supported = false;
                    return false;
            }
        } catch (Exception) {
            supported = false;
            return false;
        }
    }

    /// <summary>
    /// The player is moved out of a memory that gives the reward of a boss: give what is missing into her own data.
    /// Called when the own world is already written back, so the defeat flag is that of her own save. Returns the
    /// granted reward ids, null if not all rewards are there afterwards.
    /// </summary>
    public List<string>? GrantMemoryRewards(string memory) {
        var pd = PlayerData.instance;
        var flag = SilkHearts.OfMemory(memory)?.Flag ?? memory switch {
            "Memory_Needolin" => "spinnerDefeated",
            "Memory_First_Sinner" => "defeatedFirstWeaver",
            _ => null
        };
        if (pd == null || flag == null || !pd.GetBool(flag) || !BossRewardTable.ByFlag.TryGetValue(flag, out var boss)) {
            return null;
        }

        var granted = new List<string>();
        foreach (var reward in boss.Rewards.Where(r => r.Enabled)) {
            if (OwnsReward(pd, flag, reward.Id, out var supported) || !supported) continue;
            if (!Grant(pd, reward.Id, false)) return null;

            granted.Add(reward.Id);
        }

        return granted;
    }

    /// <summary>
    /// Give the reward through the game's own API. A player who was in the room sees what the game shows for it;
    /// anybody else gets it silently (no popup, tool tutorial or hero reaction), the chat message says it.
    /// </summary>
    private bool Grant(PlayerData pd, string id, bool present) {
        var split = id.IndexOf(':');
        var kind = id.Substring(0, split);
        var name = id.Substring(split + 1);
        try {
            switch (kind) {
                case "pd":
                    pd.SetBool(name, true);
                    pd.InvPaneHasNew = true;
                    // As her lesson does: the needle's page shows that something is new
                    if (name == nameof(PlayerData.hasChargeSlash)) pd.InvNailHasNew = true;
                    return true;
                case "tool":
                    var tool = ToolItemManager.GetToolByName(name);
                    if (present) tool.Get();
                    else tool.Unlock(null, ToolItem.PopupFlags.None);

                    return true;
                case "crest":
                    ToolItemManager.GetCrestByName(name).Unlock();
                    return true;
                case "item":
                    CollectableItemManager.GetItemByName(name).Get(present);
                    return true;
                case "pdint" when id == SilkHearts.RewardId:
                    return _hearts.Grant();
                case "spool" when id == SpoolPiece.RewardId:
                    SpoolPiece.Give(pd);
                    return true;
            }
        } catch (Exception e) {
            Logger.Warn($"Could not grant boss reward {id}: {e.Message}");
        }

        return false;
    }

    #endregion
}
