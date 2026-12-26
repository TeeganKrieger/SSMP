// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;

namespace SSMP.Game.Server.World;

/// <summary>How an administration of worlds or characters went.</summary>
internal enum AdminResult {
    Ok,
    /// <summary>The server plays no world.</summary>
    NoWorld,
    NotFound,
    /// <summary>Several have this name.</summary>
    Ambiguous,
    /// <summary>Somebody plays this character, or a server has this world open.</summary>
    InUse,
    BadName,
    NameTaken,
    /// <summary>Changed, but not written to disk (yet).</summary>
    NotSaved,
    /// <summary>The gamemode or the rules of the world do not allow it.</summary>
    NotAllowed,
    Failed
}

/// <summary>
/// Rename and delete the worlds of a server and the characters of the open one, by name. Knows nothing of the console
/// or a settings file, so that another front end (a web page) can use it as it is.
/// </summary>
internal class WorldAdmin(ServerWorldManager worlds) {
    public List<CharacterInfo>? Characters() => worlds.Characters();

    /// <summary>Null if the server plays no world.</summary>
    public List<WorldEntry>? Worlds() => worlds.Store?.List();

    /// <summary>Rename (or with a null name delete) a character of the open world.</summary>
    /// <param name="which">Its name, or the start of its ID (at least 4 signs).</param>
    /// <param name="newName">The new name, or null to delete.</param>
    /// <param name="by">Who asked for it, for the log.</param>
    public AdminResult EditCharacter(string which, string? newName, string by) {
        var result = FindCharacter(which, out var found);
        return result == AdminResult.Ok ? EditCharacterById(found!.Id, newName, by) : result;
    }

    /// <summary>A character of the open world by its name, or the start of its ID (at least 4 signs).</summary>
    public AdminResult FindCharacter(string which, out CharacterInfo? character) {
        character = null;
        if (worlds.Characters() is not { } characters) return AdminResult.NoWorld;

        var found = characters.Where(c => Same(c.Name, which)).ToList();
        if (found.Count == 0 && which.Length >= 4) {
            found = characters.Where(c => c.Id.StartsWith(which, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (found.Count != 1) return found.Count == 0 ? AdminResult.NotFound : AdminResult.Ambiguous;

        character = found[0];
        return AdminResult.Ok;
    }

    /// <summary>The same by ID only: a name that reads like another one's ID cannot get in the way.</summary>
    public AdminResult EditCharacterById(string id, string? newName, string by) {
        if (worlds.Characters() is not { } characters) return AdminResult.NoWorld;

        // Two of the same name could not be told apart here
        if (newName != null && characters.Any(c => c.Id != id && Same(c.Name, newName.Trim()))) {
            return AdminResult.NameTaken;
        }

        return worlds.EditCharacter(id, newName, by);
    }

    /// <summary>Change the difficulty of a character, also of one that somebody plays. Only in a Standard world.</summary>
    /// <param name="id">The ID of the character.</param>
    /// <param name="profile">The new difficulty.</param>
    /// <param name="by">Who asked for it, for the log of the character.</param>
    public AdminResult SetDifficulty(string id, Settings.DifficultyProfile profile, string by) =>
        worlds.SetDifficulty(id, profile, by);

    /// <summary>
    /// Rename (or with a null name delete) a world that no server has open. A deleted world is only moved to the folder
    /// of deleted ones.
    /// </summary>
    /// <param name="which">Its folder or name.</param>
    /// <param name="newName">The new name, or null to delete.</param>
    /// <param name="by">Who asked for it, for the log.</param>
    public AdminResult EditWorld(string which, string? newName, string by) {
        if (worlds.Store is not { } store) return AdminResult.NoWorld;

        var all = store.List();
        var found = all.Where(w => Same(w.Folder, which)).ToList();
        if (found.Count == 0) found = all.Where(w => Same(w.Meta.Name, which)).ToList();
        if (found.Count != 1) return found.Count == 0 ? AdminResult.NotFound : AdminResult.Ambiguous;

        var folder = found[0].Folder;
        if (Same(folder, worlds.Folder) || store.IsHeld(folder)) return AdminResult.InUse;

        var name = newName?.Trim();
        if (name != null) {
            if (name.Length is 0 or > ServerWorldManager.MaxNameLength || name.Any(char.IsControl)) {
                return AdminResult.BadName;
            }

            // The server is told a world by its name
            if (all.Any(w => w.Folder != folder && (Same(w.Meta.Name, name) || Same(w.Folder, name)))) {
                return AdminResult.NameTaken;
            }
        }

        AdminResult result;
        try {
            result = (name == null ? store.Delete(folder) : store.Rename(folder, name))
                ? AdminResult.Ok
                : AdminResult.Failed;
        } catch (Exception e) {
            Logging.Logger.Error($"Could not change the world '{folder}': {e.Message}");
            result = AdminResult.Failed;
        }

        Util.TestEventLog.Log(
            "world_edited", ("player", by), ("folder", folder), ("delete", name == null), ("result", result.ToString())
        );
        return result;
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
