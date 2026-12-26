// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using SSMP.Game.Settings;

namespace SSMP.Game.World;

/// <summary>What kind of game a world is. Chosen when it is created, never changed (docs/design/gamemodes-and-settings.md).</summary>
internal enum Gamemode : byte { Standard = 0, SteelSoul = 1, Manhunt = 2 }

/// <summary>Whether a server setting can be changed in a world.</summary>
internal enum SettingLock : byte {
    /// <summary>At any time, by admins.</summary>
    Open,
    /// <summary>Chosen when the world is created.</summary>
    Locked,
    /// <summary>The gamemode decides it, there is no choice.</summary>
    Fixed
}

/// <summary>
/// The rules of a world beyond the server settings. Every value is stored, not only the changed ones, so that a new
/// default changes no existing world. Only the rules of the world's gamemode have a meaning.
/// </summary>
internal class WorldRules {
    public const int NoLimit = -1;

    /// <summary>A revived player never has fewer maximum masks than this. Not a rule.</summary>
    public const int LeastMasks = 3;

    [JsonProperty("silkBase")]
    public int SilkBase { get; set; } = 30;

    [JsonProperty("silkPerDeath")]
    public int SilkPerDeath { get; set; } = 30;

    [JsonProperty("silkSpilledPerHit")]
    public int SilkSpilledPerHit { get; set; } = 3;

    [JsonProperty("silkSpilledByRest")]
    public int SilkSpilledByRest { get; set; } = 50;

    [JsonProperty("carrierCanBind")]
    public bool CarrierCanBind { get; set; }

    [JsonProperty("silkOnlyInArea")]
    public bool SilkOnlyInArea { get; set; }

    /// <summary>How often a character can be revived, or <see cref="NoLimit"/>.</summary>
    [JsonProperty("revivals")]
    public int Revivals { get; set; } = 2;

    [JsonProperty("masksLost")]
    public int MasksLost { get; set; } = 1;

    [JsonProperty("bindPenalty")]
    public bool BindPenalty { get; set; } = true;

    /// <summary>Whether the downed get up when the boss is beaten, instead of leaving their cocoon.</summary>
    [JsonProperty("getUpAfterBoss")]
    public bool GetUpAfterBoss { get; set; }

    /// <summary>The easiest difficulty a character may have: an index of <see cref="RuleCatalog.Difficulties"/>.</summary>
    [JsonProperty("easiestDifficulty")]
    public int EasiestDifficulty { get; set; }

    /// <summary>The silk that brings back somebody who has died this often (1 for the first death).</summary>
    public int SilkNeeded(int deaths) => System.Math.Max(1, SilkBase + SilkPerDeath * System.Math.Max(0, deaths - 1));

    /// <summary>Whether somebody who was revived this often can be revived once more.</summary>
    public bool CanBeRevived(int revivals) => Revivals == NoLimit || revivals < Revivals;

    public WorldRules Clone() => (WorldRules) MemberwiseClone();
}

/// <summary>One rule, described for people as <see cref="SettingInfo"/> does for settings.</summary>
internal sealed record RuleInfo(
    string Id, Gamemode Gamemode, string Group, string Name, string Help, int Min, int Max, int Step,
    IReadOnlyList<string>? Choices
) {
    private PropertyInfo Property { get; } = typeof(WorldRules).GetProperty(Id) ?? throw new ArgumentException($"No rule '{Id}'");

    public bool IsSwitch => Property.PropertyType == typeof(bool);

    /// <summary>true/false or a number.</summary>
    public string Read(WorldRules rules) => Property.GetValue(rules) is bool on
        ? on ? "true" : "false"
        : ((int) Property.GetValue(rules)!).ToString(CultureInfo.InvariantCulture);

    /// <summary>The value as the menus show it.</summary>
    public string Describe(WorldRules rules) => Property.GetValue(rules) switch {
        bool on => on ? "On" : "Off",
        int index when Choices != null => index >= 0 && index < Choices.Count ? Choices[index] : "?",
        WorldRules.NoLimit => "No limit",
        var value => value!.ToString()!
    };

    /// <summary>Set a value from text. Nothing changes if it does not fit.</summary>
    /// <returns>Null, or a sentence on what is allowed.</returns>
    public string? Write(WorldRules rules, string? text) {
        if (IsSwitch) {
            if (!bool.TryParse(text?.Trim(), out var on)) return "Must be true or false";
            Property.SetValue(rules, on);
            return null;
        }

        if (!int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ||
            number < Min || number > Max) return $"Must be a whole number from {Min} to {Max}";

        Property.SetValue(rules, number);
        return null;
    }
}

/// <summary>A named set of rules.</summary>
internal sealed record RulePreset(string Id, string Name, string Help, Func<WorldRules> Create);

/// <summary>All rules, presets and locks. The menus, the web page and the server share it.</summary>
internal static class RuleCatalog {
    public const string CustomPreset = "custom";

    private const string Reviving = "Reviving";
    private const string Cost = "What a revival costs";
    private const string Fights = "Fights and difficulty";

    /// <summary>From the easiest to the hardest, as the names of the difficulty presets.</summary>
    public static readonly IReadOnlyList<string> Difficulties = ["any", "assist", "easy", "normal"];

    public static readonly IReadOnlyList<RuleInfo> All = [
        Number(nameof(WorldRules.SilkBase), Reviving, "Silk for a revival",
            "Silk that somebody has to put into a cocoon after a player's first death. One needle hit gives one.", 0, 500, 5),
        Number(nameof(WorldRules.SilkPerDeath), Reviving, "More silk per further death",
            "Added for every time that player has died before.", 0, 500, 5),
        Number(nameof(WorldRules.SilkSpilledPerHit), Reviving, "Silk lost when hit",
            "What the cocoon loses when the one who carries it is hit.", 0, 50, 1),
        Number(nameof(WorldRules.SilkSpilledByRest), Reviving, "Silk lost by resting (%)",
            "What a cocoon that is not full loses when its carrier rests at a bench.", 0, 100, 10),
        Switch(nameof(WorldRules.CarrierCanBind), Reviving, "Carrier can heal",
            "Whether you can use Bind while you carry a cocoon that is not full yet."),
        Switch(nameof(WorldRules.SilkOnlyInArea), Reviving, "Only silk from the same area",
            "Only hits in the area where the player died fill the cocoon."),

        Number(nameof(WorldRules.Revivals), Cost, "Revivals per player",
            "After that, a death is final. 0 is the original Steel Soul.", WorldRules.NoLimit, 20, 1),
        Number(nameof(WorldRules.MasksLost), Cost, "Masks lost per revival",
            $"Lost for good. Nobody ever drops below {WorldRules.LeastMasks} masks.", 0, 5, 1),
        Switch(nameof(WorldRules.BindPenalty), Cost, "Weaker healing from the second revival",
            "Bind heals one mask less for a player who was revived twice or more."),

        Switch(nameof(WorldRules.GetUpAfterBoss), Fights, "Get up after a won boss fight",
            "On: whoever went down gets up with 1 health when the boss is beaten. Off: it was a death, and they have to be revived."),
        new(nameof(WorldRules.EasiestDifficulty), Gamemode.SteelSoul, Fights, "Easiest difficulty allowed",
            "Characters cannot be created with an easier difficulty than this.", 0, 3, 1, ["Any", "Assist", "Easy", "Normal"])
    ];

    private static readonly RulePreset[] SteelSoulPresets = [
        new("standard", "Standard", "Two revivals per player. Each one costs a mask for good.", () => new WorldRules()),
        new("forgiving", "Forgiving", "Any number of revivals, and a beaten boss gets everyone back up.", () => new WorldRules {
            SilkBase = 20, SilkPerDeath = 10, SilkSpilledPerHit = 1, SilkSpilledByRest = 0, CarrierCanBind = true,
            Revivals = WorldRules.NoLimit, BindPenalty = false, GetUpAfterBoss = true
        }),
        new("brutal", "Brutal", "One revival per player, for a lot of silk. No easy difficulties.", () => new WorldRules {
            SilkBase = 45, SilkPerDeath = 45, SilkSpilledPerHit = 6, SilkSpilledByRest = 100, Revivals = 1,
            EasiestDifficulty = 3
        }),
        new("original", "Original", "One death and you are out, as in the original game.", () => new WorldRules { Revivals = 0 })
    ];

    /// <summary>The first one is the default. None for a gamemode without rules.</summary>
    public static IReadOnlyList<RulePreset> Presets(Gamemode mode) => mode == Gamemode.SteelSoul ? SteelSoulPresets : [];

    public static IEnumerable<RuleInfo> Of(Gamemode mode) => All.Where(r => r.Gamemode == mode);

    public static RuleInfo? Find(string id) => All.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The preset with exactly these rules, or <see cref="CustomPreset"/>.</summary>
    public static string PresetOf(Gamemode mode, WorldRules rules) =>
        Presets(mode).FirstOrDefault(p => {
            var values = p.Create();
            return Of(mode).All(r => r.Read(values) == r.Read(rules));
        })?.Id ?? CustomPreset;

    /// <summary>Rules from a file or another player: whatever is out of range gets the default.</summary>
    public static void Sanitize(WorldRules rules) {
        var defaults = new WorldRules();
        foreach (var rule in All) {
            if (rule.Write(rules, rule.Read(rules)) != null) rule.Write(rules, rule.Read(defaults));
        }
    }

    /// <summary>Whether a difficulty is allowed: null, or why not.</summary>
    public static string? Refuses(WorldRules rules, DifficultyProfile profile) {
        if (rules.EasiestDifficulty <= 0 || rules.EasiestDifficulty >= Difficulties.Count) return null;

        DifficultyProfile.TryCreateFromPreset(Difficulties[rules.EasiestDifficulty], out var limit);
        // By each value: a custom profile must not be easier in any way
        var easier = profile.DamageTakenMultiplier < limit.DamageTakenMultiplier - 0.0001f ||
                     limit.MaxDamagePerHit == 0 && profile.MaxDamagePerHit != 0 ||
                     limit.MaxDamagePerHit != 0 && profile.MaxDamagePerHit != 0 && profile.MaxDamagePerHit < limit.MaxDamagePerHit ||
                     profile.DamageDealtMultiplier > limit.DamageDealtMultiplier + 0.0001f ||
                     profile.HazardProtection && !limit.HazardProtection ||
                     profile.InvulnerabilityMultiplier > limit.InvulnerabilityMultiplier + 0.0001f;
        return easier ? $"This world does not allow anything easier than \"{Difficulties[rules.EasiestDifficulty]}\"." : null;
    }

    /// <summary>What stays open in Steel Soul. Everything else is locked, also a setting that is added later.</summary>
    private static readonly HashSet<string> OpenInSteelSoul = [
        nameof(ServerSettings.TeamsEnabled), nameof(ServerSettings.AlwaysShowMapIcons),
        nameof(ServerSettings.OnlyBroadcastMapIconWithCompass), nameof(ServerSettings.DisplayNames),
        nameof(ServerSettings.AllowSkins), nameof(ServerSettings.EnforceVersion)
    ];

    public static SettingLock LockOf(Gamemode mode, string settingId) => mode switch {
        Gamemode.SteelSoul when settingId == nameof(ServerSettings.BossDeathMode) => SettingLock.Fixed,
        Gamemode.SteelSoul when !OpenInSteelSoul.Contains(settingId) => SettingLock.Locked,
        _ => SettingLock.Open
    };

    /// <summary>Give the settings that the gamemode decides their value.</summary>
    public static void ApplyFixed(Gamemode mode, ServerSettings settings) {
        if (mode == Gamemode.SteelSoul) settings.BossDeathMode = (byte) BossDeathMode.Downed;
    }

    /// <summary>All settings by their ID, as a world stores them.</summary>
    public static Dictionary<string, string> Store(ServerSettings settings) =>
        SettingCatalog.All.ToDictionary(s => s.Id, s => s.Read(settings));

    /// <summary>The stored settings of a world. What it does not know, or no longer fits, keeps the value it has.</summary>
    public static void Restore(IReadOnlyDictionary<string, string> stored, Gamemode mode, ServerSettings into) {
        foreach (var setting in SettingCatalog.All) {
            if (stored.TryGetValue(setting.Id, out var value)) setting.Write(into, value);
        }

        ApplyFixed(mode, into);
    }

    private static RuleInfo Switch(string id, string group, string name, string help) =>
        new(id, Gamemode.SteelSoul, group, name, help, 0, 1, 1, null);

    private static RuleInfo Number(string id, string group, string name, string help, int min, int max, int step) =>
        new(id, Gamemode.SteelSoul, group, name, help, min, max, step, null);
}
