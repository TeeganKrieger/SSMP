// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The camera zones of a boss arena often cover the whole room, because in the game only the player inside can start
/// the fight. When somebody else starts it, a player at the entrance would only see the arena and not themselves. A
/// zone whose picture does not show the player waits until it does, and is left when they walk out of its picture.
/// </summary>
internal class CameraZones {
    /// <summary>Half of what the camera shows.</summary>
    private const float HalfWidth = 14.6f;
    private const float HalfHeight = 8.3f;

    /// <summary>
    /// How far outside the picture the player is before a zone lets go. High jumps leave the picture in the game too.
    /// </summary>
    private const float MarginX = 1.5f;
    private const float MarginY = 4f;

    /// <summary>Seconds outside the picture before the current zone lets go.</summary>
    private const float ReleaseAfter = 0.5f;

    private readonly Func<bool> _othersInScene;
    private readonly HashSet<CameraLockArea> _waiting = [];
    private Hook? _hook;
    private float _outsideSince = -1f;

    public CameraZones(Func<bool> othersInScene) {
        _othersInScene = othersInScene;
    }

    public void RegisterHooks() {
        var method = typeof(CameraController).GetMethod(
            nameof(CameraController.LockToArea),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic
        );
        try {
            _hook = new Hook(method, OnLockToArea);
        } catch (Exception e) {
            Logger.Warn($"Could not hook CameraController.LockToArea: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        _hook?.Dispose();
        _hook = null;
    }

    public void Clear() {
        _waiting.Clear();
        _outsideSince = -1f;
    }

    private void OnLockToArea(
        Action<CameraController, CameraLockArea> orig, CameraController self, CameraLockArea area
    ) {
        try {
            // The current zone is locked again when its bounds change
            if (area != null && self.currentLockArea != area && MayJudge() && _othersInScene() &&
                !Shows(self, area, MarginX, MarginY)) {
                if (_waiting.Add(area)) Log(area, "waits");
                return;
            }
        } catch (Exception e) {
            Logger.Warn($"Could not judge a camera zone: {e.Message}");
        }

        orig(self, area!);
    }

    public void Update() {
        var cameras = GameCameras.SilentInstance;
        var camera = cameras == null ? null : cameras.cameraController;
        if (camera == null || !MayJudge()) {
            _outsideSince = -1f;
            return;
        }

        if (_waiting.Count > 0) {
            foreach (var area in _waiting.ToList()) {
                if (area == null || !area.isActiveAndEnabled || !area.IsInside) {
                    _waiting.Remove(area!);
                } else if (Shows(camera, area, 0f, 0f)) {
                    _waiting.Remove(area);
                    Log(area, "locks");
                    camera.LockToArea(area);
                }
            }
        }

        var current = camera.currentLockArea;
        if (current == null || !_othersInScene() || Shows(camera, current, MarginX, MarginY)) {
            _outsideSince = -1f;
        } else if (_outsideSince < 0f) {
            _outsideSince = Time.unscaledTime;
        } else if (Time.unscaledTime - _outsideSince > ReleaseAfter) {
            _outsideSince = -1f;
            _waiting.Add(current);
            Log(current, "lets_go");
            camera.ReleaseLock(current);
        }
    }

    /// <summary>
    /// Only while the player walks around: scenes of the game, deaths and doors move the hero or the camera on purpose.
    /// </summary>
    private static bool MayJudge() {
        var game = global::GameManager.UnsafeInstance;
        var hero = HeroController.SilentInstance;
        return game != null && hero != null && game.GameState == GameState.PLAYING && hero.acceptingInput &&
               hero.transitionState == HeroTransitionState.WAITING_TO_TRANSITION &&
               hero.cState is { dead: false, hazardDeath: false, hazardRespawning: false, superDashing: false };
    }

    /// <summary>Whether the player can be seen while the camera is locked to the zone.</summary>
    private static bool Shows(CameraController camera, CameraLockArea area, float marginX, float marginY) {
        var hero = HeroController.instance.transform.position;
        area.GetWorldBounds(out var xMin, out var yMin, out var xMax, out var yMax, out _, out _);
        return Shows(hero.x, xMin, xMax, camera.xLimit.Start, camera.xLimit.End, HalfWidth + marginX) &&
               Shows(hero.y, yMin, yMax, camera.yLimit.Start, camera.yLimit.End, HalfHeight + marginY);
    }

    private static bool Shows(float hero, float min, float max, float roomMin, float roomMax, float reach) {
        // As the camera reads them
        if (min < roomMin) min = roomMin;
        if (max < 0f || max > roomMax) max = roomMax;
        // Bounds that are not set up yet, or a room without limits, say nothing
        if (max < min) return true;

        return hero > min - reach && hero < max + reach;
    }

    private static void Log(CameraLockArea area, string what) {
        TestEventLog.Log(
            "camera_zone", ("scene", SceneUtil.GetCurrentSceneName()), ("object", area.name), ("what", what),
            ("heroX", HeroController.instance.transform.position.x)
        );
    }
}
