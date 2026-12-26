// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// One Mist for everybody: every game links the doors of a maze room by chance, so two who walk through the same door
/// would end up in different rooms. The first one in a room tells the server how its doors lead, the others follow
/// (see <see cref="MazeRoom.Follow"/>). How far each one is in the maze is joined, so that the next room is linked the
/// same whoever is first there.
/// </summary>
internal class MazeSync {
    public const string PulseType = "mazecount";

    private readonly Func<bool> _connected;
    private readonly List<Hook> _hooks = [];

    /// <summary>What the server says, per room.</summary>
    private readonly Dictionary<string, MazeRoom> _shared = new();

    private MazeController? _controller;
    private IReadOnlyList<TransitionPoint> _doors = [];
    private bool _unsent;
    private int _linking;

    private static readonly FieldInfo? Correct =
        typeof(MazeController).GetField("correctDoors", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Links the doors with the number that every game derives for it (see SceneSeeds).</summary>
    private readonly Action<Component, string, System.Action> _common;

    public MazeSync(Func<bool> connected, Action<Component, string, System.Action> common) {
        _connected = connected;
        _common = common;
    }

    public void RegisterHooks() {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try {
            _hooks.Add(new Hook(
                typeof(MazeController).GetMethod(nameof(MazeController.Activate), members),
                (Action<Action<MazeController>, MazeController>) ((orig, self) => {
                    // Before the game links its own doors and picks what is in the room
                    Guard(() => {
                        if (_connected() && !self.IsCapScene &&
                            _shared.TryGetValue(self.gameObject.scene.name, out var room)) {
                            Join(room.Count);
                        }
                    });
                    orig(self);
                })
            ));
            _hooks.Add(new Hook(
                typeof(MazeController).GetMethod("LinkDoors", members),
                (Action<Action<MazeController, IReadOnlyList<TransitionPoint>>, MazeController,
                    IReadOnlyList<TransitionPoint>>) ((orig, self, doors) => {
                    // It calls itself until there is a right door
                    if (_linking > 0) {
                        orig(self, doors);
                        return;
                    }

                    _linking++;
                    try {
                        // Two who come the same way at once get the same doors before anybody has said a word
                        _common(self, Way(), () => orig(self, doors));
                    } finally {
                        _linking--;
                    }

                    Guard(() => OnLinked(self, doors));
                })
            ));
        } catch (Exception e) {
            Logger.Warn($"Could not hook the maze: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        _shared.Clear();
        _controller = null;
        _doors = [];
        _unsent = false;
    }

    private static void Guard(System.Action act) {
        try {
            act();
        } catch (Exception e) {
            Logger.Warn($"Could not share the maze:\n{e}");
        }
    }

    /// <summary>What the game links the doors by, apart from chance.</summary>
    private static string Way() {
        var data = PlayerData.instance;
        return string.Join(
            "/", "maze", data.PreviousMazeScene, data.PreviousMazeDoor, data.PreviousMazeTargetDoor, Count().Write()
        );
    }

    private void OnLinked(MazeController controller, IReadOnlyList<TransitionPoint> doors) {
        if (!_connected()) return;

        _controller = controller;
        _doors = doors.Where(d => d).ToList();
        _unsent = true;
        // Before the silkflies hear of the right door
        if (_shared.TryGetValue(controller.gameObject.scene.name, out var room)) Apply(room);
    }

    /// <summary>The doors of this game, once, to tell the server after it has this player in the room.</summary>
    public string? TakeOffer(string scene) {
        if (!_unsent || !_controller || _controller!.gameObject.scene.name != scene) return null;

        _unsent = false;
        var doors = Read().Where(d => d.Scene.Length > 0 && d.Gate.Length > 0).ToList();
        return doors.Count == 0 ? null : new MazeRoom(Count(), doors).Write();
    }

    /// <summary>How far this player is, for those who are in the room already; null outside of the maze.</summary>
    public string? CountMessage() =>
        _controller && !_controller!.IsCapScene ? PulseType + "|" + Count().Write() : null;

    /// <returns>What to answer: this player is further than the one who said how far it is.</returns>
    public string? OnCount(string[] parts) {
        if (!_connected() || !_controller || _controller!.IsCapScene || parts.Length != 2) return null;

        var theirs = MazeCount.Parse(parts[1]);
        if (theirs == null) return null;

        Join(theirs);
        return Count() == theirs ? null : CountMessage();
    }

    public void OnTold(string scene, string payload) {
        var room = MazeRoom.Parse(payload);
        if (room == null) return;

        _shared[scene] = room;
        if (!_connected() || !_controller || _controller!.gameObject.scene.name != scene) return;

        // Both came at once: the doors change under the one who was not first, unless it is on its way out
        var hero = HeroController.instance;
        if (!hero || hero.transitionState == GlobalEnums.HeroTransitionState.EXITING_SCENE) return;

        if (!_controller.IsCapScene) Join(room.Count);
        Apply(room);
    }

    public void OnForget(string scene) => _shared.Remove(scene);

    private static MazeCount Count() {
        var data = PlayerData.instance;
        return new MazeCount(
            data.CorrectMazeDoorsEntered, data.IncorrectMazeDoorsEntered, data.EnteredMazeRestScene
        );
    }

    private static void Join(MazeCount theirs) {
        var own = Count();
        var joined = MazeCount.Join(own, theirs);
        if (joined == own) return;

        var data = PlayerData.instance;
        data.CorrectMazeDoorsEntered = joined.Correct;
        data.IncorrectMazeDoorsEntered = joined.Incorrect;
        data.EnteredMazeRestScene = joined.Rested;
        TestEventLog.Log("maze_count", ("correct", joined.Correct), ("incorrect", joined.Incorrect));
    }

    private IReadOnlyList<MazeDoor> Read() {
        var correct = (List<TransitionPoint>?) Correct?.GetValue(_controller) ?? [];
        return _doors.Where(d => d)
                     .Select(d => new MazeDoor(d.name, d.targetScene ?? "", d.entryPoint ?? "", correct.Contains(d)))
                     .ToList();
    }

    private void Apply(MazeRoom room) {
        if (Correct?.GetValue(_controller) is not List<TransitionPoint> correct) return;

        // The door this player came in by, if the game knows where it came from
        var data = PlayerData.instance;
        var entry = global::GameManager.instance.entryGateName;
        var wayBack = entry == data.PreviousMazeTargetDoor ? entry : "";

        var own = Read();
        var next = MazeRoom.Follow(own, room.Doors, wayBack ?? "", Exists);
        var changed = 0;
        var points = _doors.Where(d => d).ToList();
        for (var i = 0; i < points.Count; i++) {
            var point = points[i];
            var door = next[i];
            if (door == own[i]) continue;

            changed++;
            if (door.Scene != own[i].Scene) point.SetTargetScene(door.Scene);
            point.entryPoint = door.Gate;
            if (!door.Correct) correct.Remove(point);
            else if (!correct.Contains(point)) correct.Add(point);
        }

        if (changed == 0) return;

        TestEventLog.Log(
            "maze_followed", ("scene", _controller!.gameObject.scene.name), ("changed", changed),
            ("way_back", wayBack), ("right", string.Join(" ", correct.Where(c => c).Select(c => c.name)))
        );
        if (_controller!.IsDoorLinkComplete) PointFlies(correct.FirstOrDefault(c => c));
    }

    /// <summary>The silkflies took the right door when the doors were linked.</summary>
    private static void PointFlies(TransitionPoint? right) {
        if (!right) return;

        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            var variable = fsm.FsmVariables.FindFsmGameObject("Correct Gate");
            if (variable == null || !variable.Value || !variable.Value.GetComponent<TransitionPoint>()) continue;

            variable.Value = right!.gameObject;
        }
    }

    private static bool Exists(MazeDoor door) {
        var map = SceneTeleportMap.GetTeleportMap();
        var from = door.Name.StartsWith("left") ? "right" : door.Name.StartsWith("right") ? "left" :
            door.Name.StartsWith("top") ? "bot" : door.Name.StartsWith("bot") ? "top" : null;
        return from != null && door.Gate.StartsWith(from) && map.TryGetValue(door.Scene, out var scene) &&
               scene.TransitionGates.Contains(door.Gate);
    }
}
