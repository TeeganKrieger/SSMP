// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The bundles that the game's own catalogue names, with their files and what they depend on. It is read from the
/// catalogue in memory, a little each frame: asking the game for locations (<c>LoadResourceLocationsAsync</c>) has
/// frozen it.
/// </summary>
internal static class BundleCatalog {
    /// <summary>Milliseconds of a frame that the reading may take.</summary>
    private const long FrameMilliseconds = 3;

    public class Entry {
        public string File = "", Path = "", Name = "";
        public long Size;
        public IResourceLocation Location = null!;
        public readonly HashSet<string> Depends = [];
    }

    private static Dictionary<string, Entry>? _entries;
    private static bool _reading;

    /// <summary>Give the entries by the file name of the bundle, reading them first if need be.</summary>
    public static IEnumerator Read(Action<Dictionary<string, Entry>> done) {
        while (_reading) yield return null;

        if (_entries == null) {
            _reading = true;
            var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            var clock = Stopwatch.StartNew();
            var total = Stopwatch.StartNew();
            var frames = 0;
            var slice = 0L;
            try {
                foreach (var locator in Addressables.ResourceLocators.ToList()) {
                    foreach (var key in locator.Keys.ToList()) {
                        try {
                            if (locator.Locate(key, null, out var locations)) Note(entries, locations);
                        } catch (Exception e) {
                            Logger.Debug($"Could not look up \"{key}\" in the catalogue: {e.Message}");
                        }

                        if (clock.ElapsedMilliseconds < FrameMilliseconds) continue;

                        frames++;
                        slice = System.Math.Max(slice, clock.ElapsedMilliseconds);
                        yield return null;
                        clock.Restart();
                    }
                }
            } finally {
                _reading = false;
            }

            _entries = entries;
            Util.TestEventLog.Log(
                "bundle_catalog", ("bundles", entries.Count), ("frames", frames), ("seconds", total.Elapsed.TotalSeconds),
                ("longest_slice_ms", slice)
            );
        }

        done(_entries);
    }

    /// <summary>The file name of a bundle, without its ending: the same for a path, a name and a loaded bundle.</summary>
    public static string FileOf(string path) {
        var name = path.Substring(path.LastIndexOfAny(['/', '\\']) + 1);
        return name.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 7) : name;
    }

    private static void Note(Dictionary<string, Entry> entries, IList<IResourceLocation> locations) {
        foreach (var location in locations) {
            if (location.Data is AssetBundleRequestOptions) {
                Bundle(entries, location);
                continue;
            }

            if (!location.HasDependencies) continue;

            // The first is the bundle that holds it, the others are what that one needs
            Entry? holder = null;
            foreach (var dependency in location.Dependencies) {
                if (dependency.Data is not AssetBundleRequestOptions) continue;

                var entry = Bundle(entries, dependency);
                if (holder == null) holder = entry;
                else if (entry != holder) holder.Depends.Add(entry.File);
            }
        }
    }

    private static Entry Bundle(Dictionary<string, Entry> entries, IResourceLocation location) {
        var path = Addressables.ResourceManager.TransformInternalId(location);
        var file = FileOf(path);
        if (entries.TryGetValue(file, out var known)) return known;

        var options = (AssetBundleRequestOptions) location.Data;
        var entry = new Entry {
            File = file, Path = path, Name = options.BundleName, Location = location,
            Size = System.IO.File.Exists(path) ? new FileInfo(path).Length : options.BundleSize
        };
        entries[file] = entry;
        return entry;
    }

    /// <summary>The entry of a loaded bundle, whose name is that of its file or the catalogue's own for it.</summary>
    public static Entry? Of(Dictionary<string, Entry> entries, string bundleName) =>
        entries.TryGetValue(FileOf(bundleName), out var entry)
            ? entry
            : entries.Values.FirstOrDefault(e => e.Name == bundleName || bundleName.Contains(e.Name) && e.Name.Length > 0);
}
