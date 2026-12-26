// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The lying cocoons on the game's map, with the mark the game has for the own cocoon. In the room the player is in
/// they are at their place; elsewhere in the middle of their room, whose size the game does not know.
/// </summary>
internal class CocoonMap {
    private readonly List<GameObject> _marks = [];

    public void Show(GameMap map, IReadOnlyCollection<RunCocoon> cocoons) =>
        Show(
            map, cocoons.Where(c => c.Carrier == null).Select(c => (c.Scene, c.X, c.Y)).ToList(),
            map.shadeMarker == null ? null : map.shadeMarker.gameObject
        );

    /// <summary>Marks of other things that are at a place in a room.</summary>
    public void Show(GameMap map, IReadOnlyCollection<(string Scene, float X, float Y)> places, GameObject? template) {
        Clear();
        try {
            if (template == null) return;

            var here = SceneUtil.GetCurrentSceneName();
            foreach (var cocoon in places) {
                var zone = map.GetMapZoneFromSceneName(cocoon.Scene);
                if (zone == GlobalEnums.MapZone.NONE) continue;

                map.GetSceneInfo(cocoon.Scene, zone, out var scene, out var sceneObject, out var scenePosition);
                if (sceneObject == null) continue;

                var current = cocoon.Scene == here;
                var position = map.GetMapPosition(
                    current ? new Vector2(cocoon.X, cocoon.Y) : new Vector2(0.5f, 0.5f), scene, sceneObject,
                    scenePosition, current ? map.currentSceneSize : Vector2.one
                );
                var mark = Object.Instantiate(template, template.transform.parent);
                mark.name = "SSMP Cocoon Mark";
                // The script would hide it, and move it where the own cocoon is
                if (mark.GetComponent<MapMarkerArrow>() is { } arrow && arrow != null) Object.DestroyImmediate(arrow);
                mark.transform.localPosition = new Vector3(position.x, position.y, template.transform.localPosition.z);
                mark.SetActive(true);
                _marks.Add(mark);
            }

            TestEventLog.Log("run_map_marks", ("count", _marks.Count));
        } catch (Exception e) {
            Logger.Warn($"Could not show the cocoons on the map: {e.Message}");
        }
    }

    public void Clear() {
        foreach (var mark in _marks) {
            if (mark != null) Object.Destroy(mark);
        }

        _marks.Clear();
    }
}
