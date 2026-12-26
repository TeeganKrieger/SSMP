// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-11-15: Removed the boss door and boss statue variable lists
// 2026-12-19: World/personal classes, story bundle, boss defeat flags; personal values and geo rocks not synced
// 2026-12-23: The hosting player's random rolls of who is in a room are treated as world values
// 2026-12-24: World PlayerData changes are no longer limited to the scene host

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using SSMP.Collection;
using SSMP.Logging;
using SSMP.Util;

// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
// ReSharper disable UnusedAutoPropertyAccessor.Global
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider
// adding the 'required' modifier or declaring as nullable.

namespace SSMP.Game.Client.Save;

/// <summary>
/// Serializable data class that stores mappings for what scene data should be synchronised and their indices used for networking.
/// </summary>
internal class SaveDataMapping {
    /// <summary>
    /// The file path of the embedded resource file for save data.
    /// </summary>
    private const string SaveDataFilePath = "SSMP.Resource.save-data.json";

    /// <summary>
    /// The static instance of the mapping.
    /// </summary>
    [JsonIgnore] private static SaveDataMapping _instance;

    /// <summary>
    /// PlayerData variables that mark a boss or mini boss as defeated. Copied from the boss table of the test harness
    /// (<c>defeatedFlags</c>); most start with <c>defeated</c>, the others (Skull Tyrant, Widow, Groal, The Unravelled,
    /// Bonetown boss, rock rollers, guards, jailers, ...) have their own names. The Captain Blueblood marker
    /// <c>bayPirateBossDefeated_posX</c> is a float: the x position of the kill, 0 until he is defeated.
    /// </summary>
    private static readonly HashSet<string> BossDefeatFlags = [
        "ant02GuardDefeated", "bayPirateBossDefeated_posX", "boneEastJailerKilled", "bonegraveRosaryPilgrimDefeated",
        "churchRhinoKilled", "defeatedAntQueen", "defeatedAntQueenAfterRedMemory", "defeatedAntTrapper",
        "defeatedBayGull", "defeatedBayTownAssault", "defeatedBellBeast", "defeatedBlueAngel",
        "defeatedBoneFlyerGiant", "defeatedBoneFlyerGiantGolemScene", "DefeatedBonetownBoss", "defeatedBroodMother",
        "defeatedCloverDancers", "defeatedCogworkDancers", "defeatedCoralBridgeGuard1", "defeatedCoralBridgeGuard2",
        "defeatedCoralDrillers", "defeatedCoralDrillerSolo", "defeatedCoralKing", "defeatedCrowCourt",
        "defeatedDockForemen", "defeatedFirstWeaver", "defeatedFlowerQueen", "defeatedGreyWarrior",
        "defeatedGuardBoneEast25", "defeatedKelpPirateCrew", "defeatedLace1", "defeatedLaceTower",
        "defeatedLastJudge", "defeatedMossEvolver", "defeatedMossMother", "defeatedPhantom",
        "defeatedRoachkeeperChef", "defeatedSeth", "defeatedShellwoodRosaryPilgrim", "defeatedSongChevalierBoss",
        "defeatedSongGolem", "defeatedSplinterQueen", "DefeatedSwampShaman", "defeatedTormentedTrobbio",
        "defeatedTrobbio", "defeatedVampireGnatBoss", "defeatedWhiteCloverstag", "defeatedWispPyreEffigy",
        "defeatedZapCoreEnemy", "defeatedZapGuard1", "dicePilgrimDefeated", "garmondBlackThreadDefeated",
        "greymoor05_killedJailer", "killedRoostingCrowman", "rockRollerDefeated_bone01", "rockRollerDefeated_bone06",
        "rockRollerDefeated_bone07", "roofCrabDefeated", "skullKingDefeated", "skullKingDefeatedBlackThreaded",
        "spinnerDefeated", "wardBossDefeated"
    ];

    /// <summary>
    /// Whether the given PlayerData variable is a boss defeat flag: in <see cref="BossDefeatFlags"/>, or (fallback for
    /// flags not in the list) named <c>defeated*</c>. These are world state, and the server logs a kill and shares it
    /// with the players.
    /// </summary>
    /// <param name="name">The PlayerData variable name.</param>
    /// <returns>True if the variable is a boss defeat flag.</returns>
    public static bool IsSharedDefeatFlag(string? name) {
        return name != null && (BossDefeatFlags.Contains(name) || name.StartsWith("defeated", StringComparison.Ordinal));
    }

    /// <summary>
    /// Whether an encoded value of a boss defeat flag means the boss is defeated: a bool that is true, or for the float
    /// marker (<c>bayPirateBossDefeated_posX</c>) a value that is not 0.
    /// </summary>
    /// <param name="name">The PlayerData variable name.</param>
    /// <param name="value">The encoded value.</param>
    /// <returns>True if the variable is a boss defeat flag and the value marks the boss as defeated.</returns>
    public static bool IsSharedDefeatValue(string? name, byte[] value) {
        if (!IsSharedDefeatFlag(name)) {
            return false;
        }

        return value.Length switch {
            1 => value[0] == 1,
            sizeof(float) => BitConverter.ToSingle(value, 0) != 0f,
            _ => false
        };
    }

    /// <inheritdoc cref="_instance"/>
    [JsonIgnore]
    public static SaveDataMapping Instance {
        get {
            if (_instance == null) {
                var loadedInstance = FileUtil.LoadObjectFromEmbeddedJson<SaveDataMapping>(SaveDataFilePath);

                _instance = loadedInstance ??
                            throw new InvalidDataException("Could not load save data mapping from embedded JSON");
                _instance.Initialize();
            }

            return _instance;
        }
    }

    /// <summary>
    /// Dictionary mapping player data variable names to variable properties (containing for example whether they
    /// should be synchronised).
    /// </summary>
    [JsonProperty("playerData")]
    public Dictionary<string?, VarProperties> PlayerDataVarProperties { get; private set; }

    /// <summary>
    /// Bi-directional lookup that maps save data names and their indices.
    /// </summary>
    [JsonIgnore]
    public BiLookup<string?, ushort> PlayerDataIndices { get; private set; }

    /// <summary>
    /// Deserialized key-value pairs for the geo rock data in the JSON.
    /// </summary>
#pragma warning disable 0649
    [JsonProperty("geoRocks")] private readonly List<KeyValuePair<PersistentItemKey, bool>> _geoRockDataValues;
#pragma warning restore 0649

    /// <summary>
    /// Dictionary mapping geo rock item keys to booleans indicating whether they should be synchronised.
    /// </summary>
    [JsonIgnore]
    public Dictionary<PersistentItemKey, bool> GeoRockBools { get; private set; }

    /// <summary>
    /// Bi-directional lookup that maps geo rock names and their indices.
    /// </summary>
    [JsonIgnore]
    public BiLookup<PersistentItemKey, ushort> GeoRockIndices { get; private set; }

    /// <summary>
    /// Deserialized key-value pairs for the persistent bool data in the JSON.
    /// </summary>
#pragma warning disable 0649
    [JsonProperty("persistentBoolItems")]
    private readonly List<KeyValuePair<PersistentItemKey, VarProperties>> _persistentBoolsDataValues;
#pragma warning restore 0649

    /// <summary>
    /// Dictionary mapping persistent bool item keys to variable properties (containing for example whether they
    /// should be synchronised).
    /// </summary>
    [JsonIgnore]
    public Dictionary<PersistentItemKey, VarProperties> PersistentBoolVarProperties { get; private set; }

    /// <summary>
    /// Bi-directional lookup that maps persistent bool item keys and their indices.
    /// </summary>
    [JsonIgnore]
    public BiLookup<PersistentItemKey, ushort> PersistentBoolIndices { get; private set; }

    /// <summary>
    /// Deserialized key-value pairs for the persistent int data in the JSON.
    /// </summary>
#pragma warning disable 0649
    [JsonProperty("persistentIntItems")]
    private readonly List<KeyValuePair<PersistentItemKey, VarProperties>> _persistentIntDataValues;
#pragma warning restore 0649

    /// <summary>
    /// Dictionary mapping persistent int item keys to variable properties (containing for example whether they
    /// should be synchronised).
    /// </summary>
    [JsonIgnore]
    public Dictionary<PersistentItemKey, VarProperties> PersistentIntVarProperties { get; private set; }

    /// <summary>
    /// Bi-directional lookup that maps persistent int item keys and their indices.
    /// </summary>
    [JsonIgnore]
    public BiLookup<PersistentItemKey, ushort> PersistentIntIndices { get; private set; }

    /// <summary>
    /// Deserialized list of strings that represent variable names with the type of a string list.
    /// </summary>
    [JsonProperty("stringListVariables")] public readonly List<string?> StringListVariables;

    /// <summary>
    /// Deserialized list of strings that represent variable names with the type of a vector3 list.
    /// </summary>
    [JsonProperty("vectorListVariables")] public readonly List<string?> VectorListVariables;

    /// <summary>
    /// Deserialized list of strings that represent variable names with the type of integer list.
    /// </summary>
    [JsonProperty("intListVariables")] public readonly List<string?> IntListVariables;

    /// <summary>
    /// The class of a geo rock: always personal (decision D3).
    /// </summary>
    public const SaveClass GeoRockClass = SaveClass.Personal;

    /// <summary>
    /// Whether the save data index belongs to a world value (PlayerData, persistent item), as opposed to personal
    /// values and geo rocks.
    /// </summary>
    /// <param name="index">The save data index.</param>
    /// <returns>True if the index is known and world.</returns>
    public bool IsWorldIndex(ushort index) {
        if (PlayerDataIndices.TryGetValue(index, out var name)) {
            return name != null && PlayerDataVarProperties.TryGetValue(name, out var pd) && pd.Class == SaveClass.World;
        }

        if (PersistentBoolIndices.TryGetValue(index, out var boolKey)) {
            return PersistentBoolVarProperties.TryGetValue(boolKey, out var b) && b.Class == SaveClass.World;
        }

        if (PersistentIntIndices.TryGetValue(index, out var intKey)) {
            return PersistentIntVarProperties.TryGetValue(intKey, out var i) && i.Class == SaveClass.World;
        }

        return false;
    }

    /// <summary>
    /// Whether the save data index belongs to the story bundle (decision D1).
    /// </summary>
    /// <param name="index">The save data index.</param>
    /// <returns>True if the index is part of the story bundle.</returns>
    public bool IsStoryBundleIndex(ushort index) {
        if (PlayerDataIndices.TryGetValue(index, out var name)) {
            return name != null && PlayerDataVarProperties.TryGetValue(name, out var pd) && pd.StoryBundle;
        }

        if (PersistentBoolIndices.TryGetValue(index, out var boolKey)) {
            return PersistentBoolVarProperties.TryGetValue(boolKey, out var b) && b.StoryBundle;
        }

        return PersistentIntIndices.TryGetValue(index, out var intKey) &&
               PersistentIntVarProperties.TryGetValue(intKey, out var i) && i.StoryBundle;
    }

    /// <summary>
    /// Log the test event <c>save_class_table</c> with the number of values per class.
    /// </summary>
    /// <param name="side">"client" or "server".</param>
    /// <param name="extra">Additional fields to append.</param>
    public void LogClassTable(string side, params (string Key, object? Value)[] extra) {
        static int Count<T>(IEnumerable<T> props, Func<T, bool> predicate) => props.Count(predicate);

        var pd = PlayerDataVarProperties.Values;
        var items = PersistentBoolVarProperties.Values.Concat(PersistentIntVarProperties.Values).ToList();

        var fields = new List<(string Key, object? Value)> {
            ("side", side),
            ("world", Count(pd, p => p.Class == SaveClass.World)),
            ("personal", Count(pd, p => p.Class == SaveClass.Personal)),
            ("unsure", 0),
            ("storyBundle", Count(pd, p => p.StoryBundle) + Count(items, p => p.StoryBundle)),
            ("items", new {
                world = Count(items, p => p.Class == SaveClass.World),
                personal = Count(items, p => p.Class == SaveClass.Personal),
                geoRocks = GeoRockBools.Count
            }),
            ("unclassified", Count(pd, p => p.ClassValue == null) + Count(items, p => p.ClassValue == null))
        };
        fields.AddRange(extra);

        TestEventLog.Log("save_class_table", fields.ToArray());
    }

    /// <summary>
    /// Initializes the class by converting the deserialized data fields into the various dictionaries and lookups.
    /// </summary>
    private void Initialize() {
        if (PlayerDataVarProperties == null) {
            Logger.Warn("Player data bools for save data is null");
            return;
        }

        if (_geoRockDataValues == null) {
            Logger.Warn("Geo rock data values for save data is null");
            return;
        }

        if (_persistentBoolsDataValues == null) {
            Logger.Warn("Persistent bools data values for save data is null");
            return;
        }

        if (_persistentIntDataValues == null) {
            Logger.Warn("Persistent int data values for save data is null");
            return;
        }

        PlayerDataIndices = new BiLookup<string?, ushort>();
        ushort index = 0;
        foreach (var playerDataBool in PlayerDataVarProperties.Keys) {
            PlayerDataIndices.Add(playerDataBool, index++);
        }

        GeoRockBools = _geoRockDataValues.ToDictionary(kv => kv.Key, kv => kv.Value);
        GeoRockIndices = new BiLookup<PersistentItemKey, ushort>();
        foreach (var geoRockData in GeoRockBools.Keys) {
            GeoRockIndices.Add(geoRockData, index++);
        }

        PersistentBoolVarProperties = _persistentBoolsDataValues.ToDictionary(kv => kv.Key, kv => kv.Value);
        PersistentBoolIndices = new BiLookup<PersistentItemKey, ushort>();
        foreach (var persistentBoolData in PersistentBoolVarProperties.Keys) {
            PersistentBoolIndices.Add(persistentBoolData, index++);
        }

        PersistentIntVarProperties = _persistentIntDataValues.ToDictionary(kv => kv.Key, kv => kv.Value);
        PersistentIntIndices = new BiLookup<PersistentItemKey, ushort>();
        foreach (var persistentIntData in PersistentIntVarProperties.Keys) {
            PersistentIntIndices.Add(persistentIntData, index++);
        }

        ApplyClassPolicy();

        // Process special "InitialValue" values in the PlayerData variable properties
        // These values can only be string lists or integers, but are read by the JSON deserializer, which means that
        // they'll be of type JArray or Int64 (long), so we convert them to their proper values
        foreach (var varProps in PlayerDataVarProperties.Values) {
            var initialValue = varProps.InitialValue;
            if (initialValue is JArray jArray) {
                varProps.InitialValue = jArray.ToObject<List<string>>();
            } else if (initialValue is long longValue) {
                varProps.InitialValue = (int) longValue;
            }
        }
    }

    /// <summary>
    /// Random rolls of the game (<c>GameManager.TimePasses</c>) that decide which enemies or bystanders are in a room.
    /// Only the hosting player sends them, the others take that roll back after their own. The merge of the save on
    /// leaving keeps a player's own value.
    /// </summary>
    public static readonly HashSet<string> SharedRolls = [
        "skullKingWillInvade", "enemyGroupAnt04", "halfwayCrowEnemyGroup", "pilgrimGroupBonegrave",
        "pilgrimGroupShellgrave", "pilgrimGroupGreymoorField", "bonetownCrowd", "belltownCrowd", "halfwayCrowd",
        "pilgrimRestCrowd", "shermaWoundedPilgrim", "pinstressInsideSitting"
    ];

    /// <summary>
    /// Derive how values are synced from their class (own saves design): world PlayerData is shared state, so it is
    /// stored globally on the server (<see cref="SyncType.Server"/>) and synced; personal values (and all geo rocks,
    /// decision D3) are not synced. Who may change a world value is decided by the class and merge rule alone, never
    /// by who is scene host: only the hosting player may take something back, everybody else sends progress
    /// (<c>free</c>: anything). A PlayerData change is seen once, so one that was held back for the scene role would
    /// be lost (#310).
    /// </summary>
    private void ApplyClassPolicy() {
        // Rolled by every game for itself, but they decide who is in a room: the hosting player's roll counts
        foreach (var name in SharedRolls) {
            if (!PlayerDataVarProperties.TryGetValue(name, out var roll)) continue;

            roll.Class = SaveClass.World;
            roll.Merge = "session";
        }

        // Personal values are never synced: they live in the player's own save
        foreach (var varProps in PlayerDataVarProperties.Values.Concat(PersistentBoolVarProperties.Values)
                                                        .Concat(PersistentIntVarProperties.Values)) {
            if (varProps.Class == SaveClass.Personal) {
                varProps.Sync = false;
            }
        }

        foreach (var geoRock in GeoRockBools.Keys.ToList()) {
            GeoRockBools[geoRock] = false;
        }

        foreach (var varProps in PlayerDataVarProperties.Values) {
            if (varProps.Class != SaveClass.World) {
                continue;
            }

            varProps.Sync = true;
            varProps.SyncType = SyncType.Server;
            varProps.Additive = false;
            varProps.IgnoreSceneHost = true;
        }
    }

    /// <summary>
    /// Properties for save data variables that denote things like whether to synchronise the values.
    /// </summary>
    internal class VarProperties {
        /// <summary>
        /// Whether to sync this value. If true, the variable <seealso cref="SyncType"/> indicates where to store
        /// the synced values.
        /// </summary>
        public bool Sync { get; set; }

        /// <summary>
        /// The sync type of this value. Type Player is used for player specific values and Server is used for
        /// global world specific values.
        /// </summary>
        public SyncType SyncType { get; set; }

        /// <summary>
        /// Whether to ignore the check for scene host when sending/processing a save data for this value.
        /// </summary>
        public bool IgnoreSceneHost { get; set; }

        /// <summary>
        /// The type of the variable that holds this value.
        /// </summary>
        public string VarType { get; set; }

        /// <summary>
        /// Whether the value for this variable should be handled additively, i.e. by networking the delta of the
        /// value instead of the actual value. This is used for variables that can be modified by multiple players
        /// at once and thus can have incorrect values due to networking race conditions.
        /// </summary>
        public bool Additive { get; set; }

        /// <summary>
        /// The initial value of the variable if it is not the default for the type. Otherwise, it will be null.
        /// </summary>
        public object? InitialValue { get; set; }

        /// <summary>
        /// The class of this value in the own saves/world sync model: whether it is world state (shared, the host's
        /// world is authoritative while connected) or personal (never synced). See
        /// <c>docs/design/own-saves-world-sync.md</c>.
        /// </summary>
        [JsonIgnore]
        public SaveClass Class {
            get => ClassValue ?? SaveClass.World;
            set => ClassValue = value;
        }

        /// <summary>
        /// The class as read from the JSON, null if the entry has none (unclassified, treated as world).
        /// </summary>
        [JsonProperty("Class")]
        public SaveClass? ClassValue { get; set; }

        /// <summary>
        /// For world PlayerData: how the session value is merged into the joiner's own save (or, max, union,
        /// session, bundle). Null for personal values and persistent items.
        /// </summary>
        public string? Merge { get; set; }

        /// <summary>
        /// Whether this value belongs to the story bundle (act flags, act-gate bosses, black thread items), which is
        /// world while connected but only merged into the joiner's save as a whole (decision D1).
        /// </summary>
        public bool StoryBundle { get; set; }
    }

    /// <summary>
    /// The class of a save value: world state or personal state.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter), true)]
    internal enum SaveClass {
        World,
        Personal
    }

    /// <summary>
    /// The sync type for sync properties indicating whether values are global or player specific.
    /// </summary>
    [JsonConverter(typeof(StringEnumConverter))]
    internal enum SyncType {
        Player,
        Server
    }
}
