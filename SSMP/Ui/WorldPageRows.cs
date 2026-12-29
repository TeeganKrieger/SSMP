// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Ui.World;
using SSMP.Util;

namespace SSMP.Ui;

/// <summary>
/// Rows for server settings and world rules, shared by the pages that create a world and the server settings menu.
/// </summary>
internal static class WorldPageRows {
    public static string LockedHelp => Texts.Get("server_settings.set_at_creation");

    public static string ModeName(Gamemode mode) => mode switch {
        Gamemode.SteelSoul => Texts.Get("gamemodes.steel_soul"),
        Gamemode.Manhunt => Texts.Get("gamemodes.manhunt"),
        _ => Texts.Get("gamemodes.standard")
    };

    public static string PresetName(Gamemode mode, string? preset) =>
        RuleCatalog.Presets(mode).FirstOrDefault(p => p.Id == preset)?.Name ?? Texts.Get("gamemodes.custom");

    /// <summary>"Steel Soul, Brutal", or only the gamemode where it has no rules.</summary>
    public static string ModeLine(Gamemode mode, string? preset) =>
        RuleCatalog.Presets(mode).Count == 0 ? ModeName(mode) : $"{ModeName(mode)}, {PresetName(mode, preset)}";

    /// <summary>All rules of a world, to read only.</summary>
    public static List<PageRow> Rules(Gamemode mode, WorldRules rules) => RuleCatalog.Of(mode, rules).Select(rule => new PageRow {
        Key = rule.Id, Title = rule.Name, Right = rule.Describe(rules), Heading = rule.GroupTitle
    }).ToList();

    /// <summary>The rules with arrows, to choose them.</summary>
    public static List<PageRow> EditableRules(Gamemode mode, WorldRules rules) {
        var rows = Rules(mode, rules);
        foreach (var row in rows) row.Arrows = true;
        return rows;
    }

    /// <summary>One press left or right on a rule.</summary>
    public static void StepRule(RuleInfo rule, WorldRules rules, int direction) {
        var value = rule.Read(rules);
        if (rule.IsSwitch) {
            rule.Write(rules, value == "true" ? "false" : "true");
            return;
        }

        var number = int.Parse(value, CultureInfo.InvariantCulture);
        if (rule.Min == WorldRules.NoLimit) {
            // "No limit" stands after the highest number
            var count = rule.Max + 2;
            var index = number == WorldRules.NoLimit ? rule.Max + 1 : number;
            index = (index + direction + count) % count;
            number = index == rule.Max + 1 ? WorldRules.NoLimit : index;
        } else if (rule.Choices != null) {
            var count = rule.Choices.Count;
            number = (number + direction + count) % count;
        } else {
            number = System.Math.Max(rule.Min, System.Math.Min(rule.Max, number + direction * rule.Step));
        }

        rule.Write(rules, number.ToString(CultureInfo.InvariantCulture));
    }

    public static string Display(SettingInfo info, string value) {
        if (info.IsSwitch) return Texts.Get(value == "true" ? "buttons.on" : "buttons.off");
        if (info.Choices == null) return value;

        return int.TryParse(value, out var index) && index >= 0 && index < info.Choices.Count
            ? info.Choices[index]
            : value;
    }

    /// <summary>The value after one press, as text.</summary>
    /// <param name="steps">How many steps of a number one press is worth.</param>
    public static string Stepped(SettingInfo info, string value, int direction, int steps = 1) {
        if (info.IsSwitch) return value == "true" ? "false" : "true";
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return value;

        if (info.Choices != null) {
            var count = info.Choices.Count;
            number = ((int) number + direction + count) % count;
        } else {
            number = System.Math.Round(number + direction * info.Step * steps, 2);
            number = System.Math.Max(info.Min, System.Math.Min(info.Max, number));
        }

        return number.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The settings that are chosen when a world of this gamemode is made: the locked ones, and the fixed ones to see.
    /// Values without effect, as damage values without PvP, are left out.
    /// </summary>
    public static List<PageRow> LockedSettings(Gamemode mode, ServerSettings settings) => SettingCatalog.All
        // Notifications are open in every world, and are still chosen along with the rest
        .Where(info => RuleCatalog.LockOf(mode, info.Id) != SettingLock.Open ||
                       info.Group == SettingCatalog.Notifications)
        .Where(info => info.Parent == null || SettingCatalog.Find(info.Parent) is not { } parent ||
                       parent.Read(settings) != "false")
        .Select(info => {
            var open = RuleCatalog.LockOf(mode, info.Id) != SettingLock.Fixed;
            return new PageRow {
                Key = info.Id, Title = info.Name, Right = Display(info, info.Read(settings)), Heading = SettingCatalog.GroupTitle(info.Group),
                Arrows = open, Enabled = open
            };
        }).ToList();
}
