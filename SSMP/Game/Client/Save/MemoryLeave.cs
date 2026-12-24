using System;
using SSMP.Game.Client.Reward;
using SSMP.Game.Client.Teleport;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Where a joiner wakes who is thrown out of a memory (the session ends inside it). The game keeps the respawn point
/// and the map zone inside the memory, so that loading the save plays it again, which a joiner's save must not do.
/// </summary>
internal sealed class MemoryLeave {
    /// <summary>The marker that the game saves at when a Silk Heart memory returns to the room of the boss.</summary>
    private const string HeartMarker = "Silk Heart Memory Respawn Marker";

    private record Point(string Scene, string Marker, int Type, GlobalEnums.MapZone Zone, GlobalEnums.ExtraRestZones Extra);

    /// <summary>The last respawn point outside a memory that was seen in this session.</summary>
    private Point? _last;

    public void Forget() => _last = null;

    /// <summary>Remember the respawn point of the player while it is not in a memory.</summary>
    public void Note(PlayerData pd) {
        if (global::GameManager.IsMemoryScene(pd.mapZone) || RespawnHelper.IsMemoryPlace(pd.respawnScene)) return;
        if (_last is { } last && last.Scene == pd.respawnScene && last.Marker == pd.respawnMarkerName &&
            last.Zone == pd.mapZone) return;

        _last = new Point(pd.respawnScene, pd.respawnMarkerName, pd.respawnType, pd.mapZone, pd.extraRestZone);
    }

    /// <summary>
    /// Move the respawn point out of a memory: to where the game returns to after that memory (Silk Hearts), otherwise
    /// to the last respawn point before it, otherwise to a bench. The map zone becomes that of the respawn point. Does
    /// nothing to a respawn point and zone that have nothing to do with a memory.
    /// </summary>
    /// <param name="pd">The player data.</param>
    /// <param name="scene">The scene the player is in, or null when the save is only being loaded.</param>
    /// <returns>The memory that was left, or null.</returns>
    public string? Repair(PlayerData pd, string? scene) {
        var respawnInMemory = RespawnHelper.IsMemoryPlace(pd.respawnScene);
        var memory = RespawnHelper.IsMemoryPlace(scene) ? scene : respawnInMemory ? pd.respawnScene : null;

        Point? to = null;
        if (memory != null && SilkHearts.OfMemory(memory) is { } heart && pd.GetBool(heart.Flag) &&
            RespawnHelper.IsValidRespawn(heart.Scene, HeartMarker)) {
            to = InScene(heart.Scene, HeartMarker, 0);
        } else if (respawnInMemory) {
            if (_last != null && RespawnHelper.IsValidRespawn(_last.Scene, _last.Marker)) {
                to = _last;
            } else if (RespawnHelper.TryFindBench(pd, Array.Empty<string>(), out var bench, out var marker, out _)) {
                to = InScene(bench, marker, 1);
            }
        }

        if (to != null) {
            pd.ResetTempRespawn();
            pd.respawnScene = to.Scene;
            pd.respawnMarkerName = to.Marker;
            pd.respawnType = to.Type;
            pd.mapZone = to.Zone;
            pd.extraRestZone = to.Extra;
            pd.nonLethalRespawnScene = null;
            pd.nonLethalRespawnMarker = null;
            pd.nonLethalRespawnType = -1;
        } else {
            FixZone(pd);
        }

        return memory;
    }

    /// <summary>A map zone left over from a memory becomes that of the room of the respawn point.</summary>
    public static void FixZone(PlayerData pd) {
        if (global::GameManager.IsMemoryScene(pd.mapZone) && !RespawnHelper.IsMemoryPlace(pd.respawnScene)) {
            SetZoneOfRespawn(pd);
        }
    }

    /// <summary>Set the map zone to that of the room of the respawn point, as a rest there would.</summary>
    public static void SetZoneOfRespawn(PlayerData pd) {
        if (!SceneTeleportMap.GetTeleportMap().TryGetValue(pd.respawnScene, out var info)) return;

        pd.mapZone = info.MapZone;
        pd.extraRestZone = info.ExtraRestZone;
    }

    private static Point InScene(string scene, string marker, int type) =>
        SceneTeleportMap.GetTeleportMap().TryGetValue(scene, out var info)
            ? new Point(scene, marker, type, info.MapZone, info.ExtraRestZone)
            : new Point(scene, marker, type, GlobalEnums.MapZone.NONE, GlobalEnums.ExtraRestZones.None);
}
