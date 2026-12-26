// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Game.Client.Save;
using UnityEngine.SceneManagement;

namespace SSMP.Util;

/// <summary>
/// Whether the game is used for multiplayer right now. Hooks that stay for the whole run of the game ask this before
/// they change anything: installed but not connected, the mod leaves the game as it is.
/// </summary>
internal static class SessionState {
    private const string MenuScene = "Menu_Title";

    /// <summary>Set by the client manager.</summary>
    public static Func<bool> Connected = () => false;

    /// <summary>A session ended in the game and the title menu has not been reached since.</summary>
    private static bool _leaving;

    /// <summary>Connected, on the way out of a session, or with the multiplayer saves active.</summary>
    public static bool IsActive => Connected() || _leaving || MultiplayerSaveLocation.IsMultiplayerActive;

    /// <summary>The connection is gone.</summary>
    public static void OnDisconnected() {
        SceneEvents.ActiveSceneChanged -= OnSceneChanged;
        _leaving = SceneManager.GetActiveScene().name != MenuScene;
        if (_leaving) SceneEvents.ActiveSceneChanged += OnSceneChanged;
    }

    private static void OnSceneChanged(Scene from, Scene to) {
        if (to.name != MenuScene) return;

        _leaving = false;
        SceneEvents.ActiveSceneChanged -= OnSceneChanged;
    }
}
