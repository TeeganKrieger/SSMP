// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Spectate;

/// <summary>
/// The colours of a room go by where the hero is: markers by their distance to the hero, and regions by the trigger of
/// the hero's light. Both are given the watched spot instead. The hero itself does not move, so no trigger wakes.
/// </summary>
internal class WatchColours {
    /// <summary>Seconds between two looks for the regions of the room.</summary>
    private const float FindSeconds = 2f;

    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly FieldInfo? AffectsHeroLight =
        typeof(SceneAppearanceRegion).GetField("affectHeroLight", Flags);

    private static readonly FieldInfo? AffectsBloom = typeof(SceneAppearanceRegion).GetField("affectBloom", Flags);

    private readonly HashSet<SceneAppearanceRegion> _inside = [];
    private SceneAppearanceRegion[] _regions = [];
    private float _nextFind;

    private Vector3? _at;
    private Hook? _markerHook;

    private Transform? _light;
    private Vector3 _lightHome;
    private Vector3 _lightOffset;

    /// <summary>Once a frame: the room is seen at this spot.</summary>
    public void Follow(Vector3 spot) {
        try {
            _at = spot;
            var method = typeof(GradeMarker).GetMethod("Update", Flags);
            if (_markerHook == null && method != null) {
                _markerHook = new Hook(method, (Action<Action<GradeMarker>, GradeMarker>) OnMarkerUpdate);
            }

            MoveLight(spot);
            FollowRegions(spot);
        } catch (Exception e) {
            Logger.Warn($"Could not show the colours of the watched spot: {e.Message}");
        }
    }

    /// <summary>The room is left or the watching ends: everything goes by the hero again.</summary>
    public void Restore() {
        try {
            _markerHook?.Dispose();
            _markerHook = null;
            _at = null;
            foreach (var region in _inside) Leave(region);
            _inside.Clear();
            _regions = [];
            _nextFind = 0f;
            if (_light != null) _light.localPosition = _lightHome;
            _light = null;
        } catch (Exception e) {
            Logger.Warn($"Could not give the colours back to the hero: {e.Message}");
        }
    }

    private void OnMarkerUpdate(Action<GradeMarker> orig, GradeMarker self) {
        var hero = HeroController.SilentInstance;
        if (_at is not { } at || hero == null) {
            orig(self);
            return;
        }

        var transform = hero.transform;
        var home = transform.position;
        transform.position = new Vector3(at.x, at.y, home.z);
        try {
            orig(self);
        } finally {
            transform.position = home;
        }
    }

    private void MoveLight(Vector3 spot) {
        var hero = HeroController.SilentInstance;
        if (hero == null || hero.heroLight == null) return;

        var light = hero.heroLight.transform;
        // The darkness moves by itself; a light that holds it would push it further
        if (hero.vignette != null && hero.vignette.transform.IsChildOf(light)) return;

        if (_light == null) {
            _light = light;
            _lightHome = light.localPosition;
            _lightOffset = light.position - hero.transform.position;
        }

        _light.position = new Vector3(spot.x + _lightOffset.x, spot.y + _lightOffset.y, _light.position.z);
    }

    private void FollowRegions(Vector3 spot) {
        if (Time.unscaledTime >= _nextFind) {
            _nextFind = Time.unscaledTime + FindSeconds;
            _regions = UnityEngine.Object.FindObjectsByType<SceneAppearanceRegion>(FindObjectsSortMode.None);
        }

        foreach (var region in _regions) {
            if (region == null) continue;

            var inside = region.isActiveAndEnabled &&
                         region.GetComponents<Collider2D>().Any(c => c.OverlapPoint(spot));
            if (inside && _inside.Add(region)) Enter(region);
            else if (!inside && _inside.Remove(region)) Leave(region);
        }
    }

    // What the game does when the hero's light enters a region, without the light entering it
    private static void Enter(SceneAppearanceRegion region) {
        var hero = HeroController.SilentInstance;
        if (hero != null && hero.heroLight != null && AffectsHeroLight?.GetValue(region) is true) {
            hero.heroLight.AddInside(region, false);
        }

        var sceneManager = global::GameManager.instance.sm;
        if (sceneManager != null) sceneManager.AddInsideAppearanceRegion(region, false);
        if (AffectsBloom?.GetValue(region) is true) Bloom()?.AddInside(region, false);
    }

    /// <summary>Also for a region that is gone with its room: the hero's light and the bloom outlast it.</summary>
    private static void Leave(SceneAppearanceRegion region) {
        var hero = HeroController.SilentInstance;
        if (hero != null && hero.heroLight != null) hero.heroLight.RemoveInside(region);

        var gameManager = global::GameManager.SilentInstance;
        if (region != null && gameManager != null && gameManager.sm != null) {
            gameManager.sm.RemoveInsideAppearanceRegion(region, false);
        }

        Bloom()?.RemoveInside(region, false);
    }

    private static BloomOptimized? Bloom() {
        var cameras = GameCameras.SilentInstance;
        return cameras == null || cameras.cameraController == null
            ? null
            : cameras.cameraController.GetComponent<BloomOptimized>();
    }
}
