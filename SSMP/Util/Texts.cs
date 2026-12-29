// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// The texts that players read, from Resource/texts.json (see docs/texts.md). The file is inside the DLL; a texts.json
/// beside the DLL wins over it, entry by entry. What is wrong there is logged and the text of the DLL is used.
///
/// Ask for a text when it is shown, not in a field: then nothing runs before the texts are read.
/// </summary>
internal static class Texts {
    public const string FileName = "texts.json";
    private const string ResourceName = "SSMP.Resource.texts.json";

    private static readonly Regex Placeholder = new(@"\{([A-Za-z][A-Za-z0-9]*)\}", RegexOptions.Compiled);
    private static readonly object Lock = new();

    private static Dictionary<string, string>? _texts;

    /// <summary>"Ann", "Ann and Ben" or "Ann, Ben and Cat".</summary>
    public static string JoinNames(IReadOnlyList<string> names) => names.Count == 1
        ? names[0]
        : Get("lists.last", ("list", string.Join(", ", names.Take(names.Count - 1))), ("last", names[names.Count - 1]));

    /// <summary>
    /// The texts of one section by their keys, for a list that is looked up by the game's names. Made anew each time.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Table(string section, params string[] keys) =>
        keys.ToDictionary(key => key, key => Get($"{section}.{key}"));

    /// <summary>Every text whose key starts so, by key, for the web page that fills them in itself.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Section(string prefix) =>
        (_texts ?? Load()).Where(entry => entry.Key.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>The text of a key, with its placeholders filled in.</summary>
    /// <param name="key">The path of the entry in the file, with points.</param>
    /// <param name="values">What stands for each placeholder.</param>
    public static string Get(string key, params (string Name, object? Value)[] values) {
        var texts = _texts ?? Load();
        if (!texts.TryGetValue(key, out var text)) {
            // Cannot happen with a key of the code (see the offline check)
            Logger.Error($"Texts: there is no text with the key \"{key}\"");
            return key;
        }

        return values.Length == 0 ? text : Fill(text, values);
    }

    /// <summary>One pass, so that braces in a value stay as they are.</summary>
    private static string Fill(string text, (string Name, object? Value)[] values) =>
        Placeholder.Replace(text, match => {
            foreach (var (name, value) in values) {
                if (name == match.Groups[1].Value) return value?.ToString() ?? "";
            }

            return match.Value;
        });

    /// <summary>
    /// Read the texts anew. Called at the start, after the log is set up; a text that is asked for earlier reads them
    /// too.
    /// </summary>
    /// <param name="folder">Where to look for the own file, null for the folder of the DLL.</param>
    public static IReadOnlyDictionary<string, string> Reload(string? folder = null) {
        lock (Lock) {
            _texts = null;
            return Load(folder);
        }
    }

    private static Dictionary<string, string> Load(string? folder = null) {
        lock (Lock) {
            if (_texts != null) return _texts;

            var texts = Embedded();
            try {
                Override(texts, Path.Combine(folder ?? DefaultFolder(), FileName));
            } catch (Exception e) {
                Logger.Warn($"Texts: could not read the own {FileName}, the built-in texts are used: {e.Message}");
            }

            return _texts = texts;
        }
    }

    private static string DefaultFolder() {
        // Empty for a program in one file
        var location = typeof(Texts).Assembly.Location;
        return string.IsNullOrEmpty(location) ? AppContext.BaseDirectory : Path.GetDirectoryName(location)!;
    }

    private static Dictionary<string, string> Embedded() {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        try {
            using var stream = typeof(Texts).Assembly.GetManifestResourceStream(ResourceName)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            Flatten(JObject.Parse(reader.ReadToEnd()), "", (key, value) => {
                if (value.Type == JTokenType.String) texts[key] = (string) value!;
            });
        } catch (Exception e) {
            Logger.Error($"Texts: the built-in texts cannot be read:\n{e}");
        }

        return texts;
    }

    /// <summary>Put the entries of the own file over the built-in ones, those that fit.</summary>
    private static void Override(Dictionary<string, string> texts, string path) {
        if (!File.Exists(path)) return;

        JObject file;
        try {
            // Comments are allowed
            file = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
        } catch (JsonReaderException e) {
            Logger.Warn(
                $"Texts: {path} is not valid JSON at line {e.LineNumber}, column {e.LinePosition}; the built-in texts " +
                $"are used. {e.Message}"
            );
            return;
        }

        var taken = 0;
        var refused = 0;
        Flatten(file, "", (key, value) => {
            if (Refusal(texts, key, value) is { } reason) {
                refused++;
                var line = value is IJsonLineInfo info && info.HasLineInfo() ? $" (line {info.LineNumber})" : "";
                Logger.Warn($"Texts: \"{key}\"{line} of the own {FileName} is not used: {reason}");
                return;
            }

            texts[key] = (string) value!;
            taken++;
        });
        Logger.Info($"Texts: {taken} texts taken from {path}, {refused} not used");
    }

    private static string? Refusal(Dictionary<string, string> texts, string key, JToken value) {
        if (!texts.TryGetValue(key, out var original)) return "there is no such text";
        if (value.Type != JTokenType.String) return "it is not a text in quotes";

        var text = (string) value!;
        if (string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(original)) return "it is empty";

        var needed = Names(original);
        var given = Names(text);
        var missing = needed.Except(given).ToList();
        if (missing.Count > 0) return "it lacks " + string.Join(", ", missing.Select(n => "{" + n + "}"));

        var unknown = given.Except(needed).ToList();
        return unknown.Count > 0
            ? "there is nothing to fill in for " + string.Join(", ", unknown.Select(n => "{" + n + "}"))
            : null;
    }

    private static HashSet<string> Names(string text) =>
        new(Placeholder.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value));

    private static void Flatten(JObject node, string prefix, Action<string, JToken> entry) {
        foreach (var property in node.Properties()) {
            var key = prefix + property.Name;
            if (property.Value is JObject inner) Flatten(inner, key + ".", entry);
            else entry(key, property.Value);
        }
    }
}
