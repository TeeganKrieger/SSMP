// Added in this fork of SSMP, 2026. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Client;

/// <summary>Which room the local player has left when the active scene changes.</summary>
internal static class SceneLeave {
    /// <summary>
    /// The room to report as left, or null. On a ride (bellway, ventrica) the room is unloaded before the travel scene
    /// becomes active, so Unity gives no name for the old scene; the room entered last is the one that was left.
    /// </summary>
    /// <param name="lastScene">The room the server was told this player is in.</param>
    /// <param name="oldScene">The name of the scene that was active, empty if it was already unloaded.</param>
    /// <param name="newScene">The name of the scene that becomes active.</param>
    public static string? LeftScene(string? lastScene, string? oldScene, string newScene) {
        if (string.IsNullOrEmpty(lastScene)) return null;
        if (oldScene == lastScene) return lastScene;

        return string.IsNullOrEmpty(oldScene) && newScene != lastScene ? lastScene : null;
    }
}
