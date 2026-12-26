// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using System.Text;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation;

/// <summary>
/// A clip of the hero that has no <see cref="AnimationClip"/> value goes over the network by its name and library, in
/// the effect info of <see cref="AnimationClip.Named"/>. Both games have the same build, so the others find it too.
/// </summary>
internal static class NamedClip {
    /// <summary>The effect info has a single byte for its length.</summary>
    private const int MaxLength = byte.MaxValue;

    private static readonly Dictionary<tk2dSpriteAnimationClip, string> Libraries = new();

    private static readonly Dictionary<(string Library, string Name),
        (tk2dSpriteAnimation Library, tk2dSpriteAnimationClip Clip)> Found = new();

    private static bool _listed;

    /// <returns>The effect info, or null if the name does not fit.</returns>
    public static byte[]? Encode(tk2dSpriteAnimationClip clip) {
        var name = Encoding.UTF8.GetBytes(clip.name);
        if (name.Length is 0 or > MaxLength) return null;

        // Clips of cutscene libraries are not on the figure of a player, and names such as "Kneel" are not unique
        var full = Encoding.UTF8.GetBytes(clip.name + "\n" + LibraryOf(clip));
        return full.Length <= MaxLength ? full : name;
    }

    public static bool TryDecode(byte[]? info, out string name, out string library) {
        name = library = "";
        if (info is not { Length: > 0 }) return false;

        var parts = Encoding.UTF8.GetString(info).Split('\n');
        name = parts[0];
        library = parts.Length > 1 ? parts[1] : "";
        return name.Length > 0;
    }

    /// <summary>The clip of a library by their names, if that library is loaded here.</summary>
    public static tk2dSpriteAnimationClip? Find(string library, string name) {
        if (library.Length == 0) return null;

        // Looking through everything that is loaded takes a moment, a pose may come many times. A library that was
        // unloaded with its scene leaves clips without pictures
        if (Found.TryGetValue((library, name), out var known) && known.Library) return known.Clip;

        var source = Resources.FindObjectsOfTypeAll<tk2dSpriteAnimation>()
                              .FirstOrDefault(l => l.name == library && l.clips != null && l.clips.Any(IsIt));
        if (!source) return null;

        var clip = source!.clips.First(IsIt);
        Found[(library, name)] = (source, clip);
        return clip;

        bool IsIt(tk2dSpriteAnimationClip? c) => c != null && c.name == name && c.frames is { Length: > 0 };
    }

    /// <summary>
    /// Log once which clips of the hero's own libraries go by name, to see what there is without playing it all.
    /// </summary>
    public static void LogUnlisted(tk2dSpriteAnimator hero, System.Func<string, bool> isListed) {
        if (_listed || !hero.Library) return;
        _listed = true;

        var libraries = HeroController.instance.configs
                                      .Select(group => group.Config.heroAnimOverrideLib)
                                      .Prepend(hero.Library)
                                      .Where(library => library)
                                      .Distinct();
        foreach (var library in libraries) {
            var names = library.clips.Where(c => c != null && c.name.Length > 0 && !isListed(c.name))
                               .Select(c => c.name)
                               .ToArray();
            TestEventLog.Log("hero_clips_by_name", ("library", library.name), ("count", names.Length),
                ("clips", string.Join("|", names)));
        }
    }

    private static string LibraryOf(tk2dSpriteAnimationClip clip) {
        if (Libraries.TryGetValue(clip, out var cached)) return cached;

        var library = Resources.FindObjectsOfTypeAll<tk2dSpriteAnimation>()
                               .FirstOrDefault(l => l.clips != null && l.clips.Contains(clip));
        return Libraries[clip] = library ? library!.name : "";
    }
}
