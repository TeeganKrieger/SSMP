// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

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

    /// <summary>
    /// The world and character of the session, or null: in a world every character has its own history, whatever slot
    /// the game plays it from.
    /// </summary>
    public static string? Character { get; set; }

    /// <summary>The player's own entries for a slot, in a world session for its character.</summary>
    public static string Personal(int slot) =>
        Character != null && MultiplayerSaveLocation.IsWorldCacheActive
            ? Path.Combine(FileUtil.GetConfigPath(), "history", $"character-{Character}.json")
            : Get("", slot);

    /// <summary>The shared history kept in the folder of a world.</summary>
    public static string WorldFolder(string folder) => Path.Combine(folder, "history.json");

    /// <summary>The shared history of the world hosted from a slot.</summary>
    public static string World(int slot) => Get("world-", slot);

    public static void Clear(int slot) {
        // The slot of world sessions is refilled with every character
        if (MultiplayerSaveLocation.IsWorldCacheActive) return;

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
