// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using SSMP.Logging;

namespace SSMP.Api.Addon;

/// <summary>
/// Keeps out add-ons that were made for the original mod. They expect its enemies, saves and messages, which are
/// different here.
/// </summary>
internal static class AddonCheck {
    /// <summary>The plugin ID of the original mod, which its add-ons depend on.</summary>
    public const string OriginalId = "ssmp";

    private static readonly Regex MissingDependency =
        new(@"^Could not load \[(?<plugin>.+?)\] because it has missing dependencies: (?<missing>.+)$");

    private static readonly List<string> RefusedNames = [];

    /// <summary>The names of the add-ons that were refused, each once.</summary>
    public static IReadOnlyList<string> Refused => RefusedNames;

    /// <summary>Whether the add-on was made for this version of the API. If not, it is remembered as refused.</summary>
    /// <param name="addon">The add-on.</param>
    /// <param name="getName">Gives its name; an add-on for another API may fail even at that.</param>
    public static bool Fits(Addon addon, Func<string> getName) {
        string name;
        uint? version = null;
        try {
            name = getName();
            version = addon.ApiVersion;
        } catch (Exception e) {
            Logger.Warn($"Could not ask an add-on for its name and API version:\n{e}");
            name = addon.GetType().Assembly.GetName().Name;
        }

        if (version == Addon.CurrentApiVersion) return true;

        Logger.Warn($"Add-on {name} is not used: it was made for API version {version?.ToString() ?? "unknown"}, " +
                    $"this is version {Addon.CurrentApiVersion}. Add-ons for the original SSMP do not work here");
        Remember(name);
        return false;
    }

    /// <summary>
    /// Note the add-ons that BepInEx itself did not load, as the original mod that they need is not there.
    /// </summary>
    /// <param name="errors">What BepInEx reported about the dependencies of plugins.</param>
    public static void NoteNotLoaded(IEnumerable<string> errors) {
        foreach (var error in errors) {
            var match = MissingDependency.Match(error);
            if (!match.Success) continue;

            foreach (var missing in match.Groups["missing"].Value.Split(',')) {
                // "ssmp" or "ssmp (v0.3.1 or newer)"
                if (missing.Trim().Split(' ')[0] == OriginalId) Remember(match.Groups["plugin"].Value);
            }
        }
    }

    private static void Remember(string name) {
        if (!RefusedNames.Contains(name)) RefusedNames.Add(name);
    }
}
