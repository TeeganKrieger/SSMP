using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Ui.World;

namespace SSMP.Ui;

/// <summary>
/// The page of the multiplayer menu for the player's own difficulty. A preset is chosen or a single setting changed,
/// which makes it "Custom"; nothing counts before it is saved.
/// </summary>
internal class DifficultyPage(Func<IMultiplayerSource> source, Action back, Action<string> say) {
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

    private DifficultyProfile _profile = new();

    /// <summary>Begin with what is saved.</summary>
    public void Start() {
        _profile = source().Difficulty.Clone();
        _profile.Sanitize();
    }

    public Page Build() {
        var saved = source().Difficulty;
        var changed = !_profile.Equals(saved);
        var rows = new List<PageRow> {
            new() {
                Key = "preset", Title = "Preset", Right = Capitalize(_profile.Preset), Arrows = true,
                Marked = _profile.Preset != DifficultyProfile.NormalPresetName
            }
        };
        rows.AddRange(Settings.Select(s => new PageRow {
            Key = s.Name, Title = s.Name, Right = s.Value(_profile), Arrows = true, Marked = s.Changed(_profile)
        }));

        return new Page {
            Title = "Difficulty",
            OneClick = true,
            Rows = rows,
            Help = row => Settings.FirstOrDefault(s => s.Name == row.Key)?.Help ??
                          "Only for you. The other players choose their own.",
            Adjust = (row, direction) => Step(row.Key, direction),
            Choose = row => Step(row.Key, 1),
            Status = changed ? "Not saved yet." : "",
            Back = back,
            Buttons = [
                new PageButton { Label = "Back" },
                new PageButton { Label = "Reset", Press = () => _profile = new DifficultyProfile() },
                new PageButton { Label = "Save", Enabled = changed, Press = Save }
            ]
        };
    }

    // The menu draws the page again when something on it is different
    private void Step(string key, int direction) {
        if (key == "preset") StepPreset(direction);
        else Settings.First(s => s.Name == key).Step(_profile, direction);
    }

    private void StepPreset(int direction) {
        var index = Array.IndexOf(Presets, _profile.Preset);
        index = index < 0
            ? direction > 0 ? 0 : Presets.Length - 1
            : (index + direction + Presets.Length) % Presets.Length;
        if (DifficultyProfile.TryCreateFromPreset(Presets[index], out var profile)) _profile = profile;
    }

    private void Save() {
        source().Difficulty = _profile.Clone();
        back();
        say($"Difficulty set to: {Capitalize(source().Difficulty.Preset)}");
    }

    private static string Percent(float value) =>
        System.Math.Round(value * 100f).ToString(CultureInfo.InvariantCulture) + "%";

    private static bool IsOne(float value) => System.Math.Abs(value - 1f) < 0.0001f;

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value.Substring(1);
}
