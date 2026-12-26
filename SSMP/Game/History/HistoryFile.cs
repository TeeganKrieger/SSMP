// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.IO;
using Newtonsoft.Json;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.History;

/// <summary>
/// Reading and writing the mod's own history files. Nothing here throws: a missing or damaged file reads as nothing,
/// and a write that fails leaves the old file.
/// </summary>
internal static class HistoryFile {
    public static T? Read<T>(string path) where T : class {
        try {
            return File.Exists(path) ? JsonConvert.DeserializeObject<T>(File.ReadAllText(path)) : null;
        } catch (Exception e) {
            Logger.Warn($"Could not read history file \"{path}\": {e.Message}");
            TestEventLog.Log("history_file_damaged", ("path", path), ("error", e.GetType().Name));
            return null;
        }
    }

    /// <summary>Write beside the file and then swap, so that a crash never leaves half a file.</summary>
    public static void Write(string path, object content) {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(content));
            if (File.Exists(path)) {
                File.Replace(temp, path, null);
            } else {
                File.Move(temp, path);
            }
        } catch (Exception e) {
            Logger.Warn($"Could not write history file \"{path}\": {e.Message}");
            TestEventLog.Log("history_file_write_failed", ("path", path), ("error", e.GetType().Name));
        }
    }

    /// <summary>Put a file aside, for a save slot whose character is gone.</summary>
    public static void Retire(string path) {
        try {
            if (!File.Exists(path)) return;

            var old = path + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(path, old);
            TestEventLog.Log("history_file_retired", ("path", path));
        } catch (Exception e) {
            Logger.Warn($"Could not put history file \"{path}\" aside: {e.Message}");
        }
    }
}
