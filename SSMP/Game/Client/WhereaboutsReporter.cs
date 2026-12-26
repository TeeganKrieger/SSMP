// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using GlobalEnums;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Math_Vector2 = SSMP.Math.Vector2;

namespace SSMP.Game.Client;

/// <summary>
/// Tells the server about once a second where on the game's map the local player is, if that changed. The game itself
/// computes the place, so every room it has on its map works. Only the server gets it.
/// </summary>
internal class WhereaboutsReporter {
    private const float Interval = 1f;

    /// <summary>
    /// How far the player has to have moved, in units of the map (a room is about 1.6 wide).
    /// </summary>
    private const float MinimumMove = 0.02f;

    private readonly NetClient _netClient;

    private WhereaboutsUpdate? _last;

    /// <summary>
    /// The map that the reference room was looked up on, and its place there; null if it has none.
    /// </summary>
    private GameMap? _map;
    private Vector2? _origin;

    private float _nextTime;
    private bool _failed;

    public WhereaboutsReporter(NetClient netClient) {
        _netClient = netClient;
    }

    /// <summary>
    /// Forget what was sent when the connection ends, so that the next server is told anew.
    /// </summary>
    public void Initialize() => _netClient.DisconnectEvent += () => _last = null;

    public void RegisterHooks() => EventHooks.HeroControllerUpdate += OnHeroUpdate;

    public void DeregisterHooks() => EventHooks.HeroControllerUpdate -= OnHeroUpdate;

    private void OnHeroUpdate(HeroController hero) {
        if (!_netClient.IsConnected || Time.unscaledTime < _nextTime || Spectate.WorldSpectator.IsSpectating) return;

        _nextTime = Time.unscaledTime + Interval;
        var gameManager = global::GameManager.instance;
        if (!gameManager || !gameManager.gameMap || gameManager.IsInSceneTransition) return;

        try {
            var now = Read(gameManager, gameManager.gameMap, hero);
            if (_last != null && !IsNews(_last, now)) return;

            _netClient.UpdateManager.SetPacketData(ServerUpdatePacketId.Whereabouts, now);
            _last = now;
        } catch (Exception e) {
            // Once: this comes back every second
            if (!_failed) Logger.Warn($"Could not find the place on the map:\n{e}");
            _failed = true;
        }
    }

    private static bool IsNews(WhereaboutsUpdate last, WhereaboutsUpdate now) =>
        last.Scene != now.Scene || last.MapRoom != now.MapRoom || last.Zone != now.Zone ||
        last.MapZone != now.MapZone || last.HasPlace != now.HasPlace ||
        System.Math.Abs(last.Place.X - now.Place.X) > MinimumMove ||
        System.Math.Abs(last.Place.Y - now.Place.Y) > MinimumMove;

    private WhereaboutsUpdate Read(global::GameManager gameManager, GameMap map, HeroController hero) {
        // The room as the game chooses it for its compass
        string scene;
        MapZone zone;
        if (!string.IsNullOrEmpty(map.overriddenSceneName)) {
            scene = map.overriddenSceneName;
            zone = map.overriddenSceneRegion;
        } else {
            scene = MazeController.NewestInstance && !MazeController.NewestInstance.IsCapScene
                ? "DustMazeCompassMarker"
                : gameManager.sceneName;
            zone = map.currentSceneMapZone;
        }

        var room = map.GetSceneName(scene);
        if (room != scene) zone = map.GetMapZoneFromSceneName(room);

        var result = new WhereaboutsUpdate {
            Scene = SceneUtil.GetCurrentSceneName(),
            MapRoom = room,
            Zone = gameManager.GetCurrentMapZoneEnum().ToString(),
            MapZone = zone.ToString()
        };

        map.GetSceneInfo(room, zone, out var mapScene, out var mapObject, out var middle);
        if (_map != map) {
            map.GetSceneInfo(
                WhereaboutsUpdate.ReferenceRoom, map.GetMapZoneFromSceneName(WhereaboutsUpdate.ReferenceRoom),
                out _, out var reference, out var at
            );
            _origin = reference ? at : null;
            _map = map;
        }

        if (!mapObject || _origin is not { } origin) return result;

        var place = map.GetMapPosition(hero.transform.position, mapScene, mapObject, middle, map.currentSceneSize);

        // The game moves some zones on its map for a while (the Slab, the Mist); a picture of the map stands still
        var mover = mapObject.GetComponentInParent<PositionConditions>(true);
        if (mover && mover.hasStarted) {
            place -= (Vector2) (mover.transform.localPosition - mover.initialLocalPos);
        }

        place -= origin;
        if (float.IsNaN(place.x) || float.IsNaN(place.y)) return result;

        result.HasPlace = true;
        result.Place = new Math_Vector2(place.x, place.y);
        return result;
    }
}
