// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Quest.Rooms;
using SSMP.Game.Client.Save;
using SSMP.Util;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Parts of a room that the game loads as an extra scene, depending on a test (e.g. a boss with its floor). The test may
/// ask for an ability or quest, which every player has of their own, so two players would stand in different rooms. Who
/// loads such a scene says so; the server keeps it while the room has players (the scene host's word first) and all
/// load the same one, at best already while entering. A scene that is loaded is never taken away.
/// </summary>
internal class AdditiveSceneSync {
    private const BindingFlags Members =
        BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private const float CheckInterval = 0.5f;

    /// <summary>How far loaders that exclude each other are followed.</summary>
    private const int MaxDepth = 3;

    /// <summary>
    /// Extra scenes that show a first visit, with the own value that says it was seen. Who has it is not made to watch
    /// again because another player of the room sees it for the first time.
    /// </summary>
    private static readonly (string Scene, string Loader, string Seen)[] FirstVisits = [
        ("Belltown", "Cutscene Loader", "SeenBelltownCutscene"),
        ("Bellway_City", "Cutscene Loader", "visitedCitadel"),
        ("Song_02", "Cutscene Loader", "visitedCitadel")
    ];

    private int _depth;
    private readonly FollowedTests _tests = new();

    private readonly Action<string, string> _send;
    private readonly Func<bool?> _isSceneHost;

    private readonly List<Hook> _hooks = [];

    /// <summary>What the server says is loaded: scene, then path of the loader, then the loaded scene.</summary>
    private readonly Dictionary<string, Dictionary<string, string>> _claims = new();

    /// <summary>What the own test of a loader gave.</summary>
    private readonly Dictionary<SceneAdditiveLoadConditional, string> _own = new();

    /// <summary>The loaders of this room that have loaded, with the loaded scene.</summary>
    private readonly Dictionary<SceneAdditiveLoadConditional, string> _loaded = new();

    /// <summary>Loads that were started after entering and are not finished.</summary>
    private readonly Dictionary<SceneAdditiveLoadConditional, (string Loaded, string Room)> _late = new();

    /// <summary>Scenes whose room was left while they loaded, with that room.</summary>
    private readonly Dictionary<string, string> _orphans = new();

    private bool _report;
    private bool _reportedAsHost;
    private bool _check;
    private float _nextCheck;
    private bool _questCheck;

    /// <summary>Whether this is no fight, talk or change of rooms, for the loads that a quest asks for.</summary>
    public Func<bool> Quiet = () => true;

    /// <param name="send">Sends the loader path and loaded scene of the current room.</param>
    /// <param name="isSceneHost">Whether this player is the scene host, null while not known.</param>
    public AdditiveSceneSync(Action<string, string> send, Func<bool?> isSceneHost) {
        _send = send;
        _isSceneHost = isSceneHost;

        // Not only while connected: what a session leaves behind would stop the first room of the next game
        try {
            _cleanHook = new Hook(
                typeof(SceneAdditiveLoadConditional).GetMethod(
                    "Unload", Members, null, [typeof(Scene), typeof(List<AsyncOperationHandle<SceneInstance>>)], null
                ),
                (Action<Action<Scene, List<AsyncOperationHandle<SceneInstance>>>, Scene,
                    List<AsyncOperationHandle<SceneInstance>>>) ((orig, scene, operations) => {
                    try {
                        RemoveDeadLoaders();
                    } catch (Exception e) {
                        Logger.Warn($"Could not remove dead scene loaders: {e.Message}");
                    }

                    orig(scene, operations);
                })
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook SceneAdditiveLoadConditional.Unload: {e.Message}");
        }
    }

    // ReSharper disable once NotAccessedField.Local
    private readonly Hook? _cleanHook;

    /// <summary>
    /// The game only takes a loader off its list if its scene had finished loading. One whose room was left before that
    /// stays, destroyed, and the next change of rooms throws on it: a black screen until the game is restarted.
    /// </summary>
    private static void RemoveDeadLoaders() {
        if (typeof(SceneAdditiveLoadConditional).GetField("_additiveSceneLoads", Members)?.GetValue(null) is not
            List<SceneAdditiveLoadConditional> loaders) return;

        var removed = loaders.RemoveAll(l => !l);
        if (removed > 0) TestEventLog.Log("additive_scene_dead_loaders", ("removed", removed));
    }

    public void RegisterHooks() {
        Add("TryTestLoad", OnTryTestLoad);
        Add("OnWasLoaded", OnWasLoaded);
        HookCutsceneTitle();
        SSMP.Util.SceneEvents.SceneLoaded += OnSceneLoaded;
        _tests.RegisterHooks();
    }

    public void DeregisterHooks() {
        SSMP.Util.SceneEvents.SceneLoaded -= OnSceneLoaded;
        _tests.DeregisterHooks();
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        _claims.Clear();
        OnRoomChanged("");
        _orphans.Clear();
    }

    /// <summary>
    /// The script of a cutscene scene waits for the name of the area to have been shown. The game shows none for the
    /// area the player is in already, and the script would hold the player for good: who has been there before without
    /// having seen the cutscene, and now loads it, by the own test or by following.
    /// </summary>
    private void HookCutsceneTitle() {
        try {
            var area = typeof(AreaTitleController).GetField("currentAreaData", Members)!;
            var identifier = area.FieldType.GetField("Identifier", Members)!;
            _hooks.Add(new Hook(
                typeof(AreaTitleController).GetMethod("Finish", Members),
                (Action<Action<AreaTitleController>, AreaTitleController>) ((orig, self) => {
                    var data = PlayerData.instance;
                    var scene = self.gameObject.scene.name;
                    if (data != null && scene.EndsWith("_cutscene", StringComparison.Ordinal) &&
                        identifier.GetValue(area.GetValue(self)) is string name && name.Length > 0 &&
                        data.currentArea == name) {
                        // The title sets it again
                        data.currentArea = "";
                        TestEventLog.Log("cutscene_title_shown_again", ("scene", scene), ("area", name));
                    }

                    orig(self);
                })
            ));
        } catch (Exception e) {
            Logger.Warn($"Could not hook the area title of cutscenes: {e.Message}");
        }
    }

    private void Add(string name, Delegate detour) {
        try {
            _hooks.Add(new Hook(typeof(SceneAdditiveLoadConditional).GetMethod(name, Members), detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook SceneAdditiveLoadConditional.{name}: {e.Message}");
        }
    }

    /// <summary>
    /// The active room changed. Loaders of the new room may have tested already, so only those of other rooms go.
    /// </summary>
    public void OnRoomChanged(string room) {
        _tests.OnRoomChanged(room);
        // The game only unloads what has finished loading
        foreach (var pair in _late.Where(p => !IsIn(p.Key, room)).ToList()) {
            _late.Remove(pair.Key);
            if (Field(pair.Key, "sceneLoaded") is not false) continue;

            _orphans[pair.Value.Loaded] = pair.Value.Room;
            (typeof(SceneAdditiveLoadConditional).GetField("_additiveSceneLoads", Members)?.GetValue(null) as IList)
                ?.Remove(pair.Key);
        }

        foreach (var loader in _loaded.Keys.Where(l => !IsIn(l, room)).ToList()) _loaded.Remove(loader);
        foreach (var loader in _own.Keys.Where(l => !IsIn(l, room)).ToList()) _own.Remove(loader);
        _report = _loaded.Count > 0;
        _reportedAsHost = false;
        _check = true;
        _questCheck = false;
    }

    private static bool IsIn(SceneAdditiveLoadConditional loader, string room) =>
        loader && loader.gameObject.scene.name == room;

    /// <summary>The server's word about a room.</summary>
    public void OnClaim(string scene, string loaderPath, string loaded) {
        if (!_claims.TryGetValue(scene, out var claims)) _claims[scene] = claims = new Dictionary<string, string>();

        claims[loaderPath] = loaded;
        _check = true;
    }

    public void OnForget(string scene) => _claims.Remove(scene);

    public void Update() {
        _tests.Update();

        var isHost = _isSceneHost();
        if (isHost != null && _loaded.Count > 0 && (_report || isHost.Value && !_reportedAsHost)) {
            _report = false;
            _reportedAsHost = isHost.Value;
            var scene = SceneUtil.GetCurrentSceneName();
            foreach (var pair in _loaded) {
                if (pair.Key && pair.Key.gameObject.scene.name == scene) {
                    _send(RoomSync.PathOf(pair.Key.transform), pair.Value);
                }
            }
        }

        if (!_check && !_questCheck || Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + CheckInterval;
        LoadClaimed();
    }

    /// <summary>Load what others in this room have and this player has not, while they are already in it.</summary>
    private void LoadClaimed() {
        var gameManager = global::GameManager.instance;
        if (!gameManager || gameManager.IsInSceneTransition || !HeroController.instance ||
            gameManager.GameState != GlobalEnums.GameState.PLAYING) return;

        _check = false;
        var scene = SceneUtil.GetCurrentSceneName();
        if (_questCheck && Quiet()) {
            _questCheck = false;
            LoadForQuests(scene);
        }

        if (!_claims.TryGetValue(scene, out var claims)) return;

        foreach (var loader in Object.FindObjectsByType<SceneAdditiveLoadConditional>(FindObjectsSortMode.None)) {
            if (!loader.isActiveAndEnabled || loader.gameObject.scene.name != scene || _late.ContainsKey(loader) ||
                !claims.TryGetValue(RoomSync.PathOf(loader.transform), out var claimed)) continue;

            // It has something already (loaded or loading): that stays, a player may stand in it
            if (IsRegistered(loader)) {
                if (_loaded.TryGetValue(loader, out var mine) && mine != claimed) Log(loader, claimed, "kept_own");
                continue;
            }

            // What a quest asks for waits for a quiet moment
            if (HasQuestTests(loader) && !Quiet()) {
                _check = true;
                continue;
            }

            // Tested now, with the values of now
            if (SceneManager.GetSceneByName(claimed).isLoaded || !Test(loader) || NameOf(loader) != claimed) continue;

            LoadLate(loader, claimed, scene, "late");
        }
    }

    /// <summary>
    /// The quests of the players in the room grew: a loader that asks for one and has loaded nothing may now say yes.
    /// </summary>
    public void OnQuestsRaised() => _questCheck = true;

    private void LoadForQuests(string scene) {
        foreach (var loader in Object.FindObjectsByType<SceneAdditiveLoadConditional>(FindObjectsSortMode.None)) {
            if (!loader.isActiveAndEnabled || loader.gameObject.scene.name != scene || !HasQuestTests(loader) ||
                _late.ContainsKey(loader) || IsRegistered(loader) || !Test(loader)) continue;

            var name = NameOf(loader);
            if (name.Length == 0 || SceneManager.GetSceneByName(name).isLoaded) continue;

            LoadLate(loader, name, scene, "quest");
        }
    }

    private void LoadLate(SceneAdditiveLoadConditional loader, string loaded, string room, string how) {
        _late[loader] = (loaded, room);
        Log(loader, loaded, how);
        // The game sets this for every room change, but only clears it if the room had an extra scene to load. The
        // room is entered by now, so it is left over, and the loader would do nothing
        SceneAdditiveLoadConditional.LoadInSequence = false;
        // Tests (with the claim), registers and loads as when the room is entered
        typeof(SceneAdditiveLoadConditional).GetMethod("Start", Members)?.Invoke(loader, null);
    }

    private static bool HasQuestTests(SceneAdditiveLoadConditional loader) =>
        Field(loader, "questTests") is QuestTest[] { Length: > 0 };

    private bool OnTryTestLoad(Func<SceneAdditiveLoadConditional, bool> orig, SceneAdditiveLoadConditional self) {
        var main = Field(self, "sceneNameToLoad") as string;
        var alt = Field(self, "altSceneNameToLoad") as string;
        var before = Field(self, "loadAlt") is true;

        // Loaded or loading (asked again by another loader's blacklist): what it loads must not change anymore
        if (IsRegistered(self)) {
            orig(self);
            Set(self, "loadAlt", before);
            return !string.IsNullOrEmpty(before ? alt : main);
        }

        // Only ever set by the test, so it must be cleared after a claim has set it
        Set(self, "loadAlt", false);
        // A boss that is loaded this way is there as in the save host's world, see BossPresence
        var result = false;
        _tests.WithHostValues(self.gameObject, () => result = orig(self));
        var own = result ? (Field(self, "loadAlt") is true ? alt : main) ?? "" : "";
        _own[self] = own;

        if (_depth >= MaxDepth) return result;

        var room = self.gameObject.scene.name;
        var path = RoomSync.PathOf(self.transform);
        if (!_claims.TryGetValue(room, out var claims) || !claims.TryGetValue(path, out var claimed) ||
            claimed == own || claimed != main && claimed != alt) {
            _tests.Unfollow(room, path);
            return result;
        }

        // The world is the same for everybody: only what is the player's own may be overruled
        if (WorldDifference(self, claimed == main, out var field)) {
            Log(self, claimed, "world_differs", field);
            _tests.Unfollow(room, path);
            return result;
        }

        var seen = FirstVisits.FirstOrDefault(v => v.Scene == room && v.Loader == self.name).Seen;
        if (seen != null && PlayerData.instance.GetBool(seen)) {
            Log(self, claimed, "seen_already", seen);
            _tests.Unfollow(room, path);
            return result;
        }

        Set(self, "loadAlt", claimed != main);
        Log(self, claimed, "instead_of_" + (own.Length == 0 ? "nothing" : own));
        // Only the main scene tells which of the own values the other player passed with
        _tests.Follow(
            room, path, claimed, claimed == main ? FailedValues(self) : new Dictionary<string, bool>(),
            claimed == main ? FailedQuests(self) : []
        );
        return true;
    }

    /// <summary>The quest tests of the loader that the own player fails.</summary>
    private static List<QuestTest> FailedQuests(SceneAdditiveLoadConditional loader) =>
        RoomQuests.OwnOnly(
            () => (Field(loader, "questTests") as QuestTest[] ?? []).Where(t => t.Quest && !t.IsFulfilled).ToList()
        );

    /// <summary>
    /// The own values the loader's test failed on, with what it wanted. From the first group that no world value fails.
    /// </summary>
    private static Dictionary<string, bool> FailedValues(SceneAdditiveLoadConditional loader) {
        var groups = (Field(loader, "tests") as PlayerDataTest)?.TestGroups ?? [];
        foreach (var group in groups) {
            var failed = group.Tests.Where(t => !t.IsFulfilled(PlayerData.instance)).ToList();
            if (failed.Any(t => IsWorld(t.FieldName))) continue;

            return failed.Where(t => t.Type == PlayerDataTest.TestType.Bool)
                         .GroupBy(t => t.FieldName)
                         .ToDictionary(g => g.Key, g => g.First().BoolValue);
        }

        return new Dictionary<string, bool>();
    }

    /// <summary>
    /// Whether the loader's test gives something else here than for the player who claimed, because of the world.
    /// Read from the current values every time, as world values may arrive after the claim.
    /// </summary>
    /// <param name="loader">The loader.</param>
    /// <param name="wantsMain">Whether the claim is the main scene (the test passed for them), else the other.</param>
    /// <param name="field">The world field (or loader) that differs.</param>
    private bool WorldDifference(SceneAdditiveLoadConditional loader, bool wantsMain, out string field) {
        field = "";

        // Passed here and failed there: that can only be their own if the test asks for anything personal
        if (!wantsMain) {
            if (HasPersonalCondition(loader, 0)) return false;

            field = FieldsOf(loader).FirstOrDefault() ?? "";
            return true;
        }

        // Failed here: some group must be kept from passing by personal values only
        var groups = (Field(loader, "tests") as PlayerDataTest)?.TestGroups;
        if (groups is { Length: > 0 }) {
            var passable = false;
            foreach (var group in groups) {
                var world = group.Tests.FirstOrDefault(t => IsWorld(t.FieldName) && !t.IsFulfilled(PlayerData.instance));
                if (world.FieldName == null) {
                    passable = true;
                    break;
                }

                if (field.Length == 0) field = world.FieldName;
            }

            if (!passable) return true;
        }

        // Quests and doors are the player's own. A loader that excludes this one is judged by what it asks for
        foreach (var other in Field(loader, "otherLoaderBlacklist") as SceneAdditiveLoadConditional[] ?? []) {
            if (!other || !Test(other) || HasPersonalCondition(other, 0)) continue;

            field = FieldsOf(other).FirstOrDefault() ?? other.name;
            return true;
        }

        return false;
    }

    private static bool HasPersonalCondition(SceneAdditiveLoadConditional loader, int depth) =>
        FieldsOf(loader).Any(name => !IsWorld(name)) ||
        Field(loader, "questTests") is Array { Length: > 0 } ||
        Field(loader, "doorWhiteList") is Array { Length: > 0 } ||
        Field(loader, "doorBlackList") is Array { Length: > 0 } ||
        depth < MaxDepth && Field(loader, "otherLoaderBlacklist") is SceneAdditiveLoadConditional[] others &&
        others.Any(other => other && HasPersonalCondition(other, depth + 1));

    private static IEnumerable<string> FieldsOf(SceneAdditiveLoadConditional loader) =>
        (Field(loader, "tests") as PlayerDataTest)?.TestGroups?.SelectMany(g => g.Tests).Select(t => t.FieldName) ?? [];

    /// <summary>World values are the same for everybody in the session, anything else is the player's own.</summary>
    private static bool IsWorld(string field) =>
        SaveDataMapping.Instance.PlayerDataVarProperties.TryGetValue(field, out var properties) &&
        properties.Class == SaveDataMapping.SaveClass.World;

    /// <summary>The loader's test with the claims, counted so that loaders that exclude each other end.</summary>
    private bool Test(SceneAdditiveLoadConditional loader) {
        _depth++;
        try {
            return typeof(SceneAdditiveLoadConditional).GetMethod("TryTestLoad", Members)?.Invoke(loader, null) is true;
        } finally {
            _depth--;
        }
    }

    private static string NameOf(SceneAdditiveLoadConditional loader) =>
        Field(loader, Field(loader, "loadAlt") is true ? "altSceneNameToLoad" : "sceneNameToLoad") as string ?? "";

    private static bool IsRegistered(SceneAdditiveLoadConditional loader) =>
        typeof(SceneAdditiveLoadConditional).GetField("_additiveSceneLoads", Members)?.GetValue(null) is IList list &&
        list.Contains(loader);

    private void OnWasLoaded(Action<SceneAdditiveLoadConditional> orig, SceneAdditiveLoadConditional self) {
        var loaded = NameOf(self);

        // The flag it sets is the player's own: not for a scene they only have because of another player
        // Nor for one that only another player's quest asked for
        if ((!_own.TryGetValue(self, out var own) || own == loaded) && FailedQuests(self).Count == 0) orig(self);

        var late = _late.Remove(self);
        if (Field(self, "sceneLoaded") is not true) return;

        if (late) _tests.OnLateLoad();

        _loaded[self] = loaded;
        _report = true;
        TestEventLog.Log(
            "additive_scene_loaded", ("scene", self.gameObject.scene.name), ("loaded", loaded),
            ("loader", self.name), ("own", _own.TryGetValue(self, out own) ? own : loaded)
        );
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
        if (!_orphans.TryGetValue(scene.name, out var room)) return;

        _orphans.Remove(scene.name);
        if (SceneUtil.GetCurrentSceneName() == room) return;

        TestEventLog.Log("additive_scene_orphan_unloaded", ("loaded", scene.name));
        SceneManager.UnloadSceneAsync(scene);
    }

    private static void Log(SceneAdditiveLoadConditional loader, string claimed, string how, string field = "") =>
        TestEventLog.Log(
            "additive_scene_followed", ("scene", loader.gameObject.scene.name), ("loaded", claimed),
            ("loader", loader.name), ("how", how), ("field", field)
        );

    private static object? Field(object? target, string name) =>
        typeof(SceneAdditiveLoadConditional).GetField(name, Members)?.GetValue(target);

    private static void Set(SceneAdditiveLoadConditional target, string name, object value) =>
        typeof(SceneAdditiveLoadConditional).GetField(name, Members)?.SetValue(target, value);
}
