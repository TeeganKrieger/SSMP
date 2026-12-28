// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Arena;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Rooms whose own FSM runs the fight and only starts it for the local hero. On a client its start leads nowhere, as
/// the boss of the scene host is what fights: the scene host's room is started when another player is in its range.
/// The scene host is never moved or shut out by it: where the started state closes doors on a host who is outside, the
/// doors stay open for this player and unseen walls take their place for everything else.
/// </summary>
internal partial class BossWakeSync {
    /// <param name="State">The state in which the room's "Control" FSM waits.</param>
    /// <param name="Event">What the hero in the range sends it.</param>
    /// <param name="Range">The child of the room object that is the range.</param>
    /// <param name="Fighting">
    /// The state that the start leads to and that the room stays in for the whole fight, where that state shuts the
    /// arena and moves the hero. Null where the start does neither.
    /// </param>
    /// <param name="Early">A further state in which the room waits for the same event, or null.</param>
    private sealed record RoomStart(
        string Scene, string Object, string State, string Event, string Range, string? Fighting = null,
        string? Early = null
    );

    private static readonly RoomStart[] RoomStarts = [
        // The Unravelled
        new("Ward_02", "Boss Scene", "Idle", "ENTER", "Start Range"),
        // The Forebrothers Signis and Gron
        new("Dock_09", "Boss Scene", "Battle Ready", "ENTER", "Battle Start Range"),
        // Savage Beastfly: its charge only ends at a wall, which without this is only there for a host who walked in
        new("Ant_19", "Boss Scene", "Idle", "ENTER", "Start Range", "Start", "Early Start Range")
    ];

    /// <summary>Seconds between searches for a room object that was not found.</summary>
    private const float RoomSearchSeconds = 2f;

    private PlayMakerFSM? _room;
    private string _roomScene = "";
    private float _nextRoomSearch;

    /// <summary>The walls that stand for doors left open for this player, with those doors and the fight's state.</summary>
    private readonly List<GameObject> _walls = [];
    private List<PlayMakerFSM> _wallGates = [];
    private PlayMakerFSM? _wallRoom;
    private string _wallState = "";

    private void CheckRoomStarts() {
        UpdateRoomWalls();
        if (!_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost || !_othersInScene()) return;

        var scene = CurrentScene;
        var start = RoomStarts.FirstOrDefault(r => r.Scene == scene);
        if (start == null) return;

        if (_roomScene != scene || _room == null) {
            if (Time.unscaledTime < _nextRoomSearch) return;

            _nextRoomSearch = Time.unscaledTime + RoomSearchSeconds;
            _roomScene = scene;
            _room = UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None).FirstOrDefault(
                f => f.FsmName == "Control" && f.gameObject.name == start.Object &&
                     f.FsmStates.Any(s => s.Name == start.State)
            );
            if (_room == null) return;
        }

        var current = _room.ActiveStateName;
        if (!_room.isActiveAndEnabled || current != start.State && current != start.Early) return;

        var range = _room.transform.Find(start.Range);
        if (range == null || !range.gameObject.activeInHierarchy) return;

        var colliders = range.GetComponents<Collider2D>();
        if (!OtherPlayers().Any(p => Touches(colliders, p))) return;

        TestEventLog.Log("boss_room_started", ("scene", scene), ("state", current), ("fsmEvent", start.Event));
        ArenaSync.RemoteWakeAt = Time.unscaledTime;
        if (start.Fighting != null) {
            StartWithoutHero(_room, start.Fighting, start.Event);
        } else {
            _room.SendEvent(start.Event);
        }
    }

    /// <summary>
    /// Send the start to a room whose doors may not close for this player now: the parts of the state it leads to that
    /// close them or move the hero are left out, and walls that the hero passes through stand in for the doors.
    /// </summary>
    private void StartWithoutHero(PlayMakerFSM room, string fighting, string eventName) {
        var gates = ConductorSync.GatesClosedBy(room, fighting);
        var hero = HeroController.SilentInstance;
        var state = room.FsmStates.FirstOrDefault(s => s.Name == fighting);
        if (hero == null || state == null || gates.Count == 0 || ArenaSync.MayCloseHere(gates)) {
            room.SendEvent(eventName);
            return;
        }

        var off = state.Actions.Where(a => a.Enabled && (ClosesDoors(a) || MovesHero(room, a, hero))).ToList();
        foreach (var action in off) action.Enabled = false;

        try {
            // The state is entered within this call
            room.SendEvent(eventName);
        } finally {
            foreach (var action in off) action.Enabled = true;
        }

        _wallRoom = room;
        _wallState = fighting;
        _wallGates = gates.Where(g => ArenaSync.IsGateFsm(g.Fsm)).ToList();
        foreach (var gate in _wallGates) {
            if (ArenaBounds.Footprint(gate.GetComponent<Collider2D>()) is { } area) AddWall(area, hero);
        }

        // Whatever else the room put in the way (Beastfly's "Top Blocker") does not hold this player either
        foreach (var action in state.Actions.OfType<ActivateGameObject>()) {
            var target = room.Fsm.GetOwnerDefaultTarget(action.gameObject);
            if (target != null) PassThrough(target, hero);
        }

        TestEventLog.Log("boss_room_walls", ("scene", CurrentScene), ("up", true), ("walls", _walls.Count));
    }

    private static bool ClosesDoors(FsmStateAction action) => action switch {
        SendEventByName send => send.sendEvent?.Value is "BG CLOSE" or "BG QUICK CLOSE",
        SendEventByNameV2 send => send.sendEvent?.Value is "BG CLOSE" or "BG QUICK CLOSE",
        _ => false
    };

    private static bool MovesHero(PlayMakerFSM fsm, FsmStateAction action, HeroController hero) {
        if (!action.GetType().Name.StartsWith("SetPosition", System.StringComparison.OrdinalIgnoreCase)) return false;

        var field = action.GetType().GetField("GameObject") ?? action.GetType().GetField("gameObject");
        return field?.GetValue(action) is FsmOwnerDefault target &&
               fsm.Fsm.GetOwnerDefaultTarget(target) == hero.gameObject;
    }

    private void AddWall(Rect area, HeroController hero) {
        var wall = new GameObject("SSMP Arena Wall") { layer = (int) GlobalEnums.PhysLayers.TERRAIN };
        wall.transform.position = area.center;
        wall.AddComponent<BoxCollider2D>().size = area.size;
        PassThrough(wall, hero);
        _walls.Add(wall);
    }

    private static void PassThrough(GameObject solid, HeroController hero) {
        var own = hero.GetComponentsInChildren<Collider2D>(true);
        foreach (var collider in solid.GetComponentsInChildren<Collider2D>(true)) {
            foreach (var body in own) Physics2D.IgnoreCollision(body, collider, true);
        }
    }

    /// <summary>
    /// The walls go when the fight is over, and give way to the doors themselves once this player is inside.
    /// </summary>
    private void UpdateRoomWalls() {
        if (_wallRoom == null && _walls.Count == 0) return;

        var over = _wallRoom == null || _wallRoom.ActiveStateName != _wallState;
        if (!over && !ArenaSync.MayCloseHere(_wallGates)) return;

        if (!over) {
            foreach (var gate in _wallGates) {
                if (gate != null) gate.SendEvent("BG CLOSE");
            }
        }

        TestEventLog.Log("boss_room_walls", ("scene", CurrentScene), ("up", false), ("over", over));
        ClearRoomWalls();
    }

    private void ClearRoomWalls() {
        foreach (var wall in _walls) {
            if (wall != null) UnityEngine.Object.Destroy(wall);
        }

        _walls.Clear();
        _wallGates = [];
        _wallRoom = null;
    }
}
