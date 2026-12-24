using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Util;
using Vector3 = SSMP.Math.Vector3;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The save-time merge of own saves and the host's world (design step 6). While connected the live PlayerData and
/// SceneData show the host's world; what is written to the player's own save is <c>f(own baseline, live value)</c> per
/// world key:
/// <list type="bullet">
/// <item><c>or</c>: own || live; <c>max</c>: larger of both; <c>union</c>: both collections together.</item>
/// <item><c>setonce</c> (float marker, 0 = not yet): the live (host) value, the own one if the host has none.</item>
/// <item><c>session</c>: the live value only if the player changed it during the session (it differs from the last
/// value the server has), otherwise the own value.</item>
/// <item>story bundle: the own value, unless "adopt host's story progress" is on, then or/max for all bundle keys
/// together.</item>
/// </list>
/// Scene items: bool or, int max. Items the own save did not have and that are not adopted are left out. The merge is
/// computed on a snapshot of the live objects and applied either to shallow clones (for saving, the live objects are not
/// touched) or to the live objects (<see cref="Apply"/>, when the session ends).
/// </summary>
internal static class WorldMerge {
    private static readonly Dictionary<string, FieldInfo> PlayerDataFields =
        typeof(PlayerData).GetFields().ToDictionary(field => field.Name);

    /// <summary>
    /// PlayerData fields that the save data maps as byte arrays but whose actual type is a game type; they are
    /// encoded as JSON like in <see cref="SaveManager"/>.
    /// </summary>
    private static readonly Dictionary<string, Type> JsonTypes = PlayerDataFields.Values
        .Where(field => field.FieldType != typeof(byte[]) &&
                        SaveDataMapping.Instance.PlayerDataVarProperties.TryGetValue(field.Name, out var props) &&
                        props.VarType == "System.Byte[]")
        .ToDictionary(field => field.Name, field => field.FieldType);

    private static bool _audited;

    private const BindingFlags NonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

    private static readonly FieldInfo? BoolsField = typeof(SceneData).GetField("persistentBools", NonPublic);
    private static readonly FieldInfo? IntsField = typeof(SceneData).GetField("persistentInts", NonPublic);

    private static readonly MethodInfo? MemberwiseClone = typeof(object).GetMethod("MemberwiseClone", NonPublic);

    /// <summary>A PlayerData value that the merge changes.</summary>
    internal record PlayerDataChange(string Name, object? Value);

    /// <summary>A persistent item that the merge changes (<c>Remove</c> removes it).</summary>
    internal record ItemChange(PersistentItemKey Key, bool IsBool, object? Value, bool Remove);

    /// <summary>The outcome of a merge computation.</summary>
    internal class Result {
        public readonly List<PlayerDataChange> PlayerData = [];
        public readonly List<ItemChange> Items = [];
        public int Keys;
        public int Unchanged;
        public int FromHost;
        public int KeptOwn;
        public int Mixed;
        public int OrKept;
        public int MaxKept;
        public int UnionAdded;
        public int SessionOnlyReverted;
        public int BundleKept;
        public int BundleAdopted;
        public int Errors;
        public readonly List<(ushort Index, string? Key, string Type, string Message)> ErrorDetails = [];

        /// <summary>Fights of the host's world that stay unwon in the own save, see <see cref="BossGroups"/>.</summary>
        public readonly SortedSet<string> HeldFights = [];

        /// <summary>
        /// The items of those fights that the merge puts back to the own value, with the defeat flags of the fight.
        /// </summary>
        public readonly List<(ItemChange Change, List<string> Flags)> HeldItems = [];

        public bool HasChanges => PlayerData.Count > 0 || Items.Count > 0;
    }

    /// <summary>
    /// Compute the merge of the live values against the own baseline.
    /// </summary>
    internal static Result Compute(
        PlayerData pd,
        SceneData sd,
        IReadOnlyDictionary<ushort, byte[]?> ownBaseline,
        IReadOnlyDictionary<ushort, byte[]> known,
        bool adoptStory,
        Act3OwnData? act3 = null,
        IReadOnlyDictionary<ushort, byte[]>? joined = null
    ) {
        var mapping = SaveDataMapping.Instance;
        var result = new Result();

        // Whether the own save is already in Act 3: then waking up there is its own progress
        var ownAct3 = mapping.PlayerDataIndices.TryGetValue(StoryWake.ActFlag, out var actIndex) &&
                      ownBaseline.TryGetValue(actIndex, out var actBytes) && actBytes != null &&
                      Decode(StoryWake.ActFlag, actBytes) is true;

        foreach (var index in ownBaseline.Keys.Concat(known.Keys).Distinct()) {
            try {
                if (!mapping.IsWorldIndex(index)) {
                    continue;
                }

                ownBaseline.TryGetValue(index, out var ownBytes);
                known.TryGetValue(index, out var knownBytes);
                var isBundle = mapping.IsStoryBundleIndex(index);

                if (mapping.PlayerDataIndices.TryGetValue(index, out var name)) {
                    // A wake-up that this player did in the session is not dropped with the story bundle
                    var adopt = adoptStory || ownAct3 && name is StoryWake.WokeUp or "act3_enclaveWakeSceneCompleted";
                    MergePlayerData(result, pd, name, index, ownBytes, knownBytes, isBundle, adopt);
                } else if (mapping.PersistentBoolIndices.TryGetValue(index, out var boolKey)) {
                    MergeItem(result, sd, boolKey, true, ownBytes, isBundle, adoptStory);
                } else if (mapping.PersistentIntIndices.TryGetValue(index, out var intKey)) {
                    MergeItem(result, sd, intKey, false, ownBytes, isBundle, adoptStory);
                }
            } catch (Exception e) {
                result.Errors++;
                var key = mapping.PlayerDataIndices.TryGetValue(index, out var pdName) ? pdName :
                    mapping.PersistentBoolIndices.TryGetValue(index, out var bk) ? $"{bk.SceneName}/{bk.Id}" :
                    mapping.PersistentIntIndices.TryGetValue(index, out var ik) ? $"{ik.SceneName}/{ik.Id}" : null;
                result.ErrorDetails.Add((index, key, e.GetType().Name, e.Message));
            }
        }

        // A guest's own save gets only the fights won before or while connected
        if (!adoptStory && joined != null) {
            try {
                HoldFights(result, pd, sd, ownBaseline, joined);
            } catch (Exception e) {
                result.Errors++;
                result.ErrorDetails.Add((0, "boss fights", e.GetType().Name, e.Message));
            }
        }

        // What the start of Act 3 changed beyond the world, for a player whose own save stays in Act 2
        if (!adoptStory && !ownAct3) {
            act3?.Restore(pd, result);
        }

        return result;
    }

    /// <summary>
    /// Replace the changes of the merge for everything of a fight that the guest has not won by the own values.
    /// </summary>
    private static void HoldFights(
        Result result,
        PlayerData pd,
        SceneData sd,
        IReadOnlyDictionary<ushort, byte[]?> ownBaseline,
        IReadOnlyDictionary<ushort, byte[]> joined
    ) {
        var mapping = SaveDataMapping.Instance;

        bool Live(ushort index) {
            if (mapping.PlayerDataIndices.TryGetValue(index, out var name)) {
                return name != null && PlayerDataFields.TryGetValue(name, out var field) &&
                       BossGroups.IsSet(Encode(field.GetValue(pd), name));
            }

            return LiveItem(sd, index, out _, out _) is true or > 0;
        }

        bool Own(ushort index) => ownBaseline.TryGetValue(index, out var own) && BossGroups.IsSet(own);
        bool Joined(ushort index) => joined.TryGetValue(index, out var value) && BossGroups.IsSet(value);

        var held = BossGroups.Held(Own, Joined, Live);

        foreach (var (index, fights) in held) {
            if (!ownBaseline.TryGetValue(index, out var ownBytes)) continue;

            var differs = false;
            if (mapping.PlayerDataIndices.TryGetValue(index, out var name)) {
                if (name == null || ownBytes == null || !PlayerDataFields.TryGetValue(name, out var field)) continue;

                var own = Decode(name, ownBytes);
                result.PlayerData.RemoveAll(c => c.Name == name);
                if (!ownBytes.SequenceEqual(Encode(field.GetValue(pd), name))) {
                    result.PlayerData.Add(new PlayerDataChange(name, own));
                    differs = true;
                }
            } else {
                var live = LiveItem(sd, index, out var key, out var isBool);
                if (key == null) continue;

                var own = OwnItem(ownBytes, isBool);
                result.Items.RemoveAll(c => c.IsBool == isBool && c.Key.Equals(key));
                if (!Equals(own, live)) {
                    var change = new ItemChange(key, isBool, own, own == null);
                    result.Items.Add(change);
                    var flags = fights.SelectMany(f => f.Proofs)
                                      .Select(p => mapping.PlayerDataIndices.TryGetValue(p, out var n) ? n : null)
                                      .Where(n => n != null)
                                      .Select(n => n!)
                                      .ToList();
                    result.HeldItems.Add((change, flags));
                    differs = true;
                }
            }

            if (differs) result.HeldFights.UnionWith(fights.Select(f => f.Name));
        }

        // What the game set by itself because of the host's fights
        foreach (var (value, _) in BossGroups.HeldFollowers(Own, Joined, Live)) {
            if (!mapping.PlayerDataIndices.TryGetValue(value, out var index) ||
                !ownBaseline.TryGetValue(index, out var ownBytes) || ownBytes == null ||
                !PlayerDataFields.TryGetValue(value, out var field)) {
                continue;
            }

            result.PlayerData.RemoveAll(c => c.Name == value);
            if (ownBytes.SequenceEqual(Encode(field.GetValue(pd), value))) continue;

            result.PlayerData.Add(new PlayerDataChange(value, Decode(value, ownBytes)));
            result.HeldFights.Add(value);
        }
    }

    private static object? LiveItem(SceneData sd, ushort index, out PersistentItemKey? key, out bool isBool) {
        isBool = SaveDataMapping.Instance.PersistentBoolIndices.TryGetValue(index, out key);
        if (isBool) {
            return sd.PersistentBools.TryGetValue(key!.SceneName, key.Id, out var b) && b != null ? b.Value : null;
        }

        if (!SaveDataMapping.Instance.PersistentIntIndices.TryGetValue(index, out key)) return null;

        return sd.PersistentInts.TryGetValue(key.SceneName, key.Id, out var i) && i != null ? i.Value : null;
    }

    private static object? OwnItem(byte[]? bytes, bool isBool) =>
        bytes is not { Length: > 0 } ? null :
        isBool ? bytes[0] == 1 : bytes[0] == 255 ? -1 : (int) bytes[0];

    /// <summary>
    /// For a save after the end of the session: the loaded room has stored the host's state over items that were put
    /// back. Put them back again, unless the player has won the fight since (its flag is set now).
    /// </summary>
    internal static void HoldAgain(
        Result result,
        PlayerData pd,
        IEnumerable<(ItemChange Change, List<string> Flags)> held
    ) {
        foreach (var (change, flags) in held) {
            if (flags.Any(flag => PlayerDataFields.TryGetValue(flag, out var f) && f.GetValue(pd) is true)) continue;

            result.Items.RemoveAll(c => c.IsBool == change.IsBool && c.Key.Equals(change.Key));
            result.Items.Add(change);
        }
    }

    private static byte[] Encode(object? value, string name) {
        // Game types are always JSON, whatever the mapping says for the field (fast travel data has no encoder)
        Type? type = null;
        if (value != null && !JsonTypes.TryGetValue(name, out type) && value is FastTravelLocationData) {
            type = typeof(FastTravelLocationData);
        }

        if (value != null && type != null) {
            return EncodeUtil.EncodeSaveDataValue(
                System.Text.Encoding.UTF8.GetBytes(JsonUtil.ToJson(value, type)),
                name
            );
        }

        return EncodeUtil.EncodeSaveDataValue(value, name);
    }

    private static object? Decode(string name, byte[] bytes) {
        var value = EncodeUtil.DecodeSaveDataValue(name, bytes);
        if (!JsonTypes.TryGetValue(name, out var type) && name == "DiscoveredLocations") {
            type = typeof(FastTravelLocationData);
        }

        return value is byte[] json && type != null
            ? JsonUtil.FromJson(System.Text.Encoding.UTF8.GetString(json), type)
            : value;
    }

    /// <summary>
    /// Log <c>world_field_unencodable</c> once for every world PlayerData field whose type the merge cannot encode.
    /// </summary>
    internal static void AuditEncodable() {
        if (_audited) {
            return;
        }

        _audited = true;
        foreach (var (name, props) in SaveDataMapping.Instance.PlayerDataVarProperties) {
            if (props.Class != SaveDataMapping.SaveClass.World || !PlayerDataFields.TryGetValue(name, out var field)) {
                continue;
            }

            var type = field.FieldType;
            var ok = type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(byte[]) ||
                     type == typeof(UnityEngine.Vector2) || type == typeof(UnityEngine.Vector3) ||
                     type == typeof(List<string>) || type == typeof(HashSet<string>) || type == typeof(List<int>) ||
                     type == typeof(List<UnityEngine.Vector3>) || type == typeof(FastTravelLocationData);
            if (!ok) {
                TestEventLog.Log("world_field_unencodable", ("key", name), ("type", type.FullName));
            }
        }
    }

    private static void MergePlayerData(
        Result result,
        PlayerData pd,
        string? name,
        ushort index,
        byte[]? ownBytes,
        byte[]? knownBytes,
        bool isBundle,
        bool adoptStory
    ) {
        if (name == null || ownBytes == null || !PlayerDataFields.TryGetValue(name, out var field) ||
            !SaveDataMapping.Instance.PlayerDataVarProperties.TryGetValue(name, out var props)) {
            return;
        }

        var own = Decode(name, ownBytes);
        var live = field.GetValue(pd);
        var liveBytes = Encode(live, name);
        result.Keys++;

        object? written;
        var rule = props.Merge;
        if (isBundle) {
            if (adoptStory) {
                written = OrMax(own, live) ?? live;
                if (!ownBytes.SequenceEqual(liveBytes)) {
                    result.BundleAdopted++;
                }
            } else {
                written = own;
                if (!ownBytes.SequenceEqual(liveBytes)) {
                    result.BundleKept++;
                }
            }
        } else {
            switch (rule) {
                case "or" or "max":
                    written = OrMax(own, live) ?? live;
                    break;
                case "union":
                    written = Union(own, live) ?? live;
                    break;
                case "setonce":
                    // A marker that is set once (0 = not yet): the host's value wins, the own one stays if the host has none
                    written = live is float liveSingle && liveSingle == 0f && own is float ownSingle ? ownSingle : live;
                    break;
                case "session":
                    // Only a value that the player changed herself in the session (it differs from what the server
                    // last had) is part of her progress, otherwise it is the host's session state
                    var changed = knownBytes == null || !knownBytes.SequenceEqual(liveBytes);
                    written = changed ? live : own;
                    if (!changed && !ownBytes.SequenceEqual(liveBytes)) {
                        result.SessionOnlyReverted++;
                    }

                    break;
                default:
                    written = live;
                    break;
            }
        }

        Classify(result, name, own, live, written, ownBytes, liveBytes, isBundle, rule);
        if (!Encode(written, name).SequenceEqual(liveBytes)) {
            result.PlayerData.Add(new PlayerDataChange(name, written));
        }
    }

    private static void Classify(
        Result result,
        string name,
        object? own,
        object? live,
        object? written,
        byte[] ownBytes,
        byte[] liveBytes,
        bool isBundle,
        string? rule
    ) {
        var writtenBytes = Encode(written, name);
        if (ownBytes.SequenceEqual(liveBytes)) {
            result.Unchanged++;
            return;
        }

        if (writtenBytes.SequenceEqual(liveBytes)) {
            result.FromHost++;
            if (!isBundle && rule == "or") result.OrKept++;
            if (!isBundle && rule == "max") result.MaxKept++;
        } else if (writtenBytes.SequenceEqual(ownBytes)) {
            result.KeptOwn++;
            if (!isBundle && rule == "or") result.OrKept++;
            if (!isBundle && rule == "max") result.MaxKept++;
        } else {
            result.Mixed++;
            if (rule == "union") result.UnionAdded++;
        }
    }

    private static void MergeItem(
        Result result,
        SceneData sd,
        PersistentItemKey key,
        bool isBool,
        byte[]? ownBytes,
        bool isBundle,
        bool adoptStory
    ) {
        object? live;
        if (isBool) {
            live = sd.PersistentBools.TryGetValue(key.SceneName, key.Id, out var b) && b != null ? b.Value : null;
        } else {
            live = sd.PersistentInts.TryGetValue(key.SceneName, key.Id, out var i) && i != null ? i.Value : null;
        }

        object? own = null;
        if (ownBytes is { Length: > 0 }) {
            own = isBool ? ownBytes[0] == 1 : (ownBytes[0] == 255 ? -1 : (int) ownBytes[0]);
        }

        result.Keys++;
        if (Equals(own, live)) {
            result.Unchanged++;
            return;
        }

        object? written;
        if (isBundle && !adoptStory) {
            written = own;
            result.BundleKept++;
        } else {
            written = live == null ? own : own == null ? live : OrMax(own, live);
            if (isBundle) {
                result.BundleAdopted++;
            }
        }

        if (Equals(written, live)) {
            result.FromHost++;
            return;
        }

        if (Equals(written, own)) {
            result.KeptOwn++;
            if (!isBundle) {
                if (isBool) result.OrKept++;
                else result.MaxKept++;
            }
        } else {
            result.Mixed++;
        }

        result.Items.Add(new ItemChange(key, isBool, written, written == null));
    }

    /// <summary>
    /// OR for bools, max for ints, null if the type has no monotonic rule.
    /// </summary>
    private static object? OrMax(object? own, object? live) {
        return (own, live) switch {
            (bool a, bool b) => a || b,
            (int a, int b) => System.Math.Max(a, b),
            (float a, float b) => System.Math.Max(a, b),
            _ => null
        };
    }

    /// <summary>
    /// Union of two collections (own elements first), null for other types.
    /// </summary>
    private static object? Union(object? own, object? live) {
        switch (own, live) {
            case (List<string> a, List<string> b):
                return a.Concat(b).Distinct().ToList();
            case (List<int> a, List<int> b):
                return a.Concat(b).Distinct().ToList();
            case (List<Vector3> a, List<Vector3> b):
                return a.Concat(b).Distinct().ToList();
            case (FastTravelLocationData a, FastTravelLocationData b): {
                var merged = new FastTravelLocationData();
                foreach (var (key, data) in a.Enumerate()) {
                    merged.SetData(key, data);
                }

                foreach (var (key, data) in b.Enumerate()) {
                    var cur = merged.GetData(key);
                    merged.SetData(key, new FastTravelLocationData.Data {
                        HasAppeared = cur.HasAppeared || data.HasAppeared,
                        IsSeen = cur.IsSeen || data.IsSeen
                    });
                }

                return merged;
            }
            case (HashSet<string> a, HashSet<string> b): {
                var set = new HashSet<string>(a);
                set.UnionWith(b);
                return set;
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// Create copies of PlayerData and SceneData with the merge applied; the given live objects are not changed.
    /// Returns the originals when the merge changes nothing of the respective object.
    /// </summary>
    internal static (PlayerData, SceneData) CreateMergedCopies(PlayerData pd, SceneData sd, Result result) {
        var mergedPd = pd;
        var mergedSd = sd;

        if (result.PlayerData.Count > 0 && MemberwiseClone != null) {
            mergedPd = (PlayerData) MemberwiseClone.Invoke(pd, null);
            foreach (var change in result.PlayerData) {
                PlayerDataFields[change.Name].SetValue(mergedPd, change.Value);
            }
        }

        if (result.Items.Count > 0 && MemberwiseClone != null && BoolsField != null && IntsField != null) {
            mergedSd = (SceneData) MemberwiseClone.Invoke(sd, null);
            BoolsField.SetValue(mergedSd, CopyCollection(sd.PersistentBools, BoolsField.FieldType));
            IntsField.SetValue(mergedSd, CopyCollection(sd.PersistentInts, IntsField.FieldType));
            Apply(mergedSd, result.Items);
        }

        return (mergedPd, mergedSd);
    }

    private static object CopyCollection<T, TContainer>(
        SceneData.PersistentItemDataCollection<T, TContainer> source,
        Type collectionType
    ) where TContainer : SceneData.SerializableItemData<T>, new() {
        var copy = (SceneData.PersistentItemDataCollection<T, TContainer>) Activator.CreateInstance(
            collectionType,
            true
        )!;
        source.Mutate(item => copy.SetValue(new PersistentItemData<T> {
            ID = item.ID,
            SceneName = item.SceneName,
            IsSemiPersistent = item.IsSemiPersistent,
            Value = item.Value,
            Mutator = item.Mutator
        }));
        return copy;
    }

    /// <summary>
    /// Write the merge into the live objects (end of the session).
    /// </summary>
    internal static void Apply(PlayerData pd, SceneData sd, Result result) {
        foreach (var change in result.PlayerData) {
            PlayerDataFields[change.Name].SetValue(pd, change.Value);
        }

        Apply(sd, result.Items);
    }

    private static void Apply(SceneData sd, List<ItemChange> items) {
        foreach (var change in items) {
            var key = change.Key;
            if (change.IsBool) {
                if (change.Remove) {
                    sd.PersistentBools.Remove(key.SceneName, key.Id);
                    continue;
                }

                sd.PersistentBools.TryGetValue(key.SceneName, key.Id, out var existing);
                sd.PersistentBools.SetValue(new PersistentItemData<bool> {
                    ID = key.Id,
                    SceneName = key.SceneName,
                    Value = (bool) change.Value!,
                    IsSemiPersistent = existing?.IsSemiPersistent == true || SaveManager.SemiPersistentKeys.Contains(key),
                    Mutator = existing?.Mutator ?? default
                });
            } else {
                if (change.Remove) {
                    sd.PersistentInts.Remove(key.SceneName, key.Id);
                    continue;
                }

                sd.PersistentInts.TryGetValue(key.SceneName, key.Id, out var existing);
                sd.PersistentInts.SetValue(new PersistentItemData<int> {
                    ID = key.Id,
                    SceneName = key.SceneName,
                    Value = (int) change.Value!,
                    IsSemiPersistent = existing?.IsSemiPersistent == true || SaveManager.SemiPersistentKeys.Contains(key),
                    Mutator = existing?.Mutator ?? default
                });
            }
        }
    }
}
