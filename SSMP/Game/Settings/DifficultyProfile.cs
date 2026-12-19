using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using SSMP.Networking.Packet;

namespace SSMP.Game.Settings;

/// <summary>
/// Per-player difficulty (assist) profile. Only affects the local character of the player that the profile belongs
/// to: damage taken, damage dealt by their own attacks, hazard damage and invulnerability time after a hit.
/// Each player chooses their own profile on the client (stored in the mod settings); the client applies it locally and
/// sends it to the server, which keeps it for the session so that it can be viewed by others.
/// This class does not touch any Unity or game types, so it can be used by the standalone server.
/// </summary>
internal class DifficultyProfile : IEquatable<DifficultyProfile> {
    /// <summary>
    /// Name of the preset that represents unmodified game behaviour.
    /// </summary>
    public const string NormalPresetName = "normal";

    /// <summary>
    /// Name used for a profile that was changed manually after applying a preset.
    /// </summary>
    public const string CustomPresetName = "custom";

    /// <summary>Minimum value for <see cref="DamageTakenMultiplier"/>.</summary>
    private const float MinDamageTakenMultiplier = 0.1f;

    /// <summary>Maximum value for <see cref="DamageTakenMultiplier"/>.</summary>
    private const float MaxDamageTakenMultiplier = 4f;

    /// <summary>Minimum value for <see cref="DamageDealtMultiplier"/>.</summary>
    private const float MinDamageDealtMultiplier = 0.1f;

    /// <summary>Maximum value for <see cref="DamageDealtMultiplier"/>.</summary>
    private const float MaxDamageDealtMultiplier = 10f;

    /// <summary>Minimum value for <see cref="InvulnerabilityMultiplier"/>.</summary>
    private const float MinInvulnerabilityMultiplier = 0.5f;

    /// <summary>Maximum value for <see cref="InvulnerabilityMultiplier"/>.</summary>
    private const float MaxInvulnerabilityMultiplier = 10f;

    /// <summary>Maximum value for <see cref="MaxDamagePerHit"/>.</summary>
    private const byte MaxMaxDamagePerHit = 10;

    /// <summary>
    /// The name of the preset that this profile was last set to, or <see cref="CustomPresetName"/> if individual
    /// settings were changed afterwards.
    /// </summary>
    [JsonProperty("preset")]
    public string Preset { get; set; } = NormalPresetName;

    /// <summary>
    /// Multiplier for damage (in masks) that the player takes. The result is rounded down, but a hit that would deal
    /// at least one mask always deals at least one mask (the game ignores hits of zero damage entirely, which would
    /// also skip hazard respawns).
    /// </summary>
    [JsonProperty("damageTakenMultiplier")]
    public float DamageTakenMultiplier { get; set; } = 1f;

    /// <summary>
    /// The maximum number of masks a single hit can deal to the player after applying the multiplier. 0 means no cap.
    /// </summary>
    [JsonProperty("maxDamagePerHit")]
    public byte MaxDamagePerHit { get; set; }

    /// <summary>
    /// Multiplier for damage that the player's own attacks (needle, tools, silk skills) deal to enemies. The result
    /// is rounded to the nearest integer with a minimum of 1 for hits that deal damage.
    /// </summary>
    [JsonProperty("damageDealtMultiplier")]
    public float DamageDealtMultiplier { get; set; } = 1f;

    /// <summary>
    /// Whether environmental hazards (spikes, pits, acid, lava, etc.) still respawn the player, but without losing
    /// any health.
    /// </summary>
    [JsonProperty("hazardProtection")]
    public bool HazardProtection { get; set; }

    /// <summary>
    /// Multiplier for the invulnerability time after the player is hit.
    /// </summary>
    [JsonProperty("invulnerabilityMultiplier")]
    public float InvulnerabilityMultiplier { get; set; } = 1f;

    /// <summary>
    /// Dictionary of preset names to a function that creates the preset.
    /// </summary>
    private static readonly Dictionary<string, Func<DifficultyProfile>> PresetFactories = new() {
        {
            NormalPresetName, () => new DifficultyProfile()
        }, {
            "easy", () => new DifficultyProfile {
                Preset = "easy",
                DamageTakenMultiplier = 1f,
                MaxDamagePerHit = 1,
                DamageDealtMultiplier = 1.25f,
                HazardProtection = false,
                InvulnerabilityMultiplier = 1.5f
            }
        }, {
            "assist", () => new DifficultyProfile {
                Preset = "assist",
                DamageTakenMultiplier = 0.5f,
                MaxDamagePerHit = 1,
                DamageDealtMultiplier = 1.5f,
                HazardProtection = true,
                InvulnerabilityMultiplier = 2f
            }
        }, {
            "story", () => new DifficultyProfile {
                Preset = "story",
                DamageTakenMultiplier = 0.5f,
                MaxDamagePerHit = 1,
                DamageDealtMultiplier = 2f,
                HazardProtection = true,
                InvulnerabilityMultiplier = 3f
            }
        }
    };

    /// <summary>
    /// The names of all available presets.
    /// </summary>
    public static IEnumerable<string> PresetNames => PresetFactories.Keys;

    /// <summary>
    /// The names of the individually settable settings, with a short description of each.
    /// </summary>
    public static readonly IReadOnlyList<(string Name, string Description)> SettingDescriptions = [
        ("damagetaken", "multiplier for damage taken (0.1-4, rounded down, min 1 mask)"),
        ("maxhit", "max masks of damage per hit (0-10, 0 = no cap)"),
        ("damagedealt", "multiplier for damage dealt to enemies (0.1-10)"),
        ("hazardprotection", "hazards respawn without damage (true/false)"),
        ("invuln", "multiplier for invulnerability time after a hit (0.5-10)")
    ];

    /// <summary>Values offered by the UI for <see cref="DamageTakenMultiplier"/>.</summary>
    public static readonly float[] DamageTakenSteps = [0.1f, 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f, 4f];

    /// <summary>Values offered by the UI for <see cref="MaxDamagePerHit"/>.</summary>
    public static readonly float[] MaxDamagePerHitSteps = [0f, 1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f, 9f, 10f];

    /// <summary>Values offered by the UI for <see cref="DamageDealtMultiplier"/>.</summary>
    public static readonly float[] DamageDealtSteps = [0.1f, 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f, 5f, 10f];

    /// <summary>Values offered by the UI for <see cref="InvulnerabilityMultiplier"/>.</summary>
    public static readonly float[] InvulnerabilitySteps = [0.5f, 0.75f, 1f, 1.5f, 2f, 3f, 5f, 10f];

    /// <summary>
    /// Whether this profile changes any game behaviour compared to normal.
    /// </summary>
    [JsonIgnore]
    public bool IsDefault => System.Math.Abs(DamageTakenMultiplier - 1f) < 0.0001f &&
                             MaxDamagePerHit == 0 &&
                             System.Math.Abs(DamageDealtMultiplier - 1f) < 0.0001f &&
                             !HazardProtection &&
                             System.Math.Abs(InvulnerabilityMultiplier - 1f) < 0.0001f;

    /// <summary>
    /// Try to create a profile from the preset with the given name.
    /// </summary>
    /// <param name="name">The name of the preset (case-insensitive).</param>
    /// <param name="profile">The resulting profile if the preset exists.</param>
    /// <returns>True if the preset exists, false otherwise.</returns>
    public static bool TryCreateFromPreset(string name, out DifficultyProfile profile) {
        if (!PresetFactories.TryGetValue(name.ToLowerInvariant(), out var factory)) {
            profile = null!;
            return false;
        }

        profile = factory();
        return true;
    }

    /// <summary>
    /// Whether a preset with the given name exists.
    /// </summary>
    /// <param name="name">The name (case-insensitive).</param>
    /// <returns>True if the preset exists.</returns>
    public static bool IsPreset(string name) {
        return PresetFactories.ContainsKey(name.ToLowerInvariant());
    }

    /// <summary>
    /// Get the next value from a list of steps in the given direction, relative to a current value that may lie
    /// between steps (e.g. when it was set by command). The result is clamped to the first/last step.
    /// </summary>
    /// <param name="steps">The ascending list of steps.</param>
    /// <param name="current">The current value.</param>
    /// <param name="direction">+1 for the next higher step, -1 for the next lower step.</param>
    /// <returns>The new value.</returns>
    public static float Step(float[] steps, float current, int direction) {
        const float epsilon = 0.0001f;

        if (direction > 0) {
            foreach (var step in steps) {
                if (step > current + epsilon) {
                    return step;
                }
            }

            return steps[steps.Length - 1];
        }

        for (var i = steps.Length - 1; i >= 0; i--) {
            if (steps[i] < current - epsilon) {
                return steps[i];
            }
        }

        return steps[0];
    }

    /// <summary>
    /// Set <see cref="DamageTakenMultiplier"/> (clamped) and update the preset name.
    /// </summary>
    /// <param name="value">The new value.</param>
    public void SetDamageTaken(float value) {
        DamageTakenMultiplier = Clamp(value, MinDamageTakenMultiplier, MaxDamageTakenMultiplier);
        UpdatePresetName();
    }

    /// <summary>
    /// Set <see cref="MaxDamagePerHit"/> (clamped) and update the preset name.
    /// </summary>
    /// <param name="value">The new value, 0 for no cap.</param>
    public void SetMaxDamagePerHit(int value) {
        MaxDamagePerHit = (byte) System.Math.Max(0, System.Math.Min(MaxMaxDamagePerHit, value));
        UpdatePresetName();
    }

    /// <summary>
    /// Set <see cref="DamageDealtMultiplier"/> (clamped) and update the preset name.
    /// </summary>
    /// <param name="value">The new value.</param>
    public void SetDamageDealt(float value) {
        DamageDealtMultiplier = Clamp(value, MinDamageDealtMultiplier, MaxDamageDealtMultiplier);
        UpdatePresetName();
    }

    /// <summary>
    /// Set <see cref="HazardProtection"/> and update the preset name.
    /// </summary>
    /// <param name="value">The new value.</param>
    public void SetHazardProtection(bool value) {
        HazardProtection = value;
        UpdatePresetName();
    }

    /// <summary>
    /// Set <see cref="InvulnerabilityMultiplier"/> (clamped) and update the preset name.
    /// </summary>
    /// <param name="value">The new value.</param>
    public void SetInvulnerability(float value) {
        InvulnerabilityMultiplier = Clamp(value, MinInvulnerabilityMultiplier, MaxInvulnerabilityMultiplier);
        UpdatePresetName();
    }

    /// <summary>
    /// Set <see cref="Preset"/> to the name of the preset that matches all values of this profile, or to
    /// <see cref="CustomPresetName"/> if none matches.
    /// </summary>
    public void UpdatePresetName() {
        foreach (var pair in PresetFactories) {
            var preset = pair.Value();
            if (SameValues(preset)) {
                Preset = pair.Key;
                return;
            }
        }

        Preset = CustomPresetName;
    }

    /// <summary>
    /// Whether this profile has the same setting values as the given profile, ignoring the preset name.
    /// </summary>
    private bool SameValues(DifficultyProfile other) {
        return System.Math.Abs(DamageTakenMultiplier - other.DamageTakenMultiplier) < 0.0001f &&
               MaxDamagePerHit == other.MaxDamagePerHit &&
               System.Math.Abs(DamageDealtMultiplier - other.DamageDealtMultiplier) < 0.0001f &&
               HazardProtection == other.HazardProtection &&
               System.Math.Abs(InvulnerabilityMultiplier - other.InvulnerabilityMultiplier) < 0.0001f;
    }

    /// <summary>
    /// Try to set an individual setting by name from a string value. Values are clamped to valid ranges.
    /// On success, <see cref="Preset"/> becomes the name of the matching preset or <see cref="CustomPresetName"/>.
    /// </summary>
    /// <param name="name">The name of the setting (case-insensitive, see <see cref="SettingDescriptions"/>).</param>
    /// <param name="value">The string value.</param>
    /// <param name="error">The error message if the setting could not be set.</param>
    /// <returns>True if the setting was set, false otherwise.</returns>
    public bool TrySetSetting(string name, string value, out string error) {
        error = "";
        var normalized = name.ToLowerInvariant().Replace("_", "").Replace("-", "");

        switch (normalized) {
            case "damagetaken":
            case "damagetakenmultiplier":
            case "taken":
                if (!TryParseFloat(value, out var taken, out error)) {
                    return false;
                }

                DamageTakenMultiplier = Clamp(taken, MinDamageTakenMultiplier, MaxDamageTakenMultiplier);
                break;
            case "maxhit":
            case "maxdamage":
            case "maxdamageperhit":
                if (!byte.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxHit)) {
                    error = "Please provide a whole number between 0 and 10";
                    return false;
                }

                MaxDamagePerHit = System.Math.Min(maxHit, MaxMaxDamagePerHit);
                break;
            case "damagedealt":
            case "damagedealtmultiplier":
            case "dealt":
                if (!TryParseFloat(value, out var dealt, out error)) {
                    return false;
                }

                DamageDealtMultiplier = Clamp(dealt, MinDamageDealtMultiplier, MaxDamageDealtMultiplier);
                break;
            case "hazardprotection":
            case "hazard":
            case "hazards":
                if (!TryParseBool(value, out var hazard, out error)) {
                    return false;
                }

                HazardProtection = hazard;
                break;
            case "invuln":
            case "invulnerability":
            case "invulnerabilitymultiplier":
            case "iframes":
                if (!TryParseFloat(value, out var invuln, out error)) {
                    return false;
                }

                InvulnerabilityMultiplier = Clamp(invuln, MinInvulnerabilityMultiplier, MaxInvulnerabilityMultiplier);
                break;
            default:
                error = $"Unknown setting '{name}'. Valid settings: " +
                        string.Join(", ", SettingDescriptions.Select(s => s.Name));
                return false;
        }

        UpdatePresetName();
        return true;
    }

    /// <summary>
    /// Apply the damage taken settings to a raw amount of damage in masks.
    /// </summary>
    /// <param name="rawDamage">The raw damage that the game wants to deal.</param>
    /// <returns>The damage that should be dealt instead.</returns>
    public int ApplyDamageTaken(int rawDamage) {
        if (rawDamage <= 0) {
            return rawDamage;
        }

        // Round down, but with a small epsilon to protect against float imprecision (e.g. 3 * 0.333...)
        var scaled = (int) System.Math.Floor(rawDamage * DamageTakenMultiplier + 0.0001f);
        scaled = System.Math.Max(1, scaled);

        if (MaxDamagePerHit > 0) {
            scaled = System.Math.Min(scaled, MaxDamagePerHit);
        }

        return scaled;
    }

    /// <summary>
    /// Apply the damage dealt multiplier to a raw amount of damage dealt to an enemy.
    /// </summary>
    /// <param name="rawDamage">The raw damage of the hit.</param>
    /// <returns>The damage that the hit should deal instead.</returns>
    public int ApplyDamageDealt(int rawDamage) {
        if (rawDamage <= 0) {
            return rawDamage;
        }

        var scaled = (int) System.Math.Round(rawDamage * DamageDealtMultiplier, MidpointRounding.AwayFromZero);
        return System.Math.Max(1, scaled);
    }

    /// <summary>
    /// Create a deep copy of this profile.
    /// </summary>
    /// <returns>The copy.</returns>
    public DifficultyProfile Clone() {
        return (DifficultyProfile) MemberwiseClone();
    }

    /// <summary>
    /// Get an object representation of this profile for structured logging.
    /// </summary>
    /// <returns>An anonymous object with the profile values.</returns>
    public object ToLogObject() {
        return new {
            preset = Preset,
            damageTaken = DamageTakenMultiplier,
            maxHit = MaxDamagePerHit,
            damageDealt = DamageDealtMultiplier,
            hazardProtection = HazardProtection,
            invuln = InvulnerabilityMultiplier
        };
    }

    /// <summary>
    /// Get a human-readable multi-line description of this profile.
    /// </summary>
    /// <returns>The description.</returns>
    public string ToDisplayString() {
        return $"preset: {Preset}\n" +
               $"  damagetaken: {Format(DamageTakenMultiplier)}x, maxhit: " +
               $"{(MaxDamagePerHit == 0 ? "none" : MaxDamagePerHit.ToString())}\n" +
               $"  damagedealt: {Format(DamageDealtMultiplier)}x, invuln: {Format(InvulnerabilityMultiplier)}x\n" +
               $"  hazardprotection: {HazardProtection}";
    }

    /// <summary>
    /// Write this profile into the given packet.
    /// </summary>
    /// <param name="packet">The packet to write into.</param>
    public void WriteData(IPacket packet) {
        packet.Write(Preset.Length > 32 ? Preset.Substring(0, 32) : Preset);
        packet.Write(DamageTakenMultiplier);
        packet.Write(MaxDamagePerHit);
        packet.Write(DamageDealtMultiplier);
        packet.Write(HazardProtection);
        packet.Write(InvulnerabilityMultiplier);
    }

    /// <summary>
    /// Read this profile from the given packet.
    /// </summary>
    /// <param name="packet">The packet to read from.</param>
    public void ReadData(IPacket packet) {
        Preset = packet.ReadString();
        if (Preset.Length > 32) {
            Preset = Preset.Substring(0, 32);
        }

        DamageTakenMultiplier = Clamp(packet.ReadFloat(), MinDamageTakenMultiplier, MaxDamageTakenMultiplier);
        MaxDamagePerHit = System.Math.Min(packet.ReadByte(), MaxMaxDamagePerHit);
        DamageDealtMultiplier = Clamp(packet.ReadFloat(), MinDamageDealtMultiplier, MaxDamageDealtMultiplier);
        HazardProtection = packet.ReadBool();
        InvulnerabilityMultiplier = Clamp(
            packet.ReadFloat(), MinInvulnerabilityMultiplier, MaxInvulnerabilityMultiplier
        );
    }

    /// <summary>
    /// Clamp all values to their valid ranges. Used after loading from file, since the file may be edited by hand.
    /// </summary>
    public void Sanitize() {
        // ReSharper disable once ConstantNullCoalescingCondition
        Preset ??= CustomPresetName;
        if (Preset.Length > 32) {
            Preset = Preset.Substring(0, 32);
        }

        DamageTakenMultiplier = Clamp(DamageTakenMultiplier, MinDamageTakenMultiplier, MaxDamageTakenMultiplier);
        MaxDamagePerHit = System.Math.Min(MaxDamagePerHit, MaxMaxDamagePerHit);
        DamageDealtMultiplier = Clamp(DamageDealtMultiplier, MinDamageDealtMultiplier, MaxDamageDealtMultiplier);
        InvulnerabilityMultiplier = Clamp(
            InvulnerabilityMultiplier, MinInvulnerabilityMultiplier, MaxInvulnerabilityMultiplier
        );
    }

    /// <summary>
    /// Clamp a float between a minimum and maximum, also mapping NaN to the minimum.
    /// </summary>
    private static float Clamp(float value, float min, float max) {
        if (float.IsNaN(value)) {
            return min;
        }

        return System.Math.Max(min, System.Math.Min(max, value));
    }

    /// <summary>
    /// Format a float compactly with invariant culture.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The formatted value.</returns>
    public static string Format(float value) {
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Try to parse a float with invariant culture, also accepting percentages such as "50%".
    /// </summary>
    private static bool TryParseFloat(string value, out float result, out string error) {
        error = "";
        var isPercentage = value.EndsWith("%");
        var toParse = isPercentage ? value.TrimEnd('%') : value;

        if (!float.TryParse(toParse, NumberStyles.Float, CultureInfo.InvariantCulture, out result) ||
            float.IsNaN(result) || float.IsInfinity(result)) {
            error = "Please provide a number such as 0.5 or 50%";
            return false;
        }

        if (isPercentage) {
            result /= 100f;
        }

        return true;
    }

    /// <summary>
    /// Try to parse a boolean, also accepting on/off, yes/no and 1/0.
    /// </summary>
    private static bool TryParseBool(string value, out bool result, out string error) {
        error = "";
        switch (value.ToLowerInvariant()) {
            case "true":
            case "on":
            case "yes":
            case "1":
                result = true;
                return true;
            case "false":
            case "off":
            case "no":
            case "0":
                result = false;
                return true;
            default:
                result = false;
                error = "Please provide a boolean value (true/false)";
                return false;
        }
    }

    /// <inheritdoc />
    public bool Equals(DifficultyProfile? other) {
        if (other is null) {
            return false;
        }

        if (ReferenceEquals(this, other)) {
            return true;
        }

        return Preset == other.Preset &&
               DamageTakenMultiplier.Equals(other.DamageTakenMultiplier) &&
               MaxDamagePerHit == other.MaxDamagePerHit &&
               DamageDealtMultiplier.Equals(other.DamageDealtMultiplier) &&
               HazardProtection == other.HazardProtection &&
               InvulnerabilityMultiplier.Equals(other.InvulnerabilityMultiplier);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) {
        return obj is DifficultyProfile other && Equals(other);
    }

    /// <inheritdoc />
    public override int GetHashCode() {
        unchecked {
            var hashCode = Preset.GetHashCode();
            hashCode = (hashCode * 397) ^ DamageTakenMultiplier.GetHashCode();
            hashCode = (hashCode * 397) ^ MaxDamagePerHit.GetHashCode();
            hashCode = (hashCode * 397) ^ DamageDealtMultiplier.GetHashCode();
            hashCode = (hashCode * 397) ^ HazardProtection.GetHashCode();
            hashCode = (hashCode * 397) ^ InvulnerabilityMultiplier.GetHashCode();
            return hashCode;
        }
    }
}
