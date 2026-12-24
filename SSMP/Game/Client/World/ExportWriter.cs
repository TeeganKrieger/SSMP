using System;
using System.IO;

namespace SSMP.Game.Client.World;

/// <summary>
/// Writes an exported character over a single-player slot: the only code that writes to one. The slot that was there is
/// copied beside first, and the new file takes its place in one step. Knows nothing of the game.
/// </summary>
internal static class ExportWriter {
    /// <summary>The name part of the copy of an overwritten slot.</summary>
    public const string BackupMark = ".before-export-";

    /// <param name="defaultFolder">The single-player save folder.</param>
    /// <param name="slotPath">The slot file, directly in that folder or below a folder of it.</param>
    /// <param name="bytes">The new content of the slot.</param>
    /// <returns>The copy of the old slot, null if the slot was empty.</returns>
    /// <exception cref="InvalidOperationException">The path is not a slot of the single-player folder.</exception>
    public static string? Write(string defaultFolder, string slotPath, byte[] bytes) {
        var root = Path.GetFullPath(defaultFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var path = Path.GetFullPath(slotPath);
        if (bytes.Length == 0) throw new InvalidOperationException("Nothing to write");
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) {
            throw new InvalidOperationException($"'{path}' is not in the single-player folder");
        }

        // The multiplayer folders lie inside the single-player one and are never a target
        var relative = path.Substring(root.Length + 1).Replace(Path.DirectorySeparatorChar, '/');
        if (relative.StartsWith("ssmp/", StringComparison.OrdinalIgnoreCase)) {
            throw new InvalidOperationException($"'{path}' is a multiplayer file");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".export-tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None)) {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }

        if (!File.Exists(path)) {
            File.Move(temp, path);
            return null;
        }

        // Never over an earlier copy
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        var backup = path + BackupMark + stamp;
        for (var i = 2; File.Exists(backup); i++) backup = $"{path}{BackupMark}{stamp}-{i}";
        File.Copy(path, backup, false);
        File.Replace(temp, path, null);
        return backup;
    }
}
