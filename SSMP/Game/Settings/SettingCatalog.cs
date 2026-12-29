// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: Setting for shared traps and platforms
// 2026-12-29: The texts are in texts.json

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Settings;

/// <summary>One server setting, described for people: the in-game menu, the web page and the chat command share it.</summary>
/// <param name="Id">The property of <see cref="ServerSettings"/>, also the name in the settings file.</param>
/// <param name="Group">The heading it is listed under.</param>
/// <param name="Min">The lowest value of a number.</param>
/// <param name="Max">The highest value of a number.</param>
/// <param name="Step">What one press changes a number by.</param>
/// <param name="ChoiceCount">How many values 0, 1, 2.. a choice has, otherwise 0.</param>
/// <param name="Parent">The switch that must be on for this setting to have an effect, null if there is none.</param>
/// <param name="Section">The heading above this and the following settings within the group, null if there is none.</param>
internal sealed record SettingInfo(
    string Id, string Group, double Min, double Max, double Step, int ChoiceCount, string? Parent,
    SettingSection? Section = null
) {
    /// <summary>The short name.</summary>
    public string Name => Texts.Get($"server_settings.settings.{Id}.name");

    /// <summary>One sentence on what it does.</summary>
    public string Help => Texts.Get($"server_settings.settings.{Id}.help");

    /// <summary>The names of the values of a choice, otherwise null.</summary>
    public IReadOnlyList<string>? Choices => ChoiceCount == 0
        ? null
        : Enumerable.Range(0, ChoiceCount).Select(i => Texts.Get($"server_settings.settings.{Id}.choices.{i}")).ToList();

    private static readonly ServerSettings Defaults = new();

    private PropertyInfo Property { get; } = typeof(ServerSettings).GetProperty(Id)
                                             ?? throw new ArgumentException($"No setting '{Id}'");

    public bool IsSwitch => Property.PropertyType == typeof(bool);

    /// <summary>The value of a new installation, as text.</summary>
    public string Default => Read(Defaults);

    /// <summary>Manhunt worlds tell nothing in the chat unless it is chosen: it tells hunters what runners do.</summary>
    private bool OffInManhunt => Group == SettingCatalog.Notifications;

    /// <summary>The value of a new world of this gamemode, as text.</summary>
    public string DefaultFor(Gamemode mode) => mode == Gamemode.Manhunt && OffInManhunt ? "false" : Default;

    /// <summary>The sentence on what it does, in a world of this gamemode.</summary>
    public string HelpFor(Gamemode mode) =>
        mode == Gamemode.Manhunt && OffInManhunt ? Texts.Get("server_settings.tells_hunters", ("help", Help)) : Help;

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
            if (!bool.TryParse(text, out var on)) return Texts.Get("server_settings.values.true_or_false");
            Property.SetValue(settings, on);
            return null;
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
            !(number >= Min && number <= Max)) {
            return Texts.Get(
                "server_settings.values.number_range", ("min", Min.ToString(CultureInfo.InvariantCulture)),
                ("max", Max.ToString(CultureInfo.InvariantCulture))
            );
        }

        var whole = Property.PropertyType != typeof(float);
        if (whole && number != System.Math.Floor(number)) return Texts.Get("server_settings.values.whole_number");
        Property.SetValue(settings, Convert.ChangeType(number, Property.PropertyType, CultureInfo.InvariantCulture));
        return null;
    }
}

/// <summary>A heading within a long group. All settings below it carry the same one.</summary>
/// <param name="Id">Its name in texts.json.</param>
internal sealed record SettingSection(string Id) {
    public string Name => Texts.Get($"server_settings.sections.{Id}.name");
    public string Help => Texts.Get($"server_settings.sections.{Id}.help");
}

/// <summary>All server settings in the order they are shown.</summary>
internal static class SettingCatalog {
    // The groups and sections are named by these everywhere in the code; what is shown is in texts.json
    private const string Bosses = "Bosses";
    private const string Enemies = "Enemies";
    private const string Players = "Players";
    private const string World = "World and server";
    private const string Pvp = "Player versus player";

    /// <summary>What the chat tells everybody. Open at any time, in Manhunt in the lobby.</summary>
    public const string Notifications = "Notifications";

    // Before All: static fields are filled in the order they stand in
    private static readonly SettingSection InTheChat = new("in_the_chat");
    private static readonly SettingSection DamageModifiers = new("damage_modifiers");

    public static readonly IReadOnlyList<SettingInfo> All = [
        Choice(nameof(ServerSettings.BossDeathMode), Bosses, 4),
        Choice(nameof(ServerSettings.BossJoinMode), Bosses, 3),
        Switch(nameof(ServerSettings.ShareBossRewards), Bosses),
        Choice(nameof(ServerSettings.CatchUpMode), Bosses, 3),
        Choice(nameof(ServerSettings.CatchUpWho), Bosses, 2),
        Switch(nameof(ServerSettings.ReviveInBossFights), Bosses),
        Number(nameof(ServerSettings.ReviveMasks), Bosses, 1, 10, 1),
        Switch(nameof(ServerSettings.GoDownEverywhere), Bosses),

        Switch(nameof(ServerSettings.EnemyHealthScaling), Enemies),
        Number(nameof(ServerSettings.BossHealthScalingPercent), Enemies,
            0, ServerSettings.MaxHealthScalingPercent, 5, nameof(ServerSettings.EnemyHealthScaling)),
        Number(nameof(ServerSettings.EnemyHealthScalingPercent), Enemies,
            0, ServerSettings.MaxHealthScalingPercent, 5, nameof(ServerSettings.EnemyHealthScaling)),
        Number(nameof(ServerSettings.HealthScalingFalloffPercent), Enemies,
            0, 100, 5, nameof(ServerSettings.EnemyHealthScaling)),
        Number(nameof(ServerSettings.EnemyHealthScalingMaxPlayers), Enemies, 0, 255, 1,
            nameof(ServerSettings.EnemyHealthScaling)),
        Switch(nameof(ServerSettings.EnemyHealthScaleDown), Enemies,
            nameof(ServerSettings.EnemyHealthScaling)),
        Choice(nameof(ServerSettings.EnemyAggroMode), Enemies, 4),
        Number(nameof(ServerSettings.AggroLastHitSeconds), Enemies, 0, 255, 1),

        Switch(nameof(ServerSettings.DisplayNames), Players),
        Switch(nameof(ServerSettings.AllowSkins), Players),
        Switch(nameof(ServerSettings.AlwaysShowMapIcons), Players),
        Switch(nameof(ServerSettings.OnlyBroadcastMapIconWithCompass), Players),
        Switch(nameof(ServerSettings.AllowTeleport), Players),
        Switch(nameof(ServerSettings.AllowReturn), Players),

        Number(nameof(ServerSettings.DonationPriceMultiplier), World, 0.1, 10, 0.1),
        Switch(nameof(ServerSettings.SharedTraps), World),
        Switch(nameof(ServerSettings.EnforceVersion), World),
        Switch(nameof(ServerSettings.NotifyBosses), Notifications) with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyGauntlets), Notifications) with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyFleas), Notifications) with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyWishes), Notifications) with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyStations), Notifications) with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyActs), Notifications) with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyAbilities), Notifications) with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyUpgrades), Notifications) with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyTools), Notifications) with { Section = InTheChat },

        Switch(nameof(ServerSettings.IsPvpEnabled), Pvp),
        Switch(nameof(ServerSettings.TeamsEnabled), Pvp),
        Damage(nameof(ServerSettings.NeedleDamage)),
        Damage(nameof(ServerSettings.NeedleStrikeDamage)),
        Damage(nameof(ServerSettings.SilkSpearDamage)),
        Damage(nameof(ServerSettings.ThreadStormDamage)),
        Damage(nameof(ServerSettings.CrossStitchDamage)),
        Damage(nameof(ServerSettings.SharpDartDamage)),
        Damage(nameof(ServerSettings.RuneRageDamage)),
        Damage(nameof(ServerSettings.PaleNailsDamage)),
        Damage(nameof(ServerSettings.VoltFilamentDamage)),
        Damage(nameof(ServerSettings.ShamanDamage)),
        Damage(nameof(ServerSettings.StraightPinDamage)),
        Damage(nameof(ServerSettings.ThreefoldPinDamage)),
        Damage(nameof(ServerSettings.LongpinDamage)),
        Damage(nameof(ServerSettings.TacksDamage)),
        Damage(nameof(ServerSettings.WardingBellDamage)),
        Damage(nameof(ServerSettings.ClawMirrorDamage)),
        Damage(nameof(ServerSettings.ClawMirrorUpgradedDamage)),
        Damage(nameof(ServerSettings.SawtoothCircletDamage)),
        Damage(nameof(ServerSettings.PoisonBrewDamage))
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

    /// <summary>The heading of a group as the menus show it.</summary>
    public static string GroupTitle(string group) => Texts.Get("server_settings.groups." + group switch {
        Bosses => "bosses",
        Enemies => "enemies",
        Players => "players",
        World => "world",
        Notifications => "notifications",
        Pvp => "pvp",
        _ => group
    });

    private static SettingInfo Switch(string id, string group, string? parent = null) =>
        new(id, group, 0, 1, 1, 0, parent);

    private static SettingInfo Choice(string id, string group, int choices) =>
        new(id, group, 0, choices - 1, 1, choices, null);

    private static SettingInfo Number(string id, string group, double min, double max, double step, string? parent = null) =>
        new(id, group, min, max, step, 0, parent);

    private static SettingInfo Damage(string id) =>
        Number(id, Pvp, 0, 255, 1, nameof(ServerSettings.IsPvpEnabled)) with { Section = DamageModifiers };
}
