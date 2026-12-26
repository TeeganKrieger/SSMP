// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Last Judge's room shuts its entrance by switching a plain object on: no FSM, no gate events, and nothing that opens
/// it again (the game's player leaves at the other side). A player who was at the entrance when somebody else started
/// the fight had it shut in his face, before and after the kill. It follows the door policy of the other arenas now and
/// goes away when the fight is won.
/// </summary>
internal partial class ArenaSync {
    private const string RoomDoorScene = "Coral_Judge_Arena";
    private const string RoomDoorPath = "Boss Scene/Gate L";
    private const string RoomDoorWon = "defeatedLastJudge";

    private const float RoomDoorInterval = 0.1f;

    private GameObject? _roomDoor;
    /// <summary>The room wants the door shut and it is kept open for this player.</summary>
    private bool _roomDoorHeld;
    private Rect? _roomDoorArea;
    private float _nextRoomDoorTick;

    private void ClearRoomDoor() {
        _roomDoor = null;
        _roomDoorHeld = false;
        _roomDoorArea = null;
    }

    private void TickRoomDoor() {
        if (Time.unscaledTime < _nextRoomDoorTick) return;

        _nextRoomDoorTick = Time.unscaledTime + RoomDoorInterval;
        if (!_netClient.IsConnected || CurrentScene != RoomDoorScene) return;

        // Found only while it is on, which is when there is something to do
        if (_roomDoor == null) _roomDoor = GameObject.Find(RoomDoorPath);
        var door = _roomDoor;
        if (door == null || !door.activeSelf && !_roomDoorHeld) return;

        if (PlayerData.instance.GetBool(RoomDoorWon)) {
            _roomDoorHeld = false;
            if (!door.activeSelf) return;

            door.SetActive(false);
            TestEventLog.Log("arena_door_opened", ("scene", CurrentScene), ("key", RoomDoorPath), ("why", "won"));
            return;
        }

        if (door.activeInHierarchy) _roomDoorArea ??= DoorArea(door);
        if (_roomDoorArea is not { } area) return;

        // The arena is to the right of this door
        var inside = Rect.MinMaxRect(area.xMax, area.yMin, area.xMax + 500f, area.yMax);
        var shut = ArenaDoorPolicy.MayClose(inside, null, [area], IsLockedOut);
        if (door.activeSelf) {
            // A door that is shut behind the player stays shut
            if (shut || IsBehind(area)) return;

            door.SetActive(false);
            _roomDoorHeld = true;
            TestEventLog.Log("arena_door_held", ("scene", CurrentScene), ("key", RoomDoorPath));
        } else if (shut) {
            _roomDoorHeld = false;
            door.SetActive(true);
            TestEventLog.Log("arena_door_shut", ("scene", CurrentScene), ("key", RoomDoorPath));
        }
    }

    /// <summary>Whether the hero is past the door, on the side of the fight.</summary>
    private static bool IsBehind(Rect door) {
        var hero = HeroController.SilentInstance;
        return hero != null && hero.transform.position.x > door.xMax;
    }

    /// <summary>The door's footprint over the whole height: it comes down from above.</summary>
    private static Rect DoorArea(GameObject door) {
        var bounds = door.GetComponentsInChildren<Collider2D>()
                         .Where(c => c.enabled && !c.isTrigger)
                         .Select(c => c.bounds)
                         .ToArray();
        var x = door.transform.position.x;
        var left = bounds.Length > 0 ? bounds.Min(b => b.min.x) : x - 1.5f;
        var right = bounds.Length > 0 ? bounds.Max(b => b.max.x) : x + 1.5f;
        return Rect.MinMaxRect(left, -1000f, right, 1000f);
    }
}
