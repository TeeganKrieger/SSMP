// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Keeps how an original looks while its FSMs are initialised for a takeover. That initialisation runs the actions of
/// states like "Init" and "Dormant", which hide a boss, move it to its starting point or take it off its layer until its
/// intro. In a running fight the intro never comes again, so the boss would stay invisible (Grand Mother Silk).
/// </summary>
internal class BodyStateGuard {
    /// <summary>
    /// The original of which the state is kept.
    /// </summary>
    private readonly GameObject _host;

    /// <summary>
    /// The copy that the player saw until now.
    /// </summary>
    private readonly GameObject _client;

    /// <summary>
    /// The renderers of the original and its children, with whether they were on.
    /// </summary>
    private readonly List<(Renderer Renderer, bool Enabled)> _renderers = [];

    /// <summary>
    /// The colliders of the original and its children, with whether they were on.
    /// </summary>
    private readonly List<(Collider2D Collider, bool Enabled)> _colliders = [];

    private readonly Vector3 _position;
    private readonly Quaternion _rotation;
    private readonly Vector3 _scale;
    private readonly int _layer;

    public BodyStateGuard(GameObject host, GameObject client) {
        _host = host;
        _client = client;

        foreach (var renderer in host.GetComponentsInChildren<Renderer>(true)) {
            _renderers.Add((renderer, renderer.enabled));
        }

        foreach (var collider in host.GetComponentsInChildren<Collider2D>(true)) {
            _colliders.Add((collider, collider.enabled));
        }

        _position = host.transform.localPosition;
        _rotation = host.transform.localRotation;
        _scale = host.transform.localScale;
        _layer = host.layer;
    }

    /// <summary>
    /// Undoes what the initialisation changed. A renderer or collider that it switched gets the state of the same part
    /// of the copy, or its own from before if the copy does not have that part. Anything else is left alone.
    /// </summary>
    public void Restore(ushort entityId) {
        var restored = new List<string>();

        foreach (var (renderer, before) in _renderers) {
            if (renderer == null || renderer.enabled == before) continue;

            var counterpart = FindCounterpart(renderer);
            var wanted = counterpart != null ? counterpart.enabled : before;
            if (renderer.enabled == wanted) continue;

            renderer.enabled = wanted;
            restored.Add($"{renderer.name}:{renderer.GetType().Name}={wanted}");
        }

        foreach (var (collider, before) in _colliders) {
            if (collider == null || collider.enabled == before) continue;

            var counterpart = FindCounterpart(collider);
            var wanted = counterpart != null ? counterpart.enabled : before;
            if (collider.enabled == wanted) continue;

            collider.enabled = wanted;
            restored.Add($"{collider.name}:{collider.GetType().Name}={wanted}");
        }

        var transform = _host.transform;
        if (transform.localPosition != _position || transform.localScale != _scale ||
            transform.localRotation != _rotation) {
            transform.localPosition = _position;
            transform.localRotation = _rotation;
            transform.localScale = _scale;
            restored.Add("transform");
        }

        if (_host.layer != _layer) {
            _host.layer = _layer;
            restored.Add($"layer={_layer}");
        }

        if (restored.Count > 0) {
            TestEventLog.Log(
                "entity_takeover_body_kept",
                ("ssmpId", entityId), ("object", _host.name), ("restored", string.Join(", ", restored))
            );
        }
    }

    /// <summary>
    /// The same component on the same part of the copy, or null.
    /// </summary>
    private T? FindCounterpart<T>(T component) where T : UnityEngine.Component {
        var path = "";
        for (var t = component.transform; t != _host.transform; t = t.parent) {
            if (t == null) return null;

            path = path.Length == 0 ? t.name : $"{t.name}/{path}";
        }

        var part = path.Length == 0 ? _client.transform : _client.transform.Find(path);
        if (part == null) return null;

        // An object can have several colliders: the one at the same place in the list
        var type = component.GetType();
        var index = System.Array.IndexOf(component.GetComponents(type), component);
        var others = part.GetComponents(type);
        return index >= 0 && index < others.Length ? others[index] as T : null;
    }
}
