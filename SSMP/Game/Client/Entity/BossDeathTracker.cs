using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Remembers on a scene client that a boss of the scene is dying (its death sequence runs on the scene host), so that
/// interactions that the boss' death sequence enables nearby (the bind prompt of Widow, ...) are not enabled on this
/// client: the scene host is the only one that may interact with the dying boss, everybody else sees it. See
/// docs/design/boss-rewards.md.
/// </summary>
internal static class BossDeathTracker {
    /// <summary>
    /// Seconds after the death during which nearby interactions are blocked.
    /// </summary>
    private const float BlockSeconds = 300f;

    /// <summary>
    /// Distance from the dying boss (or its corpse) within which an interaction is blocked.
    /// </summary>
    private const float BlockRadius = 40f;

    private static Vector3 _position;
    private static float _until = -1f;
    private static string _scene = "";

    /// <summary>
    /// Note that a boss died or is dying in the current scene (called on scene clients only).
    /// </summary>
    public static void NoteDying(Vector3 position) {
        _position = position;
        _until = Time.unscaledTime + BlockSeconds;
        _scene = SceneManager.GetActiveScene().name;
    }

    /// <summary>
    /// Whether an interactable at the given position must not be enabled on this client.
    /// </summary>
    public static bool IsBlocked(Vector3 interactablePosition, string interactableName) {
        if (Time.unscaledTime > _until || SceneManager.GetActiveScene().name != _scene) {
            return false;
        }

        var near = ((Vector2) (interactablePosition - _position)).magnitude <= BlockRadius;
        if (near) {
            TestEventLog.Log(
                "boss_interaction_blocked",
                ("object", interactableName),
                ("scene", _scene),
                ("distance", System.Math.Round(((Vector2) (interactablePosition - _position)).magnitude, 1))
            );
        }

        return near;
    }

    /// <summary>
    /// Forget the state (disconnect).
    /// </summary>
    public static void Reset() {
        _until = -1f;
    }
}
