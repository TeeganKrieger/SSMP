using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The start of Act 3 (<c>GameManager.StartAct3</c>) rewrites much more than the act: wishes end, quest items go, the
/// tools are unequipped, the respawn point moves to the tower. A guest who does not adopt the story goes home with
/// their own Act 2, so what it changed is noted here and put back in their own save wherever it still is as Act 3 left
/// it. What they changed since, and what they earned, stays.
///
/// Nothing needs to be stored: every write of the own save goes through the merge, so the disk never has the values of
/// the session without the own ones being put back.
/// </summary>
internal class Act3OwnData {
    /// <summary>
    /// Not put back: the corpse's rosaries were given back and must not be there twice, the journal only counts up,
    /// and the act itself belongs to the story bundle.
    /// </summary>
    private static readonly HashSet<string> Kept = [
        "geo", "HeroCorpseScene", "HeroCorpseMarkerGuid", "HeroCorpseMarkerGuidString", "HeroCorpseMoneyPool",
        "HeroCorpseType", "IsSilkSpoolBroken", "EnemyJournalKillData", StoryWake.ActFlag, StoryWake.WokeUp,
        "act3_enclaveWakeSceneCompleted"
    ];

    /// <summary>The respawn point goes back as a whole while it is still in the tower.</summary>
    private static readonly string[] Respawn =
        ["respawnScene", "respawnMarkerName", "respawnType", "mapZone", "extraRestZone"];

    /// <summary>
    /// The wishes of Act 3's own line. They are accepted on the way into Act 3 (not by <c>StartAct3</c> itself) and by
    /// playing there, so they are told by name.
    /// </summary>
    private const string Act3Wishes = "Black Thread";

    /// <summary>
    /// Flags that the game only sets while the world is in Act 3 (<c>GameManager.TimePasses</c>), in any visit.
    /// </summary>
    private static readonly string[] Act3Flags =
        [
            "enclaveNPC_songKnightFan", "pinstressQuestReady", "HuntressRuntAppeared", "CrowCourtInSession",
            "FleaGamesCanStart", "songChevalierActiveInSong_02", "songChevalierActiveInSong_24",
            "songChevalierActiveInSong_07", "songChevalierActiveInHang_02",
            // Written by rooms of the Act 3 world: what a visitor sees there (the destroyed Bonetown hides map pins)
            "seenBonetownDestroyed", "SeenMortLeft", "sawPlinneyLeft", "MetEnclaveScaredPilgrim",
            "mapperConvo_WhiteFlower", "shermaCaretakerConvo1", "shermaCaretakerConvoFinal"
        ];

    private const string WallScene = "Song_Enclave_Tube";
    private const string WallId = "One Way Wall";

    private static readonly FieldInfo[] Fields = typeof(PlayerData).GetFields(BindingFlags.Public | BindingFlags.Instance)
        .Where(f => !f.IsInitOnly && !Kept.Contains(f.Name))
        .ToArray();

    /// <summary>A value (or one entry of a named list) before and after. An empty string is "not there".</summary>
    private readonly record struct Change(string Own, string Act3);

    private readonly Dictionary<string, Change> _values = new();
    private readonly Dictionary<(string Field, string Name), Change> _entries = new();
    private readonly Dictionary<string, Change> _respawn = new();

    /// <summary>Whether the wall was closed before Act 3 opened it.</summary>
    private (bool Noted, bool? Own) _wall;

    /// <summary>The wishes of Act 3 and the unset flags of <see cref="Act3Flags"/> of the own save at the join.</summary>
    private (HashSet<string> Wishes, List<string> Unset)? _joined;

    /// <summary>The own save as it was loaded, before anything of the session is on it.</summary>
    public void NoteOwn(PlayerData pd) {
        var wishes = new HashSet<string>(
            pd.QuestCompletionData.GetValidNames().Where(n => n.StartsWith(Act3Wishes, StringComparison.Ordinal))
        );
        // With them every flag that is about Act 3 by its name (first meetings and talks there)
        var named = typeof(PlayerData).GetFields()
                                      .Where(f => f.FieldType == typeof(bool) && f.Name.Contains("Act3") &&
                                                  IsPersonal(f.Name))
                                      .Select(f => f.Name);
        var unset = Act3Flags.Concat(named).Where(name => !pd.GetBool(name)).ToList();
        _joined = (wishes, unset);
    }

    private static bool IsPersonal(string name) {
        var mapping = SaveDataMapping.Instance;
        return mapping.PlayerDataVarProperties.TryGetValue(name, out var props) &&
               props.Class == SaveDataMapping.SaveClass.Personal;
    }

    /// <summary>Run the start of Act 3 and note what it changes.</summary>
    public void Record(Action startAct3) {
        var pd = PlayerData.instance;
        var sceneData = SceneData.instance;
        var before = Snapshot(pd);
        var wall = Wall(sceneData);

        startAct3();

        var after = Snapshot(pd);
        if (before.TryGetValue(Respawn[0], out _)) {
            foreach (var name in Respawn) {
                if (before.TryGetValue(name, out var own) && after.TryGetValue(name, out var act3)) {
                    _respawn[name] = new Change(_respawn.TryGetValue(name, out var first) ? first.Own : (string) own,
                        (string) act3);
                }
            }
        }

        foreach (var pair in before) {
            var name = pair.Key;
            if (Respawn.Contains(name) || !after.TryGetValue(name, out var now)) continue;

            if (pair.Value is Dictionary<string, string> ownList && now is Dictionary<string, string> newList) {
                foreach (var entry in ownList.Keys.Union(newList.Keys)) {
                    Note(
                        _entries, (name, entry), ownList.TryGetValue(entry, out var o) ? o : "",
                        newList.TryGetValue(entry, out var n) ? n : ""
                    );
                }
            } else if (pair.Value is string ownValue && now is string newValue) {
                Note(_values, name, ownValue, newValue);
            }
        }

        if (!_wall.Noted && wall != true && Wall(sceneData) == true) _wall = (true, wall);

        TestEventLog.Log(
            "act3_own_noted", ("values", string.Join(",", _values.Keys)),
            ("entries", string.Join(",", _entries.Keys.Select(k => $"{k.Field}:{k.Name}"))),
            ("respawn", _respawn.TryGetValue(Respawn[0], out var r) ? r.Own : ""), ("wall", _wall.Noted)
        );
    }

    private static void Note<T>(Dictionary<T, Change> changes, T key, string own, string act3) {
        if (own == act3) return;

        changes[key] = new Change(changes.TryGetValue(key, out var first) ? first.Own : own, act3);
    }

    /// <summary>
    /// Add to a merge of the own save what goes back: values that are still as the start of Act 3 left them.
    /// </summary>
    public void Restore(PlayerData pd, WorldMerge.Result result) {
        var restored = new List<string>();
        foreach (var pair in _values) {
            Guard(pair.Key, () => {
                var field = typeof(PlayerData).GetField(pair.Key)!;
                if (Json(field.GetValue(pd), field.FieldType) != pair.Value.Act3) return;

                Add(result, pair.Key, JsonUtil.FromJson(pair.Value.Own, field.FieldType), restored);
            });
        }

        foreach (var list in _entries.GroupBy(e => e.Key.Field)) {
            Guard(list.Key, () => {
                var field = typeof(PlayerData).GetField(list.Key)!;
                var live = field.GetValue(pd);
                if (live == null || Entries(live) is not { } entries) return;

                // A copy: the game goes on with its own list
                var copy = Copy(live);
                var (runtime, type) = entries;
                var values = (IDictionary) Activator.CreateInstance(runtime.GetValue(live).GetType());
                foreach (DictionaryEntry entry in (IDictionary) runtime.GetValue(live)) values[entry.Key] = entry.Value;

                var changed = false;
                foreach (var entry in list) {
                    var name = entry.Key.Name;
                    var current = values.Contains(name) ? Json(values[name], type) : "";
                    if (current != entry.Value.Act3) continue;

                    if (entry.Value.Own == "") values.Remove(name);
                    else values[name] = JsonUtil.FromJson(entry.Value.Own, type);
                    changed = true;
                }

                if (!changed) return;

                runtime.SetValue(copy, values);
                Add(result, list.Key, copy, restored);
            });
        }

        if (_respawn.TryGetValue(Respawn[0], out var tower) && Json(pd.respawnScene, typeof(string)) == tower.Act3) {
            foreach (var pair in _respawn) {
                Guard(pair.Key, () => {
                    var field = typeof(PlayerData).GetField(pair.Key)!;
                    Add(result, pair.Key, JsonUtil.FromJson(pair.Value.Own, field.FieldType), restored);
                });
            }
        }

        if (_wall.Noted && Wall(SceneData.instance) == true) {
            var key = new PersistentItemKey { Id = WallId, SceneName = WallScene };
            result.Items.Add(new WorldMerge.ItemChange(key, true, _wall.Own, _wall.Own == null));
            restored.Add(WallId);
        }

        Guard("Act 3 wishes and flags", () => RestoreAct3Only(pd, result, restored));

        if (restored.Count > 0) TestEventLog.Log("act3_own_restored", ("values", string.Join(",", restored)));
    }

    /// <summary>What an Act 2 save can not have got by itself: taken out of it again.</summary>
    private void RestoreAct3Only(PlayerData pd, WorldMerge.Result result, List<string> restored) {
        // In a world of Act 2 the same flags (the knight that was woken) are the player's own doing
        if (!pd.blackThreadWorld || _joined is not var (ownWishes, unset)) return;

        foreach (var name in unset.Where(pd.GetBool)) Add(result, name, false, restored);

        // On top of what was put back above
        const string field = nameof(PlayerData.QuestCompletionData);
        var wishes = result.PlayerData.LastOrDefault(c => c.Name == field)?.Value ?? pd.QuestCompletionData;
        if (Entries(wishes) is not var (runtime, _)) return;

        var values = (IDictionary) runtime.GetValue(wishes);
        var added = values.Keys.Cast<string>()
                          .Where(n => n.StartsWith(Act3Wishes, StringComparison.Ordinal) && !ownWishes.Contains(n))
                          .ToList();
        if (added.Count == 0) return;

        var kept = (IDictionary) Activator.CreateInstance(values.GetType());
        foreach (DictionaryEntry entry in values) {
            if (!added.Contains((string) entry.Key)) kept[entry.Key] = entry.Value;
        }

        var copy = Copy(wishes);
        runtime.SetValue(copy, kept);
        Add(result, field, copy, restored);
        restored.AddRange(added);
    }

    internal static object Copy(object value) =>
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!
                      .Invoke(value, null);

    /// <summary>After the merge's own changes, so that this one counts.</summary>
    private static void Add(WorldMerge.Result result, string name, object? value, List<string> restored) {
        result.PlayerData.Add(new WorldMerge.PlayerDataChange(name, value));
        restored.Add(name);
    }

    private static void Guard(string name, Action action) {
        try {
            action();
        } catch (Exception e) {
            Logger.Warn($"Could not put back '{name}' of the own save:\n{e}");
        }
    }

    private static bool? Wall(SceneData? sceneData) =>
        sceneData != null && sceneData.PersistentBools.TryGetValue(WallScene, WallId, out var item) && item != null
            ? item.Value
            : null;

    /// <summary>The dictionary of a named list of the game and the type of its entries, null for other types.</summary>
    internal static (FieldInfo Runtime, Type Entry)? Entries(object value) {
        for (var type = value.GetType(); type != null; type = type.BaseType) {
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(SerializableNamedList<,>)) continue;

            var runtime = type.GetField("RuntimeData", BindingFlags.Instance | BindingFlags.NonPublic);
            return runtime == null ? null : (runtime, type.GetGenericArguments()[0]);
        }

        return null;
    }

    private static string Json(object? value, Type type) => JsonUtil.ToJson(value, type);

    /// <summary>Every field as JSON, a named list entry by entry.</summary>
    private static Dictionary<string, object> Snapshot(PlayerData pd) {
        var values = new Dictionary<string, object>();
        foreach (var field in Fields) {
            try {
                var value = field.GetValue(pd);
                if (value != null && Entries(value) is var (runtime, type)) {
                    var list = new Dictionary<string, string>();
                    foreach (DictionaryEntry entry in (IDictionary) runtime.GetValue(value)) {
                        list[(string) entry.Key] = Json(entry.Value, type);
                    }

                    values[field.Name] = list;
                } else {
                    values[field.Name] = Json(value, field.FieldType);
                }
            } catch (Exception e) {
                Logger.Debug($"Could not note '{field.Name}' before Act 3: {e.Message}");
            }
        }

        return values;
    }
}
