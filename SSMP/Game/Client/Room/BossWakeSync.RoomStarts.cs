using System.Linq;
using SSMP.Game.Client.Arena;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Rooms whose own FSM runs the fight and only starts it for the local hero. On a client its start leads nowhere, as
/// the boss of the scene host is what fights: the scene host's room is started when another player is in its range.
/// Only for rooms whose start does not take or move the hero.
/// </summary>
internal partial class BossWakeSync {
    /// <param name="State">The state in which the room's "Control" FSM waits.</param>
    /// <param name="Event">What the hero in the range sends it.</param>
    /// <param name="Range">The child of the room object that is the range.</param>
    private sealed record RoomStart(string Scene, string Object, string State, string Event, string Range);

    private static readonly RoomStart[] RoomStarts = [
        // The Unravelled
        new("Ward_02", "Boss Scene", "Idle", "ENTER", "Start Range"),
        // The Forebrothers Signis and Gron
        new("Dock_09", "Boss Scene", "Battle Ready", "ENTER", "Battle Start Range")
    ];

    /// <summary>Seconds between searches for a room object that was not found.</summary>
    private const float RoomSearchSeconds = 2f;

    private PlayMakerFSM? _room;
    private string _roomScene = "";
    private float _nextRoomSearch;

    private void CheckRoomStarts() {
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

        if (!_room.isActiveAndEnabled || _room.ActiveStateName != start.State) return;

        var range = _room.transform.Find(start.Range);
        if (range == null || !range.gameObject.activeInHierarchy) return;

        var colliders = range.GetComponents<Collider2D>();
        if (!OtherPlayers().Any(p => Touches(colliders, p))) return;

        TestEventLog.Log("boss_room_started", ("scene", scene), ("state", start.State), ("event", start.Event));
        ArenaSync.RemoteWakeAt = Time.unscaledTime;
        _room.SendEvent(start.Event);
    }
}
