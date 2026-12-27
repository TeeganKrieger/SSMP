// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The bundles that the game's own catalogue names, by their file names. It is read from the
/// catalogue in memory, a little each frame: asking the game for locations (<c>LoadResourceLocationsAsync</c>) has
/// frozen it.
/// </summary>
internal static class BundleCatalog {
    /// <summary>Milliseconds of a frame that the reading may take.</summary>
    private const long FrameMilliseconds = 3;

    private static Dictionary<string, IResourceLocation>? _entries;
    private static bool _reading;

    /// <summary>Give the entries by the file name of the bundle, reading them first if need be.</summary>
    public static IEnumerator Read(Action<Dictionary<string, IResourceLocation>> done) {
        while (_reading) yield return null;

        if (_entries == null) {
            _reading = true;
            var entries = new Dictionary<string, IResourceLocation>(StringComparer.OrdinalIgnoreCase);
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

    private static void Note(Dictionary<string, IResourceLocation> entries, IList<IResourceLocation> locations) {
        foreach (var location in locations) {
            if (location.Data is AssetBundleRequestOptions) {
                Bundle(entries, location);
                continue;
            }

            if (!location.HasDependencies) continue;

            // The first is the bundle that holds it, the others are what that one needs
            foreach (var dependency in location.Dependencies) {
                if (dependency.Data is AssetBundleRequestOptions) Bundle(entries, dependency);
            }
        }
    }

    private static void Bundle(Dictionary<string, IResourceLocation> entries, IResourceLocation location) {
        var file = FileOf(Addressables.ResourceManager.TransformInternalId(location));
        if (!entries.ContainsKey(file)) entries[file] = location;
    }
}
