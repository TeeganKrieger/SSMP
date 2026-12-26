// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The picture of a cocoon: a copy of the game's own hero cocoon (every room has its prefab) with nothing but what
/// draws. Its scripts would hand out rosaries and mend the spool of whoever hits it.
/// </summary>
internal class CocoonVisual {
    private static bool _logged;

    private readonly GameObject _object;
    private readonly Vector3 _scale;
    private readonly float _depth;

    private CocoonVisual(GameObject made, float depth) {
        _object = made;
        _scale = made.transform.localScale;
        _depth = depth;
    }

    public bool Exists => _object != null;

    /// <summary>A new one, hidden until it is placed; null where the game has no cocoon to copy.</summary>
    public static CocoonVisual? Create() {
        try {
            var gameManager = global::GameManager.instance;
            var prefab = gameManager == null || gameManager.sm == null ? null : gameManager.sm.heroCorpsePrefab;
            if (prefab == null) return null;

            // Under an inactive object: nothing of the copy wakes up before its scripts are gone
            var holder = new GameObject("SSMP Cocoon Holder");
            holder.SetActive(false);
            try {
                var made = Object.Instantiate(prefab, holder.transform);
                made.name = "SSMP Cocoon";
                Strip(made);
                if (!_logged) {
                    _logged = true;
                    TestEventLog.Log("run_cocoon_parts", ("parts", Describe(made)));
                }

                made.SetActive(false);
                made.transform.SetParent(null, false);
                return new CocoonVisual(made, prefab.transform.position.z);
            } finally {
                Object.Destroy(holder);
            }
        } catch (Exception e) {
            Logger.Warn($"Could not make the picture of a cocoon: {e.Message}");
            return null;
        }
    }

    /// <summary>At a place in the room, or hanging on a carrier at an offset from them.</summary>
    public void Place(Transform? carrier, Vector3 at, float scale) {
        if (_object == null) return;

        var position = carrier == null
            ? new Vector3(at.x, at.y, _depth)
            : carrier.position + at;
        _object.transform.position = position;
        _object.transform.localScale = _scale * scale;
        if (!_object.activeSelf) _object.SetActive(true);
    }

    public void Destroy() {
        if (_object != null) Object.Destroy(_object);
    }

    private static bool Draws(Component component) =>
        component is Transform or MeshFilter or MeshRenderer or SpriteRenderer or ParticleSystem or
            ParticleSystemRenderer or tk2dBaseSprite or tk2dSpriteAnimator;

    private static void Strip(GameObject made) {
        // Some parts need others, which can only go after them
        for (var pass = 0; pass < 5; pass++) {
            var others = made.GetComponentsInChildren<Component>(true).Where(c => c != null && !Draws(c)).ToList();
            if (others.Count == 0) break;

            others.Reverse();
            foreach (var other in others) {
                if (other != null && !IsNeeded(other)) Object.DestroyImmediate(other);
            }
        }
    }

    private static bool IsNeeded(Component component) =>
        component.GetComponents<Component>().Any(
            other => other != null && other != component && other.GetType()
                .GetCustomAttributes(typeof(RequireComponent), true)
                .Cast<RequireComponent>()
                .Any(r => new[] { r.m_Type0, r.m_Type1, r.m_Type2 }.Any(t => t != null && t.IsInstanceOfType(component)))
        );

    private static List<string> Describe(GameObject made) =>
        made.GetComponentsInChildren<Transform>(true)
            .Select(t => $"{t.name}({(t.gameObject.activeSelf ? "on" : "off")}):" +
                         string.Join(",", t.GetComponents<Component>().Skip(1).Select(c => c.GetType().Name)))
            .ToList();
}
