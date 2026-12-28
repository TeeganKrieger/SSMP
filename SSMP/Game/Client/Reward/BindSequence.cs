// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// What the players who do not bind Widow need while another one does. The binder has a bench only after the sequence:
/// bind, memory, and waking up in the shrine again. Until then the benches of the shrine cannot be used by the others
/// either. Their room was also loaded for the fight, and only the memory reloads it, for the binder alone: it is
/// loaded again for them once the binder has left. See docs/design/boss-rewards.md.
/// </summary>
internal static class BindSequence {
    private const string Scene = "Belltown_Shrine";
    private const string Boss = "Spinner Boss";

    /// <summary>States of the boss after the last bind: nothing is left of it to show or to do.</summary>
    private static readonly string[] OverStates = ["Fade", "Fade To Black", "Get Needolin", "To Memory Scene"];

    /// <summary>Seconds the binder needs to wake up after they are back in the room.</summary>
    private const float WakeSeconds = 8f;

    /// <summary>Longest wait for a binder who left the room and does not come back.</summary>
    private const float AwaySeconds = 300f;

    /// <summary>Longest wait of all.</summary>
    private const float TotalSeconds = 900f;

    /// <summary>Seconds after the binder left before the room is loaded again.</summary>
    private const float ReloadSeconds = 2f;

    /// <summary>Seconds after the binder left without the boss counting as defeated before the gates open.</summary>
    private const float GiveUpSeconds = 10f;

    /// <summary>Longest wait of a player who entered during the bind and saw nobody leave.</summary>
    private const float EnteredLateSeconds = 60f;

    /// <summary>Loads the current room again with the hero where it stands, false if that can not be done now.</summary>
    public static Func<bool>? ReloadRoom;

    /// <summary>The loaded room of the boss, 0 elsewhere.</summary>
    private static int _room;

    /// <summary>Whether the room was loaded while the boss was not defeated, and not loaded again since.</summary>
    private static bool _stale;

    /// <summary>The room in which the binder is known.</summary>
    private static int _deathRoom;

    /// <summary>Seconds after the reload before the new room's gates are opened.</summary>
    private const float ReopenSeconds = 2f;

    /// <summary>The room that was reloaded, 0 without one; and when to open the gates of the new one.</summary>
    private static int _reloadedFrom;

    private static float _reopenAt = -1f;

    private static bool _binderLeft;
    private static bool _someoneLeft;
    private static bool _gatesOpened;
    private static float _defeatedAt = -1f;
    private static float _dueAt = -1f;

    /// <summary>Whether a player with the given ID is still connected.</summary>
    public static Func<ushort, bool>? IsConnected;

    private static bool _held;
    private static ushort _binder;
    private static float _start;
    private static float _away = -1f;
    private static float _back = -1f;
    private static float _selfLeft = -1f;

    private static float _nextBlock;

    private static readonly Blocker Block = new();

    private class Blocker : IInteractableBlocker {
        public bool IsBlocking => _held;
    }

    /// <summary>A boss with a death sequence died on the scene host, noted on a scene client.</summary>
    public static void NoteDeath(string bossObject, ushort binder) {
        if (!bossObject.StartsWith(Boss, StringComparison.Ordinal) || SceneUtil.GetCurrentSceneName() != Scene) {
            return;
        }

        _held = true;
        _binder = binder;
        _start = Time.unscaledTime;
        _away = _back = _selfLeft = -1f;
        _deathRoom = SceneManager.GetActiveScene().handle;
        _binderLeft = false;
        TestEventLog.Log("bind_bench_held", ("binder", binder));
        BlockBenches();
    }

    /// <summary>
    /// Whether a boss that this player takes over has finished its death sequence on the previous scene host (who left
    /// for the memory), so it must not show up again with the last pose of the bind.
    /// </summary>
    public static bool IsOver(GameObject? host, System.Collections.Generic.IEnumerable<string?> states) =>
        host != null && host.name == Boss && states.Any(state => Array.IndexOf(OverStates, state) >= 0);

    public static void OnPlayerLeaveScene(ushort id) {
        if (SceneManager.GetActiveScene().name != Scene) return;

        if (_defeatedAt >= 0f) _someoneLeft = true;
        if (id == _binder) _binderLeft = true;
        if (!_held || id != _binder) return;

        _away = Time.unscaledTime;
        _back = -1f;
    }

    public static void OnPlayerEnterScene(ushort id) {
        if (_held && id == _binder && _away >= 0f && SceneUtil.GetCurrentSceneName() == Scene) {
            _back = Time.unscaledTime;
        }
    }

    /// <summary>Called a few times a second.</summary>
    public static void Update() {
        UpdateRoom();
        if (!_held) return;

        var now = Time.unscaledTime;
        var here = SceneUtil.GetCurrentSceneName() == Scene;
        // Elsewhere nothing tells what the binder does: only wait so long
        if (here) _selfLeft = -1f;
        else if (_selfLeft < 0f) _selfLeft = now;
        var reason = _back >= 0f && now - _back > WakeSeconds ? "binder_back"
            : IsConnected?.Invoke(_binder) == false ? "binder_gone"
            : _away >= 0f && _back < 0f && now - _away > AwaySeconds ? "binder_away"
            : _selfLeft >= 0f && now - _selfLeft > AwaySeconds ? "left_room"
            : now - _start > TotalSeconds ? "timeout"
            : null;
        if (reason != null) {
            Release(reason);
        } else if (here && now >= _nextBlock) {
            // The room may have been loaded again
            BlockBenches();
        }
    }

    /// <summary>
    /// Load the room again for a player who does not bind, so its gates, camera lock, light, music and remains are as
    /// for the binder who comes back from the memory.
    /// </summary>
    private static void UpdateRoom() {
        var scene = SceneManager.GetActiveScene();
        if (scene.name != Scene) {
            _room = _reloadedFrom = 0;
            _reopenAt = -1f;
            return;
        }

        var pd = PlayerData.instance;
        if (pd == null || Teleport.TeleportRecovery.IsTransitionState()) return;

        if (_room != scene.handle) {
            _room = scene.handle;
            _stale = !pd.spinnerDefeated;
            _someoneLeft = _gatesOpened = false;
            _defeatedAt = _dueAt = -1f;
        }

        ReopenAfterReload(scene.handle);

        // Who goes into the memory with the binder comes back to a room that the game loads
        if (Room.MemoryTogether.IsFollowing) return;

        // The original boss is only on for the player who runs it, who is the one that binds
        if (!_stale || GameObject.Find(Boss) != null) return;

        var now = Time.unscaledTime;
        var defeated = pd.spinnerDefeated;
        if (defeated && _defeatedAt < 0f) _defeatedAt = now;

        var watched = _deathRoom == _room;
        var binderGone = watched && (_binderLeft || IsConnected?.Invoke(_binder) == false);
        // Who entered during the bind does not know the binder
        var due = binderGone ||
                  !watched && defeated && (_someoneLeft || now - _defeatedAt > EnteredLateSeconds);
        if (!due) {
            _dueAt = -1f;
            return;
        }

        if (_dueAt < 0f) _dueAt = now;
        if (now - _dueAt < (defeated ? ReloadSeconds : GiveUpSeconds)) return;

        if (!_gatesOpened) {
            _gatesOpened = true;
            OpenGates(defeated);
        }

        // Without the defeat the boss would be there again after a load: the gates have to do
        if (defeated && ReloadRoom?.Invoke() == true) {
            _stale = false;
            _reloadedFrom = _room;
            TestEventLog.Log("bind_room_reload", ("watched", watched), ("binderGone", binderGone));
        }
    }

    /// <summary>
    /// The gates of the fight start shut in a freshly loaded room, and the reload does not always leave them switched
    /// off as the defeated room would: open them in the new room too.
    /// </summary>
    private static void ReopenAfterReload(int room) {
        if (_reloadedFrom == 0 || room == _reloadedFrom) return;

        var now = Time.unscaledTime;
        if (_reopenAt < 0f) {
            _reopenAt = now + ReopenSeconds;
            return;
        }

        if (now < _reopenAt) return;

        _reloadedFrom = 0;
        _reopenAt = -1f;
        OpenGates(true);
    }

    /// <summary>
    /// Open the gates and the camera lock of the fight, also for a player who can not be moved yet.
    /// </summary>
    private static void OpenGates(bool defeated) {
        var count = 0;
        foreach (var fsm in UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            if (!fsm.name.StartsWith("Battle Gate", StringComparison.Ordinal)) continue;

            fsm.SendEvent("BG OPEN");
            count++;
        }

        var camLock = GameObject.Find("Boss Scene/CamLock B");
        if (camLock != null) camLock.SetActive(false);

        TestEventLog.Log("bind_gates_opened", ("gates", count), ("defeated", defeated));
    }

    /// <summary>Forget the room, on disconnect.</summary>
    public static void Reset() {
        Release("disconnect");
        _room = _deathRoom = _reloadedFrom = 0;
        _reopenAt = -1f;
        _stale = false;
    }

    private static void BlockBenches() {
        _nextBlock = Time.unscaledTime + 1f;
        foreach (var bench in Resources.FindObjectsOfTypeAll<RestBench>()) {
            if (bench.gameObject.scene.name != Scene) continue;

            foreach (var interactable in bench.GetComponentsInChildren<InteractableBase>(true)) {
                interactable.AddBlocker(Block);
            }
        }
    }

    /// <summary>Whether another player still binds in this room.</summary>
    public static bool IsBinding => _held && !_binderLeft && SceneUtil.GetCurrentSceneName() == Scene;

    public static void Release(string reason) {
        if (!_held) return;

        _held = false;
        TestEventLog.Log("bind_bench_released", ("reason", reason));
    }
}
