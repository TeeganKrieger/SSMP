// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// run.sh edited.json: what an edited texts.json changes and what is wrong in it, by key. It is read with the
// loader of the mod, so what is refused here is refused in the game.
using System.Text.RegularExpressions;
using SSMP.Logging;
using SSMP.Util;

internal static class Owner {
    public static int Report(string path) {
        var folder = Directory.CreateTempSubdirectory("texts").FullName;
        var builtIn = Texts.Reload(folder).ToDictionary(e => e.Key, e => e.Value);
        File.Copy(path, Path.Combine(folder, Texts.FileName));
        Logger.Lines.Clear();
        var effective = Texts.Reload(folder);
        Directory.Delete(folder, true);

        var unknown = new List<string>();
        var missing = new List<string>();
        var other = new List<string>();
        foreach (var line in Logger.Lines) {
            var refused = Regex.Match(line, "^Texts: \"(.*?)\"( \\(line \\d+\\))? of the own texts.json is not used: (.*)$");
            if (!refused.Success) {
                Console.WriteLine("THE FILE CANNOT BE READ, none of it counts:\n  " + line);
                return 1;
            }

            var (key, at, why) = (refused.Groups[1].Value, refused.Groups[2].Value, refused.Groups[3].Value);
            if (why == "there is no such text") unknown.Add(key + at);
            else if (why.StartsWith("it lacks")) missing.Add($"{key}{at}: {why}, needed as in \"{builtIn[key]}\"");
            else other.Add($"{key}{at}: {why}");
        }

        var changed = effective.Where(e => builtIn[e.Key] != e.Value)
            .Select(e => $"{e.Key}: \"{builtIn[e.Key]}\" -> \"{e.Value}\"").ToList();
        var tooLong = effective.Where(e => builtIn[e.Key] != e.Value)
            .Select(e => Limits.Over(e.Key, e.Value, builtIn[e.Key])).OfType<string>().ToList();

        Section("changed", changed);
        Section("unknown key (ignored)", unknown);
        Section("missing placeholder (built-in text is used)", missing);
        Section("not used for another reason (built-in text is used)", other);
        Section("WARNING too long", tooLong);
        return unknown.Count + missing.Count + other.Count == 0 ? 0 : 1;
    }

    private static void Section(string title, List<string> lines) {
        Console.WriteLine($"{title}: {lines.Count}");
        foreach (var line in lines) Console.WriteLine("  " + line);
    }
}

// The length limits of docs/texts.md
internal static class Limits {
    public static string? Over(string key, string text, string builtIn) {
        var parts = key.Split('.');
        var setting = key.StartsWith("server_settings.settings.") || parts[0] is "own_settings" or "difficulty";
        var rule = key.StartsWith("world_rules.rules.") || key.StartsWith("world_rules.presets.");
        int? limit = null;
        if (setting || rule) {
            if (parts[^1] == "name") limit = rule ? 43 : 30;
            else if (parts[^1] == "help") limit = 140;
            else if (parts.Contains("choices")) limit = 28;
        }

        // Screens of the mod's own that cut a line off with dots
        if (limit == null && parts[0] is "worlds" or "characters" or "new_world" or "import" or "dates") {
            limit = System.Math.Max(builtIn.Length + 6, builtIn.Length * 5 / 4);
        }

        return text.Length > limit ? $"{key}: {text.Length} characters, limit {limit}: \"{text}\"" : null;
    }
}
