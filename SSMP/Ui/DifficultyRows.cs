// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Ui.World;
using SSMP.Util;

namespace SSMP.Ui;

/// <summary>
/// The rows that choose the difficulty of a character: a preset, or single values, which make it "Custom". What the
/// rules of the world refuse is greyed. Used when a character is made and in the server settings menu.
/// </summary>
internal class DifficultyRows {
    public const string PresetKey = "preset";

    private record Setting(
        string Key, string Id, Action<DifficultyProfile, int> Step, Func<DifficultyProfile, string> Value,
        Func<DifficultyProfile, bool> Changed, Action<DifficultyProfile, DifficultyProfile> Copy
    );

    private static readonly string[] Presets = DifficultyProfile.PresetNames.ToArray();

    private static readonly Setting[] Settings = [
        new(
            "Damage taken", "damage_taken",
            (p, step) => p.SetDamageTaken(
                DifficultyProfile.Step(DifficultyProfile.DamageTakenSteps, p.DamageTakenMultiplier, step)),
            p => Percent(p.DamageTakenMultiplier), p => !IsOne(p.DamageTakenMultiplier),
            (from, to) => to.SetDamageTaken(from.DamageTakenMultiplier)
        ),
        new(
            "Max damage per hit", "max_hit",
            (p, step) => p.SetMaxDamagePerHit((int) DifficultyProfile.Step(
                DifficultyProfile.MaxDamagePerHitSteps, p.MaxDamagePerHit, step)),
            p => p.MaxDamagePerHit switch { 0 => Texts.Get("difficulty.no_limit"), 1 => Texts.Get("difficulty.one_mask"), var masks => Texts.Get("difficulty.masks", ("masks", masks)) },
            p => p.MaxDamagePerHit != 0, (from, to) => to.SetMaxDamagePerHit(from.MaxDamagePerHit)
        ),
        new(
            "Damage dealt", "damage_dealt",
            (p, step) => p.SetDamageDealt(
                DifficultyProfile.Step(DifficultyProfile.DamageDealtSteps, p.DamageDealtMultiplier, step)),
            p => Percent(p.DamageDealtMultiplier), p => !IsOne(p.DamageDealtMultiplier),
            (from, to) => to.SetDamageDealt(from.DamageDealtMultiplier)
        ),
        new(
            "Hazard protection", "hazard_protection",
            (p, _) => p.SetHazardProtection(!p.HazardProtection),
            p => Texts.Get(p.HazardProtection ? "buttons.on" : "buttons.off"), p => p.HazardProtection,
            (from, to) => to.SetHazardProtection(from.HazardProtection)
        ),
        new(
            "Invulnerability time", "invulnerability",
            (p, step) => p.SetInvulnerability(
                DifficultyProfile.Step(DifficultyProfile.InvulnerabilitySteps, p.InvulnerabilityMultiplier, step)),
            p => Percent(p.InvulnerabilityMultiplier), p => !IsOne(p.InvulnerabilityMultiplier),
            (from, to) => to.SetInvulnerability(from.InvulnerabilityMultiplier)
        )
    ];

    /// <summary>The rules of the world, null in a Standard world.</summary>
    private readonly WorldRules? _rules;

    /// <summary>What is chosen right now.</summary>
    public DifficultyProfile Profile { get; private set; }

    public DifficultyRows(DifficultyProfile? start, WorldRules? rules) {
        Profile = start?.Clone() ?? new DifficultyProfile();
        Profile.Sanitize();
        _rules = rules;
    }

    /// <summary>Why the world does not allow what is chosen, or null.</summary>
    public string? Refusal => _rules == null ? null : RuleCatalog.Refuses(_rules, Profile);

    /// <summary>The name of a preset as the menus show it.</summary>
    public static string Name(DifficultyProfile profile) => profile.Preset switch {
        "" => "",
        "normal" => Texts.Get("difficulty.presets.normal"),
        "easy" => Texts.Get("difficulty.presets.easy"),
        "assist" => Texts.Get("difficulty.presets.assist"),
        "story" => Texts.Get("difficulty.presets.story"),
        "custom" => Texts.Get("difficulty.presets.custom"),
        var other => char.ToUpperInvariant(other[0]) + other.Substring(1)
    };

    public List<PageRow> Rows(bool editable) {
        var rows = new List<PageRow> {
            new() {
                Key = PresetKey, Title = Texts.Get("difficulty.preset_row"), Right = Name(Profile), Arrows = editable, Enabled = editable,
                Marked = Profile.Preset != DifficultyProfile.NormalPresetName, Dim = Refusal != null
            }
        };
        rows.AddRange(Settings.Select(s => new PageRow {
            Key = s.Key, Title = Texts.Get($"difficulty.{s.Id}.name"), Right = s.Value(Profile), Arrows = editable, Enabled = editable,
            Marked = s.Changed(Profile), Dim = Refused(s)
        }));
        return rows;
    }

    /// <summary>Whether this value alone is already easier than the world allows.</summary>
    private bool Refused(Setting setting) {
        if (_rules == null) return false;

        var alone = new DifficultyProfile();
        setting.Copy(Profile, alone);
        return RuleCatalog.Refuses(_rules, alone) != null;
    }

    public string Help(string key) => key == PresetKey
        ? Texts.Get("difficulty.preset_help")
        : Settings.FirstOrDefault(s => s.Key == key) is { } setting ? Texts.Get($"difficulty.{setting.Id}.help") : "";

    public void Step(string key, int direction) {
        var profile = Profile.Clone();
        if (key == PresetKey) profile = StepPreset(profile, direction);
        else Settings.FirstOrDefault(s => s.Key == key)?.Step(profile, direction);
        Profile = profile;
    }

    private static DifficultyProfile StepPreset(DifficultyProfile profile, int direction) {
        var index = Array.IndexOf(Presets, profile.Preset);
        index = index < 0
            ? direction > 0 ? 0 : Presets.Length - 1
            : (index + direction + Presets.Length) % Presets.Length;
        return DifficultyProfile.TryCreateFromPreset(Presets[index], out var next) ? next : profile;
    }

    private static string Percent(float value) =>
        System.Math.Round(value * 100f).ToString(CultureInfo.InvariantCulture) + "%";

    private static bool IsOne(float value) => System.Math.Abs(value - 1f) < 0.0001f;
}
