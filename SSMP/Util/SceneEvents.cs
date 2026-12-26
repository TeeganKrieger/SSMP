// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// The scene events of Unity for the parts of this mod. Unity calls all handlers in one go, so an exception in one
/// skips every handler after it: one unreadable save item in a room kept the client manager from ever telling the
/// server that the player had left the previous one. Here every handler runs, whatever happens in the others.
/// </summary>
internal static class SceneEvents {
    private static bool _installed;
    private static Action<Scene, Scene>? _activeSceneChanged;
    private static Action<Scene, LoadSceneMode>? _sceneLoaded;

    /// <inheritdoc cref="SceneManager.activeSceneChanged"/>
    public static event Action<Scene, Scene> ActiveSceneChanged {
        add {
            Install();
            _activeSceneChanged += value;
        }
        remove => _activeSceneChanged -= value;
    }

    /// <inheritdoc cref="SceneManager.sceneLoaded"/>
    public static event Action<Scene, LoadSceneMode> SceneLoaded {
        add {
            Install();
            _sceneLoaded += value;
        }
        remove => _sceneLoaded -= value;
    }

    private static void Install() {
        if (_installed) return;

        _installed = true;
        SceneManager.activeSceneChanged += (oldScene, newScene) => {
            foreach (var handler in _activeSceneChanged?.GetInvocationList() ?? []) {
                try {
                    ((Action<Scene, Scene>) handler)(oldScene, newScene);
                } catch (Exception e) {
                    Report(handler, newScene, e);
                }
            }
        };
        SceneManager.sceneLoaded += (scene, mode) => {
            foreach (var handler in _sceneLoaded?.GetInvocationList() ?? []) {
                try {
                    ((Action<Scene, LoadSceneMode>) handler)(scene, mode);
                } catch (Exception e) {
                    Report(handler, scene, e);
                }
            }
        };
    }

    private static void Report(Delegate handler, Scene scene, Exception e) {
        var name = $"{handler.Method.DeclaringType?.Name}.{handler.Method.Name}";
        Logger.Error($"Scene handler {name} failed in '{scene.name}':\n{e}");
        TestEventLog.Log("scene_handler_failed", ("handler", name), ("scene", scene.name), ("error", e.GetType().Name));
    }
}
