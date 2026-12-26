// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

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
/// What a room picks by chance (the trap sets of the Mist, children switched on at random) is the same for everybody,
/// without anybody rolling for the others: every game derives it from the session's number, which the server gives
/// everybody, the room's round (see the server's RoomRounds), the chooser and how often it drew. The game has one
/// stream of numbers per room visit, made after the room's first objects drew from the one of the room before, so each
/// chooser gets a stream of its own.
/// </summary>
internal class SceneSeeds {
    private readonly Func<bool> _connected;
    private readonly List<Hook> _hooks = [];

    private int? _session;
    private readonly Dictionary<string, (int Kept, int Fresh)> _rounds = new();

    /// <summary>How often a chooser of a loaded scene drew.</summary>
    private readonly Dictionary<(Scene Scene, string Chooser), int> _draws = new();

    private readonly HashSet<Scene> _logged = [];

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
                    Seeded(self, "", () => orig(self)))
            ));
            _hooks.Add(new Hook(
                typeof(GetRandomChildSceneSeed).GetMethod(nameof(GetRandomChildSceneSeed.OnEnter), members),
                (Action<Action<GetRandomChildSceneSeed>, GetRandomChildSceneSeed>) ((orig, self) =>
                    Seeded(self.Fsm.FsmComponent, self.Fsm.Name + "/" + self.State?.Name, () => orig(self)))
            ));
        } catch (Exception e) {
            Logger.Warn($"Could not hook the scene seed: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        _session = null;
        _rounds.Clear();
        _draws.Clear();
        _logged.Clear();
    }

    /// <summary>The game's scene seed: kept over a few changes of rooms.</summary>
    private void Seeded(Component? chooser, string what, System.Action draw) {
        var manager = global::GameManager.instance;
        if (!manager || Stream == null || NumberFor(chooser, what, false) is not { } number) {
            draw();
            return;
        }

        var games = manager.SceneSeededRandom;
        Stream.SetValue(manager, new Random(number));
        try {
            draw();
        } finally {
            Stream.SetValue(manager, games);
        }
    }

    /// <summary>A roll with Unity's chance: new at every visit of the room, the same for all who are in that one.</summary>
    public void Common(Component chooser, string what, System.Action draw) {
        if (NumberFor(chooser, what, true) is not { } number) {
            draw();
            return;
        }

        var games = UnityEngine.Random.state;
        UnityEngine.Random.InitState(number);
        try {
            draw();
        } finally {
            UnityEngine.Random.state = games;
        }
    }

    private int? NumberFor(Component? chooser, string what, bool fresh) {
        if (!_connected() || _session is not { } session || !chooser ||
            chooser!.gameObject.scene.name == "DontDestroyOnLoad") return null;

        var scene = chooser.gameObject.scene;
        _rounds.TryGetValue(scene.name, out var round);
        if (_logged.Add(scene)) {
            TestEventLog.Log(
                "scene_seed", ("scene", scene.name), ("session", session), ("kept", round.Kept), ("fresh", round.Fresh)
            );
        }

        var key = scene.name + "/" + RoomSync.PathOf(chooser.transform) + "/" + what + (fresh ? "/fresh" : "");
        _draws.TryGetValue((scene, key), out var before);
        _draws[(scene, key)] = before + 1;

        return Mix(Mix(session, scene.name, fresh ? round.Fresh : round.Kept), key, before);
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
        foreach (var key in _draws.Keys.Where(k => !k.Scene.isLoaded).ToList()) _draws.Remove(key);
        _logged.RemoveWhere(s => !s.isLoaded);
    }

    /// <summary>"session|scene:kept:fresh;...", see the server's RoomRounds.</summary>
    public void OnTold(string payload) {
        var parts = payload.Split('|');
        if (parts.Length != 2 || !TryNumber(parts[0], out var session)) return;

        if (_session != session) _rounds.Clear();
        _session = session;
        foreach (var entry in parts[1].Split(';')) {
            var values = entry.Split(':');
            if (values.Length == 3 && TryNumber(values[1], out var kept) && TryNumber(values[2], out var fresh)) {
                _rounds[values[0]] = (kept, fresh);
            }
        }
    }

    private static bool TryNumber(string text, out int number) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number);
}
