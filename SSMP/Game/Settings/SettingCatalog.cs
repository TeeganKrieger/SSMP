using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace SSMP.Game.Settings;

/// <summary>One server setting, described for people: the in-game menu, the web page and the chat command share it.</summary>
/// <param name="Id">The property of <see cref="ServerSettings"/>, also the name in the settings file.</param>
/// <param name="Group">The heading it is listed under.</param>
/// <param name="Name">The short name.</param>
/// <param name="Help">One sentence on what it does.</param>
/// <param name="Min">The lowest value of a number.</param>
/// <param name="Max">The highest value of a number.</param>
/// <param name="Step">What one press changes a number by.</param>
/// <param name="Choices">The names of the values 0, 1, 2.. if it is a choice, otherwise null.</param>
/// <param name="Parent">The switch that must be on for this setting to have an effect, null if there is none.</param>
internal sealed record SettingInfo(
    string Id, string Group, string Name, string Help, double Min, double Max, double Step,
    IReadOnlyList<string>? Choices, string? Parent
) {
    private static readonly ServerSettings Defaults = new();

    private PropertyInfo Property { get; } = typeof(ServerSettings).GetProperty(Id)
                                             ?? throw new ArgumentException($"No setting '{Id}'");

    public bool IsSwitch => Property.PropertyType == typeof(bool);

    /// <summary>The value of a new installation, as text.</summary>
    public string Default => Read(Defaults);

    /// <summary>The value as text: true/false, or a number with a point.</summary>
    public string Read(ServerSettings settings) {
        var value = Property.GetValue(settings);
        return value is bool on ? on ? "true" : "false" : Convert.ToString(value, CultureInfo.InvariantCulture)!;
    }

    /// <summary>Set the value from text. Nothing changes if it does not fit.</summary>
    /// <returns>Null, or a sentence on what is allowed.</returns>
    public string? Write(ServerSettings settings, string? text) {
        text = text?.Trim() ?? "";
        if (IsSwitch) {
            if (!bool.TryParse(text, out var on)) return "Must be true or false";
            Property.SetValue(settings, on);
            return null;
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
            !(number >= Min && number <= Max)) {
            return string.Format(CultureInfo.InvariantCulture, "Must be a number from {0} to {1}", Min, Max);
        }

        var whole = Property.PropertyType != typeof(float);
        if (whole && number != System.Math.Floor(number)) return "Must be a whole number";
        Property.SetValue(settings, Convert.ChangeType(number, Property.PropertyType, CultureInfo.InvariantCulture));
        return null;
    }
}

/// <summary>All server settings in the order they are shown.</summary>
internal static class SettingCatalog {
    private const string Bosses = "Bosses";
    private const string Enemies = "Enemies";
    private const string Players = "Players";
    private const string World = "World and server";
    private const string Pvp = "Player versus player";

    public static readonly IReadOnlyList<SettingInfo> All = [
        Choice(nameof(ServerSettings.BossDeathMode), Bosses, "Dying in a boss fight",
            "What happens to a player who dies while others are still fighting.",
            "Back to the bench", "Downed until it is over", "Back outside the arena", "Watch the others"),
        Choice(nameof(ServerSettings.BossJoinMode), Bosses, "Joining a running fight",
            "Whether players nearby are brought into a boss fight that has already started.",
            "Off", "Ask", "Automatic"),
        Switch(nameof(ServerSettings.ShareBossRewards), Bosses, "Share boss rewards",
            "Abilities and items given for beating a boss go to all players."),

        Switch(nameof(ServerSettings.EnemyHealthScaling), Enemies, "More health with more players",
            "Enemies and bosses get extra health for each additional player in the room."),
        Number(nameof(ServerSettings.BossHealthScalingPercent), Enemies, "Boss health per player (%)",
            "Extra health of bosses for each additional player.", 0, ServerSettings.MaxHealthScalingPercent, 5,
            nameof(ServerSettings.EnemyHealthScaling)),
        Number(nameof(ServerSettings.EnemyHealthScalingPercent), Enemies, "Enemy health per player (%)",
            "Extra health of normal enemies for each additional player.", 0, ServerSettings.MaxHealthScalingPercent, 5,
            nameof(ServerSettings.EnemyHealthScaling)),
        Number(nameof(ServerSettings.EnemyHealthScalingMaxPlayers), Enemies, "Most players counted",
            "More players than this add no further health. 0 means no limit.", 0, 255, 1,
            nameof(ServerSettings.EnemyHealthScaling)),
        Switch(nameof(ServerSettings.EnemyHealthScaleDown), Enemies, "Less health when players leave",
            "The extra health goes down again when a player leaves the room.",
            nameof(ServerSettings.EnemyHealthScaling)),
        Choice(nameof(ServerSettings.EnemyAggroMode), Enemies, "Who enemies attack",
            "How enemies choose between several players.",
            "Last attacker, then closest", "Closest player", "Last attacker", "As in the original game"),
        Number(nameof(ServerSettings.AggroLastHitSeconds), Enemies, "Seconds on the last attacker",
            "How long an enemy stays on whoever hit it, if it goes for the last attacker first.", 0, 255, 1),

        Switch(nameof(ServerSettings.DisplayNames), Players, "Show names", "Show the players' names above them."),
        Switch(nameof(ServerSettings.AllowSkins), Players, "Skins", "Players can use skins."),
        Switch(nameof(ServerSettings.AlwaysShowMapIcons), Players, "Always show players on the map",
            "Every player is always shown on the map."),
        Switch(nameof(ServerSettings.OnlyBroadcastMapIconWithCompass), Players, "Map only with the Compass",
            "Players are shown on the map only while they have the Compass equipped."),
        Switch(nameof(ServerSettings.AllowTeleport), Players, "Teleport",
            "Everyone may use /tp to go to another player. Admins always can."),
        Switch(nameof(ServerSettings.AllowReturn), Players, "Return",
            "Everyone may use /return to go back to their last bench."),

        Number(nameof(ServerSettings.DonationPriceMultiplier), World, "Price of donations",
            "What donation wishes cost, as a multiple of the original price.", 0.1, 10, 0.1),
        Switch(nameof(ServerSettings.EnforceVersion), World, "Same version only",
            "Players with a different version of the mod cannot join."),

        Switch(nameof(ServerSettings.IsPvpEnabled), Pvp, "Players can hurt each other",
            "Attacks also damage other players."),
        Switch(nameof(ServerSettings.TeamsEnabled), Pvp, "Teams",
            "Players can join teams. Players of the same team cannot hurt each other."),
        Damage(nameof(ServerSettings.NeedleDamage), "Needle"),
        Damage(nameof(ServerSettings.NeedleStrikeDamage), "Needle Strike"),
        Damage(nameof(ServerSettings.SilkSpearDamage), "Silkspear"),
        Damage(nameof(ServerSettings.ThreadStormDamage), "Thread Storm"),
        Damage(nameof(ServerSettings.CrossStitchDamage), "Cross Stitch"),
        Damage(nameof(ServerSettings.SharpDartDamage), "Sharpdart"),
        Damage(nameof(ServerSettings.RuneRageDamage), "Rune Rage"),
        Damage(nameof(ServerSettings.PaleNailsDamage), "Pale Nails"),
        Extra(nameof(ServerSettings.VoltFilamentDamage), "Volt Filament"),
        Extra(nameof(ServerSettings.ShamanDamage), "Shaman Crest"),
        Damage(nameof(ServerSettings.StraightPinDamage), "Straight Pin"),
        Damage(nameof(ServerSettings.ThreefoldPinDamage), "Threefold Pin"),
        Damage(nameof(ServerSettings.LongpinDamage), "Longpin"),
        Damage(nameof(ServerSettings.TacksDamage), "Tacks"),
        Damage(nameof(ServerSettings.WardingBellDamage), "Warding Bell"),
        Damage(nameof(ServerSettings.ClawMirrorDamage), "Claw Mirror"),
        Damage(nameof(ServerSettings.ClawMirrorUpgradedDamage), "Claw Mirror, upgraded"),
        Damage(nameof(ServerSettings.SawtoothCircletDamage), "Sawtooth Circlet"),
        Damage(nameof(ServerSettings.PoisonBrewDamage), "Poisoned Flea Brew")
    ];

    public static SettingInfo? Find(string id) =>
        All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The value of a setting as the menus name it.</summary>
    public static string Describe(string id, ServerSettings settings) {
        var info = Find(id);
        if (info == null) return "";

        var value = info.Read(settings);
        return info.Choices != null && int.TryParse(value, out var index) && index >= 0 && index < info.Choices.Count
            ? info.Choices[index]
            : value;
    }

    private static SettingInfo Switch(string id, string group, string name, string help, string? parent = null) =>
        new(id, group, name, help, 0, 1, 1, null, parent);

    private static SettingInfo Choice(string id, string group, string name, string help, params string[] choices) =>
        new(id, group, name, help, 0, choices.Length - 1, 1, choices, null);

    private static SettingInfo Number(
        string id, string group, string name, string help, double min, double max, double step, string? parent = null
    ) => new(id, group, name, help, min, max, step, null, parent);

    private static SettingInfo Damage(string id, string name) =>
        Number(id, Pvp, name, $"Masks of damage {name} deals to another player.", 0, 255, 1,
            nameof(ServerSettings.IsPvpEnabled));

    private static SettingInfo Extra(string id, string name) =>
        Number(id, Pvp, name + " bonus", $"Extra half masks that silk skills deal with {name}.", 0, 255, 1,
            nameof(ServerSettings.IsPvpEnabled));
}
