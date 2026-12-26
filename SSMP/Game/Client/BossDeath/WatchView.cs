// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// What a spectator sees. The game's picture belongs to the hero: the darkness at the screen's edges is fixed to the
/// hero's body, and the camera only keeps to the zones that the hero stands in. Both go by the watched player instead.
/// </summary>
internal class WatchView {
    /// <summary>Seconds between two looks for the camera zones of the room.</summary>
    private const float ZoneSeconds = 2f;

    private CameraLockArea[] _zones = [];
    private float _nextZones;
    private CameraLockArea? _zone;

    private Transform? _darkness;
    private Vector3 _darknessHome;
    private Vector3 _darknessOffset;

    /// <summary>
    /// Move the darkness to the watched player and give the point where the camera belongs for them.
    /// </summary>
    public Vector2 Follow(CameraController camera, Vector3 target) {
        MoveDarkness(target);

        var area = ZoneAt(target);
        if (area != _zone) {
            _zone = area;
            TestEventLog.Log(
                "watch_view",
                ("scene", SceneUtil.GetCurrentSceneName()), ("zone", area == null ? null : area.name), ("x", target.x)
            );
        }

        var xMin = camera.xLimit.Start;
        var xMax = camera.xLimit.End;
        var yMin = camera.yLimit.Start;
        var yMax = camera.yLimit.End;
        if (area != null) {
            // As the game reads them
            if (area.cameraXMin > xMin) xMin = area.cameraXMin;
            if (area.cameraXMax >= 0f && area.cameraXMax < xMax) xMax = area.cameraXMax;
            if (area.cameraYMin > yMin) yMin = area.cameraYMin;
            if (area.cameraYMax >= 0f && area.cameraYMax < yMax) yMax = area.cameraYMax;
        }

        return new Vector2(Mathf.Clamp(target.x, xMin, xMax), Mathf.Clamp(target.y, yMin, yMax));
    }

    /// <summary>Give the darkness back to the hero.</summary>
    public void Restore() {
        if (_darkness != null) _darkness.localPosition = _darknessHome;
        _darkness = null;
        _zones = [];
        _zone = null;
        _nextZones = 0f;
    }

    private void MoveDarkness(Vector3 target) {
        var hero = HeroController.SilentInstance;
        if (hero == null || hero.vignette == null) return;

        if (_darkness == null) {
            _darkness = hero.vignette.transform;
            _darknessHome = _darkness.localPosition;
            _darknessOffset = _darkness.position - hero.transform.position;
        }

        _darkness.position = new Vector3(
            target.x + _darknessOffset.x, target.y + _darknessOffset.y, _darkness.position.z
        );
    }

    /// <summary>The camera zone with the highest priority around a point, null if there is none.</summary>
    private CameraLockArea? ZoneAt(Vector3 point) {
        if (Time.unscaledTime >= _nextZones) {
            _nextZones = Time.unscaledTime + ZoneSeconds;
            _zones = Object.FindObjectsByType<CameraLockArea>(FindObjectsSortMode.None);
        }

        CameraLockArea? best = null;
        foreach (var area in _zones) {
            if (area == null || !area.isActiveAndEnabled || best != null && area.priority < best.priority) continue;

            var collider = area.GetComponent<Collider2D>();
            if (collider != null && collider.OverlapPoint(point)) best = area;
        }

        return best;
    }
}
