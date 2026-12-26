// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SSMP.Game.World;

namespace SSMP.Game.Client.World;

/// <summary>A save of a character that the server has not confirmed yet.</summary>
internal class PendingSave {
    /// <summary>The version of the character that the save was made from, see CharacterUpload.BasedOn.</summary>
    public long SavedAt { get; set; }

    public string Save { get; set; } = "";
    public CharacterSummary Summary { get; set; } = new();
}

/// <summary>
/// What a player keeps beside the server: the last save of each character until the server has it, and the character
/// they used last in each world. Knows nothing of the game.
/// </summary>
internal class CharacterCache {
    private const string LastUsedFile = "last-characters.json";

    private readonly string _folder;

    public CharacterCache(string folder) => _folder = folder;

    public void Write(string worldId, string characterId, PendingSave pending) {
        Directory.CreateDirectory(_folder);
        Replace(PathOf(worldId, characterId), JsonConvert.SerializeObject(pending));
    }

    public PendingSave? Read(string worldId, string characterId) {
        var path = PathOf(worldId, characterId);
        if (!File.Exists(path)) return null;

        try {
            var pending = JsonConvert.DeserializeObject<PendingSave>(File.ReadAllText(path));
            return pending is { Save.Length: > 0 } ? pending : null;
        } catch (Exception e) when (e is JsonException or IOException) {
            Logging.Logger.Warn($"Could not read the cached save '{path}': {e.Message}");
            return null;
        }
    }

    /// <summary>The server has it.</summary>
    public void Delete(string worldId, string characterId) => File.Delete(PathOf(worldId, characterId));

    /// <summary>The server did not take it: it is kept beside, for a look by hand.</summary>
    public void SetAside(string worldId, string characterId) {
        var path = PathOf(worldId, characterId);
        if (!File.Exists(path)) return;

        File.Copy(path, $"{path}.refused-{DateTime.UtcNow:yyyyMMdd-HHmmss}", true);
        File.Delete(path);
    }

    public string? LastUsed(string worldId) => ReadLastUsed().TryGetValue(worldId, out var id) ? id : null;

    public void SetLastUsed(string worldId, string characterId) {
        var all = ReadLastUsed();
        all[worldId] = characterId;
        Directory.CreateDirectory(_folder);
        Replace(Path.Combine(_folder, LastUsedFile), JsonConvert.SerializeObject(all));
    }

    private Dictionary<string, string> ReadLastUsed() {
        var path = Path.Combine(_folder, LastUsedFile);
        try {
            return File.Exists(path)
                ? JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(path)) ?? new()
                : new();
        } catch (Exception e) when (e is JsonException or IOException) {
            return new();
        }
    }

    private static void Replace(string path, string content) {
        var temp = path + ".tmp";
        File.WriteAllText(temp, content);
        if (File.Exists(path)) File.Replace(temp, path, null);
        else File.Move(temp, path);
    }

    /// <summary>The IDs come from a server: only letters and digits of them get into a file name.</summary>
    public string PathOf(string worldId, string characterId) =>
        Path.Combine(_folder, $"{Clean(worldId)}-{Clean(characterId)}.json");

    public static string Clean(string id) => new(id.Where(char.IsLetterOrDigit).Take(64).ToArray());
}
