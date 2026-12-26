// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.IO;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Game.World;

namespace SSMP.Game.Server.World;

/// <summary>A new world as the config of a server names it, without a menu.</summary>
internal static class NewWorldOptions {
    /// <param name="name">The name of the world.</param>
    /// <param name="gamemode">"standard" (or empty) or "steelsoul".</param>
    /// <param name="preset">The ID of a preset of the rules, empty for the first one.</param>
    /// <param name="rules">Single rules by their ID, which go over those of the preset.</param>
    /// <param name="settings">The server settings the world starts with.</param>
    /// <exception cref="InvalidDataException">Something is unknown. Rules cannot be corrected later.</exception>
    public static WorldSave Create(
        string name, string? gamemode, string? preset, IReadOnlyDictionary<string, string>? rules,
        ServerSettings settings
    ) {
        var mode = (gamemode ?? "").Replace(" ", "").Replace("-", "").Replace("_", "").ToLowerInvariant() switch {
            "" or "standard" => Gamemode.Standard,
            "steelsoul" => Gamemode.SteelSoul,
            _ => throw new InvalidDataException($"Unknown gamemode '{gamemode}': standard or steelsoul")
        };
        var presets = RuleCatalog.Presets(mode);
        WorldRules? values = null;
        if (!string.IsNullOrWhiteSpace(preset)) {
            var found = presets.FirstOrDefault(p => p.Id.Equals(preset!.Trim(), System.StringComparison.OrdinalIgnoreCase));
            values = found?.Create() ?? throw new InvalidDataException(
                presets.Count == 0
                    ? "A Standard world has no rules, so no preset"
                    : $"Unknown preset '{preset}': {string.Join(", ", presets.Select(p => p.Id))}"
            );
        }

        foreach (var (id, value) in rules ?? new Dictionary<string, string>()) {
            if (RuleCatalog.Find(id) is not { } rule || rule.Gamemode != mode) {
                throw new InvalidDataException($"This gamemode has no rule '{id}'");
            }

            values ??= presets[0].Create();
            if (rule.Write(values, value) is { } error) throw new InvalidDataException($"Rule '{id}': {error}");
        }

        if (mode != Gamemode.Standard) values ??= presets[0].Create();
        return WorldSave.Create(name, mode, values, settings);
    }
}
