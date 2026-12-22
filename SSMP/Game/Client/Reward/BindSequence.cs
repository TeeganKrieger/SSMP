using System;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// What the players who do not bind Widow need while another one does. The binder has a bench only after the sequence:
/// bind, memory, and waking up in the shrine again. Until then the benches of the shrine cannot be used by the others
/// either. See docs/design/boss-rewards.md.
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
        if (!_held || id != _binder || SceneManager.GetActiveScene().name != Scene) {
            return;
        }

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
        if (!_held) return;

        var now = Time.unscaledTime;
        var here = SceneUtil.GetCurrentSceneName() == Scene;
        // Elsewhere nothing tells what the binder does: only wait so long
        if (!here && _selfLeft < 0f) _selfLeft = now;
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

    private static void BlockBenches() {
        _nextBlock = Time.unscaledTime + 1f;
        foreach (var bench in Resources.FindObjectsOfTypeAll<RestBench>()) {
            if (bench.gameObject.scene.name != Scene) continue;

            foreach (var interactable in bench.GetComponentsInChildren<InteractableBase>(true)) {
                interactable.AddBlocker(Block);
            }
        }
    }

    public static void Release(string reason) {
        if (!_held) return;

        _held = false;
        TestEventLog.Log("bind_bench_released", ("reason", reason));
    }
}
