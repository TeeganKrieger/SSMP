// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.Client.Teleport;

/// <summary>
/// Helpers for the respawn point of the local player (bench or death respawn marker): validity against the game's
/// scene teleport map and the search for an alternative bench. Used by <c>/return</c> and the safe respawn.
/// </summary>
internal static class RespawnHelper {
    /// <summary>
    /// The scene and marker the game falls back to when the saved respawn point is invalid.
    /// </summary>
    public const string FallbackScene = "Tut_01";

    /// <summary>
    /// Get the respawn point the game would use right now: the temporary respawn if one is set, otherwise the
    /// saved bench respawn.
    /// </summary>
    /// <returns>The scene and marker, either may be null or empty if the save has none.</returns>
    public static (string? Scene, string? Marker) GetCurrentRespawn(PlayerData playerData) {
        return !string.IsNullOrEmpty(playerData.tempRespawnScene)
            ? (playerData.tempRespawnScene, playerData.tempRespawnMarker)
            : (playerData.respawnScene, playerData.respawnMarkerName);
    }

    /// <summary>
    /// Whether the given scene and marker are a respawn point that the game accepts (it otherwise falls back to the
    /// start of the game) and that is not a memory.
    /// </summary>
    public static bool IsValidRespawn(string? scene, string? marker) {
        if (string.IsNullOrEmpty(scene) || string.IsNullOrEmpty(marker) || IsMemoryPlace(scene)) {
            return false;
        }

        var map = SceneTeleportMap.GetTeleportMap();
        return map.TryGetValue(scene, out var info) && info.RespawnPoints.Contains(marker) ||
               map.Any(kvp => kvp.Key.StartsWith(scene, StringComparison.Ordinal) &&
                              kvp.Value.RespawnPoints.Contains(marker));
    }

    /// <summary>
    /// Whether a scene is part of a memory: by its name, or by its map zone (the game counts Clover as one).
    /// </summary>
    public static bool IsMemoryPlace(string? scene) =>
        !string.IsNullOrEmpty(scene) &&
        (ClientTeleportManager.IsMemoryScene(scene) ||
         SceneTeleportMap.GetTeleportMap().TryGetValue(scene!, out var info) &&
         global::GameManager.IsMemoryScene(info.MapZone));

    /// <summary>
    /// Find a bench in a scene the player has visited, other than the excluded scenes. The game has a list of benches
    /// (scenesEncounteredBench) but never fills it.
    /// </summary>
    /// <param name="playerData">The player data with the scenes the player has visited.</param>
    /// <param name="excludedScenes">Scenes that must not be used.</param>
    /// <param name="scene">The scene of the bench.</param>
    /// <param name="marker">The respawn marker of the bench.</param>
    /// <param name="candidates">The number of benches that were looked at.</param>
    /// <returns>True if a bench was found.</returns>
    public static bool TryFindBench(
        PlayerData playerData,
        ICollection<string> excludedScenes,
        out string scene,
        out string marker,
        out int candidates
    ) {
        scene = "";
        marker = "";
        candidates = 0;

        var map = SceneTeleportMap.GetTeleportMap();
        var visited = playerData.scenesVisited;
        if (visited == null) {
            return false;
        }

        // First a bench that is free and open in every state of the world, then in the order of the first visits
        foreach (var benchScene in SafeBenches.Where(visited.Contains).Concat(visited).Distinct()) {
            if (excludedScenes.Contains(benchScene) || IsMemoryPlace(benchScene) ||
                !map.TryGetValue(benchScene, out var info) || info.RespawnPoints.Find(IsBench) is not { } bench) {
                continue;
            }

            candidates++;
            if (scene.Length > 0) {
                continue;
            }

            scene = benchScene;
            marker = bench;
        }

        return scene.Length > 0;
    }

    /// <summary>
    /// The respawn type for a marker: 1 (rest at a bench) if the marker is a bench, otherwise 0 (wake up on the ground).
    /// </summary>
    public static int RespawnTypeFor(string marker) => IsBench(marker) ? 1 : 0;

    private static bool IsBench(string marker) => marker.IndexOf("bench", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>Benches near the start of the game that cost nothing.</summary>
    private static readonly string[] SafeBenches = ["Bone_04", "Bonetown"];
}
