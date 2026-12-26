// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using SSMP.Game.Client.Reward;
using SSMP.Game.Client.Teleport;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Memories. The game keeps the respawn point of most memories inside them, so that loading the save plays them again,
/// and the character of a world is loaded exactly like that: she comes back into the memory. Nothing moves her out at
/// the join, since there is no other place where her save would ever be loaded and the memory played.
/// Only at the end of a session is she moved out for good, and only where nothing of the story can be lost that way
/// (see <see cref="CanLeave"/>). The memories that keep the respawn point outside (the big ones) need nothing: their
/// entrance stays open until the boss is beaten.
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

    /// <summary>
    /// The one memory in which the player is kept without the world's defeat flag. The game sets that flag only on the
    /// way back, and the room it returns to loads its boss scene only while it is not set (Bone_05, "Boss Additive
    /// Loader"): with it, the way back would run in a room that the game never has at that moment.
    /// </summary>
    private const string LateFlagMemory = "Memory_Silk_Heart_BellBeast";

    /// <summary>The flag of that memory, a field of the PlayerData.</summary>
    public const string LateFlag = "defeatedBellBeast";

    /// <summary>The world has the late flag set, and this player does not get it until the memory is over.</summary>
    private bool _flagHeld;

    /// <summary>The memory for which the save on entry was asked for.</summary>
    private string? _entrySaved;

    public void Forget() {
        _last = null;
        _flagHeld = false;
        _entrySaved = null;
    }

    /// <summary>Remember the respawn point of the player while it is not in a memory.</summary>
    public void Note(PlayerData pd) {
        if (global::GameManager.IsMemoryScene(pd.mapZone) || RespawnHelper.IsMemoryPlace(pd.respawnScene)) return;
        if (_last is { } last && last.Scene == pd.respawnScene && last.Marker == pd.respawnMarkerName &&
            last.Zone == pd.mapZone) return;

        _last = Of(pd);
    }

    /// <summary>
    /// Whether the game has to save now: the first moment the player plays in a memory that holds her respawn point.
    /// Only that save makes the server's character wake there; after a crash or a killed game it would otherwise be the
    /// one from before the memory, with a fought boss and nothing for it.
    /// </summary>
    /// <param name="pd">The player data.</param>
    /// <param name="scene">The scene the player is in.</param>
    /// <param name="playing">Whether the player has control, with no transition running.</param>
    public bool EntrySaveDue(PlayerData pd, string scene, bool playing) {
        if (scene != pd.respawnScene || !RespawnHelper.IsMemoryPlace(scene)) {
            _entrySaved = null;
            return false;
        }

        if (!playing || _entrySaved == scene) return false;

        _entrySaved = scene;
        return true;
    }

    private static bool InLateFlagMemory(PlayerData pd, string scene) =>
        pd.respawnScene == LateFlagMemory || scene == LateFlagMemory;

    /// <summary>
    /// The world's value of the late flag arrives. Returns whether it must not be written into the player data now:
    /// another player finished first, and this player's memory and way back must run as in the game.
    /// </summary>
    public bool ParkLateFlag(PlayerData pd, string scene, bool value) {
        if (!InLateFlagMemory(pd, scene)) return false;

        _flagHeld = value;
        return true;
    }

    /// <summary>
    /// Take the late flag out of the player data while its memory runs (it arrived before the player went in). Returns
    /// whether it was taken out.
    /// </summary>
    public bool HoldLateFlag(PlayerData pd, string scene) {
        if (!InLateFlagMemory(pd, scene) || !pd.defeatedBellBeast) return false;

        pd.defeatedBellBeast = false;
        _flagHeld = true;
        return true;
    }

    /// <summary>Give a held flag back once the memory is over. Returns whether it was written.</summary>
    public bool ReleaseLateFlag(PlayerData pd, string scene) {
        if (!_flagHeld || InLateFlagMemory(pd, scene)) return false;

        _flagHeld = false;
        pd.defeatedBellBeast = true;
        return true;
    }

    /// <summary>
    /// Whether the memory that holds the respawn point gives the reward of this defeat flag when it is played, so that
    /// the reward must not be given otherwise.
    /// </summary>
    public bool RewardWaitsAtHome(PlayerData pd, string flag) =>
        SilkHearts.OfMemory(pd.respawnScene) is { } heart && heart.Flag == flag && !CanLeave(pd, pd.respawnScene);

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
