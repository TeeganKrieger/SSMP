using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Random = System.Random;

namespace SSMP.Game.Client.Room;

/// <summary>
/// What the game picks with its scene seed (the trap sets of the Mist, children switched on by chance) is the same for
/// everybody in a room. The game has one stream of random numbers per room visit, made after the room's first objects
/// drew from the one of the room before, so a shared seed alone would not do: while a game is connected, every chooser
/// draws from a stream of its own, made of the room's seed, the chooser and how often it drew. The seed of the first
/// player of a room is kept by the server while anybody is in it, and told to everybody before they get there.
/// </summary>
internal class SceneSeeds {
    /// <summary>For this many changes of rooms a game keeps a seed of its own, as the game does.</summary>
    private const int Kept = 3;

    private readonly Func<bool> _connected;
    private readonly List<Hook> _hooks = [];

    /// <summary>What the server says, per scene: the room it was told for and the seed.</summary>
    private readonly Dictionary<string, (string Room, int Seed)> _shared = new();

    private readonly Dictionary<string, (int Seed, int Left)> _own = new();

    /// <summary>Own seeds that were drawn from and that the server has not heard of.</summary>
    private readonly Dictionary<string, int> _untold = new();

    /// <summary>How often a chooser of a loaded scene drew.</summary>
    private readonly Dictionary<(Scene Scene, string Chooser), int> _draws = new();

    private static readonly PropertyInfo? Stream = typeof(global::GameManager).GetProperty(
        "SceneSeededRandom", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
    );

    public SceneSeeds(Func<bool> connected) {
        _connected = connected;
    }

    public void RegisterHooks() {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try {
            _hooks.Add(new Hook(
                typeof(ActivateRandomChildren).GetMethod("OnEnable", members),
                (Action<Action<ActivateRandomChildren>, ActivateRandomChildren>) ((orig, self) =>
                    Draw(self, "", () => orig(self)))
            ));
            _hooks.Add(new Hook(
                typeof(GetRandomChildSceneSeed).GetMethod(nameof(GetRandomChildSceneSeed.OnEnter), members),
                (Action<Action<GetRandomChildSceneSeed>, GetRandomChildSceneSeed>) ((orig, self) =>
                    Draw(self.Fsm.FsmComponent, self.Fsm.Name + "/" + self.State?.Name, () => orig(self)))
            ));
        } catch (Exception e) {
            Logger.Warn($"Could not hook the scene seed: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        _shared.Clear();
        _own.Clear();
        _untold.Clear();
        _draws.Clear();
    }

    private void Draw(Component? chooser, string what, System.Action draw) {
        var manager = global::GameManager.instance;
        if (!_connected() || !manager || !chooser || Stream == null ||
            chooser!.gameObject.scene.name == "DontDestroyOnLoad") {
            draw();
            return;
        }

        var scene = chooser.gameObject.scene;
        var key = RoomSync.PathOf(chooser.transform) + "/" + what;
        _draws.TryGetValue((scene, key), out var before);
        _draws[(scene, key)] = before + 1;

        var seed = SeedOf(scene.name);
        var games = manager.SceneSeededRandom;
        Stream.SetValue(manager, new Random(Mix(seed, scene.name + "/" + key, before)));
        try {
            draw();
        } finally {
            Stream.SetValue(manager, games);
        }
    }

    private int SeedOf(string scene) {
        if (_shared.TryGetValue(scene, out var told)) {
            _own[scene] = (told.Seed, Kept);
            return told.Seed;
        }

        if (!_own.TryGetValue(scene, out var own)) {
            own = (UnityEngine.Random.Range(0, 99999), Kept);
            _own[scene] = own;
            TestEventLog.Log("scene_seed", ("scene", scene), ("seed", own.Seed), ("from", "own"));
        }

        _untold[scene] = own.Seed;
        return own.Seed;
    }

    /// <summary>The same number for the same words in every game: a string's own hash is not promised to be.</summary>
    internal static int Mix(int seed, string chooser, int draw) {
        unchecked {
            var hash = 2166136261u;
            foreach (var character in chooser) hash = (hash ^ character) * 16777619u;
            hash = (hash ^ (uint) seed) * 16777619u;
            hash = (hash ^ (uint) draw) * 16777619u;
            return (int) (hash & int.MaxValue);
        }
    }

    public void OnRoomChanged(string room) {
        foreach (var scene in _own.Keys.ToList()) {
            var (seed, left) = _own[scene];
            if (scene == room) _own[scene] = (seed, Kept);
            else if (left <= 1) _own.Remove(scene);
            else _own[scene] = (seed, left - 1);
        }

        foreach (var key in _draws.Keys.Where(k => !k.Scene.isLoaded).ToList()) _draws.Remove(key);
    }

    /// <summary>"scene|seed" for each seed of this game that the server should know, once it has this player in the room.</summary>
    public IEnumerable<string> Untold() {
        if (_untold.Count == 0) return [];

        // A room that was left before it could be told is forgotten
        var messages = _untold.Where(u => SceneManager.GetSceneByName(u.Key).isLoaded)
                              .Select(u => u.Key + "|" + u.Value.ToString(CultureInfo.InvariantCulture))
                              .ToList();
        _untold.Clear();
        return messages;
    }

    public void OnTold(string room, string payload) {
        var parts = payload.Split('|');
        if (parts.Length != 2 ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed)) return;

        _shared[parts[0]] = (room, seed);
        TestEventLog.Log("scene_seed", ("scene", parts[0]), ("seed", seed), ("from", "server"));
    }

    /// <summary>The room is empty: the next one in it picks anew.</summary>
    public void OnForget(string room) {
        foreach (var scene in _shared.Where(s => s.Value.Room == room).Select(s => s.Key).ToList()) {
            _shared.Remove(scene);
        }
    }
}
