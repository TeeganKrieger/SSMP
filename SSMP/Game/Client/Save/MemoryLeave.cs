using System;
using System.Collections.Generic;
using System.Reflection;
using SSMP.Game.Client.Reward;
using SSMP.Game.Client.Teleport;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Joiners and memories. The game keeps the respawn point of a memory inside it, so that loading the save plays it
/// again. A joiner is only moved out of a memory for good where nothing of the story can be lost that way (see
/// <see cref="CanLeave"/>). Every other memory stays in her save as the game wrote it; a visit that starts with such a
/// save only borrows the respawn point.
/// </summary>
internal sealed class MemoryLeave {
    /// <summary>The marker that the game saves at when a Silk Heart memory returns to the room of the boss.</summary>
    private const string HeartMarker = "Silk Heart Memory Respawn Marker";

    /// <summary>The quest that the return script of a Silk Heart memory starts in some boss rooms.</summary>
    private const string HeartQuest = "Citadel Ascent Silk Defeat";

    /// <summary>The boss room whose return script is known not to start the quest.</summary>
    private const string HeartRoomWithoutQuest = "Ward_02";

    private static readonly MethodInfo CloneMethod =
        typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private record Point(string Scene, string Marker, int Type, GlobalEnums.MapZone Zone, GlobalEnums.ExtraRestZones Extra);

    /// <summary>The last respawn point outside a memory that was seen in this session.</summary>
    private Point? _last;

    /// <summary>The own respawn point in a memory, while the visit uses another one.</summary>
    private Point? _borrowed;

    /// <summary>Whether the player was in the borrowed memory during this visit.</summary>
    private bool _visited;

    public void Forget() {
        _last = null;
        _borrowed = null;
        _visited = false;
    }

    /// <summary>Remember the respawn point of the player while it is not in a memory.</summary>
    public void Note(PlayerData pd) {
        if (global::GameManager.IsMemoryScene(pd.mapZone) || RespawnHelper.IsMemoryPlace(pd.respawnScene)) return;
        if (_last is { } last && last.Scene == pd.respawnScene && last.Marker == pd.respawnMarkerName &&
            last.Zone == pd.mapZone) return;

        _last = Of(pd);
    }

    /// <summary>Keep the own respawn point in a memory, before it is changed for the visit.</summary>
    public void Borrow(PlayerData pd) {
        _borrowed = Of(pd);
        _visited = false;
    }

    /// <summary>
    /// A borrowed memory that the player enters during the visit and leaves again is played: its respawn point is not
    /// given back.
    /// </summary>
    public void Watch(string scene) {
        if (_borrowed == null) return;

        if (scene == _borrowed.Scene) {
            _visited = true;
        } else if (_visited && !RespawnHelper.IsMemoryPlace(scene)) {
            _borrowed = null;
        }
    }

    /// <summary>Give the borrowed respawn point back to the player data.</summary>
    public void Restore(PlayerData pd) {
        if (_borrowed != null) Apply(pd, _borrowed);
    }

    /// <summary>
    /// The player data as the save gets it during the visit: with the borrowed respawn point, on a copy if the given
    /// data is the live instance.
    /// </summary>
    public PlayerData AsSaved(PlayerData saved, PlayerData live) {
        if (_borrowed == null) return saved;

        if (ReferenceEquals(saved, live)) saved = (PlayerData) CloneMethod.Invoke(live, null);
        Apply(saved, _borrowed);
        return saved;
    }

    /// <summary>
    /// Whether the borrowed memory will be played again at home and gives the reward of this defeat flag then, so that
    /// the reward must not be given during the visit.
    /// </summary>
    public bool RewardWaitsAtHome(PlayerData pd, string flag) =>
        _borrowed != null && SilkHearts.OfMemory(_borrowed.Scene) is { } heart && heart.Flag == flag &&
        !CanLeave(pd, _borrowed.Scene);

    /// <summary>
    /// Whether the player may wake outside this memory for good: only where the reward can be given on the spot and no
    /// script of the way back is lost. The entrances of the other story memories are not proven to work again.
    /// </summary>
    private static bool CanLeave(PlayerData pd, string memory) {
        if (SilkHearts.OfMemory(memory) is { } heart) {
            if (!pd.GetBool(heart.Flag)) return false;
            if (heart.Scene == HeartRoomWithoutQuest) return true;

            var quest = pd.QuestCompletionData.GetData(HeartQuest);
            return quest.IsAccepted || quest.IsCompleted;
        }

        return memory switch {
            "Memory_Needolin" => pd.GetBool("spinnerDefeated"),
            "Memory_First_Sinner" => pd.GetBool("defeatedFirstWeaver"),
            _ => false
        };
    }

    /// <summary>
    /// The session ends: if the player is in a memory (or her respawn point is) that may be left for good, give its
    /// reward and move the respawn point out, to where the game returns to after that memory (Silk Hearts), otherwise to
    /// the last respawn point before it, otherwise to a bench, with the map zone of that room.
    /// </summary>
    /// <param name="pd">The player data, already that of the own save.</param>
    /// <param name="scene">The scene the player is in.</param>
    /// <param name="grant">Gives what is missing of the rewards of a memory; null if not all of them are there.</param>
    /// <param name="granted">The rewards that were given.</param>
    /// <returns>The memory (or null) and whether the player was moved out of it.</returns>
    public (string? Memory, bool Moved) Leave(
        PlayerData pd,
        string scene,
        Func<string, List<string>?>? grant,
        out List<string> granted
    ) {
        granted = [];
        var respawnInMemory = RespawnHelper.IsMemoryPlace(pd.respawnScene);
        var inside = RespawnHelper.IsMemoryPlace(scene) ? scene : null;

        // The memory that loading would play comes first: it is the one that must not get lost
        var memory = respawnInMemory ? pd.respawnScene : inside;
        if (memory == null) {
            FixZone(pd);
            return (null, false);
        }

        // Inside another memory than that one (entered during a visit): only its reward can still be saved
        if (inside != null && inside != memory && CanLeave(pd, inside)) {
            granted.AddRange(grant?.Invoke(inside) ?? []);
        }

        if (!CanLeave(pd, memory)) return (memory, false);

        Point? to = null;
        if (SilkHearts.OfMemory(memory) is { } heart && RespawnHelper.IsValidRespawn(heart.Scene, HeartMarker)) {
            to = InScene(heart.Scene, HeartMarker, 0);
        } else if (!respawnInMemory) {
            to = Of(pd);
        } else if (_last != null && RespawnHelper.IsValidRespawn(_last.Scene, _last.Marker)) {
            to = _last;
        } else if (RespawnHelper.TryFindBench(pd, Array.Empty<string>(), out var bench, out var marker, out _)) {
            to = InScene(bench, marker, 1);
        }

        // Rewards only with a place to go to: playing the memory again would give them a second time
        if (to == null || grant?.Invoke(memory) is not { } given) return (memory, false);

        granted.AddRange(given);
        Apply(pd, to);
        FixZone(pd);
        pd.nonLethalRespawnScene = null;
        pd.nonLethalRespawnMarker = null;
        pd.nonLethalRespawnType = -1;
        return (memory, true);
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

    private static Point Of(PlayerData pd) =>
        new(pd.respawnScene, pd.respawnMarkerName, pd.respawnType, pd.mapZone, pd.extraRestZone);

    private static void Apply(PlayerData pd, Point point) {
        pd.ResetTempRespawn();
        pd.respawnScene = point.Scene;
        pd.respawnMarkerName = point.Marker;
        pd.respawnType = point.Type;
        // The save may say that the player rests, from the bench she sat on when the visit ended (#290). Type 1 is a
        // bench: only there it stays
        if (point.Type != 1) pd.atBench = false;
        pd.mapZone = point.Zone;
        pd.extraRestZone = point.Extra;
    }

    private static Point InScene(string scene, string marker, int type) =>
        SceneTeleportMap.GetTeleportMap().TryGetValue(scene, out var info)
            ? new Point(scene, marker, type, info.MapZone, info.ExtraRestZone)
            : new Point(scene, marker, type, GlobalEnums.MapZone.NONE, GlobalEnums.ExtraRestZones.None);
}
