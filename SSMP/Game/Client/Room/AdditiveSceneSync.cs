using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Parts of a room that the game loads as an extra scene, depending on a test (e.g. a boss with its floor). The test may
/// ask for an ability or quest, which every player has for herself, so two players would stand in different rooms. Who
/// loads such a scene says so; the server keeps it while the room has players (the scene host's word first) and everybody
/// loads the same one, at best already while entering. A scene that is loaded is never taken away.
/// </summary>
internal class AdditiveSceneSync {
    private const BindingFlags Members =
        BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private const float CheckInterval = 0.5f;
    private const string RestSuffix = "_rest";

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

    /// <param name="send">Sends the loader path and loaded scene of the current room.</param>
    /// <param name="isSceneHost">Whether this player is the scene host, null while not known.</param>
    public AdditiveSceneSync(Action<string, string> send, Func<bool?> isSceneHost) {
        _send = send;
        _isSceneHost = isSceneHost;
    }

    public void RegisterHooks() {
        Add("TryTestLoad", OnTryTestLoad);
        Add("OnWasLoaded", OnWasLoaded);
        SSMP.Util.SceneEvents.SceneLoaded += OnSceneLoaded;
    }

    public void DeregisterHooks() {
        SSMP.Util.SceneEvents.SceneLoaded -= OnSceneLoaded;
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        _claims.Clear();
        OnRoomChanged("");
        _orphans.Clear();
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

        if (!_check || Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + CheckInterval;
        LoadClaimed();
    }

    /// <summary>Load what others in this room have and this player has not, while she is already in it.</summary>
    private void LoadClaimed() {
        var gameManager = global::GameManager.instance;
        if (!gameManager || SceneAdditiveLoadConditional.LoadInSequence || gameManager.IsInSceneTransition ||
            !HeroController.instance) return;

        _check = false;
        var scene = SceneUtil.GetCurrentSceneName();
        if (!_claims.TryGetValue(scene, out var claims)) return;

        foreach (var loader in Object.FindObjectsByType<SceneAdditiveLoadConditional>(FindObjectsSortMode.None)) {
            if (!loader.isActiveAndEnabled || loader.gameObject.scene.name != scene || _late.ContainsKey(loader) ||
                !claims.TryGetValue(RoomSync.PathOf(loader.transform), out var claimed)) continue;

            // It has something already (loaded or loading): that stays, a player may stand in it
            if (typeof(SceneAdditiveLoadConditional).GetField("_additiveSceneLoads", Members)?.GetValue(null) is IList list &&
                list.Contains(loader)) {
                if (_loaded.TryGetValue(loader, out var mine) && mine != claimed) Log(loader, claimed, "kept_own");
                continue;
            }

            if (SceneManager.GetSceneByName(claimed).isLoaded) continue;

            _late[loader] = (claimed, scene);
            Log(loader, claimed, "late");
            // Tests (now with the claim), registers and loads as when the room is entered
            typeof(SceneAdditiveLoadConditional).GetMethod("Start", Members)?.Invoke(loader, null);
        }
    }

    private bool OnTryTestLoad(Func<SceneAdditiveLoadConditional, bool> orig, SceneAdditiveLoadConditional self) {
        // Only ever set by the test, so it must be cleared after a claim has set it
        Set(self, "loadAlt", false);
        var result = orig(self);
        var main = Field(self, "sceneNameToLoad") as string;
        var alt = Field(self, "altSceneNameToLoad") as string;
        var own = result ? (Field(self, "loadAlt") is true ? alt : main) ?? "" : "";
        _own[self] = own;

        if (!_claims.TryGetValue(self.gameObject.scene.name, out var claims)) return result;

        if (!claims.TryGetValue(RoomSync.PathOf(self.transform), out var claimed)) {
            // Two forms of one thing (e.g. the boss and its remains), each with its own loader: not both
            var other = own.EndsWith(RestSuffix) ? own.Substring(0, own.Length - RestSuffix.Length) : own + RestSuffix;
            if (own.Length == 0 || !claims.ContainsValue(other)) return result;

            Log(self, other, "blocked_" + own);
            return false;
        }

        if (claimed == own || claimed != main && claimed != alt) return result;

        Set(self, "loadAlt", claimed != main);
        Log(self, claimed, "instead_of_" + (own.Length == 0 ? "nothing" : own));
        return true;
    }

    private void OnWasLoaded(Action<SceneAdditiveLoadConditional> orig, SceneAdditiveLoadConditional self) {
        var loaded = (Field(self, "loadAlt") is true
            ? Field(self, "altSceneNameToLoad")
            : Field(self, "sceneNameToLoad")) as string ?? "";

        // The flag it sets is the player's own: not for a scene she only has because of another player
        if (!_own.TryGetValue(self, out var own) || own == loaded) orig(self);

        _late.Remove(self);
        if (Field(self, "sceneLoaded") is not true) return;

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

    private static void Log(SceneAdditiveLoadConditional loader, string claimed, string how) =>
        TestEventLog.Log(
            "additive_scene_followed", ("scene", loader.gameObject.scene.name), ("loaded", claimed),
            ("loader", loader.name), ("how", how)
        );

    private static object? Field(object? target, string name) =>
        typeof(SceneAdditiveLoadConditional).GetField(name, Members)?.GetValue(target);

    private static void Set(SceneAdditiveLoadConditional target, string name, object value) =>
        typeof(SceneAdditiveLoadConditional).GetField(name, Members)?.SetValue(target, value);
}
