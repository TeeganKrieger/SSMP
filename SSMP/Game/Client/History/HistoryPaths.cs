using System;
using System.IO;
using SSMP.Game.Client.Save;
using SSMP.Game.History;
using SSMP.Util;

namespace SSMP.Game.Client.History;

/// <summary>
/// Where the history files of a save slot are: in SSMP's config folder, never among the game's save files.
/// </summary>
internal static class HistoryPaths {
    /// <summary>A save slot was cleared or gets a new game: its history belongs to nobody any more.</summary>
    public static event Action? SlotCleared;

    /// <summary>The player's own entries for a slot.</summary>
    public static string Personal(int slot) => Get("", slot);

    /// <summary>The shared history of the world hosted from a slot.</summary>
    public static string World(int slot) => Get("world-", slot);

    public static void Clear(int slot) {
        HistoryFile.Retire(Personal(slot));
        HistoryFile.Retire(World(slot));
        SlotCleared?.Invoke();
    }

    /// <summary>
    /// The multiplayer saves and the single-player saves have their own slots, and so have two games on one PC.
    /// </summary>
    private static string Get(string prefix, int slot) {
        var folder = MultiplayerSaveLocation.IsMultiplayerActive ? "" : "default-";
        var instance = InstanceSlot.Slot == 0 ? "" : $".instance{InstanceSlot.Slot}";
        return Path.Combine(FileUtil.GetConfigPath(), "history", $"{folder}{prefix}user{slot}{instance}.json");
    }
}
