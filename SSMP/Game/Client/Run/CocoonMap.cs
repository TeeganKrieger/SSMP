// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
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

    public void Show(GameMap map, IReadOnlyCollection<RunCocoon> cocoons) {
        Clear();
        try {
            var template = map.shadeMarker;
            if (template == null) return;

            var here = SceneUtil.GetCurrentSceneName();
            foreach (var cocoon in cocoons) {
                if (cocoon.Carrier != null) continue;

                var zone = map.GetMapZoneFromSceneName(cocoon.Scene);
                if (zone == GlobalEnums.MapZone.NONE) continue;

                map.GetSceneInfo(cocoon.Scene, zone, out var scene, out var sceneObject, out var scenePosition);
                if (sceneObject == null) continue;

                var current = cocoon.Scene == here;
                var position = map.GetMapPosition(
                    current ? new Vector2(cocoon.X, cocoon.Y) : new Vector2(0.5f, 0.5f), scene, sceneObject,
                    scenePosition, current ? map.currentSceneSize : Vector2.one
                );
                var mark = Object.Instantiate(template.gameObject, template.transform.parent);
                mark.name = "SSMP Cocoon Mark";
                // The script would hide it, and move it where the own cocoon is
                Object.DestroyImmediate(mark.GetComponent<ShadeMarkerArrow>());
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
