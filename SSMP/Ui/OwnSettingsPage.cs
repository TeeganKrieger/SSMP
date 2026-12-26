// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Ui.World;

namespace SSMP.Ui;

/// <summary>
/// The page of the multiplayer menu for what is the player's own: the name and the difficulty. Of the difficulty a
/// preset is chosen or a single value changed, which makes it "Custom". Each change is saved at once.
/// </summary>
internal class OwnSettingsPage(Func<IMultiplayerSource> source, Action askName, Action back) {
    private const string NameKey = "name";
    private const string PresetKey = "preset";
    private const string Difficulty = "Difficulty";
    private const string DifficultyNote = "Only for you. The others choose their own.";

    private record Setting(
        string Name, string Help, Action<DifficultyProfile, int> Step, Func<DifficultyProfile, string> Value,
        Func<DifficultyProfile, bool> Changed
    );

    private static readonly string[] Presets = DifficultyProfile.PresetNames.ToArray();

    private static readonly Setting[] Settings = [
        new(
            "Damage taken", "How much damage each hit does to you.",
            (p, step) => p.SetDamageTaken(
                DifficultyProfile.Step(DifficultyProfile.DamageTakenSteps, p.DamageTakenMultiplier, step)),
            p => Percent(p.DamageTakenMultiplier), p => !IsOne(p.DamageTakenMultiplier)
        ),
        new(
            "Max damage per hit", "The most masks that one hit can take from you.",
            (p, step) => p.SetMaxDamagePerHit((int) DifficultyProfile.Step(
                DifficultyProfile.MaxDamagePerHitSteps, p.MaxDamagePerHit, step)),
            p => p.MaxDamagePerHit switch { 0 => "No limit", 1 => "1 mask", var masks => $"{masks} masks" },
            p => p.MaxDamagePerHit != 0
        ),
        new(
            "Damage dealt", "How much damage you do to enemies.",
            (p, step) => p.SetDamageDealt(
                DifficultyProfile.Step(DifficultyProfile.DamageDealtSteps, p.DamageDealtMultiplier, step)),
            p => Percent(p.DamageDealtMultiplier), p => !IsOne(p.DamageDealtMultiplier)
        ),
        new(
            "Hazard protection", "Spikes, thorns and the like put you back without damage.",
            (p, _) => p.SetHazardProtection(!p.HazardProtection),
            p => p.HazardProtection ? "On" : "Off", p => p.HazardProtection
        ),
        new(
            "Invulnerability time", "How long nothing can hit you after a hit.",
            (p, step) => p.SetInvulnerability(
                DifficultyProfile.Step(DifficultyProfile.InvulnerabilitySteps, p.InvulnerabilityMultiplier, step)),
            p => Percent(p.InvulnerabilityMultiplier), p => !IsOne(p.InvulnerabilityMultiplier)
        )
    ];

    public Page Build() {
        var profile = Current();
        var name = source().Name;
        var rows = new List<PageRow> {
            new() { Key = NameKey, Title = "Your name", Right = name.Length > 0 ? name : "Not set", Heading = "Name" },
            new() {
                Key = PresetKey, Title = "Preset", Right = Capitalize(profile.Preset), Arrows = true,
                Marked = profile.Preset != DifficultyProfile.NormalPresetName,
                Heading = Difficulty, HeadingNote = DifficultyNote
            }
        };
        rows.AddRange(Settings.Select(s => new PageRow {
            Key = s.Name, Title = s.Name, Right = s.Value(profile), Arrows = true, Marked = s.Changed(profile),
            Heading = Difficulty, HeadingNote = DifficultyNote
        }));

        return new Page {
            Title = "Multiplayer Settings",
            OneClick = true,
            Rows = rows,
            Help = row => row.Key switch {
                NameKey => "The others see this name.",
                PresetKey => "How hard the game is for you.",
                _ => Settings.FirstOrDefault(s => s.Name == row.Key)?.Help ?? ""
            },
            Adjust = (row, direction) => {
                if (row.Key != NameKey) Step(row.Key, direction);
            },
            Choose = row => {
                if (row.Key == NameKey) askName();
                else Step(row.Key, 1);
            },
            Back = back,
            Buttons = [
                new PageButton { Label = "Back" },
                new PageButton {
                    Label = "Reset Difficulty", Enabled = !profile.Equals(new DifficultyProfile()),
                    Press = () => source().Difficulty = new DifficultyProfile()
                }
            ]
        };
    }

    /// <summary>A copy of what is saved, to change.</summary>
    private DifficultyProfile Current() {
        var profile = source().Difficulty.Clone();
        profile.Sanitize();
        return profile;
    }

    // The menu draws the page again when something on it is different
    private void Step(string key, int direction) {
        var profile = Current();
        if (key == PresetKey) profile = StepPreset(profile, direction);
        else Settings.First(s => s.Name == key).Step(profile, direction);
        source().Difficulty = profile;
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

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value.Substring(1);
}
