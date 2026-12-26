// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SSMP.Logging;
using SSMP.Util;

namespace SSMP.Game.World;

/// <summary>Which of several copies of the same world one is.</summary>
internal enum CopyAge {
    /// <summary>There is no other copy on this computer.</summary>
    Only,
    Newest,
    Older
}

/// <summary>A world in the list of a <see cref="WorldStore"/>.</summary>
/// <param name="PlayedHere">When it was last played on this computer, by the clock of this computer.</param>
internal record WorldEntry(
    string Folder, WorldMeta Meta, IReadOnlyList<WorldCharacter> Characters, bool FromBackup, DateTime PlayedHere,
    CopyAge Age = CopyAge.Only
);

/// <summary>
/// The multiplayer worlds on this computer, one folder each: <c>save.json</c>, the version before it
/// (<c>save.json.prev</c>) and <c>backups</c>. A save is written to a temporary file that then takes the place of the old
/// one, so a crash leaves a complete file at any moment. Knows nothing of the game: the standalone server uses it too.
/// </summary>
internal class WorldStore {
    private const string FileName = "save.json";
    private const string ComputerFile = "computer.id";
    private const string PreviousName = "save.json.prev";
    private const string TempName = "save.json.tmp";
    private const string LockName = "in-use.lock";
    private const string PlayedName = "played-here.txt";
    private const string LineName = "line.txt";
    private const string BackupFolder = "backups";
    private const string TrashFolder = "deleted";
    private const int RecentBackups = 5;
    private const int DailyBackups = 14;
    private const string StampFormat = "yyyyMMdd-HHmmss-fff";

    /// <summary>Time between two of the recent backups: a save every few seconds must not push out all older ones.</summary>
    private static readonly TimeSpan RecentInterval = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerSettings Json = new() {
        Formatting = Formatting.None,
        DateTimeZoneHandling = DateTimeZoneHandling.Utc,
        // Text in a character's save that looks like a date must come back letter by letter
        DateParseHandling = DateParseHandling.None,
        Culture = CultureInfo.InvariantCulture
    };

    private readonly string _root;
    private readonly string _computer;
    private readonly object _lock = new();

    /// <summary>Worlds whose current file cannot be read: it must not take the place of a good one.</summary>
    private readonly HashSet<string> _broken = [];

    /// <param name="root">The folder that holds the worlds.</param>
    /// <param name="computer">An ID of this installation that says nothing about its owner (it is in every copy).</param>
    public WorldStore(string root, string computer) {
        _root = root;
        _computer = computer;
        Directory.CreateDirectory(root);
    }

    /// <summary>
    /// The ID of this installation for a <see cref="WorldStore"/>: random, kept in a file in the folder of the worlds.
    /// </summary>
    public static string ComputerId(string root) {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, ComputerFile);
        if (File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } known) return known;

        var id = Guid.NewGuid().ToString("N");
        File.WriteAllText(path, id);
        return id;
    }

    public static string Serialize(WorldSave save) => JsonConvert.SerializeObject(save, Json);

    /// <summary>Null if it is no world or one of a newer version of the mod.</summary>
    public static WorldSave? Deserialize(string json) {
        var save = JsonConvert.DeserializeObject<WorldSave>(json, Json);
        if (save == null || save.Meta.WorldId.Length == 0) return null;
        if (save.Meta.FormatVersion <= WorldSave.CurrentFormat) return save;

        Logger.Error($"World '{save.Meta.Name}' has format {save.Meta.FormatVersion}, this version knows {WorldSave.CurrentFormat}");
        return null;
    }

    /// <summary>
    /// All worlds, the one played last on this computer first; of several copies of a world the newest is the first.
    /// Broken ones are left out and logged, never deleted.
    /// </summary>
    public List<WorldEntry> List() {
        lock (_lock) {
            return MarkCopies(Directory.GetDirectories(_root)
                .Select(Path.GetFileName)
                .Where(folder => folder != TrashFolder)
                .Select(folder => (folder, save: Load(folder!, out var fromBackup), fromBackup))
                .Where(e => e.save != null)
                .Select(e => new WorldEntry(
                    e.folder!, e.save!.Meta, e.save.Characters.Values.ToList(), e.fromBackup,
                    PlayedHere(e.folder!) ?? e.save.Meta.LastPlayed
                )));
        }
    }

    /// <summary>
    /// Sort worlds and find the newest copy of each: the one played last on this computer, but never one of which another
    /// copy has everything and more.
    /// </summary>
    private static List<WorldEntry> MarkCopies(IEnumerable<WorldEntry> worlds) => worlds
        .GroupBy(e => e.Meta.WorldId)
        .SelectMany(world => {
            var copies = world.OrderByDescending(e => e.PlayedHere).ToList();
            if (copies.Count == 1) return copies.Select(e => (entry: e, order: e.PlayedHere));

            var newest = copies.First(e => !copies.Any(o => o.Meta.Includes(e.Meta) && !e.Meta.Includes(o.Meta)));
            return copies.Select(e => e == newest
                ? (entry: e with { Age = CopyAge.Newest }, order: copies[0].PlayedHere)
                : (entry: e with { Age = CopyAge.Older }, order: e.PlayedHere));
        })
        .OrderByDescending(e => e.order).ThenBy(e => e.entry.Age)
        .Select(e => e.entry)
        .ToList();

    /// <summary>
    /// When a world was last played on this computer. <see cref="WorldMeta.LastPlayed"/> of a copy comes from the clock
    /// of the computer that served it, so it is noted here. Without a note, as in older versions, the file tells.
    /// </summary>
    private DateTime? PlayedHere(string folder) {
        try {
            var note = PathOf(folder, PlayedName);
            if (File.Exists(note) && DateTime.TryParse(
                    File.ReadAllText(note), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var played
                )) return played;

            var path = PathOf(folder, FileName);
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Logger.Warn($"Could not read when world '{folder}' was played: {e.Message}");
            return null;
        }
    }

    private void NotePlayed(string folder, DateTime when) {
        try {
            File.WriteAllText(PathOf(folder, PlayedName), when.ToString("O", CultureInfo.InvariantCulture));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // The world itself is saved
            Logger.Warn($"Could not note when world '{folder}' was played: {e.Message}");
        }
    }

    /// <summary>Folders that hold a world none of whose files can be read by this version.</summary>
    public List<string> Unreadable() {
        lock (_lock) {
            return Directory.GetDirectories(_root)
                .Select(Path.GetFileName)
                .Where(folder => folder != TrashFolder && Load(folder!, out _) == null)
                .Select(folder => folder!)
                .ToList();
        }
    }

    /// <summary>Keep the recap of a finished match in the folder of its world.</summary>
    public void SaveRecap(string folder, HuntRecap recap) {
        lock (_lock) {
            var recaps = PathOf(folder, "recaps");
            Directory.CreateDirectory(recaps);
            File.WriteAllText(
                Path.Combine(recaps, $"match-{recap.Match}.json"),
                JsonConvert.SerializeObject(recap, Formatting.Indented)
            );
        }
    }

    /// <summary>Create a world and its folder.</summary>
    public string Create(WorldSave save) {
        lock (_lock) {
            var folder = FreeFolder(save.Meta.Name);
            Directory.CreateDirectory(Path.Combine(_root, folder));
            Write(folder, save);
            return folder;
        }
    }

    /// <summary>
    /// Load a world. If its file is broken or missing, the newest version that can be read takes its place in memory;
    /// the broken file is kept beside it.
    /// </summary>
    public WorldSave? Load(string folder, out bool fromBackup) {
        fromBackup = false;
        lock (_lock) {
            var path = PathOf(folder, FileName);
            if (TryRead(path) is { } save) {
                _broken.Remove(folder);
                return save;
            }

            if (File.Exists(path) && _broken.Add(folder)) {
                var broken = PathOf(folder, $"save.broken-{DateTime.UtcNow.ToString(StampFormat)}.json");
                File.Copy(path, broken, true);
                TestEventLog.Log("world_file_broken", ("folder", folder), ("kept", Path.GetFileName(broken)));
            }

            foreach (var other in new[] { PathOf(folder, PreviousName) }.Concat(Backups(folder))) {
                if (TryRead(other) is not { } older) continue;

                fromBackup = true;
                TestEventLog.Log(
                    "world_loaded_from_backup",
                    ("folder", folder), ("file", Path.GetFileName(other)), ("counter", older.Meta.SaveCounter)
                );
                return older;
            }

            return null;
        }
    }

    /// <summary>
    /// Write a world that was played here. Only with progress (see <see cref="SaveProgress"/>) its counter goes up, which
    /// makes it newer than the copies that others have.
    /// </summary>
    /// <param name="folder">The folder of the world.</param>
    /// <param name="save">The world.</param>
    /// <param name="progress">Whether it has progress.</param>
    /// <param name="mark">Gives the parts that changed the version of this save. Without it all have changed.</param>
    public void Save(string folder, WorldSave save, bool progress = true, Action<SaveVersion>? mark = null) {
        lock (_lock) {
            if (progress) {
                var line = LineOf(folder, save.Meta);
                save.Meta.Hosts[line] = ++save.Meta.SaveCounter;
                // Before the world: after a crash in between it is a new line, never the same number twice
                File.WriteAllLines(PathOf(folder, LineName), [folder, line, save.Meta.SaveCounter.ToString()]);

                var version = new SaveVersion { Host = line, Counter = save.Meta.SaveCounter };
                if (mark != null) {
                    mark(version);
                } else {
                    save.Meta.WorldVersion = version;
                    foreach (var character in save.Characters.Values) character.Version = version;
                }
            }

            save.Meta.LastPlayed = DateTime.UtcNow;
            Write(folder, save);
            NotePlayed(folder, save.Meta.LastPlayed);
        }
    }

    /// <summary>
    /// The name under which the saves of this folder are counted in <see cref="WorldMeta.Hosts"/>. Every save of a line
    /// has everything of those before it. So it is a new one if the folder was copied, or if the world in it is not the
    /// one that was saved last (an older version was put back).
    /// </summary>
    private string LineOf(string folder, WorldMeta meta) {
        var path = PathOf(folder, LineName);
        if (File.Exists(path) && File.ReadAllLines(path) is [var name, var line, var last, ..] && name == folder &&
            long.TryParse(last, out var counter) && meta.Hosts.TryGetValue(line, out var known) && known == counter) {
            return line;
        }

        return $"{_computer}.{Guid.NewGuid().ToString("N").Substring(0, 8)}";
    }

    /// <summary>
    /// Take a world for a server until the result is disposed. The lock is a file held open, so it also counts for other
    /// games and servers on this computer and is gone when the process is.
    /// </summary>
    /// <exception cref="IOException">Another game or server has it.</exception>
    public IDisposable Hold(string folder) {
        try {
            return OpenLock(folder);
        } catch (IOException e) {
            throw new IOException("This world is already open in another game or server on this computer", e);
        }
    }

    /// <summary>Whether a server on this computer has the world open.</summary>
    public bool IsHeld(string folder) {
        if (!File.Exists(PathOf(folder, LockName))) return false;

        try {
            OpenLock(folder).Dispose();
            return false;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return true;
        }
    }

    private FileStream OpenLock(string folder) => new(
        PathOf(folder, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
        FileOptions.DeleteOnClose
    );

    public bool Rename(string folder, string name) {
        lock (_lock) {
            if (IsHeld(folder)) return false;
            if (Load(folder, out _) is not { } save) return false;

            // The time of the file is about to change
            if (PlayedHere(folder) is { } played) NotePlayed(folder, played);
            save.Meta.Name = name;
            Write(folder, save);
            return true;
        }
    }

    /// <summary>Delete a world: it goes to the folder of deleted ones, from where it can be brought back by hand.</summary>
    public bool Delete(string folder) {
        lock (_lock) {
            var path = PathOf(folder, "");
            if (!Directory.Exists(path) || IsHeld(folder)) return false;

            var trash = Path.Combine(_root, TrashFolder);
            Directory.CreateDirectory(trash);
            Directory.Move(path, Path.Combine(trash, $"{DateTime.UtcNow.ToString(StampFormat)}-{folder}"));
            return true;
        }
    }

    /// <summary>
    /// Whether this copy was last saved by a server on this computer (or never by any), not received from another one.
    /// </summary>
    public bool HostedHere(WorldMeta meta) =>
        meta.Hosts.Count == 0 ||
        meta.Hosts.Any(h => h.Value >= meta.SaveCounter && (h.Key == _computer || h.Key.StartsWith(_computer + ".")));

    /// <summary>The newest copy of a world on this computer.</summary>
    public WorldEntry? Find(string worldId) =>
        List().Where(e => e.Meta.WorldId == worldId).OrderByDescending(e => e.Meta.SaveCounter).FirstOrDefault();

    /// <summary>
    /// Keep the copy of a world that a server sent. An own copy with anything the server's does not have stays (it is
    /// newer, or was played on elsewhere): the server's gets a folder of its own, which its next copies go to.
    /// </summary>
    /// <param name="save">The world as the server has it.</param>
    /// <param name="folder">The folder used so far in this session, or null for the first copy.</param>
    /// <returns>
    /// The folder it was written to. Null if the server runs on this computer with this very folder: the original is here
    /// already, and a copy that comes late must not go over it.
    /// </returns>
    public string? StoreMirror(WorldSave save, string? folder) {
        lock (_lock) {
            if (folder != null && IsHeld(folder)) return null;

            if (folder == null) {
                var known = List().Where(e => e.Meta.WorldId == save.Meta.WorldId).ToList();
                if (known.Any(e => IsHeld(e.Folder))) return null;

                folder = known.Where(e => save.Meta.Includes(e.Meta))
                    .OrderByDescending(e => e.Meta.SaveCounter).FirstOrDefault()?.Folder;
                if (folder == null && known.Count > 0) {
                    TestEventLog.Log(
                        "world_newer_copy_kept",
                        ("world", save.Meta.WorldId), ("own", known.Max(e => e.Meta.SaveCounter)),
                        ("server", save.Meta.SaveCounter)
                    );
                }
            }

            if (folder == null) folder = Create(save);
            else Write(folder, save);
            NotePlayed(folder, DateTime.UtcNow);
            return folder;
        }
    }

    /// <summary>
    /// The newest copy on this computer if it has something the server's copy does not have. An older one that has does
    /// not count: the player has gone on without it.
    /// </summary>
    public WorldEntry? NewerThan(WorldMeta server) => List().FirstOrDefault(e =>
        e.Meta.WorldId == server.WorldId && e.Age != CopyAge.Older && !server.Includes(e.Meta));

    private void Write(string folder, WorldSave save) {
        var path = PathOf(folder, FileName);
        var temp = PathOf(folder, TempName);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream)) {
            writer.Write(Serialize(save));
            writer.Flush();
            // On the disk before it replaces the old one: a power cut must not leave an empty file
            stream.Flush(true);
        }

        if (!File.Exists(path)) {
            File.Move(temp, path);
        } else if (_broken.Contains(folder)) {
            // Kept beside it already. The version before and the backups stay as they are
            File.Replace(temp, path, null);
        } else {
            BackUp(folder, path);
            File.Replace(temp, path, PathOf(folder, PreviousName));
        }

        _broken.Remove(folder);

        TestEventLog.Log(
            "world_saved",
            ("folder", folder), ("world", save.Meta.WorldId), ("counter", save.Meta.SaveCounter),
            ("characters", save.Characters.Count), ("bytes", new FileInfo(path).Length)
        );
    }

    /// <summary>Keep the current file of a world among its backups, however new the last one is.</summary>
    public void BackUp(string folder) {
        lock (_lock) BackUp(folder, PathOf(folder, FileName), true);
    }

    private void BackUp(string folder, string path, bool always = false) {
        try {
            var now = DateTime.UtcNow;
            var backups = Backups(folder);
            if (!always && backups.Count > 0 && StampOf(backups[0]) is { } last && now - last < RecentInterval) return;

            Directory.CreateDirectory(PathOf(folder, BackupFolder));
            File.Copy(path, PathOf(folder, Path.Combine(BackupFolder, now.ToString(StampFormat) + ".json")), true);

            backups = Backups(folder);
            var keep = new HashSet<string>(backups.Take(RecentBackups));
            // The last one of each day
            foreach (var day in backups.GroupBy(b => StampOf(b)?.Date).Take(DailyBackups)) keep.Add(day.First());
            foreach (var old in backups.Where(b => !keep.Contains(b))) File.Delete(old);
        } catch (IOException e) {
            Logger.Error($"Could not back up world '{folder}': {e.Message}");
        }
    }

    /// <summary>The backups of a world, newest first.</summary>
    private List<string> Backups(string folder) {
        var path = PathOf(folder, BackupFolder);
        return Directory.Exists(path)
            ? Directory.GetFiles(path, "*.json").Where(f => StampOf(f) != null)
                .OrderByDescending(f => f, StringComparer.Ordinal).ToList()
            : [];
    }

    private static DateTime? StampOf(string backup) => DateTime.TryParseExact(
        Path.GetFileNameWithoutExtension(backup), StampFormat, CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var stamp
    ) ? stamp : null;

    private static WorldSave? TryRead(string path) {
        if (!File.Exists(path)) return null;

        try {
            return Deserialize(File.ReadAllText(path));
        } catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) {
            Logger.Error($"Could not read world file '{path}': {e.Message}");
            return null;
        }
    }

    private string FreeFolder(string name) {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) || c == '.' || c > 127 ? '_' : c).ToArray()).Trim();
        if (clean.Length > 40) clean = clean.Substring(0, 40).Trim();
        if (clean.Length == 0 || clean == TrashFolder) clean = "world";

        var folder = clean;
        for (var i = 2; Directory.Exists(Path.Combine(_root, folder)); i++) folder = $"{clean} ({i})";
        return folder;
    }

    private string PathOf(string folder, string file) {
        // Names can come from a config file or a command
        if (folder.Length == 0 || folder != Path.GetFileName(folder) || folder is "." or "..") {
            throw new ArgumentException($"'{folder}' is no world folder", nameof(folder));
        }

        return Path.Combine(_root, folder, file);
    }
}
