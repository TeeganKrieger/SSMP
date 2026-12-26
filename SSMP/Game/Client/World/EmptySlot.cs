// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.IO;
using System.Linq;

namespace SSMP.Game.Client.World;

/// <summary>Where a single-player slot lies on disk.</summary>
/// <param name="Path">The slot's own file, directly in the single-player folder.</param>
/// <param name="BackupFolder">Where the game keeps the slot's saves of older versions.</param>
/// <param name="RestoreFolder">The folder of the slot's restore points.</param>
internal record SlotPlaces(string Path, string BackupFolder, string RestoreFolder);

/// <summary>
/// The only code that writes a single-player save, and it can only make a new one: a slot of which anything at all is
/// left on disk is never written. When in doubt a slot counts as used. Knows nothing of the game.
/// </summary>
internal static class EmptySlot {
    /// <summary>The first file or folder found that belongs to the slot, or null if there is none.</summary>
    /// <exception cref="IOException">The folder cannot be read, so nothing is known about the slot.</exception>
    /// <exception cref="UnauthorizedAccessException">The same.</exception>
    public static string? FindFile(SlotPlaces places) {
        var folder = Path.GetDirectoryName(Path.GetFullPath(places.Path))!;
        // "user2": also "user2.dat.bak1", "user2_1.0.dat" and copies made by hand, but not "user20.dat"
        var stem = Path.GetFileNameWithoutExtension(places.Path);
        var found = Belonging(folder, stem);
        if (found == null && Directory.Exists(places.BackupFolder)) found = Belonging(places.BackupFolder, stem);
        if (found != null) return found;

        // Listed and not asked for: a missing right to read must not look like a missing folder
        var restore = Path.GetFullPath(places.RestoreFolder);
        var parent = Path.GetDirectoryName(restore)!;
        if (!Directory.Exists(parent)) return null;

        var name = Path.GetFileName(restore);
        return Directory.GetFileSystemEntries(parent)
            .Where(e => Path.GetFileName(e).Equals(name, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(e => !Directory.Exists(e) || Directory.GetFileSystemEntries(e).Length > 0);
    }

    private static string? Belonging(string folder, string stem) =>
        Directory.GetFileSystemEntries(folder).FirstOrDefault(entry => {
            var name = Path.GetFileName(entry);
            return name.StartsWith(stem, StringComparison.OrdinalIgnoreCase) &&
                   (name.Length == stem.Length || !char.IsDigit(name[stem.Length]));
        });

    /// <summary>
    /// Write a new save into an empty slot. The file is complete before it gets its name, which fails if there is one
    /// already. After an error nothing is left behind.
    /// </summary>
    /// <param name="places">The slot.</param>
    /// <param name="bytes">The save.</param>
    /// <param name="create">Creates the temporary file; only tests give another one.</param>
    /// <exception cref="SlotUsedException">Something of the slot is there. Nothing was changed.</exception>
    public static void Write(SlotPlaces places, byte[] bytes, Func<string, Stream>? create = null) {
        if (bytes.Length == 0) throw new InvalidOperationException("Nothing to write");

        Check(places);
        var path = Path.GetFullPath(places.Path);
        // Not named like a slot: left over after a crash, it is no save and does not block the slot
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $"ssmp-import-{Guid.NewGuid():N}.tmp");
        try {
            using (var stream = create != null ? create(temp) : Create(temp)) stream.Write(bytes, 0, bytes.Length);

            if (new FileInfo(temp).Length != bytes.Length) throw new IOException("The save was not written completely");

            // Again, as late as possible. The move itself never replaces a file either
            Check(places);
            File.Move(temp, path);
        } finally {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static Stream Create(string path) => new FileStream(
        path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough
    );

    private static void Check(SlotPlaces places) {
        if (FindFile(places) is { } found) throw new SlotUsedException(found);
    }
}

/// <summary>The slot is not empty.</summary>
internal class SlotUsedException(string found) : Exception($"The slot is not empty: '{found}'");
