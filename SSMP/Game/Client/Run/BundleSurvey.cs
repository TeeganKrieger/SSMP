// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using SSMP.Util;
using UnityEngine;
using UnityEngine.Profiling;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// <c>/debug bundles</c>, for finding the game's art: which of the loaded bundles hold assets by these names, and what
/// loading one of them from its file costs. Only ever run by hand; it writes to the log and to a text file beside it.
/// </summary>
internal static class BundleSurvey {
    public const string Usage = "/debug bundles [name, name...] | /debug bundles load <bundle file> [asset name]";

    private const int BundlesPerFrame = 4;
    private const long FrameMilliseconds = 5;

    private static readonly string[] BuiltIn = [
        "Crest Get Anim", "Crest Get Cln", "Beast_Slash", "Boss Death FinalHit", "Silk_death_hornet_slashes",
        "Silk_thread_snap", "white_solid", "soul_orb", "web_particle", "wispy_silk_particle", "hornet_jump_ss",
        "hornet_sword_5", "boss_final_hit", "hornet_crest_claim_loop"
    ];

    private static bool _busy;

    public static void Run(string[] arguments, Action<string> reply) {
        if (_busy) {
            reply("Still busy with the last one.");
            return;
        }

        var loading = arguments.Length > 0 && arguments[0] == "load";
        if (loading && arguments.Length < 2) {
            reply(Usage);
            return;
        }

        _busy = true;
        var routine = loading
            ? Load(arguments[1], string.Join(" ", arguments.Skip(2)), reply)
            : Survey(string.Join(" ", arguments).Split(',').Select(n => n.Trim()).Where(n => n.Length > 0), reply);
        MonoBehaviourUtil.Instance.StartCoroutine(Whole(routine, reply));
    }

    private static IEnumerator Whole(IEnumerator routine, Action<string> reply) {
        yield return Guarded(routine, reply);
        _busy = false;
    }

    /// <summary>A step that fails ends it, instead of leaving it busy for good.</summary>
    private static IEnumerator Guarded(IEnumerator routine, Action<string> reply) {
        while (true) {
            object current;
            try {
                if (!routine.MoveNext()) break;
                current = routine.Current;
            } catch (Exception e) {
                Logger.Error($"Looking at the bundles failed:\n{e}");
                reply($"Failed: {e.Message}");
                break;
            }

            // Inner steps are run here too, so that theirs are caught
            if (current is IEnumerator inner) {
                var run = Guarded(inner, reply);
                while (run.MoveNext()) yield return run.Current;
            } else {
                yield return current;
            }
        }
    }

    private static string FilePath(string name) => Path.Combine(BepInEx.Paths.BepInExRootPath, name);

    private static IEnumerator Survey(IEnumerable<string> more, Action<string> reply) {
        var wanted = BuiltIn.Concat(more).ToList();
        reply("Looking through the loaded bundles...");
        Dictionary<string, BundleCatalog.Entry> entries = null!;
        yield return BundleCatalog.Read(read => entries = read);

        var text = new StringBuilder();
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clock = Stopwatch.StartNew();
        var inFrame = 0;
        var bundles = AssetBundle.GetAllLoadedAssetBundles().ToList();
        var matched = 0;
        foreach (var bundle in bundles) {
            if (inFrame >= BundlesPerFrame || clock.ElapsedMilliseconds >= FrameMilliseconds) {
                yield return null;
                clock.Restart();
                inFrame = 0;
            }

            inFrame++;
            // It may be gone since the list was made
            if (bundle == null) continue;

            var scene = bundle.isStreamedSceneAssetBundle;
            var paths = scene ? bundle.GetAllScenePaths() : bundle.GetAllAssetNames();
            var entry = BundleCatalog.Of(entries, bundle.name);
            var depends = entry == null ? [] : entry.Depends.ToList();
            var hits = paths.Where(p => wanted.Any(w => p.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0))
                            .ToList();

            text.Append("bundle ").Append(bundle.name).Append(" file=").Append(entry?.File ?? "?")
                .Append(" scene=").Append(scene).Append(" size=").Append(entry?.Size ?? -1)
                .Append(" assets=").Append(paths.Length).Append(" depends=").AppendLine(string.Join(",", depends));
            foreach (var path in paths) text.Append(hits.Contains(path) ? "  * " : "    ").AppendLine(path);

            if (hits.Count == 0) continue;

            matched++;
            foreach (var name in wanted.Where(w => hits.Any(p => p.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0))) {
                found.Add(name);
            }

            TestEventLog.Log(
                "bundle_survey", ("bundle", bundle.name), ("file", entry?.File), ("scene", scene),
                ("size", entry?.Size), ("assets", hits), ("depends", depends)
            );
        }

        var missing = wanted.Where(w => !found.Contains(w)).ToList();
        text.Insert(0, $"loaded bundles: {bundles.Count}, with a match: {matched}\n" +
                       $"not among their asset names: {string.Join(", ", missing)}\n\n");
        var file = FilePath("ssmp-bundles.txt");
        File.WriteAllText(file, text.ToString());
        TestEventLog.Log(
            "bundle_survey_done", ("loaded", bundles.Count), ("matched", matched), ("missing", missing), ("file", file)
        );
        reply($"{matched} of {bundles.Count} bundles match; written to {file}");
    }

    private static IEnumerator Load(string name, string asset, Action<string> reply) {
        Dictionary<string, BundleCatalog.Entry> entries = null!;
        yield return BundleCatalog.Read(read => entries = read);

        var key = BundleCatalog.FileOf(name);
        var matches = entries.Values.Where(e => e.File.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        var entry = entries.TryGetValue(key, out var exact) ? exact : matches.Count == 1 ? matches[0] : null;
        if (entry == null) {
            reply($"{matches.Count} bundles of the catalogue match \"{name}\".");
            yield break;
        }

        var bundle = AssetBundle.GetAllLoadedAssetBundles()
                                .FirstOrDefault(b => BundleCatalog.Of(entries, b.name) == entry);
        var already = bundle != null;
        var heap = Profiler.GetTotalAllocatedMemoryLong();
        var working = Process.GetCurrentProcess().WorkingSet64;
        var clock = Stopwatch.StartNew();
        var longest = 0f;
        if (!already) {
            var request = AssetBundle.LoadFromFileAsync(entry.Path);
            while (!request.isDone) {
                yield return null;
                longest = Mathf.Max(longest, Time.unscaledDeltaTime);
            }

            bundle = request.assetBundle;
        }

        if (bundle == null) {
            reply($"Could not load {entry.Path}.");
            yield break;
        }

        var loaded = new List<string>();
        try {
            if (asset.Length > 0 && !bundle.isStreamedSceneAssetBundle) {
                var paths = bundle.GetAllAssetNames()
                                  .Where(p => p.IndexOf(asset, StringComparison.OrdinalIgnoreCase) >= 0).Take(8);
                foreach (var path in paths) {
                    var request = bundle.LoadAssetAsync<Object>(path);
                    while (!request.isDone) {
                        yield return null;
                        longest = Mathf.Max(longest, Time.unscaledDeltaTime);
                    }

                    loaded.Add($"{path}: {Describe(request.asset)}");
                }
            }

            // The frame after, in which what was begun is finished
            yield return null;
            longest = Mathf.Max(longest, Time.unscaledDeltaTime);
            TestEventLog.Log(
                "bundle_load", ("file", entry.File), ("already_loaded", already),
                ("scene", bundle.isStreamedSceneAssetBundle), ("size", entry.Size),
                ("seconds", clock.Elapsed.TotalSeconds), ("longest_frame_ms", System.Math.Round(longest * 1000f, 1)),
                ("heap_added", Profiler.GetTotalAllocatedMemoryLong() - heap),
                ("process_added", Process.GetCurrentProcess().WorkingSet64 - working), ("assets", loaded)
            );
            File.AppendAllText(
                FilePath("ssmp-bundles.txt"),
                $"\nload {entry.File} already={already} seconds={clock.Elapsed.TotalSeconds:F2} " +
                $"longestFrameMs={longest * 1000f:F1}\n  {string.Join("\n  ", loaded)}\n"
            );
            reply(
                $"{(already ? "Was loaded" : "Loaded")} in {clock.Elapsed.TotalSeconds:F2} s, longest frame " +
                $"{longest * 1000f:F0} ms. {string.Join("; ", loaded)}"
            );
        } finally {
            // Only what was loaded here: the game's own stay
            if (!already && bundle != null) bundle.Unload(true);
        }
    }

    /// <summary>What an asset is, and whether the pictures that it draws with came with it.</summary>
    private static string Describe(Object? asset) {
        if (asset == null) return "not loaded";

        var materials = new List<Material?>();
        switch (asset) {
            case GameObject made:
                foreach (var renderer in made.GetComponentsInChildren<Renderer>(true)) {
                    materials.AddRange(renderer.sharedMaterials);
                }

                foreach (var animator in made.GetComponentsInChildren<tk2dSpriteAnimator>(true)) {
                    materials.AddRange(Materials(animator.Library));
                }

                break;
            case tk2dSpriteAnimation library:
                materials.AddRange(Materials(library));
                break;
            case tk2dSpriteCollectionData collection:
                materials.AddRange(collection.materials);
                break;
            case Sprite sprite:
                return $"Sprite, texture {(sprite.texture != null ? "there" : "missing")}";
            case RuntimeAnimatorController controller:
                return $"controller, clips {string.Join(",", controller.animationClips.Select(c => c.name))}";
        }

        var whole = materials.Count(m => m != null && m.mainTexture != null);
        return materials.Count == 0
            ? asset.GetType().Name
            : $"{asset.GetType().Name}, materials with a texture {whole} of {materials.Count}";
    }

    private static IEnumerable<Material?> Materials(tk2dSpriteAnimation? library) =>
        library == null
            ? []
            : library.clips.SelectMany(c => c.frames).Select(f => f.spriteCollection).Distinct()
                     .SelectMany(c => c == null ? new Material?[] { null } : c.materials.Cast<Material?>());
}
