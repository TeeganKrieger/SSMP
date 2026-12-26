// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-21: Every update handler runs even when another throws; failures are logged at a limited rate

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Util;

/// <summary>
/// MonoBehaviour that offers static utilities methods.
/// </summary>
internal class MonoBehaviourUtil : MonoBehaviour {
    /// <summary>
    /// The instance of this class.
    /// </summary>
    public static MonoBehaviourUtil Instance = null!;

    /// <summary>
    /// Event that is execute each Unity update tick. Every handler runs, also when another one throws.
    /// </summary>
    public event Action? OnUpdateEvent {
        add {
            _onUpdate += value;
            _handlers = null;
        }
        remove {
            _onUpdate -= value;
            _handlers = null;
        }
    }

    private Action? _onUpdate;

    /// <summary>
    /// The handlers of the update event, kept so that they are not collected again every frame.
    /// </summary>
    private Action[]? _handlers;

    /// <summary>
    /// When each failing handler was last reported: one that throws every frame must not flood the log.
    /// </summary>
    private readonly Dictionary<string, float> _reported = new();

    /// <summary>
    /// Seconds between two reports of the same failing handler.
    /// </summary>
    private const float ReportInterval = 10f;

    public void Awake() {
        if (Instance != null) {
            Destroy(this);
            return;
        }

        Instance = this;
    }

    public void Update() {
        _handlers ??= Array.ConvertAll(_onUpdate?.GetInvocationList() ?? [], handler => (Action) handler);

        // The array is replaced, not changed, when a handler subscribes or unsubscribes meanwhile
        foreach (var handler in _handlers) {
            try {
                handler();
            } catch (Exception e) {
                Report(handler, e);
            }
        }
    }

    private void Report(Action handler, Exception e) {
        var name = $"{handler.Method.DeclaringType?.Name}.{handler.Method.Name}";
        if (_reported.TryGetValue(name, out var last) && Time.unscaledTime - last < ReportInterval) {
            return;
        }

        _reported[name] = Time.unscaledTime;
        Logging.Logger.Error($"Update handler {name} failed:\n{e}");
        TestEventLog.Log("update_handler_failed", ("handler", name), ("error", e.GetType().Name));
    }

    /// <summary>
    /// Destroys all children of a given GameObject.
    /// </summary>
    /// <param name="gameObject">The GameObject to destroy all children of.</param>
    public static void DestroyAllChildren(GameObject gameObject) {
        DestroyAllChildren(gameObject, new List<string>());
    }

    /// <summary>
    /// Destroys all children of the given GameObject, excluding game objects that match the names in the
    /// given list.
    /// </summary>
    /// <param name="gameObject">The GameObject to destroy all children of.</param>
    /// <param name="exclude">The list of names to exclude.</param>
    public static void DestroyAllChildren(
        GameObject gameObject,
        List<string> exclude
    ) {
        for (var i = 0; i < gameObject.transform.childCount; i++) {
            var child = gameObject.transform.GetChild(i);

            if (exclude.Contains(child.name)) {
                continue;
            }

            Destroy(child.gameObject);
        }
    }
}
