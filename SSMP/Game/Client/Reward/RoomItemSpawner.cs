// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// Items that a room puts out after its boss, by a script that only runs for the scene host: the others get the same
/// signal once the defeat arrives. Without it they would have to leave the room and come back. Whether a player still
/// needs the item is up to the pickup itself.
/// </summary>
internal sealed class RoomItemSpawner {
    /// <summary>Room, defeat flag, and the signal that its item waits for. The host's script waits as long.</summary>
    private static readonly (string Scene, string Flag, string Event)[] Rooms = [
        ("Library_13", "defeatedTormentedTrobbio", "SPAWN ITEM")
    ];

    private const float Delay = 2f;

    /// <summary>The flag of the current room was still off while this player was there.</summary>
    private string _armedFlag = "";
    private float _spawnAt;

    public void Poll(PlayerData pd, bool isSceneHost) {
        var room = Rooms.FirstOrDefault(r => r.Scene == SceneManager.GetActiveScene().name);
        if (room.Flag == null) {
            _armedFlag = "";
            _spawnAt = 0f;
            return;
        }

        if (!pd.GetBool(room.Flag)) {
            _armedFlag = room.Flag;
            return;
        }

        if (_armedFlag == room.Flag) {
            _armedFlag = "";
            _spawnAt = isSceneHost ? 0f : Time.unscaledTime + Delay;
        }

        if (_spawnAt <= 0f || Time.unscaledTime < _spawnAt) return;

        _spawnAt = 0f;
        var registers = Object.FindObjectsByType<EventRegister>(
            FindObjectsInactive.Include, FindObjectsSortMode.None
        ).Where(register => register.SubscribedEvent == room.Event).ToList();

        // The part of the room with the boss is off for the others. Only the place of the item is taken out of it: the
        // rest would bring the boss with it. Its script starts before the signal comes with the next poll
        var hidden = registers.Where(register => !register.gameObject.activeInHierarchy).ToList();
        if (hidden.Count > 0) {
            foreach (var register in hidden) {
                register.transform.SetParent(null, true);
                register.gameObject.SetActive(true);
                TestEventLog.Log(
                    "room_item_shown", ("scene", room.Scene), ("object", register.name),
                    ("active", register.gameObject.activeInHierarchy)
                );
            }

            if (hidden.All(register => register.gameObject.activeInHierarchy)) {
                _spawnAt = Time.unscaledTime + 0.3f;
                return;
            }
        }

        var count = 0;
        foreach (var register in registers.Where(register => register.gameObject.activeInHierarchy)) {
            register.ReceiveEvent();
            count++;
        }

        TestEventLog.Log("room_item_spawned", ("scene", room.Scene), ("event", room.Event), ("listeners", count));
    }
}
