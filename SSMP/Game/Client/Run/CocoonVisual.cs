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
/// A lying cocoon: a copy of the game's own hero cocoon (every room has its prefab) with nothing but what draws and what
/// can be hit, tinted like steel around the dark shadow of Hornet in it. Its scripts would hand out rosaries and mend the
/// spool of whoever hits it.
/// </summary>
internal class CocoonVisual {
    /// <summary>The two ends of the slow shine, and the short glint on top of it.</summary>
    private static readonly Color Dull = new(0.46f, 0.52f, 0.6f), Bright = new(0.72f, 0.79f, 0.88f),
        Glint = new(0.97f, 0.99f, 1f);

    private const float ShineSeconds = 2.6f, GlintEvery = 3.4f, GlintSeconds = 0.25f;

    private static bool _logged;

    private readonly GameObject _object;
    private readonly float _depth;
    private readonly List<(SpriteRenderer Sprite, float Alpha)> _sprites;
    private readonly List<(tk2dBaseSprite Sprite, float Alpha)> _frames;

    private CocoonVisual(GameObject made, float depth) {
        _object = made;
        _depth = depth;
        // The dark Hornet inside stays dark
        _sprites = made.GetComponentsInChildren<SpriteRenderer>(true).Where(s => s.name != "Hornet")
                       .Select(s => (s, s.color.a)).ToList();
        _frames = made.GetComponentsInChildren<tk2dBaseSprite>(true).Select(s => (s, s.color.a)).ToList();
    }

    public bool Exists => _object != null;

    public Vector3 Position => _object != null ? _object.transform.position : Vector3.zero;

    /// <summary>
    /// A new one, hidden until it is placed; null where the game has no cocoon to copy. A hit calls
    /// <paramref name="onHit"/>, which says whether it took the cocoon. Without one it is only to be seen: nothing
    /// meets it.
    /// </summary>
    public static CocoonVisual? Create(Func<HitInstance, bool>? onHit) {
        try {
            var prefab = Prefab();
            if (prefab == null) return null;

            // Under an inactive object: nothing of the copy wakes up before its scripts are gone
            var holder = new GameObject("SSMP Cocoon Holder");
            holder.SetActive(false);
            try {
                var made = Object.Instantiate(prefab, holder.transform);
                made.name = "SSMP Cocoon";
                Strip(made);
                Arrange(made);
                if (onHit != null) {
                    MakeHittable(made, onHit);
                } else {
                    foreach (var collider in made.GetComponentsInChildren<Collider2D>(true)) collider.enabled = false;
                }

                if (!_logged) {
                    _logged = true;
                    Describe(made);
                }

                made.SetActive(false);
                made.transform.SetParent(null, false);
                var visual = new CocoonVisual(made, prefab.transform.position.z);
                visual.Shine(0f);
                foreach (var particles in made.GetComponentsInChildren<ParticleSystem>(true)) {
                    var main = particles.main;
                    main.startColor = Bright;
                }

                return visual;
            } finally {
                Object.Destroy(holder);
            }
        } catch (Exception e) {
            Logger.Warn($"Could not make the picture of a cocoon: {e.Message}");
            return null;
        }
    }

    /// <summary>The game's own cocoon of this room, null without one.</summary>
    public static GameObject? Prefab() {
        var gameManager = global::GameManager.instance;
        return gameManager == null || gameManager.sm == null ? null : gameManager.sm.heroCorpsePrefab;
    }

    /// <summary>
    /// How the dark Hornet shows through a lying shell: so strong, and at most so much of her own size and of the
    /// shell's width and height, so that nothing of her is beyond its outline.
    /// </summary>
    private const float LyingAlpha = 0.55f, LyingMost = 0.8f, LyingWide = 0.72f, LyingHigh = 0.76f;

    /// <summary>The size of the dark Hornet in a lying cocoon, as a part of her own.</summary>
    public static float LyingSize { get; private set; } = LyingMost;

    /// <summary>Where the prefab holds the dark Hornet, as a picture of her own.</summary>
    private const string FigurePath = "pivot/Core/Hornet";

    /// <summary>The dark Hornet out of this cocoon on its own, as it lies in it; null where there is none.</summary>
    public GameObject? Figure() {
        var source = _object == null ? null : _object.transform.Find(FigurePath)?.GetComponent<SpriteRenderer>();
        return source == null ? null : Copy(source, source.transform.position);
    }

    /// <summary>The same from the game's prefab, for a cocoon at this place that is not there.</summary>
    public static GameObject? Figure(Vector3 cocoon) {
        var prefab = Prefab();
        var source = prefab == null ? null : prefab.transform.Find(FigurePath)?.GetComponent<SpriteRenderer>();
        return prefab == null || source == null
            ? null
            : Copy(source, cocoon + (source.transform.position - prefab.transform.position));
    }

    private static GameObject Copy(SpriteRenderer source, Vector3 at) {
        var made = new GameObject("SSMP Cocoon Figure") { layer = source.gameObject.layer };
        made.transform.position = at;
        made.transform.rotation = source.transform.rotation;
        made.transform.localScale = source.transform.lossyScale;
        var picture = made.AddComponent<SpriteRenderer>();
        picture.sprite = source.sprite;
        picture.color = source.color;
        picture.flipX = source.flipX;
        picture.sharedMaterial = source.sharedMaterial;
        picture.sortingLayerID = source.sortingLayerID;
        picture.sortingOrder = source.sortingOrder;
        return made;
    }

    public void Place(float x, float y) {
        if (_object == null) return;

        _object.transform.position = new Vector3(x, y, _depth);
        if (!_object.activeSelf) _object.SetActive(true);
    }

    /// <summary>Steel: a slow shine and now and then a glint.</summary>
    public void Shine(float time) {
        var colour = Color.Lerp(Dull, Bright, 0.5f + 0.5f * Mathf.Sin(time * 2f * Mathf.PI / ShineSeconds));
        var glint = time % GlintEvery / GlintSeconds;
        if (glint < 1f) colour = Color.Lerp(colour, Glint, Mathf.Sin(glint * Mathf.PI));

        foreach (var (sprite, alpha) in _sprites) {
            if (sprite != null) sprite.color = new Color(colour.r, colour.g, colour.b, alpha);
        }

        foreach (var (sprite, alpha) in _frames) {
            if (sprite != null) sprite.color = new Color(colour.r, colour.g, colour.b, alpha);
        }
    }

    public void Destroy() {
        if (_object != null) Object.Destroy(_object);
    }

    private static bool Keeps(Component component) =>
        component is Transform or MeshFilter or MeshRenderer or SpriteRenderer or ParticleSystem or
            ParticleSystemRenderer or tk2dBaseSprite or tk2dSpriteAnimator or Collider2D;

    private static void Strip(GameObject made) {
        // Some parts need others, which can only go after them
        for (var pass = 0; pass < 5; pass++) {
            var others = made.GetComponentsInChildren<Component>(true).Where(c => c != null && !Keeps(c)).ToList();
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

    /// <summary>
    /// What the game's script would choose: the plain look, with the shadow of Hornet in it. The prefab holds every look
    /// ("Appearances/Normal", "Rosary", "Cursed") switched off.
    /// </summary>
    private static void Arrange(GameObject made) {
        foreach (var part in made.GetComponentsInChildren<Transform>(true)) {
            if (part.name == "Appearances") {
                part.gameObject.SetActive(true);
                foreach (Transform look in part) look.gameObject.SetActive(look.name == "Normal");
            }
        }

        ShowInside(made);
    }

    /// <summary>
    /// The shell is all but opaque and she lies just behind it: she goes just before it, half seen through, smaller, in
    /// its middle and turned as it is.
    /// </summary>
    private static void ShowInside(GameObject made) {
        var figure = made.transform.Find(FigurePath)?.GetComponent<SpriteRenderer>();
        var shell = made.GetComponentsInChildren<SpriteRenderer>(true)
                        .FirstOrDefault(s => s.name == "Normal" && s.transform.parent.name == "Appearances");
        if (figure == null || shell == null || figure.sprite == null || shell.sprite == null) return;

        var inside = shell.sprite.bounds;
        var own = figure.sprite.bounds.size;
        var shellScale = shell.transform.lossyScale;
        var scale = figure.transform.lossyScale;
        LyingSize = Mathf.Min(
            LyingMost,
            LyingWide * inside.size.x * Mathf.Abs(shellScale.x) / Mathf.Max(0.01f, own.x * Mathf.Abs(scale.x)),
            LyingHigh * inside.size.y * Mathf.Abs(shellScale.y) / Mathf.Max(0.01f, own.y * Mathf.Abs(scale.y))
        );

        var part = figure.transform;
        part.localScale *= LyingSize;
        part.rotation = shell.transform.rotation;
        var middle = shell.transform.TransformPoint(inside.center) - part.TransformVector(figure.sprite.bounds.center);
        // Before it by its depth alone: what hides the cocoon hides her too
        middle.z = shell.transform.position.z - 0.0002f;
        part.position = middle;
        figure.sortingLayerID = shell.sortingLayerID;
        figure.sortingOrder = shell.sortingOrder;
        var colour = figure.color;
        colour.a = LyingAlpha;
        figure.color = colour;
        TestEventLog.Log(
            "run_cocoon_inside", ("size", LyingSize), ("shellWide", inside.size.x), ("shellHigh", inside.size.y)
        );
    }

    private static void MakeHittable(GameObject made, Func<HitInstance, bool> onHit) {
        var colliders = made.GetComponentsInChildren<Collider2D>(true);
        if (colliders.Length == 0) {
            var box = made.AddComponent<BoxCollider2D>();
            box.size = new Vector2(1.6f, 2.4f);
            colliders = [box];
            TestEventLog.Log("run_cocoon_collider_added", ("layer", made.layer));
        }

        foreach (var collider in colliders) {
            // Nothing is to stand on it or bump into it
            collider.isTrigger = true;
            if (collider.gameObject.GetComponent<CocoonHit>() == null) {
                collider.gameObject.AddComponent<CocoonHit>().OnHit = onHit;
            }
        }
    }

    /// <summary>Everything the copy consists of, one line each: what of it is seen can only be judged in the game.</summary>
    private static void Describe(GameObject made) {
        foreach (var part in made.GetComponentsInChildren<Transform>(true)) {
            var path = part.name;
            for (var up = part.parent; up != null && up != made.transform.parent; up = up.parent) {
                path = $"{up.name}/{path}";
            }

            var sprite = part.GetComponent<SpriteRenderer>();
            TestEventLog.Log(
                "run_cocoon_part", ("path", path), ("on", part.gameObject.activeSelf), ("layer", part.gameObject.layer),
                ("parts", string.Join(",", part.GetComponents<Component>().Skip(1).Select(c => c.GetType().Name))),
                ("sprite", sprite == null || sprite.sprite == null ? null : sprite.sprite.name)
            );
        }
    }
}

/// <summary>What the needle meets on a lying cocoon. Enemies take no notice: it is no enemy and makes no noise.</summary>
internal class CocoonHit : MonoBehaviour, IHitResponder {
    public Func<HitInstance, bool>? OnHit;

    public bool HitRecurseUpwards => false;

    public IHitResponder.HitResponse Hit(HitInstance damageInstance) {
        try {
            if (OnHit?.Invoke(damageInstance) == true) return IHitResponder.Response.GenericHit;
        } catch (Exception e) {
            Logger.Error($"The hit on a cocoon failed:\n{e}");
        }

        return IHitResponder.Response.None;
    }
}
