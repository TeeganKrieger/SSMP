// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-11-15 to 2026-11-19: Added JSON, set and scene item sync with throttled checks; removed HK boss door data
// 2026-12-19: Join overwrite replaced by host world overlay; world/personal split; fast travel union; test logs
// 2026-12-20: Semi-persistent items and shared bench-rest reset; safe respawn at join
// 2026-12-21 to 2026-12-22: Live room display replaces SaveChanges; fixed item scans, undone payments, errors
// 2026-12-23: Items keyed as the game saves them; late room parts watched; boss presence and Act 3 notice
// 2026-12-24: Server-world characters: unknown values reset, gap check, save import into single player
// 2026-12-24: Shared quest values, memory exit and early heart boss wins; enum and Bell Beast place fixes
// 2026-12-25: A hunter of a Manhunt match sends no world values
// 2026-12-27: The carried flea is reported by the killer first
// 2026-12-25: Flea caravan, Ballow move and Bay delivery values kept when a world does not have them yet
// 2026-12-25: Nothing is sent while spectating, and what the server sends then is noted
// 2026-12-27: Joining an older world does not take a character's rescued fleas away
// 2026-12-27: /door and /flags for admins

using System;
using System.Collections;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Collection;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Room;
using SSMP.Game.Client.World;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using TeamCherry.SharedUtils;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using MapZone = GlobalEnums.MapZone;
using Object = UnityEngine.Object;

// ReSharper disable AssignNullToNotNullAttribute
#pragma warning disable CS8620 // Argument cannot be used for parameter due to differences in the nullability of
// reference types.
#pragma warning disable CS8602 // Dereference of a possibly null reference.
#pragma warning disable CS8604 // Possible null reference argument.
#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.

namespace SSMP.Game.Client.Save;

/// <summary>
/// Class that manages save data synchronisation.
/// </summary>
internal partial class SaveManager {
    /// <summary>
    /// The save data instance that contains mappings for what to sync and their indices.
    /// </summary>
    private static SaveDataMapping SaveDataMapping => SaveDataMapping.Instance;

    /// <summary>
    /// The interval in seconds at which the PlayerData is checked for changes.
    /// </summary>
    private const float PlayerDataCheckInterval = 0.1f;

    /// <summary>
    /// The fields of PlayerData by name, because looking up a field by name scans all fields of the class.
    /// </summary>
    private static readonly Dictionary<string, FieldInfo> PlayerDataFields =
        typeof(PlayerData).GetFields().ToDictionary(field => field.Name);

    /// <summary>
    /// The net client instance to send save updates.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The entity manager to check whether we are scene host.
    /// </summary>
    private readonly EntityManager _entityManager;

    /// <summary>
    /// Shows received world changes on the objects of the current room.
    /// </summary>
    private readonly RoomLiveState _room = new();

    /// <summary>The world of the session went into Act 3 while this player was in it.</summary>
    public System.Action? ActThreeArrived;

    /// <summary>
    /// Whether the player is hosting the server, which means that player specific save data is not networked
    /// to the server.
    /// </summary>
    public bool IsHostingServer { get; set; }

    /// <summary>Whether the opening of Act 3 is this player's own to see, so that others' wake-ups are not.</summary>
    public System.Func<bool>? OwnOpeningRuns;

    /// <summary>Whether this player is down: nothing is written into the player data then.</summary>
    public System.Func<bool> IsDown = () => false;

    /// <summary>
    /// List of data classes for each FSM that has a persistent int/bool or geo rock attached to it.
    /// </summary>
    private readonly List<PersistentFsmData> _persistentFsmData;

    /// <summary>
    /// Dictionary of hash codes for list variables in the PlayerData for comparing changes against.
    /// </summary>
    private readonly Dictionary<string?, int> _listHashes;

    /// <summary>
    /// Dictionary of the last JSON values of the <see cref="JsonFields"/> for comparing changes against.
    /// </summary>
    private readonly Dictionary<string, string> _jsonValues;

    /// <summary>
    /// The unscaled time at which the <see cref="JsonFields"/> should next be checked for changes.
    /// </summary>
    private float _nextJsonCheckTime;

    /// <summary>
    /// The minimum unscaled time in seconds between two save updates for the same float field. Some floats are timers
    /// that change every frame and would otherwise be sent at every check.
    /// </summary>
    private const float FloatSendInterval = 1f;

    /// <summary>
    /// Seconds after the scene role was determined during which persistent value changes count as the scene loading
    /// its saved state.
    /// </summary>
    private const float PersistentLoadWindowSeconds = 1.5f;

    /// <summary>
    /// Unscaled time until which persistent value changes count as loading, or negative if the window has not
    /// started yet in the current scene.
    /// </summary>
    private float _persistentLoadWindowEnd = -1f;

    /// <summary>
    /// The last encoded value per save data index that the server has (received from it or sent to it).
    /// </summary>
    private readonly Dictionary<ushort, byte[]> _knownServerValues = new();

    /// <summary>
    /// The unscaled time at which each float field may next be sent as a save update.
    /// </summary>
    private readonly Dictionary<string, float> _nextFloatSendTimes = new();

    /// <summary>
    /// PlayerData fields of game types (inventory, tools, crests, quests, etc.) that are synced as UTF-8 JSON in a
    /// byte array, since the server cannot reference these types. They are the fields with "System.Byte[]" as
    /// variable type in the save data, whose actual type is not a byte array.
    /// </summary>
    private static readonly Dictionary<string, FieldInfo> JsonFields = typeof(PlayerData)
        .GetFields()
        .Where(field => field.FieldType != typeof(byte[]) &&
                        SaveDataMapping.PlayerDataVarProperties.TryGetValue(field.Name, out var varProps) &&
                        varProps.Sync &&
                        varProps.VarType == "System.Byte[]"
        )
        .ToDictionary(field => field.Name);

    /// <summary>
    /// List of FieldInfo for fields in PlayerData that are simple values that should be synced. Used for looping
    /// over to check for changes and network those changes.
    /// </summary>
    private readonly List<FieldInfo> _playerDataSimpleSyncFields;

    /// <summary>
    /// Dictionary of variable names mapped to FieldInfo for fields in PlayerData that are compound values that should
    /// be synced. Used for resetting the instance of PlayerData for last values and checking for updates to compound
    /// values.
    /// </summary>
    private readonly List<FieldInfo> _playerDataCompoundSyncFields;

    /// <summary>
    /// PlayerData instance that contains the last values of the currently used PlayerData for comparison checking.
    /// </summary>
    private PlayerData? _lastPlayerData;

    /// <summary>
    /// The unscaled time at which the PlayerData should next be checked for changes.
    /// </summary>
    private float _nextPlayerDataCheckTime;

    /// <summary>
    /// List of HashSet variables in PlayerData.
    /// </summary>
    private static readonly List<string> HashSetVariables = [
        "scenesEncounteredBench",
        "scenesEncounteredCocoon",
        "scenesMapped",
        "scenesVisited"
    ];


    public SaveManager(NetClient netClient, EntityManager entityManager) {
        _netClient = netClient;
        _entityManager = entityManager;

        _persistentFsmData = [];
        _listHashes = new Dictionary<string?, int>();
        _jsonValues = new Dictionary<string, string>();
        _playerDataSimpleSyncFields = [];
        _playerDataCompoundSyncFields = [];
    }

    /// <summary>
    /// Initializes the save manager by loading the save data json.
    /// </summary>
    public void Initialize() {
        _netClient.ConnectEvent += OnConnect;

        LogClassTable();

        foreach (var field in typeof(PlayerData).GetFields()) {
            var fieldName = field.Name;

            if (!SaveDataMapping.PlayerDataVarProperties.TryGetValue(fieldName, out var varProps)
                || !varProps.Sync
                || JsonFields.ContainsKey(fieldName)
               ) {
                continue;
            }

            var compoundField = SaveDataMapping.StringListVariables.Contains(fieldName) ||
                                SaveDataMapping.VectorListVariables.Contains(fieldName) ||
                                SaveDataMapping.IntListVariables.Contains(fieldName) ||
                                HashSetVariables.Contains(fieldName);

            if (compoundField) {
                _playerDataCompoundSyncFields.Add(field);
            } else {
                _playerDataSimpleSyncFields.Add(field);
            }
        }
    }

    /// <summary>
    /// Log the test event <c>save_class_table</c>: how many save values are world, personal or unclassified, and
    /// which PlayerData fields of the game are missing from the mapping.
    /// </summary>
    private static void LogClassTable() {
        var missing = PlayerDataFields.Keys
                                      .Where(name => !SaveDataMapping.PlayerDataVarProperties.ContainsKey(name))
                                      .ToList();
        SaveDataMapping.LogClassTable(
            "client",
            ("missingFromGame", missing.Count),
            ("missing", missing.Take(10).ToList())
        );
    }

    /// <summary>
    /// Register the relevant hooks for save-related operations.
    /// </summary>
    public void RegisterHooks() {
        _knownServerValues.Clear();
        _sessionEnded = false;
        _sentPresence = -1;
        RegisterSaveHooks();
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnSceneChanged;
        SSMP.Util.SceneEvents.SceneLoaded += OnSceneLoaded;
        RegisterSemiResetHooks();

        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdatePlayerDataChecks;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdatePersistents;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdateJsonFields;
    }

    /// <summary>
    /// Deregister the relevant hooks for save-related operations.
    /// </summary>
    public void DeregisterHooks() {
        EndSession("disconnect");
        // The save hook stays: the game may still write a save on the way to the menu. RegisterSaveHooks replaces it on
        // the next connect.

        _joinPending = false;
        _overlayFirstScenePending = false;
        BossPresence.Clear();

        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnSceneChanged;
        SSMP.Util.SceneEvents.SceneLoaded -= OnSceneLoaded;
        DeregisterSemiResetHooks();

        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdatePlayerDataChecks;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdatePersistents;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdateJsonFields;
    }

    /// <summary>
    /// Callback method for when the player connects to a server, so we can reset the player data.
    /// </summary>
    /// <param name="serverInfo">The server info received from the server.</param>
    private void OnConnect(ServerInfo serverInfo) {
        if (serverInfo.FullSynchronisation) {
            ResetLastPlayerData();
            _jsonValues.Clear();
        }
    }

    /// <summary>
    /// Resets the PlayerData instance that stores the last values of all synchronised fields.
    /// </summary>
    private void ResetLastPlayerData() {
        var pd = PlayerData.instance;

        _lastPlayerData = new PlayerData();

        foreach (var field in _playerDataSimpleSyncFields) {
            var value = field.GetValue(pd);
            field.SetValue(_lastPlayerData, value);
        }

        foreach (var field in _playerDataCompoundSyncFields) {
            var value = field.GetValue(pd);
            // Unset compound fields (e.g. on a fresh PlayerData) stay unset
            field.SetValue(_lastPlayerData, value == null ? null : GetCompoundCopy(value));
        }
    }

    /// <summary>
    /// Called every unity update. Checks the PlayerData for changes at a fixed interval, because reading the synced
    /// fields boxes every value and timers in the PlayerData would otherwise send a save update every frame.
    /// </summary>
    private void OnUpdatePlayerDataChecks() {
        if (Time.unscaledTime < _nextPlayerDataCheckTime) {
            return;
        }

        _nextPlayerDataCheckTime = Time.unscaledTime + PlayerDataCheckInterval;

        if (_joinPending || Spectate.WorldSpectator.IsSpectating) {
            return;
        }

        if (!_sessionEnded && HoldsLoadedCharacter && PlayerData.instance is { } playerData) {
            _memoryLeave.Note(playerData);
            UpdateMemory(playerData);
            RecordHeartBossWin(playerData);
        }

        OnUpdatePlayerData();
        ApplyWaitingBeast();
        OnUpdateCompounds();
        SendHostPresence();
    }

    private readonly MemoryLeave _memoryLeave = new();

    private readonly BeastPlace _beastPlace = new();

    private float _nextWinCheck;

    /// <summary>A heart boss is stored as beaten when it dies, see <see cref="HeartBossWin"/>.</summary>
    private void RecordHeartBossWin(PlayerData pd) {
        if (Time.unscaledTime < _nextWinCheck) return;

        _nextWinCheck = Time.unscaledTime + 0.5f;
        var scene = SceneUtil.GetCurrentSceneName();
        // Nothing is written into a player who lies down
        if (HeartBossWin.Missing(pd, scene) is not { } flag || BossDeath.BossDeathManager.IsHolding ||
            !HeartBossWin.RoomShows(scene)) return;

        HeartBossWin.Record(pd, flag);
        TestEventLog.Log("boss_win_recorded", ("flag", flag), ("scene", scene));
    }

    /// <summary>
    /// What a running memory needs: the save that makes the player wake in it again, and the late defeat flag kept out
    /// of the way (see <see cref="MemoryLeave"/>). Before the changes of the player data are looked at, so that taking
    /// the flag out is never sent as a change.
    /// </summary>
    private void UpdateMemory(PlayerData pd) {
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        if (_memoryLeave.HoldLateFlag(pd, scene)) {
            _lastPlayerData?.SetBool(MemoryLeave.LateFlag, false);
            TestEventLog.Log("memory_flag_held", ("flag", MemoryLeave.LateFlag), ("memory", pd.respawnScene));
        } else if (_memoryLeave.ReleaseLateFlag(pd, scene)) {
            _lastPlayerData?.SetBool(MemoryLeave.LateFlag, true);
            TestEventLog.Log("memory_flag_released", ("flag", MemoryLeave.LateFlag), ("scene", scene));
        }

        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        var playing = gameManager != null && hero != null && !gameManager.IsInSceneTransition &&
                      hero.acceptingInput && !hero.controlReqlinquished;
        if (!_memoryLeave.EntrySaveDue(pd, scene, playing)) return;

        try {
            gameManager!.SaveGame(_ => { });
            TestEventLog.Log("memory_entry_saved", ("memory", scene), ("marker", pd.respawnMarkerName));
        } catch (Exception e) {
            Logger.Error($"Could not save on entering a memory:\n{e}");
        }
    }

    private static bool IsRiding(PlayerData pd) => pd.travelling || pd.IsTeleporting;

    /// <summary>Apply the place of the Bell Beast that another player set during the own ride.</summary>
    private void ApplyWaitingBeast() {
        var pd = PlayerData.instance;
        if (pd == null || _joinPending || _beastPlace.Take(IsRiding(pd)) is not { } value ||
            !SaveDataMapping.PlayerDataIndices.TryGetValue(BeastPlace.Field, out var index)) return;

        UpdateSaveWithData(index, value, true);
    }

    /// <summary>
    /// Gives what is missing of the boss rewards of a memory and returns their ids, null if not all are there.
    /// </summary>
    public Func<string, List<string>?>? GrantMemoryRewards { get; set; }

    /// <summary>Whether the reward of this defeat flag is still to come from a memory of the own save.</summary>
    public bool RewardWaitsAtHome(string flag) =>
        PlayerData.instance is { } playerData && _memoryLeave.RewardWaitsAtHome(playerData, flag);

    /// <summary>
    /// The session ends and the player goes to the menu: if she is in a memory that may be left for good, her save must
    /// not wake her there. Logs <c>memory_left</c>, or <c>memory_kept</c> for a memory that loading plays again.
    /// </summary>
    private void LeaveMemory(PlayerData playerData, string reason) {
        try {
            var (memory, moved) = _memoryLeave.Leave(
                playerData, UnityEngine.SceneManagement.SceneManager.GetActiveScene().name, GrantMemoryRewards,
                out var granted
            );
            if (memory == null) return;

            TestEventLog.Log(
                moved ? "memory_left" : "memory_kept", ("reason", reason), ("memory", memory),
                ("scene", playerData.respawnScene), ("marker", playerData.respawnMarkerName),
                ("mapZone", playerData.mapZone.ToString()), ("granted", string.Join(",", granted))
            );
        } catch (Exception e) {
            Logger.Error($"Could not move the respawn point out of the memory:\n{e}");
        }
    }

    /// <summary>The values of <see cref="BossPresence.Fields"/> that were sent last, -1 for none.</summary>
    private int _sentPresence = -1;

    /// <summary>Who hosts tells the others what of the own save decides whether a boss is there.</summary>
    private void SendHostPresence() {
        var pd = PlayerData.instance;
        var gm = global::GameManager.instance;
        if (!IsHostingServer || !_netClient.IsConnected || !gm || gm.GameState == GameState.MAIN_MENU ||
            pd is not { profileID: > 0 }) return;

        var mask = BossPresence.MaskOf(pd);
        if (mask == _sentPresence) return;

        _sentPresence = mask;
        _netClient.UpdateManager.SetSaveUpdate(SaveUpdate.HostPresenceIndex, BossPresence.Encode(mask));
        TestEventLog.Log("boss_presence_sent", ("mask", mask));
    }

    /// <summary>
    /// Check for changes in the PlayerData instance.
    /// </summary>
    private void OnUpdatePlayerData() {
        var pd = PlayerData.instance;
        if (_lastPlayerData == null) {
            return;
        }

        var gm = global::GameManager.instance;
        if (!gm) {
            return;
        }

        if (gm.GameState == GameState.MAIN_MENU || _joinPending) {
            return;
        }

        // Only the player who has the last talk ends the attack in their save. The win is shared, so it is over for all
        if (_netClient.IsConnected && pd.defeatedBayTownAssault && pd.BayTownAssaultIsActive) {
            pd.BayTownAssaultIsActive = false;
        }

        foreach (var field in _playerDataSimpleSyncFields) {
            var currentValue = field.GetValue(pd);
            var lastValue = field.GetValue(_lastPlayerData);

            if (Equals(currentValue, lastValue)) {
                continue;
            }

            // Throttle floats by leaving the last value stale, so the latest value is sent once the interval passed
            if (field.FieldType == typeof(float)) {
                if (_nextFloatSendTimes.TryGetValue(field.Name, out var nextSendTime)
                    && Time.unscaledTime < nextSendTime) {
                    continue;
                }

                _nextFloatSendTimes[field.Name] = Time.unscaledTime + FloatSendInterval;
            }

            Logger.Debug($"PlayerData value changed from: {lastValue} to {currentValue}");

            field.SetValue(_lastPlayerData, currentValue);

            if (field.FieldType == typeof(int)) {
                CheckSendSaveUpdate(
                    field.Name,
                    currentValue,
                    () => EncodeSaveDataValue(field.Name, currentValue),
                    () => {
                        var delta = (int) currentValue - (int) lastValue;
                        return EncodeSaveDataValue(field.Name, delta);
                    }
                );
            } else {
                CheckSendSaveUpdate(field.Name, currentValue, () => EncodeSaveDataValue(field.Name, currentValue));
            }
        }
    }

    /// <summary>
    /// Callback method for when the scene changes. Used to check for GeoRock, PersistentInt and PersistentBool
    /// instances in the scene.
    /// </summary>
    /// <param name="oldScene">The old scene.</param>
    /// <param name="newScene">The new scene.</param>
    private void OnSceneChanged(Scene oldScene, Scene newScene) {
        _persistentFsmData.Clear();
        _persistentLoadWindowEnd = -1f;
        _room.OnSceneChanged();

        // A room part that is loaded beside the room may be there already
        WatchItems(scene => scene == newScene || IsRoomPart(scene, newScene));

        if (_overlayFirstScenePending && !IsMenuScene(newScene.name)) {
            // Starting a new game resets the PlayerData and SceneData that were overlaid when the slot was loaded, and
            // scene items read their saved state around now, so the host's world is applied again
            _overlayFirstScenePending = false;
            ApplyHostWorld("first_scene");
            ResetLastPlayerData();
            _jsonValues.Clear();
            _joinPending = false;

            // Loading a save puts the hero on its respawn bench, whose FSM resets the semi-persistent items just like a
            // rest does. Joining is not a rest, so that reset must not be shared with everyone
            _respawnResetArmedAt = Time.unscaledTime;
            _respawnHeroFreeSince = -1f;
            _respawnResetReason = "join";
        }
    }

    /// <summary>A room part that comes later (a boss scene) has items of the room too.</summary>
    private void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
        var room = SceneManager.GetActiveScene();
        if (mode != LoadSceneMode.Additive || !IsRoomPart(scene, room)) return;

        var before = _persistentFsmData.Count;
        WatchItems(loaded => loaded == scene);
        if (_persistentFsmData.Count > before) {
            TestEventLog.Log(
                "save_room_part_watched", ("scene", scene.name), ("items", _persistentFsmData.Count - before)
            );
        }
    }

    private static bool IsRoomPart(Scene scene, Scene room) => scene != room && scene.name != room.name &&
        global::GameManager.GetBaseSceneName(scene.name) == room.name;

    /// <summary>Watch the persistent items of the scenes that are asked for.</summary>
    private void WatchItems(Func<Scene, bool> watched) {
        // Also the inactive objects: some only become active in their first frames (e.g. everything under the
        // 'Black Thread States' of a scene), and would never be watched
        foreach (var geoRock in Object.FindObjectsByType<GeoRock>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            var geoRockObject = geoRock.gameObject;

            if (!watched(geoRockObject.scene)) {
                continue;
            }

            var persistentItemData = SceneItemKeys.Of(geoRock);

            Logger.Debug($"Found Geo Rock in scene: {persistentItemData}");

            var fsm = geoRock.GetComponent<PlayMakerFSM>();
            if (!fsm) {
                Logger.Debug("  Could not find FSM belonging to Geo Rock object, skipping");
                continue;
            }

            var persistentFsmData = new PersistentFsmData {
                PersistentItemKey = persistentItemData,
                Owner = fsm,
                GetCurrentInt = () => fsm.FsmVariables.GetFsmInt("Hits").Value,
                SetCurrentInt = value => fsm.FsmVariables.GetFsmInt("Hits").Value = value,
                LastIntValue = fsm.FsmVariables.GetFsmInt("Hits").Value
            };

            _persistentFsmData.Add(persistentFsmData);
        }

        foreach (var persistentBoolItem in Object.FindObjectsByType<PersistentBoolItem>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            var itemObject = persistentBoolItem.gameObject;

            if (!watched(itemObject.scene)) {
                continue;
            }

            var persistentItemData = SceneItemKeys.Of(persistentBoolItem);

            Logger.Debug($"Found persistent bool in scene: {persistentItemData}");
            NoteSemiPersistent(persistentItemData, persistentBoolItem.GetIsSemiPersistent(), true);

            Func<bool>? getCurrentBoolFunc = null;
            Action<bool>? setCurrentBoolAction = null;

            var fsm = FSMUtility.FindFSMWithPersistentBool(itemObject.GetComponents<PlayMakerFSM>());
            if (fsm) {
                // Look the variable up each time: an FSM that was not awake yet can replace its variables
                getCurrentBoolFunc = () => fsm.FsmVariables.GetFsmBool("Activated").Value;
                setCurrentBoolAction = value => fsm.FsmVariables.GetFsmBool("Activated").Value = value;
            }

            var vinePlatform = itemObject.GetComponent<VinePlatform>();
            if (vinePlatform) {
                getCurrentBoolFunc = () => vinePlatform.activated;
                setCurrentBoolAction = value => vinePlatform.activated = value;
            }

            var breakable = itemObject.GetComponent<Breakable>();
            if (breakable) {
                getCurrentBoolFunc = () => breakable.isBroken;
                setCurrentBoolAction = value => breakable.isBroken = value;
            }

            var dreamPlant = itemObject.GetComponent<DreamPlant>();
            if (dreamPlant) {
                getCurrentBoolFunc = () => dreamPlant.completed;
                setCurrentBoolAction = value => dreamPlant.completed = value;
            }

            var dreamPlantOrb = itemObject.GetComponent<DreamPlantOrb>();
            if (dreamPlantOrb) {
                getCurrentBoolFunc = () => dreamPlantOrb.pickedUp;
                setCurrentBoolAction = value => dreamPlantOrb.pickedUp = value;
            }

            // Items without any of the above, such as collectable pickups,
            // handle their state through the item itself
            getCurrentBoolFunc ??= Tolerant(persistentBoolItem.GetCurrentValue, persistentItemData);
            setCurrentBoolAction ??= persistentBoolItem.SetValueOverride;

            var persistentFsmData = new PersistentFsmData {
                PersistentItemKey = persistentItemData,
                Owner = persistentBoolItem,
                GetCurrentBool = getCurrentBoolFunc,
                SetCurrentBool = setCurrentBoolAction,
                LastBoolValue = getCurrentBoolFunc.Invoke(),
                EntryValue = StoredValue(persistentItemData, false)
            };

            _persistentFsmData.Add(persistentFsmData);
        }

        foreach (var persistentIntItem in Object.FindObjectsByType<PersistentIntItem>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            var itemObject = persistentIntItem.gameObject;

            if (!watched(itemObject.scene)) {
                continue;
            }

            var persistentItemData = SceneItemKeys.Of(persistentIntItem);

            Logger.Debug($"Found persistent int in scene: {persistentItemData}");
            NoteSemiPersistent(persistentItemData, persistentIntItem.GetIsSemiPersistent(), false);

            var fsm = FSMUtility.FindFSMWithPersistentBool(itemObject.GetComponents<PlayMakerFSM>());

            // Items of scripts (lifts, sliding platforms, sequences) report their value through the item itself. It
            // is not overridden on receive, which would freeze it; the script is told the value instead
            var getCurrentIntFunc = Tolerant(persistentIntItem.GetCurrentValue, persistentItemData);
            Action<int> setCurrentIntAction = _ => { };
            if (fsm) {
                getCurrentIntFunc = () => fsm.FsmVariables.GetFsmInt("Value").Value;
                setCurrentIntAction = value => fsm.FsmVariables.GetFsmInt("Value").Value = value;
            }

            var persistentFsmData = new PersistentFsmData {
                PersistentItemKey = persistentItemData,
                Owner = persistentIntItem,
                GetCurrentInt = getCurrentIntFunc,
                SetCurrentInt = setCurrentIntAction,
                IsScriptInt = !fsm,
                LastIntValue = getCurrentIntFunc.Invoke(),
                EntryValue = StoredValue(persistentItemData, true)
            };

            _persistentFsmData.Add(persistentFsmData);
        }
    }

    /// <summary>
    /// Reading an item through itself can throw when its FSM has no such variable (yet). That must not end the scan of
    /// the scene, nor repeat every frame: the last value stands in and the item is read again a second later.
    /// </summary>
    private static Func<T> Tolerant<T>(Func<T> read, PersistentItemKey key) where T : struct {
        T last = default;
        var retryAt = 0f;
        return () => {
            if (Time.unscaledTime < retryAt) {
                return last;
            }

            try {
                last = read();
            } catch (Exception e) {
                retryAt = Time.unscaledTime + 1f;
                Logger.Debug($"Could not read persistent item {key}: {e.Message}");
            }

            return last;
        };
    }

    /// <summary>
    /// Checks if a save update should be sent and send it using the encode function to encode the value of the
    /// changed variable.
    /// </summary>
    /// <param name="name">The name of the variable that was changed.</param>
    /// <param name="value">The new value of the variable, used for logging.</param>
    /// <param name="encodeFunc">Function to encode the value of the variable to a byte array.</param>
    /// <param name="deltaEncodeFunc">Function to encode the delta value of the variable of the type is applicable.
    /// </param>
    private void CheckSendSaveUpdate(
        string name,
        object? value,
        Func<byte[]> encodeFunc,
        Func<byte[]>? deltaEncodeFunc = null
    ) {
        // If we are not connected or the 'permadeathMode' is 2, meaning we have broken/lost Steel Soul
        if (!_netClient.IsConnected || _sessionEnded || SendsNothing?.Invoke() == true ||
            PlayerData.instance.GetInt("permadeathMode") == 2) {
            return;
        }

        if (!SaveDataMapping.PlayerDataVarProperties.TryGetValue(name, out var varProps)) {
            Logger.Debug($"Not in save data values, not sending save update ({name})");
            return;
        }

        if (!varProps.Sync) {
            Logger.Debug($"Value should not sync, not sending save update ({name})");
            return;
        }

        // If we should do the scene host check and the player is not scene host, skip sending
        // Other players may send a flag that became true (e.g. a world event they triggered); the server only
        // accepts that if it is new for the server
        if (!varProps.IgnoreSceneHost && !IsDeterminedSceneHost && value is not true) {
            Logger.Debug($"Not scene host, but required, not sending save update ({name})");
            return;
        }

        if (!SaveDataMapping.PlayerDataIndices.TryGetValue(name, out var index)) {
            Logger.Debug($"Cannot find save data index, not sending save update ({name})");
            return;
        }

        // A guest's own roll is not the world's, see SaveDataMapping.SharedRolls
        var shared = SaveDataMapping.SharedRolls.Contains(name);
        if (shared && !IsHostingServer && !_countsRolls) return;

        // Host-authoritative world: only the hosting player may change world values arbitrarily. Everybody else
        // sends monotonic progress only (a flag that became true, an int that increased, a set that grew)
        if (varProps.Class == SaveDataMapping.SaveClass.World && !IsHostingServer && !shared &&
            !IsMonotonicProgress(name, varProps, value, index)) {
            Logger.Debug($"Not the host and not monotonic progress, not sending save update ({name})");
            return;
        }

        Func<byte[]> toUseEncodeFunc;
        var additive = varProps.Additive && deltaEncodeFunc != null;
        if (additive) {
            toUseEncodeFunc = deltaEncodeFunc!;

            Logger.Debug($"Sending \"{name}\" as save update (additive)");
        } else {
            toUseEncodeFunc = encodeFunc;

            Logger.Debug($"Sending \"{name}\" as save update");
        }

        if (name == BeastPlace.Field) _beastPlace.OwnSent();

        var update = toUseEncodeFunc.Invoke();
        Room.FleaCredit.Send(name, _entityManager.IsSceneHost, () => _netClient.UpdateManager?.SetSaveUpdate(index, update));
        // What the server is known to have, see SendWorldGaps
        if (varProps.Class == SaveDataMapping.SaveClass.World) _knownServerValues[index] = encodeFunc.Invoke();

        LogSaveUpdateSent(index, name, null, value, varProps.SyncType, additive);
    }

    /// <summary>
    /// Whether the new fast travel data keeps everything of the known data and adds something.
    /// </summary>
    private static bool Grows(FastTravelLocationData known, FastTravelLocationData value) {
        var grew = false;
        foreach (var (name, data) in known.Enumerate()) {
            var now = value.GetData(name);
            if ((data.HasAppeared && !now.HasAppeared) || (data.IsSeen && !now.IsSeen)) {
                return false;
            }
        }

        foreach (var (name, data) in value.Enumerate()) {
            var was = known.GetData(name);
            grew |= (data.HasAppeared && !was.HasAppeared) || (data.IsSeen && !was.IsSeen);
        }

        return grew;
    }

    /// <summary>
    /// Whether a new value of a world PlayerData field is monotonic progress compared to the last value known from
    /// the server (a bool that became true, an int that increased, a collection that may only grow).
    /// </summary>
    private bool IsMonotonicProgress(string name, SaveDataMapping.VarProperties varProps, object? value, ushort index) {
        // Something of the shared world that anybody may change as they like (the colour of the house)
        if (varProps.Merge == "free") return true;

        // A state that only goes on (the town, the house)
        if (value is Enum state && varProps.Merge == "max") value = Convert.ToInt32(state);

        switch (value) {
            case bool b:
                return b;
            case int i:
                if (varProps.Merge != "max") {
                    return false;
                }

                if (!_knownServerValues.TryGetValue(index, out var known)) {
                    return i > 0;
                }

                try {
                    return EncodeUtil.DecodeSaveDataValue(name, known) is not int knownInt || i > knownInt;
                } catch (Exception) {
                    return false;
                }
            case FastTravelLocationData locations:
                // Fast travel: only new locations or flags that became true count
                if (!_knownServerValues.TryGetValue(index, out var knownLocations)) {
                    return true;
                }

                try {
                    return DecodeSaveDataValue(name, knownLocations) is not FastTravelLocationData knownData ||
                           Grows(knownData, locations);
                } catch (Exception) {
                    return false;
                }
            case float f:
                // Progress that only grows (a shortcut that is let down bit by bit)
                if (varProps.Merge == "max") {
                    if (!_knownServerValues.TryGetValue(index, out var knownBytes)) {
                        return f > 0f;
                    }

                    try {
                        return EncodeUtil.DecodeSaveDataValue(name, knownBytes) is not float knownValue ||
                               f > knownValue;
                    } catch (Exception) {
                        return false;
                    }
                }

                // A set once marker (Captain Blueblood's defeat position): progress when it is set and the server has
                // no value for it yet
                if (varProps.Merge != "setonce" || f == 0f) {
                    return false;
                }

                if (!_knownServerValues.TryGetValue(index, out var knownFloat)) {
                    return true;
                }

                try {
                    return EncodeUtil.DecodeSaveDataValue(name, knownFloat) is not float knownSingle ||
                           knownSingle == 0f;
                } catch (Exception) {
                    return false;
                }
            default:
                // Enums, strings and other floats (timers, positions) are not progress; collections only grow
                return varProps.Merge == "union";
        }
    }

    /// <summary>
    /// Log the rate limited test event <c>save_update_sent</c>.
    /// </summary>
    /// <param name="index">The save data index.</param>
    /// <param name="key">The PlayerData variable name or persistent item ID.</param>
    /// <param name="scene">The scene of a persistent item, or null for PlayerData.</param>
    /// <param name="value">The new value.</param>
    /// <param name="syncType">The sync type of the value.</param>
    /// <param name="additive">Whether the value was sent as a delta.</param>
    private void LogSaveUpdateSent(
        ushort index,
        string key,
        string? scene,
        object? value,
        SaveDataMapping.SyncType syncType,
        bool additive
    ) {
        SaveUpdateEventLog.Sent.Log(
            ("index", index),
            ("key", key),
            ("scene", scene),
            ("value", SaveUpdateEventLog.FormatValue(value)),
            ("syncType", syncType.ToString()),
            ("additive", additive),
            ("isSceneHost", IsDeterminedSceneHost)
        );
    }

    /// <summary>
    /// Log the rate limited test event <c>save_update_received</c>. The packet does not carry the sender, so
    /// <c>from</c> is null (the server logs <c>save_update_relayed</c> with the sender).
    /// </summary>
    /// <param name="index">The save data index.</param>
    /// <param name="key">The PlayerData variable name or persistent item ID.</param>
    /// <param name="scene">The scene of a persistent item, or null for PlayerData.</param>
    /// <param name="value">The received value.</param>
    /// <param name="syncType">The sync type of the value, or null if unknown.</param>
    private static void LogSaveUpdateReceived(
        ushort index,
        string key,
        string? scene,
        object? value,
        SaveDataMapping.SyncType? syncType
    ) {
        SaveUpdateEventLog.Received.Log(
            ("index", index),
            ("key", key),
            ("scene", scene),
            ("value", SaveUpdateEventLog.FormatValue(value)),
            ("from", null),
            ("syncType", syncType?.ToString())
        );
    }

    /// <summary>
    /// Called every unity update. Used to check for changes in the GeoRock/PersistentInt/PersistentBool FSMs.
    /// </summary>
    private void OnUpdatePersistents() {
        _room.Update();
        // Watched rooms are not this player's to report
        if (Spectate.WorldSpectator.IsSpectating) return;

        // Wait until the server told us our role in this scene, so the values that the scene loads are not compared
        // against a stale scene host flag from the previous scene
        if (_netClient.IsConnected && !_entityManager.IsSceneRoleDetermined) {
            return;
        }

        var now = Time.unscaledTime;
        if (_netClient.IsConnected && _persistentLoadWindowEnd < 0f) {
            _persistentLoadWindowEnd = now + PersistentLoadWindowSeconds;
        }

        // Changes seen until shortly after the role was determined are the scene loading its saved state
        var isLoading = now <= _persistentLoadWindowEnd;

        foreach (var persistentFsmData in _persistentFsmData) {
            if (persistentFsmData == null) {
                continue;
            }

            try {
                // Destroyed items (broken, collected) cannot be read anymore; reading them threw every frame and
                // stopped the check of all following items
                if (persistentFsmData.Owner == null) {
                    CheckDestroyedItem(persistentFsmData, isLoading);
                    continue;
                }

                CheckPersistentItem(persistentFsmData, isLoading);
            } catch (Exception e) {
                Logger.Debug($"Could not check persistent item {persistentFsmData.PersistentItemKey}: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Leave an item out until the room is loaded again: neither the game nor the server is to store what it shows now
    /// (a door forced by /door).
    /// </summary>
    public void StopSaving(PersistentBoolItem item) {
        typeof(PersistentItem<bool>).GetField("dontSave", BindingFlags.Instance | BindingFlags.NonPublic)
                                    ?.SetValue(item, true);
        _persistentFsmData.RemoveAll(
            data => !data.IsInt && data.Owner is Component owner && owner && owner.gameObject == item.gameObject
        );
    }

    /// <summary>
    /// An item that is destroyed in the frame it changes (enemies that save their own death, like the Rosary Pilgrims)
    /// is never seen with its last value. It has written it to the scene data before it went.
    /// </summary>
    private void CheckDestroyedItem(PersistentFsmData item, bool isLoading) {
        var gameManager = global::GameManager.UnsafeInstance;
        // Leaving the room destroys everything
        if (item.GoneChecked || isLoading || gameManager == null || gameManager.IsInSceneTransition) return;

        item.GoneChecked = true;
        var stored = StoredValue(item.PersistentItemKey, item.IsInt);
        if (stored == null || stored.Equals(item.IsInt ? item.LastIntValue : item.LastBoolValue)) return;

        TestEventLog.Log(
            "save_item_gone", ("key", item.PersistentItemKey.Id), ("scene", item.PersistentItemKey.SceneName),
            ("value", SaveUpdateEventLog.FormatValue(stored))
        );
        CheckPersistentItem(item, false, stored);
    }

    /// <summary>
    /// Check a single persistent item for a changed value and send it if it should be sent.
    /// </summary>
    /// <param name="persistentFsmData">The persistent item.</param>
    /// <param name="isLoading">Whether the scene is still loading its saved state.</param>
    /// <param name="last">The value to use for an item that is gone, or null to read the item.</param>
    private void CheckPersistentItem(PersistentFsmData persistentFsmData, bool isLoading, object? last = null) {
        var itemData = persistentFsmData.PersistentItemKey;

        if (persistentFsmData.IsInt) {
            var value = last is int lastInt ? lastInt : persistentFsmData.GetCurrentInt.Invoke();
            var oldValue = persistentFsmData.LastIntValue;
            if (value == oldValue) {
                return;
            }

            persistentFsmData.LastIntValue = value;
            // It showed the value of the entry and left it: from now on coming back to it is gameplay
            if (Equals(persistentFsmData.EntryValue, oldValue)) persistentFsmData.EntryValue = null;

            Logger.Debug($"Value for {itemData} changed to: {value}");

            if (!_netClient.IsConnected) {
                return;
            }

            if (SaveDataMapping.GeoRockBools.TryGetValue(itemData, out var shouldSync) && shouldSync) {
                if (!SaveDataMapping.GeoRockIndices.TryGetValue(itemData, out var index)) {
                    Logger.Debug($"Cannot find geo rock save data index, not sending save update {itemData}");
                    return;
                }

                // Fewer hits left is progress
                TrySendPersistentUpdate(
                    persistentFsmData,
                    index, itemData, value, [(byte) value], SaveDataMapping.SyncType.Server, false,
                    value < oldValue, isLoading
                );
            } else if (
                SaveDataMapping.PersistentIntVarProperties.TryGetValue(itemData, out var varProps) &&
                varProps.Sync
            ) {
                if (value == 0 && IsSemiPersistentItem(itemData)) {
                    Logger.Debug($"Semi-persistent int {itemData} was reset, not sending");
                    return;
                }

                if (!SaveDataMapping.PersistentIntIndices.TryGetValue(itemData, out var index)) {
                    Logger.Debug($"Cannot find persistent int save data index, not sending save update {itemData}");
                    return;
                }

                TrySendPersistentUpdate(
                    persistentFsmData,
                    index, itemData, value, [(byte) value], varProps.SyncType, varProps.IgnoreSceneHost,
                    value > oldValue, isLoading
                );
            } else {
                Logger.Debug("Cannot find persistent int/geo rock data bool, not sending save update");
            }
        } else {
            var value = last is bool lastBool ? lastBool : persistentFsmData.GetCurrentBool.Invoke();
            if (value == persistentFsmData.LastBoolValue) {
                return;
            }

            if (Equals(persistentFsmData.EntryValue, persistentFsmData.LastBoolValue)) {
                persistentFsmData.EntryValue = null;
            }

            persistentFsmData.LastBoolValue = value;

            Logger.Debug($"Value for {itemData} changed to: {value}");

            if (!_netClient.IsConnected) {
                return;
            }

            if (!SaveDataMapping.PersistentBoolVarProperties.TryGetValue(itemData, out var varProps) ||
                !varProps.Sync) {
                Logger.Debug($"Persistent bool not synced, not sending save update {itemData}");
                return;
            }

            // A semi-persistent item going back to its default is the bench reset, which is shared as a reset
            // packet, never as a value (the server removes semi-persistent items itself)
            if (!value && IsSemiPersistentItem(itemData)) {
                Logger.Debug($"Semi-persistent bool {itemData} was reset, not sending");
                return;
            }

            if (!SaveDataMapping.PersistentBoolIndices.TryGetValue(itemData, out var index)) {
                Logger.Debug($"Cannot find persistent bool save data index, not sending save update {itemData}");
                return;
            }

            // Activated, broken or picked up is progress
            TrySendPersistentUpdate(
                    persistentFsmData,
                index, itemData, value, BitConverter.GetBytes(value), varProps.SyncType, varProps.IgnoreSceneHost,
                value, isLoading
            );
        }
    }

    /// <summary>
    /// Rate limited test event for persistent item changes after the scene loaded that were not sent.
    /// </summary>
    private static readonly RateLimitedEventLog PersistentSkipLog = new("save_update_skipped", 20);

    /// <summary>
    /// Log the rate limited test event <c>save_update_skipped</c>.
    /// </summary>
    private void LogPersistentChangeSkipped(PersistentItemKey itemData, object value, string reason) {
        PersistentSkipLog.Log(
            ("key", itemData.Id),
            ("scene", itemData.SceneName),
            ("value", SaveUpdateEventLog.FormatValue(value)),
            ("reason", reason),
            ("isSceneHost", IsDeterminedSceneHost)
        );
    }

    /// <summary>The value the game's scene data has for a persistent bool or int item, or null.</summary>
    private static object? StoredValue(PersistentItemKey itemData, bool isInt) {
        var sceneData = SceneData.instance;
        if (sceneData == null) return null;

        if (isInt) {
            return sceneData.persistentInts.TryGetValue(itemData.SceneName, itemData.Id, out var i) ? i?.Value : null;
        }

        return sceneData.persistentBools.TryGetValue(itemData.SceneName, itemData.Id, out var b) ? b?.Value : null;
    }

    /// <summary>
    /// Whether the game's scene data stores the given value for the persistent bool or int item.
    /// </summary>
    /// <param name="itemData">The item.</param>
    /// <param name="value">The value (bool or int).</param>
    /// <returns>True if the scene data has this exact value for the item.</returns>
    private static bool IsStoredInSceneData(PersistentItemKey itemData, object value) {
        var sceneData = SceneData.instance;
        if (sceneData == null) {
            return false;
        }

        return value switch {
            bool boolValue => sceneData.persistentBools.TryGetValue(itemData.SceneName, itemData.Id, out var b) &&
                              b != null && b.Value == boolValue,
            int intValue => sceneData.persistentInts.TryGetValue(itemData.SceneName, itemData.Id, out var i) &&
                            i != null && i.Value == intValue,
            _ => false
        };
    }

    /// <summary>
    /// Whether this client is the scene host of the current scene according to the server. False while the role in
    /// the current scene is not yet determined.
    /// </summary>
    private bool IsDeterminedSceneHost => _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost;

    /// <summary>
    /// Send a changed persistent item value if it should be sent.
    /// <list type="bullet">
    /// <item>Values equal to the last value known from the server are never sent.</item>
    /// <item>While the scene loads its saved state, only the scene host sends, and only values the server does not
    /// know yet (the first visit shares the host's state, the bulk of unchanged values is not sent).</item>
    /// <item>Afterwards the scene host sends every change, other players send changes that are progress (lever
    /// pulled, wall broken, item picked up); the server accepts those from any player in the scene.</item>
    /// </list>
    /// </summary>
    private void TrySendPersistentUpdate(
        PersistentFsmData item,
        ushort index,
        PersistentItemKey itemData,
        object value,
        byte[] encoded,
        SaveDataMapping.SyncType syncType,
        bool ignoreSceneHost,
        bool isProgress,
        bool isLoading
    ) {
        if (_sessionEnded || SendsNothing?.Invoke() == true) {
            return;
        }

        if (_knownServerValues.TryGetValue(index, out var known) && known.SequenceEqual(encoded)) {
            Logger.Debug($"Value of {itemData} equals the server value, not sending");
            return;
        }

        // A value that the local scene data had for the item on entering the room, and still has, was loaded from the
        // local save, not changed by gameplay. If the server has another value, the local one is stale (e.g. reset on
        // the server), so the server value is applied again. The entry value matters: a toll saves itself the moment
        // it is paid, so the scene data alone made a payment look like an old value, and it was taken back.
        if (value.Equals(item.EntryValue) && IsStoredInSceneData(itemData, value)) {
            if (known != null) {
                Logger.Debug($"Stale local value of {itemData} ({value}), applying the server value again");
                TestEventLog.Log(
                    "save_stale_local_value",
                    ("key", itemData.Id),
                    ("scene", itemData.SceneName),
                    ("local", SaveUpdateEventLog.FormatValue(value))
                );
                UpdateSaveWithData(index, known, false);
                return;
            }

            if (!isLoading) {
                Logger.Debug($"Value of {itemData} ({value}) was loaded from the local scene data, not sending");
                LogPersistentChangeSkipped(itemData, value, "loaded from local scene data");
                return;
            }
        }

        var isHost = IsDeterminedSceneHost;
        string? skipReason = null;
        if (isLoading) {
            if (!isHost && !ignoreSceneHost) {
                skipReason = "loading, not scene host";
            } else if (known != null) {
                skipReason = "loading, server has a value";
            }
        } else if (!isHost && !ignoreSceneHost && !isProgress) {
            skipReason = "not scene host and not progress";
        }

        // Two objects of one item can disagree while they load: what one lacks must not take back the other's
        if (skipReason == null && isLoading && !isProgress && Twins(item).Any(twin =>
                item.IsInt ? twin.LastIntValue > (int) value : twin.LastBoolValue)) {
            skipReason = "loading, another object of the item is further";
        }

        if (skipReason != null) {
            Logger.Debug($"Not sending persistent save update {itemData} = {value}: {skipReason}");
            if (!isLoading) {
                LogPersistentChangeSkipped(itemData, value, skipReason);
            }

            return;
        }

        // From here on the item can come back to its first value by gameplay (e.g. a lift)
        item.EntryValue = null;

        _netClient.UpdateManager.SetSaveUpdate(index, encoded, IsSemiPersistentItem(itemData));
        _knownServerValues[index] = encoded;

        LogSaveUpdateSent(index, itemData.Id, itemData.SceneName, value, syncType, false);
        ShowOnTwins(item, value);
    }

    /// <summary>The other watched objects of this room that are the same item, see <see cref="SceneItemKeys"/>.</summary>
    private IEnumerable<PersistentFsmData> Twins(PersistentFsmData item) => _persistentFsmData.Where(other =>
        other != item && other.Owner != null && other.IsInt == item.IsInt &&
        other.PersistentItemKey.Equals(item.PersistentItemKey));

    /// <summary>
    /// A change of one object of an item is shown on the others of the room, as a received value would be. What they
    /// show afterwards is their last value, so that nothing of it is sent back.
    /// </summary>
    private void ShowOnTwins(PersistentFsmData item, object value) {
        foreach (var twin in Twins(item).ToList()) {
            try {
                if (value is int number) {
                    ShowInt(twin, number);
                    twin.LastIntValue = twin.GetCurrentInt.Invoke();
                } else {
                    ShowBool(twin, (bool) value);
                    twin.LastBoolValue = twin.GetCurrentBool.Invoke();
                }
            } catch (Exception e) {
                Logger.Debug($"Could not show {item.PersistentItemKey} on its other object: {e.Message}");
            }
        }
    }

    /// <summary>Show a value on a watched bool item.</summary>
    private void ShowBool(PersistentFsmData data, bool value) {
        if (value && !data.GetCurrentBool.Invoke()) {
            _room.ApplyBool(data.Owner, _applyingOverlay);
        }

        data.SetCurrentBool.Invoke(value);
        data.LastBoolValue = value;
        // The new value replaces the one of the entry: going back to that one later is gameplay
        data.EntryValue = null;
    }

    /// <summary>Show a value on a watched int item.</summary>
    private void ShowInt(PersistentFsmData data, int value) {
        if (data.IsScriptInt) {
            if (data.GetCurrentInt.Invoke() != value) {
                _room.ApplyInt((PersistentIntItem) data.Owner, value, _applyingOverlay);
            }

            // What the script shows now, so that a value it did not take is not sent back
            data.LastIntValue = data.GetCurrentInt.Invoke();
        } else {
            data.SetCurrentInt.Invoke(value);
            data.LastIntValue = value;
        }

        data.EntryValue = null;
    }

    /// <summary>
    /// Check for changes in non-primitive variables in the PlayerData.
    /// </summary>
    private void OnUpdateCompounds() {
        CheckUpdates<List<string>>(
            SaveDataMapping.StringListVariables,
            GetListHashCode,
            (currentValue, lastValue) => {
                var currentList = currentValue as List<string> ?? [];
                var lastList = lastValue as List<string> ?? [];

                // TODO: also allow for negative updates, where something is deleted from the list
                // this also holds for the other two lambdas below
                var deltaList = currentList.Except(lastList).ToList();

                Logger.Debug(
                    $"String list var updated, currentList: {string.Join(", ", currentList)}, lastList: {string.Join(", ", lastList)}, deltaList: {string.Join(", ", deltaList)}"
                );

                return EncodeSaveDataValue(null, deltaList);
            }
        );

        CheckUpdates<List<Vector3>>(
            SaveDataMapping.VectorListVariables,
            GetListHashCode,
            (currentValue, lastValue) => {
                var currentList = currentValue as List<Vector3> ?? [];
                var lastList = lastValue as List<Vector3> ?? [];

                var deltaList = currentList.Except(lastList).ToList();

                Logger.Debug(
                    $"Vector3 list var updated, currentList: {string.Join(", ", currentList)}, lastList: {string.Join(", ", lastList)}, deltaList: {string.Join(", ", deltaList)}"
                );

                return EncodeSaveDataValue(null, deltaList);
            }
        );

        CheckUpdates<List<int>>(
            SaveDataMapping.IntListVariables,
            GetListHashCode,
            (currentValue, lastValue) => {
                var currentList = currentValue as List<int> ?? [];
                var lastList = lastValue as List<int> ?? [];

                var deltaList = currentList.Except(lastList).ToList();

                Logger.Debug(
                    $"Integer list var updated, currentList: {string.Join(", ", currentList)}, lastList: {string.Join(", ", lastList)}, deltaList: {string.Join(", ", deltaList)}"
                );

                return EncodeSaveDataValue(null, deltaList);
            }
        );

        CheckUpdates<HashSet<string>>(
            HashSetVariables,
            GetListHashCode,
            (currentValue, lastValue) => {
                var currentSet = currentValue as HashSet<string> ?? [];
                var lastSet = lastValue as HashSet<string> ?? [];

                var deltaList = currentSet.Except(lastSet).ToList();

                Logger.Debug(
                    $"HashSet string var updated, currentSet: {string.Join(", ", currentSet)}, lastSet: {string.Join(", ", lastSet)}, deltaList: {string.Join(", ", deltaList)}"
                );

                return EncodeSaveDataValue(null, deltaList);
            }
        );
    }

    /// <summary>
    /// Check the given PlayerData variables for changes by comparing their hashes and send a save update for each
    /// variable that changed.
    /// </summary>
    /// <param name="variableNames">The names of the variables in the PlayerData.</param>
    /// <param name="hashFunc">Function to calculate the hash of the value of a variable.</param>
    /// <param name="deltaEncodeFunc">Function to encode the difference between the current and the last value of a
    /// variable, which is used for additive variables.</param>
    /// <typeparam name="TVar">The type of the variables.</typeparam>
    private void CheckUpdates<TVar>(
        List<string?> variableNames,
        Func<TVar, int> hashFunc,
        Func<object, object, byte[]> deltaEncodeFunc
    ) {
        foreach (var varName in variableNames) {
            // Values that are not synced (personal) are not watched
            if (!SaveDataMapping.PlayerDataVarProperties.TryGetValue(varName, out var syncProps) || !syncProps.Sync) {
                continue;
            }

            // Get current value from player data based on the variable name
            var currentValue = (TVar) PlayerDataFields[varName].GetValue(PlayerData.instance);
            var currentHash = hashFunc.Invoke(currentValue);

            // Check if the dictionary contains the last hash to check against
            if (!_listHashes.TryGetValue(varName, out var lastHash)) {
                // If not, we put the hash in the dictionary and continue
                _listHashes[varName] = currentHash;
                continue;
            }

            if (currentHash == lastHash) {
                continue;
            }

            Logger.Debug($"Compound variable ({varName}) changed value");

            // Since the value changed, we update it in the dictionary
            _listHashes[varName] = currentHash;

            var lastValue = _lastPlayerData.GetVariable<TVar>(varName);

            CheckSendSaveUpdate(
                varName,
                currentValue,
                () => EncodeSaveDataValue(varName, currentValue),
                () => deltaEncodeFunc.Invoke(currentValue, lastValue)
            );

            // Also update the current value in the PlayerData instance for last values
            // We copy the value, because otherwise it will be updated whenever the list is updated
            _lastPlayerData.SetVariable(
                varName,
                currentValue == null ? currentValue : (TVar) GetCompoundCopy(currentValue)
            );
        }
    }

    /// <summary>
    /// Called every unity update. Checks the <see cref="JsonFields"/> for changes by comparing their JSON, which is
    /// only done once per second, since serialising them is too costly to do every frame.
    /// </summary>
    private void OnUpdateJsonFields() {
        if (_lastPlayerData == null || Time.unscaledTime < _nextJsonCheckTime ||
            Spectate.WorldSpectator.IsSpectating) {
            return;
        }

        _nextJsonCheckTime = Time.unscaledTime + 1f;

        var gm = global::GameManager.instance;
        if (!gm || gm.GameState == GameState.MAIN_MENU || _joinPending) {
            return;
        }

        foreach (var (name, field) in JsonFields) {
            var value = field.GetValue(PlayerData.instance);
            var json = JsonUtil.ToJson(value, field.FieldType);

            // The first value is only stored, since it is either the value received from the server or the
            // initial value of the save
            if (_jsonValues.TryGetValue(name, out var lastJson) && lastJson != json) {
                Logger.Debug($"JSON variable ({name}) changed value");

                CheckSendSaveUpdate(name, value, () => EncodeSaveDataValue(name, value));
            }

            _jsonValues[name] = json;
        }
    }

    /// <summary>
    /// Callback method for when a save update is received.
    /// </summary>
    /// <param name="saveUpdate">The save update that was received.</param>
    public void UpdateSaveWithData(SaveUpdate saveUpdate) {
        Logger.Debug($"Received save update for index: {saveUpdate.SaveDataIndex}");

        var index = saveUpdate.SaveDataIndex;
        var value = saveUpdate.Value;

        if (index == SaveUpdate.HostPresenceIndex) {
            if (!IsHostingServer) BossPresence.Receive(value);
            return;
        }

        if (index == SaveUpdate.RollOwnerIndex) {
            _countsRolls = true;
            TestEventLog.Log("world_rolls_owner", ("via", "handover"));
            return;
        }

        if (saveUpdate.IsSemiPersistent) {
            NoteSemiPersistentIndex(index);
        }

        NoteWhileSpectating(saveUpdate);
        UpdateSaveWithData(index, value, true);
    }

    /// <summary>
    /// Whether this game's random rolls are the world's although it does not host: the server has no hosting player
    /// and picked this one.
    /// </summary>
    private bool _countsRolls;

    /// <summary>
    /// Whether the joining client waits for its own save to be loaded and the host's world to be applied. While
    /// pending, received world updates are only recorded (they are applied with the overlay) and changes are not sent.
    /// </summary>
    private bool _joinPending;

    /// <summary>
    /// Whether the host's world is applied by <see cref="UpdateSaveWithData(ushort, byte[], bool)"/> as part of the
    /// overlay, even though a join is pending.
    /// </summary>
    private bool _applyingOverlay;

    /// <summary>
    /// Whether the host's world should be applied again at the first scene that is not a menu scene.
    /// </summary>
    private bool _overlayFirstScenePending;

    /// <summary>
    /// Base names of the scenes in which the last overlay found a persistent item that the own save has ahead of the
    /// host's world (e.g. a gate the player opened that is still closed for the host). Input of the safe respawn.
    /// </summary>
    private readonly HashSet<string> _overlayAheadScenes = [];

    private Hook? _startAct3Hook;

    /// <summary>The slot of the character that was loaded in this session, 0 before.</summary>
    private int _loadedSlot;

    /// <summary>The data of the character that was loaded in this session.</summary>
    private PlayerData? _loadedData;

    /// <summary>
    /// Whether the game still holds the loaded character. On the way to the menu it puts empty data in its place, under
    /// the same slot number: a save of that must never count as one of the character.
    /// </summary>
    public bool HoldsLoadedCharacter =>
        _loadedSlot > 0 && _loadedData != null && ReferenceEquals(PlayerData.instance, _loadedData) &&
        ReferenceEquals(global::GameManager.SilentInstance?.playerData, _loadedData);

    /// <summary>A hunter of a match changes nothing of the world.</summary>
    public Func<bool>? SendsNothing;

    /// <summary>Whether the session is over for this player: changes of world values are no longer sent.</summary>
    private bool _sessionEnded;

    /// <summary>
    /// The save slot of the live PlayerData. PlayerData only gets its profile ID when the game writes it for the first
    /// time, so a slot that was never saved still says 0. The GameManager knows the slot since it was loaded or created
    /// and is what the game saves to.
    /// </summary>
    private static int GetSlot(PlayerData? playerData) {
        if (playerData == null) {
            return 0;
        }

        if (playerData.profileID > 0) {
            return playerData.profileID;
        }

        var gameManager = global::GameManager.SilentInstance;
        return gameManager != null ? gameManager.profileID : 0;
    }

    /// <summary>
    /// Rate limited test event for world values where the own value differs from the host's.
    /// </summary>
    private static readonly RateLimitedEventLog OverlayDiffLog = new("world_overlay_diff", 30);

    /// <summary>
    /// Called when a client (full synchronisation, the host too) was accepted by the server, before it picks its
    /// character. Stores the world snapshot of the server and starts holding back live changes until the character is
    /// loaded and the world is laid over it.
    /// </summary>
    /// <param name="snapshot">The world snapshot that the server sent.</param>
    public void BeginJoin(CurrentSave snapshot) {
        _joinPending = true;
        _beastPlace.OwnSent();
        _sessionEnded = false;
        _overlayFirstScenePending = false;
        _loadedSlot = 0;
        _countsRolls = snapshot.SaveData.ContainsKey(SaveUpdate.RollOwnerIndex);
        if (_countsRolls) TestEventLog.Log("world_rolls_owner", ("via", "join"));

        if (snapshot.SaveData.TryGetValue(SaveUpdate.HostPresenceIndex, out var presence)) {
            BossPresence.Receive(presence);
        }

        var world = 0;
        foreach (var (index, value) in snapshot.SaveData) {
            if (SaveDataMapping.IsWorldIndex(index)) {
                _knownServerValues[index] = value;
                world++;
            }
        }

        foreach (var semiIndex in snapshot.SemiPersistentIndices) {
            NoteSemiPersistentIndex(semiIndex);
        }

        TestEventLog.Log("save_current_received", ("count", snapshot.SaveData.Count), ("world", world));
        LogFastTravel("snapshot_received", snapshot.SaveData);
    }

    /// <summary>
    /// Called when the picked character has been loaded (or a new game started): takes every world value that the
    /// server's world does not have back to that of a new game, and lays the server's world over the rest.
    /// </summary>
    /// <param name="newGame">Whether the character is a new game.</param>
    public void OnJoinSlotLoaded(bool newGame) {
        if (!_joinPending) {
            return;
        }

        Logger.Info($"Loaded the character ({(newGame ? "new game" : "existing save")})");

        _loadedSlot = GetSlot(PlayerData.instance);
        _loadedData = PlayerData.instance;
        _memoryLeave.Forget();
        ResetUnknownWorldValues();

        // Semi-persistent items in the own save are from an earlier session and may be stale (the world store resets
        // them whenever a player rests). Only the shared world's semi items count: they come with the host world.
        // Uploading the stale ones as loaded values would bring back what a bench rest reset.
        ResetOwnSemiPersistent("join");
        ApplyHostWorld("slot_loaded");
        // The opening of Act 3 is not replayed for a character that lives in this world, see Act3Personal
        if (PlayerData.instance is { blackThreadWorld: true } playerData) playerData.act3_wokeUp = true;
        if (!newGame) {
            EnsureSafeRespawn();
        }

        ResetLastPlayerData();
        _jsonValues.Clear();
        _overlayFirstScenePending = true;
    }

    /// <summary>
    /// Safe respawn (D7): the joiner's own save puts her at her respawn bench, but the host's world was just applied
    /// on top of her save. If that bench's scene is not a valid respawn point (the game would send her to the start of
    /// the game), or the overlay found state in that scene that the own save has ahead of the host (a gate she opened
    /// is closed again in the host's world, so she could be trapped), the respawn point is moved to another bench
    /// she has sat at. Runs before the game respawns the hero. Logs <c>safe_respawn</c>.
    /// </summary>
    /// <summary>
    /// Whether a persistent item can block the way (gate, door, wall, lever, bridge...). Only those make a respawn scene
    /// unsafe: an enemy killed or a breakable broken in the own save but not in the host's world traps nobody.
    /// </summary>
    private static bool IsPassageItem(string? id) {
        if (string.IsNullOrEmpty(id)) return false;
        var lower = id!.ToLowerInvariant();
        foreach (var word in new[] { "gate", "door", "wall", "lever", "bridge", "shortcut", "collapse", "blocker", "lift", "elevator", "switch", "unlock" }) {
            if (lower.Contains(word)) return true;
        }

        return false;
    }

    /// <summary>Whether the server's world has the given bool set.</summary>
    private bool IsWorldFlagSet(string name) =>
        SaveDataMapping.PlayerDataIndices.TryGetValue(name, out var index) &&
        _knownServerValues.TryGetValue(index, out var bytes) &&
        EncodeUtil.DecodeSaveDataValue(name, bytes) is true;

    private void EnsureSafeRespawn() {
        try {
            var playerData = PlayerData.instance;
            if (playerData == null) {
                return;
            }

            var (scene, marker) = Teleport.RespawnHelper.GetCurrentRespawn(playerData);
            var baseScene = string.IsNullOrEmpty(scene) ? "" : global::GameManager.GetBaseSceneName(scene);
            string? reason = null;
            if (scene == Act3Personal.IntroScene && marker == Act3Personal.IntroMarker) {
                reason = "act3_intro_point";
                // The wake-up gives the bind and the HUD back; without it the player would stay without them
                playerData.bindCutscenePlayed = true;
            } else if (Teleport.RespawnHelper.IsMemoryPlace(scene)) {
                // As when the game loads such a save by itself: she wakes in the memory and plays it
                _memoryLeave.HoldLateFlag(playerData, scene!);
                TestEventLog.Log("memory_resumed", ("memory", scene), ("marker", marker));
                return;
            } else if (!Teleport.RespawnHelper.IsValidRespawn(scene, marker)) {
                reason = "invalid_respawn";
            } else if (_overlayAheadScenes.Contains(baseScene)) {
                reason = "host_state_differs";
            }

            if (reason == null) {
                // An earlier session may have left the zone of a memory behind
                Save.MemoryLeave.FixZone(playerData);
                TestEventLog.Log(
                    "safe_respawn",
                    ("outcome", "ok"), ("reason", ""), ("scene", scene), ("marker", marker),
                    ("candidates", 0), ("to", null)
                );
                return;
            }

            if (reason == "act3_intro_point" && IsWorldFlagSet(Act3Personal.ActFlag)) {
                // Where the wake-up itself leaves the player: the same room, with a normal respawn
                playerData.ResetTempRespawn();
                playerData.respawnMarkerName = Act3Personal.AwakeMarker;
                playerData.respawnType = 0;
                TestEventLog.Log(
                    "safe_respawn",
                    ("outcome", "moved"), ("reason", reason), ("scene", scene), ("marker", marker),
                    ("candidates", 0), ("to", $"{scene}/{Act3Personal.AwakeMarker}")
                );
                return;
            }

            if (reason == "host_state_differs") {
                // Most benches of a far save differ somewhere: she stays at hers, and is told the way out
                Ui.UiManager.InternalChatBox.AddMessage(
                    "This room is different in the host's world. If you are stuck here, stand up and use /return force"
                );
                TestEventLog.Log(
                    "safe_respawn",
                    ("outcome", "kept"), ("reason", reason), ("scene", scene), ("marker", marker),
                    ("candidates", 0), ("to", null)
                );
                return;
            }

            var excluded = new HashSet<string>(_overlayAheadScenes);
            if (!string.IsNullOrEmpty(scene)) {
                excluded.Add(scene);
            }

            if (!Teleport.RespawnHelper.TryFindBench(
                    playerData, excluded, out var benchScene, out var benchMarker, out var candidates
                )) {
                if (reason == "act3_intro_point") {
                    playerData.ResetTempRespawn();
                    playerData.respawnScene = Teleport.RespawnHelper.FallbackScene;
                    playerData.respawnMarkerName = "Death Respawn Marker Init";
                    playerData.respawnType = 0;
                }

                TestEventLog.Log(
                    "safe_respawn",
                    ("outcome", "no_alternative"), ("reason", reason), ("scene", scene), ("marker", marker),
                    ("candidates", candidates), ("to", null)
                );
                return;
            }

            playerData.ResetTempRespawn();
            playerData.respawnScene = benchScene;
            playerData.respawnMarkerName = benchMarker;
            playerData.respawnType = Teleport.RespawnHelper.RespawnTypeFor(benchMarker);
            Save.MemoryLeave.SetZoneOfRespawn(playerData);
            TestEventLog.Log(
                "safe_respawn",
                ("outcome", "moved"), ("reason", reason), ("scene", scene), ("marker", marker),
                ("candidates", candidates), ("to", new { scene = benchScene, marker = benchMarker })
            );
        } catch (Exception e) {
            Logger.Error($"Could not check the respawn point:\n{e}");
        }
    }

    /// <summary>
    /// Whether the given scene name is a menu scene.
    /// </summary>
    private static bool IsMenuScene(string sceneName) {
        return sceneName.StartsWith("Menu_", StringComparison.Ordinal) ||
               sceneName is "Quit_To_Menu" or "Pre_Menu_Intro" or "Cinematic_Stag_travel";
    }

    /// <summary>
    /// A character lives in one world, so a world value that the server's world does not have is a leftover (an older
    /// copy or backup of the world, a lost connection) and goes back to that of a new game. Values that are not
    /// classified as world stay. Logs <c>world_value_reset</c>.
    /// </summary>
    private void ResetUnknownWorldValues() {
        ResetUnknownWorldValues(PlayerData.instance, SceneData.instance, _knownServerValues);
    }

    /// <summary>
    /// Lay a world over a save that is not the loaded one (the import into single player): first the world values that the
    /// world does not have go to those of a new game, then the world's are written.
    /// </summary>
    public static void LayWorldOver(PlayerData pd, SceneData sceneData, IReadOnlyDictionary<ushort, byte[]> world) {
        ResetUnknownWorldValues(pd, sceneData, world);
        foreach (var (index, encoded) in world) {
            if (!IsSyncedWorld(index) || IsSemiPersistentIndex(index)) continue;

            try {
                if (SaveDataMapping.PlayerDataIndices.TryGetValue(index, out var name)) {
                    if (name != null && PlayerDataFields.TryGetValue(name, out var field) &&
                        DecodeSaveDataValue(name, encoded) is var value &&
                        (value != null || !field.FieldType.IsValueType)) {
                        field.SetValue(pd, value);
                    }
                } else if (SaveDataMapping.PersistentBoolIndices.TryGetValue(index, out var boolKey)) {
                    sceneData.persistentBools.SetValue(new PersistentItemData<bool> {
                        ID = boolKey.Id, SceneName = boolKey.SceneName, Value = DecodeForLog(index, encoded) is true
                    });
                } else if (SaveDataMapping.PersistentIntIndices.TryGetValue(index, out var intKey) &&
                           DecodeForLog(index, encoded) is int number) {
                    sceneData.persistentInts.SetValue(new PersistentItemData<int> {
                        ID = intKey.Id, SceneName = intKey.SceneName, Value = number
                    });
                }
            } catch (Exception e) {
                Logger.Warn($"Could not write the world value {index} into the save:\n{e}");
            }
        }
    }

    /// <summary>
    /// Values that became part of the world with the shared quests: a world from before does not have them, so a missing
    /// one means unknown, and taking it (or a higher own value) away from a character would lose what the player built or
    /// bought. The saves raise the world's.
    /// </summary>
    private static readonly HashSet<string> SharedSinceQuests = [
        "enclaveLevel", "BelltownHouseState", "enclaveDonation2_Available", "enclaveAddition_CloakLine",
        "enclaveAddition_PinRack", "boneBottomAddition_RagLine", "HalfwayScarecrawAppeared", "shermaHealerActive",
        "BelltownHouseUnlocked", "BelltownHousePaintComplete", "BelltownFurnishingDesk",
        "BelltownFurnishingFairyLights", "BelltownFurnishingGramaphone", "BelltownFurnishingSpa",
        "BelltownFurnishingSpaAvailable", "BelltownHouseFlagInstalled", "BelltownHouseColour",
        // World since the story steps of the shared wishes, see StorySteps
        "BallowMovedToDivingBell", "BelltownCouriersOpenedBay",
        // The flea caravan is where the wish that moves it was done
        "CaravanTroupeLocation",
        // Fleas, world since 2026-12-27: each character of an older world has its own, and the world gets all of them
        "CaravanLechSaved", "CaravanLechReturnedToCaravan", "MetTroupeHunterWild", "tamedGiantFlea", "uncagedGiantFlea"
    ];

    /// <summary>Whether a missing world value of this name is unknown, not to be taken away.</summary>
    private static bool IsSharedSince(string name) =>
        SharedSinceQuests.Contains(name) || name.StartsWith("SavedFlea_", StringComparison.Ordinal);

    private static void ResetUnknownWorldValues(
        PlayerData pd, SceneData? sceneData, IReadOnlyDictionary<ushort, byte[]> world
    ) {
        var newGame = new PlayerData();

        foreach (var (name, index) in SaveDataMapping.PlayerDataIndices) {
            if (name == null || world.ContainsKey(index) || IsSharedSince(name) || !IsSyncedWorld(index) ||
                !PlayerDataFields.TryGetValue(name, out var field)) {
                continue;
            }

            try {
                var was = field.GetValue(pd);
                var value = field.GetValue(newGame);
                if (EncodeSaveDataValue(name, was).SequenceEqual(EncodeSaveDataValue(name, value))) continue;

                field.SetValue(pd, value);
                LogWorldReset(name, null, was);
            } catch (Exception e) {
                Logger.Warn($"Could not reset the world value '{name}':\n{e}");
            }
        }

        if (sceneData == null) return;

        RemoveUnknownItems(sceneData.persistentBools.scenes, SaveDataMapping.PersistentBoolIndices, world);
        RemoveUnknownItems(sceneData.persistentInts.scenes, SaveDataMapping.PersistentIntIndices, world);
    }

    private static void RemoveUnknownItems<T>(
        Dictionary<string, Dictionary<string, PersistentItemData<T>>> scenes,
        BiLookup<PersistentItemKey, ushort> indices,
        IReadOnlyDictionary<ushort, byte[]> world
    ) where T : struct {
        foreach (var scene in scenes) {
            foreach (var item in scene.Value.Values.ToList()) {
                // Untouched, as in a new game: nothing to take back
                if (EqualityComparer<T>.Default.Equals(item.Value, default)) continue;

                var key = new PersistentItemKey { Id = item.ID, SceneName = item.SceneName };
                if (!indices.TryGetValue(key, out var index) || world.ContainsKey(index) ||
                    !IsSyncedWorld(index)) {
                    continue;
                }

                scene.Value.Remove(item.ID);
                LogWorldReset(item.ID, item.SceneName, item.Value);
            }
        }
    }

    private static void LogWorldReset(string name, string? scene, object? old) => TestEventLog.Log(
        "world_value_reset", ("name", name), ("scene", scene), ("old", SaveUpdateEventLog.FormatValue(old))
    );

    private static bool IsSyncedWorld(ushort index) {
        var mapping = SaveDataMapping.Instance;
        if (!mapping.IsWorldIndex(index)) return false;

        if (mapping.PlayerDataIndices.TryGetValue(index, out var name)) {
            return name != null && mapping.PlayerDataVarProperties.TryGetValue(name, out var pd) && pd.Sync;
        }

        if (mapping.PersistentBoolIndices.TryGetValue(index, out var boolKey)) {
            return mapping.PersistentBoolVarProperties.TryGetValue(boolKey, out var b) && b.Sync;
        }

        return mapping.PersistentIntIndices.TryGetValue(index, out var intKey) &&
               mapping.PersistentIntVarProperties.TryGetValue(intKey, out var i) && i.Sync;
    }

    /// <summary>Milliseconds per frame that the check of the world values may take while the game goes on.</summary>
    private const double GapSliceMs = 2;

    private static List<ushort>? _worldIndices;

    /// <summary>The encoded values of a new game, filled as they are asked for.</summary>
    private static readonly Dictionary<ushort, byte[]> NewGameValues = new();

    private static PlayerData? _newGame;

    private bool _gapCheckRuns;
    private int _gapsSent;
    private int _gapsRefused;

    private static byte[] NewGameValue(ushort index, string name) {
        if (!NewGameValues.TryGetValue(index, out var value)) {
            _newGame ??= new PlayerData();
            value = EncodeSaveDataValue(name, PlayerDataFields[name].GetValue(_newGame));
            NewGameValues[index] = value;
        }

        return value;
    }

    /// <summary>
    /// The server's world depends on the live sync alone, so with every save all world values of the game are compared
    /// with what the server is known to have, and what is missing or different is sent the normal way (with its rules).
    /// Every value sent here is a gap of the live sync: <c>world_gap_sent</c>. All at once, for the save on the way out;
    /// the other saves use <see cref="StartWorldGapCheck"/>.
    /// </summary>
    public void SendWorldGaps() {
        var check = CheckWorldGaps(double.MaxValue);
        while (check.MoveNext()) { }
    }

    /// <summary>The same spread over frames. Does nothing while one runs.</summary>
    private void StartWorldGapCheck() {
        if (_gapCheckRuns) return;

        _gapCheckRuns = true;
        MonoBehaviourUtil.Instance.StartCoroutine(Sliced());
        return;

        IEnumerator Sliced() {
            try {
                var check = CheckWorldGaps(GapSliceMs);
                while (check.MoveNext()) yield return null;
            } finally {
                _gapCheckRuns = false;
            }
        }
    }

    private bool CanCheckWorldGaps() =>
        _netClient.IsConnected && !_sessionEnded && !_joinPending && !_applyingOverlay && HoldsLoadedCharacter &&
        !Spectate.WorldSpectator.IsSpectating &&
        PlayerData.instance is { } pd && SceneData.instance != null &&
        !global::GameManager.IsMemoryScene(pd.mapZone);

    private IEnumerator CheckWorldGaps(double sliceMs) {
        if (!CanCheckWorldGaps()) yield break;

        var watch = Stopwatch.StartNew();
        _worldIndices ??= SaveDataMapping.PlayerDataIndices.Select(p => p.Value)
            .Concat(SaveDataMapping.PersistentBoolIndices.Select(p => p.Value))
            .Concat(SaveDataMapping.PersistentIntIndices.Select(p => p.Value))
            .Where(IsSyncedWorld)
            .ToList();
        _gapsSent = _gapsRefused = 0;
        var frames = 1;
        var total = 0.0;
        var slowest = 0.0;
        var next = 0;
        while (next < _worldIndices.Count) {
            CheckWorldValue(_worldIndices[next++]);
            if (next >= _worldIndices.Count || watch.Elapsed.TotalMilliseconds < sliceMs) continue;

            var slice = watch.Elapsed.TotalMilliseconds;
            total += slice;
            slowest = System.Math.Max(slowest, slice);
            frames++;
            yield return null;

            if (!CanCheckWorldGaps()) yield break;
            watch.Restart();
        }

        var last = watch.Elapsed.TotalMilliseconds;
        TestEventLog.Log(
            "world_gap_check", ("sent", _gapsSent), ("refused", _gapsRefused),
            ("ms", System.Math.Round(total + last, 2)), ("slowestMs", System.Math.Round(System.Math.Max(slowest, last), 2)),
            ("frames", frames)
        );
    }

    private void CheckWorldValue(ushort index) {
        var pd = PlayerData.instance;
        try {
            if (!IsSyncedWorld(index) || IsSemiPersistentIndex(index)) return;

            string? name = null;
            string? scene = null;
            if (SaveDataMapping.PlayerDataIndices.TryGetValue(index, out var variable)) {
                name = variable;
                // Each game's own roll, and each player's own wake-up
                if (name == null || SaveDataMapping.SharedRolls.Contains(name) || name == Act3Personal.WokeUp ||
                    // Changed as anybody likes: a value of the own game that was missed must not come back
                    SaveDataMapping.Instance.PlayerDataVarProperties.TryGetValue(name, out var free) &&
                    free.Merge == "free") {
                    return;
                }
            }

            var own = GetOwnBytes(index);
            if (own == null) return;

            _knownServerValues.TryGetValue(index, out var server);
            if (server != null) {
                if (OverlayValuesEqual(index, own, server)) return;
            } else if (name != null) {
                if (own.SequenceEqual(NewGameValue(index, name))) return;
            } else if (DecodeForLog(index, own) is false or 0) {
                return;
            }

            var value = DecodeForLog(index, own);
            // Lists are sent as what was added, which is not known here. Fast travel is a union on the server
            if (name != null && value is not (bool or int or float or string or Enum or FastTravelLocationData)) {
                return;
            }

            // Never lower, whoever it is: the own game may just not have caught up
            if (server != null && value is not FastTravelLocationData && IsAhead(DecodeForLog(index, server), value)) {
                _gapsRefused++;
                return;
            }

            if (name != null) {
                var before = _knownServerValues.TryGetValue(index, out var was) ? was : null;
                var field = PlayerDataFields[name];
                var current = field.GetValue(pd);
                CheckSendSaveUpdate(name, current, () => EncodeSaveDataValue(name, current));
                if (!_knownServerValues.TryGetValue(index, out var now) || ReferenceEquals(now, before)) {
                    _gapsRefused++;
                    return;
                }
            } else {
                TryGetItemKey(index, out var key);
                name = key.Id;
                scene = key.SceneName;
                var higher = server == null || IsAhead(value, DecodeForLog(index, server));
                var ignoreSceneHost =
                    SaveDataMapping.PersistentBoolVarProperties.TryGetValue(key, out var props) && props.IgnoreSceneHost ||
                    SaveDataMapping.PersistentIntVarProperties.TryGetValue(key, out props) && props.IgnoreSceneHost;
                // Never lower; anything else only where this player may change it outside the room
                if (!higher || !IsHostingServer && !ignoreSceneHost && value is not (true or int)) {
                    _gapsRefused++;
                    return;
                }

                _netClient.UpdateManager.SetSaveUpdate(index, own, false);
                _knownServerValues[index] = own;
            }

            _gapsSent++;
            TestEventLog.Log(
                "world_gap_sent", ("name", name), ("scene", scene), ("own", SaveUpdateEventLog.FormatValue(value)),
                ("server", server == null ? null : SaveUpdateEventLog.FormatValue(DecodeForLog(index, server)))
            );
        } catch (Exception e) {
            Logger.Debug($"Could not check the world value {index}: {e.Message}");
        }
    }

    /// <summary>
    /// Apply the known world values of the host (the snapshot and the updates received since) to the live PlayerData and
    /// SceneData. World items that the host has no value for are not touched (decision D4). Logs
    /// <c>world_overlay_applied</c>, <c>world_overlay_diff</c> and <c>story_bundle_overlay</c>.
    /// </summary>
    /// <param name="phase">"slot_loaded" or "first_scene".</param>
    private void ApplyHostWorld(string phase) {
        var applied = 0;
        var differs = 0;
        var ownExtra = 0;
        var bundleKeys = 0;
        var bundleDiffers = 0;
        var bundleOwnExtra = 0;

        var diffEntries = new List<(ushort Index, byte[] Own, byte[] Host, bool Bundle)>();
        _overlayAheadScenes.Clear();

        _applyingOverlay = true;
        try {
            foreach (var (index, hostValue) in _knownServerValues.ToList()) {
                if (!SaveDataMapping.IsWorldIndex(index)) {
                    continue;
                }

                var isBundle = SaveDataMapping.IsStoryBundleIndex(index);
                byte[]? own = null;
                try {
                    own = GetOwnBytes(index);
                } catch (Exception e) {
                    Logger.Debug($"Could not read own value of save data index {index}: {e.Message}");
                }

                var differ = own != null && !OverlayValuesEqual(index, own, hostValue);
                var ahead = false;
                if (differ) {
                    differs++;
                    ahead = IsAhead(DecodeForLog(index, own!), DecodeForLog(index, hostValue));
                    if (ahead) {
                        ownExtra++;
                        if (SaveDataMapping.Instance.PersistentBoolIndices.TryGetValue(index, out var aheadKey) &&
                            IsPassageItem(aheadKey.Id)) {
                            _overlayAheadScenes.Add(global::GameManager.GetBaseSceneName(aheadKey.SceneName));
                        }
                    }

                    diffEntries.Add((index, own!, hostValue, isBundle));
                }

                if (isBundle) {
                    bundleKeys++;
                    if (differ) {
                        bundleDiffers++;
                        if (ahead) {
                            bundleOwnExtra++;
                        }
                    }
                }

                // A town or house that is further along than the world's is never taken back: the gap check raises the
                // world's
                if (ahead && SaveDataMapping.PlayerDataIndices.TryGetValue(index, out var shared) && shared != null &&
                    IsSharedSince(shared) &&
                    SaveDataMapping.Instance.PlayerDataVarProperties.TryGetValue(shared, out var sharedProps) &&
                    sharedProps.Merge != "free") {
                    continue;
                }

                // A single invalid value should not stop the player from entering the game
                try {
                    UpdateSaveWithData(index, hostValue, false);
                    applied++;
                } catch (Exception e) {
                    Logger.Warn($"Could not apply save data with index {index}, skipping:\n{e}");
                }
            }
        } finally {
            _applyingOverlay = false;
        }

        // The story bundle diffs first, so that the rate limit only drops ordinary diffs. One line per counted diff
        foreach (var entry in diffEntries.Where(e => e.Bundle).Concat(diffEntries.Where(e => !e.Bundle))) {
            LogOverlayDiff(entry.Index, entry.Own, entry.Host);
        }

        LogFastTravel("overlay_" + phase, _knownServerValues);
        TestEventLog.Log(
            "world_overlay_applied",
            ("phase", phase),
            ("applied", applied),
            ("differs", differs),
            ("ownExtra", ownExtra)
        );
        TestEventLog.Log(
            "story_bundle_overlay",
            ("phase", phase),
            ("keys", bundleKeys),
            ("differs", bundleDiffers),
            ("ownExtra", bundleOwnExtra)
        );
    }

    /// <summary>
    /// Log the test event <c>fast_travel_state</c>: the number of fast travel locations of the host's value in the
    /// given values (-1 if absent) and of the own live value, so that a missing or empty transfer can be told apart.
    /// </summary>
    private static void LogFastTravel(string stage, IReadOnlyDictionary<ushort, byte[]> values) {
        try {
            var index = SaveDataMapping.PlayerDataIndices.TryGetValue("DiscoveredLocations", out var i) ? (int) i : -1;
            byte[]? host = null;
            var present = index >= 0 && values.TryGetValue((ushort) index, out host);
            var own = PlayerData.instance?.DiscoveredLocations?.GetValidNames().Count ?? -1;
            TestEventLog.Log(
                "fast_travel_state",
                ("stage", stage),
                ("index", index),
                ("inValues", present),
                ("hostLocations", present ? FastTravelJson.Count(host) : -1),
                ("ownLocations", own),
                ("sync", SaveDataMapping.PlayerDataVarProperties.TryGetValue("DiscoveredLocations", out var p) && p.Sync),
                ("jsonField", JsonFields.ContainsKey("DiscoveredLocations"))
            );
        } catch (Exception e) {
            Logger.Debug($"Could not log fast travel state: {e.Message}");
        }
    }

    /// <summary>
    /// Log the rate limited test event <c>world_overlay_diff</c> for a world value that the host's value replaces.
    /// </summary>
    private void LogOverlayDiff(ushort index, byte[] own, byte[] host) {
        string key;
        string? scene = null;
        if (SaveDataMapping.PlayerDataIndices.TryGetValue(index, out var name)) {
            key = name ?? "";
        } else if (TryGetItemKey(index, out var itemKey)) {
            key = itemKey.Id;
            scene = itemKey.SceneName;
        } else {
            return;
        }

        OverlayDiffLog.Log(
            ("key", key),
            ("scene", scene),
            ("own", SaveUpdateEventLog.FormatValue(DecodeForLog(index, own))),
            ("host", SaveUpdateEventLog.FormatValue(DecodeForLog(index, host))),
            ("storyBundle", SaveDataMapping.IsStoryBundleIndex(index))
        );
    }

    /// <summary>
    /// Hook on the <c>SaveGameData(PlayerData, SceneData)</c> constructor, the sink of every save path (autosave,
    /// manual saves, restore points, return to menu), or null if not registered.
    /// </summary>
    private Hook? _saveGameDataHook;

    /// <summary>Whether the data of the game is that of the character of a session.</summary>
    public bool HasSessionCharacter => _loadedSlot > 0 && MultiplayerSaveLocation.IsWorldCacheActive &&
                                       PlayerData.instance != null && GetSlot(PlayerData.instance) == _loadedSlot;

    /// <summary>Raised on the main thread for every save of the game while the character of a session is loaded.</summary>
    public event System.Action<PlayerData>? Saving;

    /// <summary>
    /// Register the hooks on saving and on the start of Act 3.
    /// </summary>
    private void RegisterSaveHooks() {
        _saveGameDataHook?.Dispose();
        _saveGameDataHook = null;
        _startAct3Hook?.Dispose();
        _startAct3Hook = null;

        try {
            _startAct3Hook = new Hook(
                typeof(global::GameManager).GetMethod("StartAct3", BindingFlags.Instance | BindingFlags.NonPublic),
                (Action<Action<global::GameManager>, global::GameManager>) OnStartAct3
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook the start of Act 3:\n{e}");
        }

        try {
            var constructor = typeof(SaveGameData).GetConstructor([typeof(PlayerData), typeof(SceneData)]);
            if (constructor == null) {
                Logger.Warn("Could not find the SaveGameData(PlayerData, SceneData) constructor");
                return;
            }

            _saveGameDataHook = new Hook(
                constructor,
                (Action<Action<SaveGameData, PlayerData, SceneData>, SaveGameData, PlayerData, SceneData>)
                OnSaveGameDataConstructed
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook the SaveGameData constructor:\n{e}");
        }
    }

    /// <summary>Who plays the start of Act 3 gets its changes from the game.</summary>
    private void OnStartAct3(Action<global::GameManager> orig, global::GameManager self) {
        orig(self);
        if (_loadedSlot > 0 && MultiplayerSaveLocation.IsWorldCacheActive) Act3Personal.Mark(PlayerData.instance);
    }

    private void OnSaveGameDataConstructed(
        Action<SaveGameData, PlayerData, SceneData> orig,
        SaveGameData self,
        PlayerData playerData,
        SceneData sceneData
    ) {
        if (_loadedSlot > 0 && MultiplayerSaveLocation.IsWorldCacheActive && playerData != null && ReferenceEquals(playerData, PlayerData.instance) &&
            HoldsLoadedCharacter) {
            try {
                StartWorldGapCheck();
                Saving?.Invoke(playerData);
            } catch (Exception e) {
                Logger.Error($"Error at the save of the character:\n{e}");
            }
        }

        orig(self, playerData!, sceneData);
    }

    /// <summary>
    /// The session ends for this player (quit, kicked, connection gone): no more world changes are sent, and a memory that may be left for good is left. The next save keeps that.
    /// </summary>
    /// <param name="reason">Why, for the log.</param>
    public void EndSession(string reason) {
        if (_sessionEnded || _loadedSlot == 0) return;

        _sessionEnded = true;
        var playerData = PlayerData.instance;
        if (playerData == null || !HoldsLoadedCharacter) return;

        LeaveMemory(playerData, reason);
    }

    /// <summary>
    /// Whether the own and the host's value of a world key are the same value. The encoded bytes of persistent ints
    /// may differ in length between the server and the own save, so scalar values are compared decoded.
    /// </summary>
    private static bool OverlayValuesEqual(ushort index, byte[] own, byte[] host) {
        if (own.SequenceEqual(host)) {
            return true;
        }

        var ownValue = DecodeForLog(index, own);
        var hostValue = DecodeForLog(index, host);
        if (ownValue is byte[] || hostValue is byte[]) {
            return false;
        }

        if (ownValue is null || hostValue is null) {
            return ownValue is null && hostValue is null;
        }

        return ownValue is bool or int or float or string or Enum && ownValue.Equals(hostValue);
    }

    /// <summary>
    /// Whether the own value is further along than the host's: a bool that is true while the host's is false, or a
    /// larger int.
    /// </summary>
    private static bool IsAhead(object? own, object? host) {
        return (own, host) switch {
            (bool ownBool, bool hostBool) => ownBool && !hostBool,
            (int ownInt, int hostInt) => ownInt > hostInt,
            (float ownSingle, float hostSingle) => ownSingle > hostSingle,
            (Enum ownState, Enum hostState) => Convert.ToInt32(ownState) > Convert.ToInt32(hostState),
            _ => false
        };
    }

    /// <summary>
    /// Decode an encoded value of the given save data index for comparison and logging.
    /// </summary>
    private static object? DecodeForLog(ushort index, byte[] encoded) {
        try {
            if (SaveDataMapping.PlayerDataIndices.TryGetValue(index, out var name)) {
                return DecodeSaveDataValue(name, encoded);
            }

            if (SaveDataMapping.PersistentBoolIndices.ContainsSecond(index)) {
                return encoded.Length > 0 && encoded[0] == 1;
            }

            if (SaveDataMapping.PersistentIntIndices.ContainsSecond(index) && encoded.Length > 0) {
                return encoded[0] == 255 ? -1 : encoded[0];
            }
        } catch (Exception) {
            // Falls through to the raw value
        }

        return encoded;
    }

    /// <summary>
    /// Get the key of a persistent item or geo rock by its save data index.
    /// </summary>
    private static bool TryGetItemKey(ushort index, out PersistentItemKey itemKey) {
        return SaveDataMapping.PersistentBoolIndices.TryGetValue(index, out itemKey) ||
               SaveDataMapping.PersistentIntIndices.TryGetValue(index, out itemKey) ||
               SaveDataMapping.GeoRockIndices.TryGetValue(index, out itemKey);
    }

    /// <summary>
    /// Get the current own value of a PlayerData field or persistent item as encoded bytes.
    /// </summary>
    /// <param name="index">The save data index.</param>
    /// <returns>The encoded value, or null if the value does not exist in the loaded save (an item that the save never
    /// stored).</returns>
    private static byte[]? GetOwnBytes(ushort index) {
        if (SaveDataMapping.PlayerDataIndices.TryGetValue(index, out var name)) {
            if (name == null || !PlayerDataFields.TryGetValue(name, out var field)) {
                return null;
            }

            return EncodeSaveDataValue(name, field.GetValue(PlayerData.instance));
        }

        var sceneData = SceneData.instance;
        if (sceneData == null) {
            return null;
        }

        if (SaveDataMapping.PersistentBoolIndices.TryGetValue(index, out var boolKey)) {
            return sceneData.persistentBools.TryGetValue(boolKey.SceneName, boolKey.Id, out var b) && b != null
                ? BitConverter.GetBytes(b.Value)
                : null;
        }

        if (SaveDataMapping.PersistentIntIndices.TryGetValue(index, out var intKey)) {
            return sceneData.persistentInts.TryGetValue(intKey.SceneName, intKey.Id, out var i) && i != null
                ? [unchecked((byte) i.Value)]
                : null;
        }

        return null;
    }

    /// <summary>
    /// Update the local save with the given data (index and encoded value).
    /// </summary>
    /// <param name="index">The index of the save data.</param>
    /// <param name="encodedValue">A byte array containing the encoded value of the save data.</param>
    /// <param name="logEvent">Whether to log the <c>save_update_received</c> test event (false for the full save
    /// that is applied when joining).</param>
    /// <exception cref="NotImplementedException">Thrown when the type belonging to the save data cannot be decoded
    /// due to a missing implementation.</exception>
    private void UpdateSaveWithData(ushort index, byte[] encodedValue, bool logEvent) {
        _knownServerValues[index] = encodedValue;

        // A joining client has not loaded its own save yet (or the overlay is not final): the value is applied with
        // the overlay, not to whatever save is currently loaded
        if (_joinPending && !_applyingOverlay) {
            return;
        }

        var pd = PlayerData.instance;
        var sceneData = SceneData.instance;

        if (SaveDataMapping.PlayerDataIndices.TryGetValue(index, out var name)) {
            // A boss defeat flag shared by the server (we were in the scene of the kill) is applied even when hosting
            var isSharedDefeat = SaveDataMapping.IsSharedDefeatValue(name, encodedValue);
            if (!isSharedDefeat && CheckPlayerSpecificHosting(SaveDataMapping.PlayerDataVarProperties, name)) {
                return;
            }

            Logger.Debug($"Received save update ({index}, {name})");

            if (name == BeastPlace.Field && !_applyingOverlay && _beastPlace.Park(IsRiding(pd), encodedValue)) {
                TestEventLog.Log("beast_place_waits", ("travelling", pd.travelling), ("teleporting", pd.IsTeleporting));
                return;
            }

            var decodedObject = DecodeSaveDataValue(name, encodedValue);

            if (name == MemoryLeave.LateFlag && decodedObject is bool lateValue && _memoryLeave.ParkLateFlag(
                    pd, UnityEngine.SceneManagement.SceneManager.GetActiveScene().name, lateValue
                )) {
                TestEventLog.Log("memory_flag_held", ("flag", name), ("memory", pd.respawnScene));
                return;
            }

            if (logEvent) {
                LogSaveUpdateReceived(
                    index,
                    name,
                    null,
                    decodedObject,
                    SaveDataMapping.PlayerDataVarProperties.TryGetValue(name, out var receivedVarProps)
                        ? receivedVarProps.SyncType
                        : null
                );
            }

            // Waking up in Act 3: nobody is put back to sleep, and who has the opening to see keeps it
            if (name == Act3Personal.WokeUp && (decodedObject is false || OwnOpeningRuns?.Invoke() == true)) return;

            if (JsonFields.TryGetValue(name, out var jsonField)) {
                // An empty value would wipe the field, so it is ignored
                if (decodedObject != null) {
                    // First set the new JSON value, so we don't trigger an update and subsequently a feedback loop
                    _jsonValues[name] = JsonUtil.ToJson(decodedObject, jsonField.FieldType);
                    jsonField.SetValue(pd, decodedObject);
                }

                return;
            }

            switch (decodedObject) {
                case bool decodedBool:
                    var wasSet = pd.GetBool(name);
                    _lastPlayerData?.SetBool(name, decodedBool);
                    pd.SetBool(name, decodedBool);
                    if (decodedBool && !wasSet) {
                        _room.ApplyPlayerDataBool(name, _applyingOverlay);
                        // Live only: who joins an Act 3 world knows it
                        if (name == Act3Personal.ActFlag && logEvent && !_applyingOverlay) ActThreeArrived?.Invoke();
                    }

                    break;
                case float decodedFloat:
                    _lastPlayerData?.SetFloat(name, decodedFloat);
                    pd.SetFloat(name, decodedFloat);
                    break;
                case int decodedInt:
                    _lastPlayerData?.SetInt(name, decodedInt);
                    pd.SetInt(name, decodedInt);
                    break;
                case long decodedLong:
                    _lastPlayerData?.SetVariable(name, decodedLong);
                    pd.SetVariable(name, decodedLong);
                    break;
                case ulong decodedULong:
                    _lastPlayerData?.SetVariable(name, decodedULong);
                    pd.SetVariable(name, decodedULong);
                    break;
                case uint decodedUInt:
                    _lastPlayerData?.SetVariable(name, decodedUInt);
                    pd.SetVariable(name, decodedUInt);
                    break;
                case short decodedShort:
                    _lastPlayerData?.SetVariable(name, decodedShort);
                    pd.SetVariable(name, decodedShort);
                    break;
                case ushort decodedUShort:
                    _lastPlayerData?.SetVariable(name, decodedUShort);
                    pd.SetVariable(name, decodedUShort);
                    break;
                case double decodedDouble:
                    _lastPlayerData?.SetVariable(name, decodedDouble);
                    pd.SetVariable(name, decodedDouble);
                    break;
                case string decodedString:
                    _lastPlayerData?.SetString(name, decodedString);
                    pd.SetString(name, decodedString);
                    break;
                case null:
                    // Unset strings (e.g. HeroCorpseScene without a corpse) decode to null
                    if (SaveDataMapping.Instance.PlayerDataVarProperties.TryGetValue(name, out var nullVarProps)
                        && nullVarProps.VarType == typeof(string).FullName) {
                        _lastPlayerData?.SetString(name, null!);
                        pd.SetString(name, null!);
                    }

                    break;
                case Vector2 decodedVec2:
                    _lastPlayerData?.SetVariable(name, decodedVec2);
                    pd.SetVariable(name, decodedVec2);
                    break;
                case Vector3 decodedVec3:
                    _lastPlayerData?.SetVector3(name, decodedVec3);
                    pd.SetVector3(name, decodedVec3);
                    break;
                case List<string> decodedStringList:
                    // First set the new string list hash, so we don't trigger an update and subsequently a feedback
                    // loop
                    _listHashes[name] = GetListHashCode(decodedStringList);
                    _lastPlayerData?.SetVariable(name, (List<string>) GetCompoundCopy(decodedStringList));
                    pd.SetVariable(name, decodedStringList);
                    break;
                case List<Vector3> decodedVec3List:
                    // First set the new string list hash, so we don't trigger an update and subsequently a feedback
                    // loop
                    _listHashes[name] = GetListHashCode(decodedVec3List);
                    _lastPlayerData?.SetVariable(name, (List<Vector3>) GetCompoundCopy(decodedVec3List));
                    pd.SetVariable(name, decodedVec3List);
                    break;
                case MapZone decodedMapZone:
                    _lastPlayerData?.SetVariable(name, decodedMapZone);
                    pd.SetVariable(name, decodedMapZone);
                    break;
                case List<int> decodedIntList:
                    // First set the new string list hash, so we don't trigger an update and subsequently a feedback
                    // loop
                    _listHashes[name] = GetListHashCode(decodedIntList);
                    _lastPlayerData?.SetVariable(name, (List<int>) GetCompoundCopy(decodedIntList));
                    pd.SetVariable(name, decodedIntList);
                    break;
                case byte[] decodedBytes: {
                    var copy = decodedBytes.ToArray();
                    _lastPlayerData?.SetVariable(name, copy.ToArray());
                    pd.SetVariable(name, copy);
                    break;
                }
                case HashSet<string> decodedHashSet: {
                    _listHashes[name] = GetListHashCode(decodedHashSet);
                    _lastPlayerData?.SetVariable(name, (HashSet<string>) GetCompoundCopy(decodedHashSet));
                    pd.SetVariable(name, decodedHashSet);
                    break;
                }
                default: {
                    if (decodedObject.GetType().IsEnum) {
                        // Not SetVariable: with a boxed value its type is object, which the game drops without a word
                        var enumField = PlayerDataFields[name];
                        if (_lastPlayerData != null) enumField.SetValue(_lastPlayerData, decodedObject);
                        enumField.SetValue(pd, decodedObject);
                    } else {
                        throw new ArgumentException($"Could not decode type: {decodedObject.GetType()}");
                    }

                    break;
                }
            }
        }

        if (SaveDataMapping.GeoRockIndices.TryGetValue(index, out var itemData)) {
            var value = encodedValue[0];

            Logger.Debug($"Received geo rock save update: {itemData.Id}, {itemData.SceneName}, {value}");

            if (logEvent) {
                LogSaveUpdateReceived(index, itemData.Id, itemData.SceneName, value, SaveDataMapping.SyncType.Server);
            }

            foreach (var persistentFsmData in _persistentFsmData) {
                if (persistentFsmData.Owner == null || !persistentFsmData.IsInt) {
                    continue;
                }

                var existingItemData = persistentFsmData.PersistentItemKey;

                if (existingItemData.Id == itemData.Id && existingItemData.SceneName == itemData.SceneName) {
                    persistentFsmData.SetCurrentInt.Invoke(value);
                    persistentFsmData.LastIntValue = value;
                    persistentFsmData.EntryValue = null;
                }
            }

            sceneData.SaveMyState(
                new GeoRockData {
                    id = itemData.Id,
                    sceneName = itemData.SceneName,
                    hitsLeft = value
                }
            );
        } else if (SaveDataMapping.PersistentBoolIndices.TryGetValue(index, out itemData)) {
            if (CheckPlayerSpecificHosting(SaveDataMapping.PersistentBoolVarProperties, itemData)) {
                return;
            }

            var value = encodedValue[0] == 1;

            Logger.Debug($"Received persistent bool save update: {itemData.Id}, {itemData.SceneName}, {value}");

            if (logEvent) {
                LogSaveUpdateReceived(
                    index,
                    itemData.Id,
                    itemData.SceneName,
                    value,
                    SaveDataMapping.PersistentBoolVarProperties.TryGetValue(itemData, out var boolVarProps)
                        ? boolVarProps.SyncType
                        : null
                );
            }

            // An enemy can keep a bool and an int under the same name
            foreach (var persistentFsmData in _persistentFsmData) {
                if (persistentFsmData.Owner == null || persistentFsmData.IsInt) {
                    continue;
                }

                var existingItemData = persistentFsmData.PersistentItemKey;

                if (existingItemData.Id == itemData.Id && existingItemData.SceneName == itemData.SceneName) {
                    Logger.Debug($"Setting last bool value for {existingItemData} to {value}");
                    ShowBool(persistentFsmData, value);
                }
            }

            sceneData.persistentBools.TryGetValue(itemData.SceneName, itemData.Id, out var existingItem);
            sceneData.persistentBools.SetValue(CreateSceneItem(existingItem, itemData, value));
        } else if (SaveDataMapping.PersistentIntIndices.TryGetValue(index, out itemData)) {
            if (CheckPlayerSpecificHosting(SaveDataMapping.PersistentIntVarProperties, itemData)) {
                return;
            }

            var value = (int) encodedValue[0];
            // Add a special case for the -1 value that some persistent ints might have
            // 255 is never used in the byte space, so we use it for compact networking
            if (value == 255) {
                value = -1;
            }

            Logger.Debug($"Received persistent int save update: {itemData.Id}, {itemData.SceneName}, {value}");

            if (logEvent) {
                LogSaveUpdateReceived(
                    index,
                    itemData.Id,
                    itemData.SceneName,
                    value,
                    SaveDataMapping.PersistentIntVarProperties.TryGetValue(itemData, out var intVarProps)
                        ? intVarProps.SyncType
                        : null
                );
            }

            foreach (var persistentFsmData in _persistentFsmData) {
                if (persistentFsmData.Owner == null || !persistentFsmData.IsInt) {
                    continue;
                }

                var existingItemData = persistentFsmData.PersistentItemKey;

                if (existingItemData.Id == itemData.Id && existingItemData.SceneName == itemData.SceneName) {
                    ShowInt(persistentFsmData, value);
                }
            }

            sceneData.persistentInts.TryGetValue(itemData.SceneName, itemData.Id, out var existingItem);
            sceneData.persistentInts.SetValue(CreateSceneItem(existingItem, itemData, value));
        }
    }

    #region Semi-persistent reset

    /// <summary>
    /// Hook for <c>GameManager.ResetSemiPersistentItems</c>, which the bench rest calls (and nothing else but the
    /// death sequence, see <see cref="_deathSequenceDepth"/>).
    /// </summary>
    private Hook? _semiResetHook;

    /// <summary>Hook for <c>GameManager.TimePasses</c>, which rolls who is where.</summary>
    private Hook? _timePassesHook;

    /// <summary>
    /// Hook for <c>GameManager.PlayerDead</c>, whose coroutine resets the semi-persistent items of the local player
    /// (twice) as part of dying. That is local only: one player dying does not respawn the enemies of the others.
    /// </summary>
    private Hook? _playerDeadHook;

    /// <summary>
    /// The number of running death sequences (PlayerDead coroutines), during which a semi reset is not a bench rest.
    /// </summary>
    private static int _deathSequenceDepth;

    /// <summary>
    /// Whether the semi reset in progress was received from another player, so it is not sent again.
    /// </summary>
    private bool _applyingRemoteSemiReset;

    /// <summary>
    /// How long a pending respawn reset stays armed at most, in seconds of unscaled time.
    /// </summary>
    private const float RespawnResetMaxAge = 20f;

    /// <summary>
    /// How long the hero must be free before a pending respawn reset is dropped, in seconds of unscaled time.
    /// </summary>
    private const float RespawnResetFreeGrace = 0.5f;

    /// <summary>
    /// The unscaled time at which the death sequence ended and the respawn reset was armed, or a negative value if
    /// none is pending. Respawning at a bench makes the bench FSM call <c>ResetSemiPersistentItems</c> once more
    /// while the hero is still held (sitting), which must not count as a rest. Cleared as soon as that reset has
    /// been skipped, when the hero is free again (a respawn without a bench, so a later real rest is shared), or
    /// after <see cref="RespawnResetMaxAge"/>.
    /// </summary>
    private static float _respawnResetArmedAt = -1f;

    /// <summary>
    /// What put the hero on a bench without resting while a respawn reset is pending: "respawn" (after a death) or
    /// "join" (loading the save when joining, where the game's reset does not run at all).
    /// </summary>
    private static string _respawnResetReason = "respawn";

    /// <summary>
    /// The unscaled time since which the hero has been free (alive, not respawning, not held and not at a bench)
    /// while a respawn reset is pending, or a negative value.
    /// </summary>
    private static float _respawnHeroFreeSince = -1f;

    private void RegisterSemiResetHooks() {
        DeregisterSemiResetHooks();
        _deathSequenceDepth = 0;
        _respawnResetArmedAt = -1f;
        EventHooks.HeroControllerUpdate += OnHeroUpdateForRespawnReset;

        try {
            _semiResetHook = new Hook(
                typeof(global::GameManager).GetMethod(nameof(global::GameManager.ResetSemiPersistentItems)),
                (Action<Action<global::GameManager>, global::GameManager>) OnResetSemiPersistentItems
            );
            _playerDeadHook = new Hook(
                typeof(global::GameManager).GetMethod(nameof(global::GameManager.PlayerDead)),
                (Func<Func<global::GameManager, float, System.Collections.IEnumerator>, global::GameManager, float,
                    System.Collections.IEnumerator>) OnPlayerDead
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook the semi-persistent reset, bench resets are not shared:\n{e}");
        }

        try {
            _timePassesHook = new Hook(
                typeof(global::GameManager).GetMethod(nameof(global::GameManager.TimePasses)),
                (Action<Action<global::GameManager>, global::GameManager>) OnTimePasses
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook the passing of time, rolls are not shared:\n{e}");
        }
    }

    /// <summary>
    /// The game just rolled who is where (e.g. whether the Skull Tyrant invades Bone Bottom): while connected, a guest
    /// takes the hosting player's rolls back.
    /// </summary>
    private void OnTimePasses(Action<global::GameManager> orig, global::GameManager self) {
        orig(self);
        if (!_netClient.IsConnected || IsHostingServer || _countsRolls || _joinPending || _sessionEnded) return;

        try {
            var taken = 0;
            foreach (var name in SaveDataMapping.SharedRolls) {
                if (!SaveDataMapping.PlayerDataIndices.TryGetValue(name, out var index) ||
                    !_knownServerValues.TryGetValue(index, out var known)) continue;

                UpdateSaveWithData(index, known, false);
                taken++;
            }

            if (taken > 0) TestEventLog.Log("world_rolls_restored", ("count", taken));
        } catch (Exception e) {
            Logger.Warn($"Could not take over the host's rolls:\n{e}");
        }
    }

    private void DeregisterSemiResetHooks() {
        _semiResetHook?.Dispose();
        _semiResetHook = null;
        _timePassesHook?.Dispose();
        _timePassesHook = null;
        _playerDeadHook?.Dispose();
        _playerDeadHook = null;
        _deathSequenceDepth = 0;
        _respawnResetArmedAt = -1f;
        EventHooks.HeroControllerUpdate -= OnHeroUpdateForRespawnReset;
    }

    /// <summary>
    /// Drops a pending respawn reset once it can no longer be the respawn: when it is too old, or the hero has been
    /// free for a moment (a respawn that is not at a bench never calls the reset, so it must not swallow a later
    /// rest). Failing to drop it in time is not possible for a bench respawn, as the hero is held while sitting.
    /// </summary>
    private static void OnHeroUpdateForRespawnReset(HeroController hero) {
        if (_respawnResetArmedAt < 0f) {
            return;
        }

        var now = Time.unscaledTime;
        if (now - _respawnResetArmedAt > RespawnResetMaxAge) {
            _respawnResetArmedAt = -1f;
            return;
        }

        var gm = global::GameManager.SilentInstance;
        var free = _deathSequenceDepth == 0
                   && !hero.cState.dead
                   && !hero.controlReqlinquished
                   && (gm == null || !gm.RespawningHero)
                   && !(PlayerData.instance?.atBench ?? false);
        if (!free) {
            _respawnHeroFreeSince = -1f;
            return;
        }

        if (_respawnHeroFreeSince < 0f) {
            _respawnHeroFreeSince = now;
        } else if (now - _respawnHeroFreeSince >= RespawnResetFreeGrace) {
            _respawnResetArmedAt = -1f;
            _respawnHeroFreeSince = -1f;
        }
    }

    /// <summary>
    /// Detour for <c>GameManager.PlayerDead</c>: marks the coroutine as a death sequence for its whole duration.
    /// </summary>
    private static System.Collections.IEnumerator OnPlayerDead(
        Func<global::GameManager, float, System.Collections.IEnumerator> orig,
        global::GameManager self,
        float waitTime
    ) {
        return TrackDeathSequence(orig(self, waitTime));
    }

    private static System.Collections.IEnumerator TrackDeathSequence(System.Collections.IEnumerator inner) {
        _deathSequenceDepth++;
        try {
            while (inner.MoveNext()) {
                yield return inner.Current;
            }
        } finally {
            _deathSequenceDepth = System.Math.Max(0, _deathSequenceDepth - 1);
            if (_deathSequenceDepth == 0) {
                // The respawn follows (scene load, then the bench FSM resets once more while the hero sits)
                _respawnResetArmedAt = Time.unscaledTime;
                _respawnHeroFreeSince = -1f;
                _respawnResetReason = "respawn";
            }
        }
    }

    /// <summary>
    /// Detour for <c>GameManager.ResetSemiPersistentItems</c>. The game does the reset first; if this was a bench
    /// rest of the local player, the server is told so it resets the items for everyone. Logs
    /// <c>semi_reset_sent</c>.
    /// </summary>
    /// <remarks>
    /// The method is called by the bench rest (an FSM action in the scene, outside the DLL's C# code) and by
    /// <c>GameManager.PlayerDead</c> only; scene transitions never call it. Deaths are recognised by the running
    /// PlayerDead coroutine and the hero's dead state and stay local.
    /// </remarks>
    private void OnResetSemiPersistentItems(Action<global::GameManager> orig, global::GameManager self) {
        var itemsBefore = CountSemiPersistentItems();
        if (_respawnResetArmedAt >= 0f && _respawnResetReason == "join" && !_applyingRemoteSemiReset &&
            _netClient.IsConnected && _deathSequenceDepth == 0) {
            // Loading in at a bench when joining. The own stale items went before the host's world was applied: what is
            // set now is the host's, and the game's reset would make killed enemies live again for this player alone
            _respawnResetArmedAt = -1f;
            _respawnHeroFreeSince = -1f;
            TestEventLog.Log("semi_reset_skipped", ("reason", "join"), ("items", itemsBefore), ("kept", true));
            return;
        }

        try {
            orig(self);
        } catch (Exception e) {
            // One broken item in the scene must not keep the bench from finishing or the reset from being shared
            Logger.Warn($"Exception while resetting the semi-persistent items, finishing the reset one by one: {e.Message}");
            FinishSemiReset(self);
        }

        if (_applyingRemoteSemiReset || !_netClient.IsConnected || _joinPending || _sessionEnded) {
            return;
        }

        var hero = HeroController.SilentInstance;
        if (_deathSequenceDepth > 0 || (hero != null && hero.cState.dead)) {
            TestEventLog.Log("semi_reset_skipped", ("reason", "death"), ("items", itemsBefore));
            return;
        }

        if (_respawnResetArmedAt >= 0f) {
            // The reset of the bench FSM when the hero respawns or loads in at a bench: a consequence of dying or joining,
            // not a rest
            _respawnResetArmedAt = -1f;
            _respawnHeroFreeSince = -1f;
            TestEventLog.Log("semi_reset_skipped", ("reason", _respawnResetReason), ("items", itemsBefore));
            return;
        }

        ForgetSemiPersistentKnownValues();
        _netClient.UpdateManager.SetSemiReset();
        Logger.Info($"Bench rest reset {itemsBefore} semi-persistent item(s), sharing the reset");
        TestEventLog.Log(
            "semi_reset_sent",
            ("scene", SceneManager.GetActiveScene().name),
            ("items", itemsBefore)
        );
    }

    /// <summary>
    /// Another player rested at a bench: run the game's semi reset (scene data and the loaded semi-persistent
    /// components, like the bench does) without sending it again, healing or touching the respawn point. Logs
    /// <c>semi_reset_applied</c>.
    /// </summary>
    /// <remarks>
    /// Every client does the full reset, also for the scene it is in. Enemies of the scene are owned by the scene
    /// host and followed by the other clients through entity sync; the reset reaches all of them at the same time and
    /// does the same thing in each, so what the scene host respawns is what the others see as well (a client's
    /// local copy of an entity is driven by the host's data anyway). Doing it only on the host would leave
    /// breakables and cages of the other clients standing in their old state until they re-enter the scene.
    /// </remarks>
    /// <param name="removedOnServer">The number of items the server removed from its world store.</param>
    public void ApplyRemoteSemiReset(ushort removedOnServer) {
        NoteWhileSpectating(() => ApplyRemoteSemiReset(removedOnServer));
        ForgetSemiPersistentKnownValues();

        var gm = global::GameManager.SilentInstance;
        var itemsBefore = CountSemiPersistentItems();
        var applied = false;
        if (_joinPending) {
            // Not in a save yet: the joining overlay only applies what the server has now
            ResetOwnSemiPersistent("join_pending");
        } else if (gm != null && SceneData.instance != null && !IsMenuScene(SceneManager.GetActiveScene().name)) {
            _applyingRemoteSemiReset = true;
            try {
                gm.ResetSemiPersistentItems();
                applied = true;
            } catch (Exception e) {
                Logger.Error($"Could not apply the semi-persistent reset:\n{e}");
            } finally {
                _applyingRemoteSemiReset = false;
            }
        } else {
            ResetOwnSemiPersistent("menu");
        }

        // The components were reset, so what they show is the new baseline (their resets are not sent either way)
        foreach (var data in _persistentFsmData) {
            if (data?.Owner == null || !SemiPersistentKeys.Contains(data.PersistentItemKey)) {
                continue;
            }

            try {
                if (data.IsInt) {
                    data.LastIntValue = data.GetCurrentInt.Invoke();
                } else {
                    data.LastBoolValue = data.GetCurrentBool.Invoke();
                }
            } catch (Exception) {
                // Destroyed in the meantime
            }
        }

        TestEventLog.Log(
            "semi_reset_applied",
            ("scene", SceneManager.GetActiveScene().name),
            ("items", itemsBefore),
            ("removedOnServer", removedOnServer),
            ("components", applied)
        );
    }

    /// <summary>
    /// Finish a semi-persistent reset in which one object threw: the exception skipped all objects after it and the
    /// scene data, so killed enemies stayed dead for this player. An item that is enabled but has not started yet (just
    /// after a scene load) throws because it has no data; it reads the reset scene data when it starts. Items that were
    /// already reset have their default value, so a second reset does nothing. Logs <c>semi_reset_recovered</c>.
    /// </summary>
    private static void FinishSemiReset(global::GameManager gm) {
        var field = typeof(global::GameManager).GetField(
            "ResetSemiPersistentObjects", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        var total = 0;
        var failed = 0;
        foreach (var handler in (field?.GetValue(gm) as Action)?.GetInvocationList() ?? []) {
            total++;
            try {
                ((Action) handler).Invoke();
            } catch (Exception) {
                failed++;
            }
        }

        SceneData.instance?.ResetSemiPersistentItems();
        TestEventLog.Log("semi_reset_recovered", ("handlers", total), ("failed", failed), ("fieldFound", field != null));
    }

    /// <summary>
    /// Reset the semi-persistent items of the scene data only (nothing is loaded that could react).
    /// </summary>
    private void ResetOwnSemiPersistent(string reason) {
        var sceneData = SceneData.instance;
        if (sceneData == null) {
            return;
        }

        var before = CountSemiPersistentItems();
        sceneData.ResetSemiPersistentItems();
        if (before > 0) {
            Logger.Debug($"Reset {before} stale semi-persistent scene data item(s) ({reason})");
        }
    }

    /// <summary>
    /// The number of semi-persistent items in the scene data of the game.
    /// </summary>
    private static int CountSemiPersistentItems() {
        var sceneData = SceneData.instance;
        if (sceneData == null) {
            return 0;
        }

        return sceneData.persistentBools.scenes.Values.Sum(scene => scene.Values.Count(item => item.IsSemiPersistent)) +
               sceneData.persistentInts.scenes.Values.Sum(scene => scene.Values.Count(item => item.IsSemiPersistent));
    }

    /// <summary>
    /// Forget the server values of semi-persistent items: the server removed them with the reset.
    /// </summary>
    private void ForgetSemiPersistentKnownValues() {
        foreach (var index in _knownServerValues.Keys.ToList()) {
            if (IsSemiPersistentIndex(index)) {
                _knownServerValues.Remove(index);
            }
        }
    }

    private static bool IsSemiPersistentIndex(ushort index) {
        return (SaveDataMapping.PersistentBoolIndices.TryGetValue(index, out var key) ||
                SaveDataMapping.PersistentIntIndices.TryGetValue(index, out key)) &&
               SemiPersistentKeys.Contains(key);
    }

    /// <summary>
    /// Remember that the persistent item with the given save data index is semi-persistent, as told by the server.
    /// </summary>
    private static void NoteSemiPersistentIndex(ushort index) {
        if (SaveDataMapping.PersistentBoolIndices.TryGetValue(index, out var key) ||
            SaveDataMapping.PersistentIntIndices.TryGetValue(index, out key)) {
            SemiPersistentKeys.Add(key);
        }
    }

    /// <summary>
    /// Whether the persistent item is semi-persistent: seen as such in a loaded scene, told by the server, or flagged
    /// in the scene data.
    /// </summary>
    private static bool IsSemiPersistentItem(PersistentItemKey key) {
        if (SemiPersistentKeys.Contains(key)) {
            return true;
        }

        var sceneData = SceneData.instance;
        return sceneData != null &&
               ((sceneData.persistentBools.TryGetValue(key.SceneName, key.Id, out var b) && b?.IsSemiPersistent == true) ||
                (sceneData.persistentInts.TryGetValue(key.SceneName, key.Id, out var i) && i?.IsSemiPersistent == true));
    }

    #endregion

    /// <summary>
    /// Keys of the persistent items that were seen as semi-persistent in a loaded scene. Semi-persistent items are
    /// reset by the game at a bench, but a received value for an item we have no entry for would be created without
    /// the flag, so it would never reset for this player.
    /// </summary>
    internal static readonly HashSet<PersistentItemKey> SemiPersistentKeys = [];

    /// <summary>
    /// Remember that a persistent item in the loaded scene is semi-persistent and repair a scene data entry that
    /// lost the flag (it was created from a received value before the scene was visited).
    /// </summary>
    private static void NoteSemiPersistent(PersistentItemKey key, bool isSemiPersistent, bool isBool) {
        if (!isSemiPersistent) {
            return;
        }

        SemiPersistentKeys.Add(key);

        var sceneData = SceneData.instance;
        if (sceneData == null) {
            return;
        }

        if (isBool) {
            if (sceneData.persistentBools.TryGetValue(key.SceneName, key.Id, out var boolItem) && boolItem != null) {
                boolItem.IsSemiPersistent = true;
            }
        } else if (sceneData.persistentInts.TryGetValue(key.SceneName, key.Id, out var intItem) && intItem != null) {
            intItem.IsSemiPersistent = true;
        }
    }

    /// <summary>
    /// Create the scene data item for a received value, keeping how the game handles the item if it is already known.
    /// </summary>
    /// <param name="existingItem">The item currently in the scene data, or null if there is none.</param>
    /// <param name="itemKey">The key of the item.</param>
    /// <param name="value">The received value.</param>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <returns>The new scene data item.</returns>
    private static PersistentItemData<T> CreateSceneItem<T>(
        PersistentItemData<T>? existingItem,
        PersistentItemKey itemKey,
        T value
    ) {
        var isSemiPersistent = existingItem?.IsSemiPersistent == true || SemiPersistentKeys.Contains(itemKey);

        return new PersistentItemData<T> {
            ID = itemKey.Id,
            SceneName = itemKey.SceneName,
            Value = value,
            IsSemiPersistent = isSemiPersistent,
            Mutator = existingItem?.Mutator ?? default
        };
    }

    /// <summary>
    /// Check whether the player is hosting and the received save data is player specific and should thus be ignored.
    /// </summary>
    /// <param name="dict">The dictionary containing the variable properties of the save data.</param>
    /// <param name="value">The key of the save data in the dictionary.</param>
    /// <typeparam name="TKey">The type of the key.</typeparam>
    /// <returns>True if the data should be ignored, false otherwise.</returns>
    private bool CheckPlayerSpecificHosting<TKey>(Dictionary<TKey, SaveDataMapping.VarProperties> dict, TKey value) {
        if (!IsHostingServer) {
            return false;
        }

        if (!dict.TryGetValue(value, out var varProps)) {
            return true;
        }

        if (varProps.SyncType != SaveDataMapping.SyncType.Player) {
            return false;
        }

        Logger.Debug($"Received player specific save update ({value}), but player is hosting");
        return true;
    }

    /// <summary>
    /// Encode a save data value by first recasting HK/Unity internal types to SSMP types and then using the EncodeUtil.
    /// </summary>
    /// <param name="name">The name of the save data variable.</param>
    /// <param name="value">The object to encode, which should be part of save data.</param>
    /// <returns>A byte array containing the encoded data.</returns>
    private static byte[] EncodeSaveDataValue(string? name, object? value) {
        // First cast HK or Unity internal types to SSMP types, this is to make sure we can use our internal
        // EncodeUtil to encode all types. This util is also used on the server side, where (in the case of the
        // standalone server) we have no reference of HK or Unity internal types
        var casted = value switch {
            Vector2 v => (Math.Vector2) v,
            Vector3 v => (Math.Vector3) v,
            MapZone m => (Serialization.MapZone) m,
            List<Vector3> l => l.Select(v => (Math.Vector3) v).ToList(),
            _ when name != null && JsonFields.TryGetValue(name, out var field) =>
                System.Text.Encoding.UTF8.GetBytes(JsonUtil.ToJson(value, field.FieldType)),
            FastTravelLocationData locations =>
                System.Text.Encoding.UTF8.GetBytes(JsonUtil.ToJson(locations, typeof(FastTravelLocationData))),
            _ => value
        };

        return EncodeUtil.EncodeSaveDataValue(casted, name);
    }

    /// <summary>
    /// Decode a save data value by first using the EncodeUtil and then recasting SSMP types to SS/Unity internal types. 
    /// </summary>
    /// <param name="name">The name of the save data variable.</param>
    /// <param name="encodedValue">A byte array containing the encoded data.</param>
    /// <returns>The decoded object.</returns>
    private static object? DecodeSaveDataValue(string? name, byte[] encodedValue) {
        var val = EncodeUtil.DecodeSaveDataValue(name, encodedValue);

        // Now we cast SSMP types to SS or Unity internal types, this is to make sure we can use our internal
        // EncodeUtil to decode all types. This util is also used on the server side, where (in the case of the
        // standalone server) we have no reference of SS or Unity internal types
        return val switch {
            Math.Vector2 v => (Vector2) v,
            Math.Vector3 v => (Vector3) v,
            Serialization.MapZone m => (MapZone) m,
            List<Math.Vector3> l => l.Select(v => (Vector3) v).ToList(),
            byte[] b when name != null && JsonFields.TryGetValue(name, out var field) =>
                JsonUtil.FromJson(System.Text.Encoding.UTF8.GetString(b), field.FieldType),
            byte[] b when name == "DiscoveredLocations" =>
                JsonUtil.FromJson(System.Text.Encoding.UTF8.GetString(b), typeof(FastTravelLocationData)),
            int i when name != null && PlayerDataFields.TryGetValue(name, out var enumField) &&
                       enumField.FieldType.IsEnum => Enum.ToObject(enumField.FieldType, i),
            _ => val
        };
    }

    /// <summary>
    /// Get the current save data as a dictionary with mapped indices and encoded values. This returns the global save
    /// data if the <paramref name="server"/> boolean is set. Otherwise, it returns the player save data.
    /// </summary>
    /// <returns>A dictionary with mapped indices and byte-encoded values.</returns>
    public static Dictionary<ushort, byte[]> GetCurrentSaveData(bool server) {
        return GetCurrentSaveData(server, out _);
    }

    /// <inheritdoc cref="GetCurrentSaveData(bool)"/>
    /// <param name="server">Whether to get the global save data instead of the player save data.</param>
    /// <param name="semiIndices">The indices of the returned scene items that are semi-persistent. Semi-persistent
    /// items are part of the shared world, so they are included for the global save data only; the own world
    /// (player save data) never includes them.</param>
    public static Dictionary<ushort, byte[]> GetCurrentSaveData(bool server, out HashSet<ushort> semiIndices) =>
        GetSaveData(server, PlayerData.instance, SceneData.instance, out semiIndices);

    /// <summary>
    /// The world values of a save that are not those of a new game: the world of a converted save.
    /// </summary>
    public static Dictionary<ushort, byte[]> GetWorldOf(PlayerData pd, SceneData sd, out HashSet<ushort> semiIndices) {
        var all = GetSaveData(true, pd, sd, out semiIndices);
        var world = all.Where(v => SaveDataMapping.Instance.IsWorldIndex(v.Key) &&
                                   !(SaveDataMapping.Instance.PlayerDataIndices.TryGetValue(v.Key, out var name) &&
                                     name != null && v.Value.SequenceEqual(NewGameValue(v.Key, name))))
                       .ToDictionary(v => v.Key, v => v.Value);
        semiIndices.RemoveWhere(index => !world.ContainsKey(index));
        return world;
    }

    private static Dictionary<ushort, byte[]> GetSaveData(
        bool server, PlayerData pd, SceneData sd, out HashSet<ushort> semiIndices
    ) {
        semiIndices = [];

        var saveData = new Dictionary<ushort, byte[]>();

        AddToSaveData(
            saveData,
            typeof(PlayerData).GetFields(),
            fieldInfo => fieldInfo.Name,
            ShouldSync(SaveDataMapping.PlayerDataVarProperties, server),
            SaveDataMapping.PlayerDataIndices,
            fieldInfo => fieldInfo.GetValue(pd)
        );

        AddSceneData(
            saveData,
            sd.geoRocks.scenes,
            // All geo rocks are server data, so they are only added when we are getting server data
            key => server && SaveDataMapping.GeoRockBools.TryGetValue(key, out var sync) && sync,
            SaveDataMapping.GeoRockIndices,
            null
        );

        AddSceneData(
            saveData,
            sd.persistentBools.scenes,
            ShouldSync(SaveDataMapping.PersistentBoolVarProperties, server),
            SaveDataMapping.PersistentBoolIndices,
            server ? semiIndices : null
        );

        AddSceneData(
            saveData,
            sd.persistentInts.scenes,
            ShouldSync(SaveDataMapping.PersistentIntVarProperties, server),
            SaveDataMapping.PersistentIntIndices,
            server ? semiIndices : null
        );

        return saveData;
    }

    /// <summary>
    /// Get a function that checks whether a key should be synced, which is the case if its variable properties
    /// allow it and its sync type matches the type of data we are getting.
    /// </summary>
    /// <param name="varProperties">The dictionary containing the variable properties of the keys.</param>
    /// <param name="server">Whether we are getting the global save data instead of the player save data.</param>
    /// <typeparam name="TLookup">The type of the keys.</typeparam>
    /// <returns>The function that checks a key.</returns>
    private static Func<TLookup, bool> ShouldSync<TLookup>(
        Dictionary<TLookup, SaveDataMapping.VarProperties> varProperties,
        bool server
    ) {
        return key => varProperties.TryGetValue(key, out var varProps) &&
                      varProps.Sync &&
                      (varProps.SyncType == SaveDataMapping.SyncType.Server) == server;
    }

    /// <summary>
    /// Add the values of the given collection that should be synced to the given save data.
    /// </summary>
    /// <param name="saveData">The dictionary of indices and byte-encoded values to add to.</param>
    /// <param name="enumerable">The collection containing the values.</param>
    /// <param name="keyFunc">Function to get the key of an item in the collection for the mappings.</param>
    /// <param name="shouldSync">Function that checks whether the value of a key should be synced.</param>
    /// <param name="indexMapping">The mapping from a key to its save data index.</param>
    /// <param name="valueFunc">Function to get the value to encode from an item in the collection.</param>
    /// <typeparam name="TCollection">The type of the items in the collection.</typeparam>
    /// <typeparam name="TLookup">The type of the keys in the mappings.</typeparam>
    private static void AddToSaveData<TCollection, TLookup>(
        Dictionary<ushort, byte[]> saveData,
        IEnumerable<TCollection> enumerable,
        Func<TCollection, TLookup> keyFunc,
        Func<TLookup, bool> shouldSync,
        BiLookup<TLookup, ushort> indexMapping,
        Func<TCollection, object> valueFunc
    ) {
        foreach (var collectionValue in enumerable) {
            var key = keyFunc.Invoke(collectionValue);

            if (!shouldSync.Invoke(key) || !indexMapping.TryGetValue(key, out var index)) {
                continue;
            }

            var value = valueFunc.Invoke(collectionValue);

            saveData.Add(index, EncodeSaveDataValue(key as string, value));
        }
    }

    /// <summary>
    /// Add the persistent items of all scenes in a <see cref="SceneData"/> collection to the given save data.
    /// Semi-persistent items are only included (and their indices collected) when <paramref name="semiIndices"/> is
    /// given: they are part of the shared world until a player rests at a bench.
    /// </summary>
    /// <param name="saveData">The dictionary of indices and byte-encoded values to add to.</param>
    /// <param name="scenes">The items of the collection, mapped by scene name and then by item ID.</param>
    /// <param name="shouldSync">Function that checks whether the value of an item should be synced.</param>
    /// <param name="indexMapping">The mapping from an item to its save data index.</param>
    /// <typeparam name="T">The type of the value of the items.</typeparam>
    private static void AddSceneData<T>(
        Dictionary<ushort, byte[]> saveData,
        Dictionary<string, Dictionary<string, PersistentItemData<T>>> scenes,
        Func<PersistentItemKey, bool> shouldSync,
        BiLookup<PersistentItemKey, ushort> indexMapping,
        HashSet<ushort>? semiIndices
    ) where T : struct {
        var items = scenes.Values.SelectMany(scene => scene.Values)
                          .Where(item => semiIndices != null || !item.IsSemiPersistent)
                          .ToList();
        AddToSaveData(
            saveData,
            items,
            item => new PersistentItemKey { Id = item.ID, SceneName = item.SceneName },
            shouldSync,
            indexMapping,
            item => item.Value
        );

        if (semiIndices == null) {
            return;
        }

        foreach (var item in items) {
            if (item.IsSemiPersistent &&
                indexMapping.TryGetValue(new PersistentItemKey { Id = item.ID, SceneName = item.SceneName }, out var index) &&
                saveData.ContainsKey(index)) {
                semiIndices.Add(index);
            }
        }
    }

    /// <summary>
    /// Get the hash code of the combined values in a collection.
    /// </summary>
    /// <param name="values">The collection to calculate the hash code for.</param>
    /// <returns>0 if the collection is empty or null, otherwise a hash code that does not depend on the order of the
    /// values.</returns>
    private static int GetListHashCode<T>(IEnumerable<T>? values) {
        var hash = 0;
        if (values == null) {
            return hash;
        }

        foreach (var value in values) {
            hash ^= value?.GetHashCode() ?? 0;
        }

        return hash;
    }

    /// <summary>
    /// Get a copy of the given object for compound objects in the PlayerData, such as string lists, integer lists,
    /// vector lists and string hash sets.
    /// </summary>
    /// <param name="value">The object value to get a copy from.</param>
    /// <returns>The copy of the given value.</returns>
    /// <exception cref="ArgumentException">Thrown when a copy cannot be made, due to the given value being of a
    /// non-compound or non-PlayerData type.</exception>
    private static object GetCompoundCopy(object value) {
        return value switch {
            List<string> stringListValue => new List<string>(stringListValue),
            List<int> intListValue => new List<int>(intListValue),
            List<Vector3> vecListValue => new List<Vector3>(vecListValue),
            HashSet<string> hashSetStringValue => new HashSet<string>(hashSetStringValue),
            _ => throw new ArgumentException($"Cannot get copy of value with type: {value.GetType()}")
        };
    }
}
