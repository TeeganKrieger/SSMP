// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: Setting for shared traps and platforms

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using SSMP.Game.World;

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
/// <param name="Section">The heading above this and the following settings within the group, null if there is none.</param>
internal sealed record SettingInfo(
    string Id, string Group, string Name, string Help, double Min, double Max, double Step,
    IReadOnlyList<string>? Choices, string? Parent, SettingSection? Section = null
) {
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
        mode == Gamemode.Manhunt && OffInManhunt ? $"{Help} Tells hunters what runners do." : Help;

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

/// <summary>A heading within a long group. All settings below it carry the same one.</summary>
/// <param name="Name">The heading.</param>
/// <param name="Help">A short line on what the settings below it have in common.</param>
internal sealed record SettingSection(string Name, string Help);

/// <summary>All server settings in the order they are shown.</summary>
internal static class SettingCatalog {
    private const string Bosses = "Bosses";
    private const string Enemies = "Enemies";
    private const string Players = "Players";
    private const string World = "World and server";
    private const string Pvp = "Player versus player";

    /// <summary>What the chat tells everybody. Open at any time, in Manhunt in the lobby.</summary>
    public const string Notifications = "Notifications";

    // Before All: static fields are filled in the order they stand in
    private static readonly SettingSection InTheChat = new(
        "In the Chat", "What everybody is told. In Manhunt it tells hunters what runners do."
    );
    private static readonly SettingSection DamageModifiers = new(
        "Damage Modifiers", "How many masks a player loses when another player hits them."
    );

    public static readonly IReadOnlyList<SettingInfo> All = [
        Choice(nameof(ServerSettings.BossDeathMode), Bosses, "If you die in a boss fight",
            "What happens when you die while others still fight. A rule of the world can say if you get up when they win.",
            "Go back to your bench", "Stay down until it's over", "Respawn and sit it out", "Watch the others fight"),
        Choice(nameof(ServerSettings.BossJoinMode), Bosses, "Join a fight in progress",
            "Players in the room can jump into a boss fight that started without them.",
            "Off", "Ask them first", "Bring everyone in"),
        Switch(nameof(ServerSettings.ShareBossRewards), Bosses, "Everyone gets boss rewards",
            "When a boss gives an ability or an item, every player gets it, even those who weren't there."),
        Choice(nameof(ServerSettings.CatchUpMode), Bosses, "Catch-up for players",
            "Players who join get what more than half of the other characters already have.",
            "Off", "Abilities only", "Everything"),
        Choice(nameof(ServerSettings.CatchUpWho), Bosses, "Who gets the catch-up",
            "All players, every time they join, or only a new character when it starts.",
            "All players", "New characters only"),
        Switch(nameof(ServerSettings.ReviveInBossFights), Bosses, "Revive in boss fights",
            "Bind next to a downed friend during a boss fight: they get up, and you don't heal. " +
            "Needs \"Stay down until it's over\"."),
        Number(nameof(ServerSettings.ReviveMasks), Bosses, "Masks after a revive",
            "How many masks a player gets up with after a friend revived them.", 1, 10, 1),
        Switch(nameof(ServerSettings.GoDownEverywhere), Bosses, "Go down everywhere",
            "You go down outside boss fights too: a friend revives you with a Bind, or you give up."),

        Switch(nameof(ServerSettings.EnemyHealthScaling), Enemies, "Tougher with more players",
            "Enemies and bosses get extra health for every extra player in the room."),
        Number(nameof(ServerSettings.BossHealthScalingPercent), Enemies, "Extra boss health (%)",
            "Health a boss gains for the first extra player. At 100, it has twice the health against two players.",
            0, ServerSettings.MaxHealthScalingPercent, 5, nameof(ServerSettings.EnemyHealthScaling)),
        Number(nameof(ServerSettings.EnemyHealthScalingPercent), Enemies, "Extra enemy health (%)",
            "Health a regular enemy gains for the first extra player. At 100, it has twice the health against two players.",
            0, ServerSettings.MaxHealthScalingPercent, 5, nameof(ServerSettings.EnemyHealthScaling)),
        Number(nameof(ServerSettings.HealthScalingFalloffPercent), Enemies, "Falloff per player (%)",
            "Each extra player adds this much less health than the one before. At 0, everyone adds the same.",
            0, 100, 5, nameof(ServerSettings.EnemyHealthScaling)),
        Number(nameof(ServerSettings.EnemyHealthScalingMaxPlayers), Enemies, "Stop at this many players",
            "Enemies and bosses don't get any tougher beyond this many players. 0 means there is no limit.", 0, 255, 1,
            nameof(ServerSettings.EnemyHealthScaling)),
        Switch(nameof(ServerSettings.EnemyHealthScaleDown), Enemies, "Easier when someone leaves",
            "Enemies and bosses lose the extra health again when a player leaves the room.",
            nameof(ServerSettings.EnemyHealthScaling)),
        Choice(nameof(ServerSettings.EnemyAggroMode), Enemies, "Who enemies go after",
            "How enemies and bosses pick a target when there are several players.",
            "Last attacker, then closest", "Closest player", "Last attacker", "Same as the original game"),
        Number(nameof(ServerSettings.AggroLastHitSeconds), Enemies, "Seconds they chase an attacker",
            "How long they go after whoever hit them. Only matters for \"Last attacker, then closest\".", 0, 255, 1),

        Switch(nameof(ServerSettings.DisplayNames), Players, "Show player names",
            "Every player's name floats above their head."),
        Switch(nameof(ServerSettings.AllowSkins), Players, "Allow skins",
            "Players can change how they look. Skins aren't finished yet, so they may not work properly."),
        Switch(nameof(ServerSettings.AlwaysShowMapIcons), Players, "Show everyone on the map",
            "You can always see on your map where the other players are."),
        Switch(nameof(ServerSettings.OnlyBroadcastMapIconWithCompass), Players, "Compass shows you to others",
            "Others see you on their map while you wear the Compass. " +
            "If \"Show everyone on the map\" is off too, nobody is shown."),
        Switch(nameof(ServerSettings.AllowTeleport), Players, "Teleport to other players",
            "Everyone can use /tp in the chat to jump to another player. In a Standard world admins always can."),
        Switch(nameof(ServerSettings.AllowReturn), Players, "Return to the bench",
            "Everyone can use /return in the chat to get back to their last bench. In a Standard world the host always can."),

        Number(nameof(ServerSettings.DonationPriceMultiplier), World, "Cost of donations",
            "How much wishes that ask for a donation cost. 2 is twice the normal price, 0.5 is half.", 0.1, 10, 0.1),
        Switch(nameof(ServerSettings.SharedTraps), World, "Shared traps and platforms",
            "A trap or crumbling platform one player sets off goes off for everyone in the room."),
        Switch(nameof(ServerSettings.EnforceVersion), World, "Same mod version required",
            "Players can only join with exactly the same version of the mod as the server."),
        Switch(nameof(ServerSettings.NotifyBosses), Notifications, "Bosses Beaten",
            "Say who defeated a boss. What you receive from it is always said.") with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyGauntlets), Notifications, "Gauntlets Won",
            "Say who won a gauntlet.") with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyFleas), Notifications, "Fleas Rescued",
            "Say who rescued a flea, and how many are saved.") with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyWishes), Notifications, "Wishes Completed",
            "Say who completed a wish.") with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyStations), Notifications, "Stations Opened",
            "Say who opened a station or another way.") with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyActs), Notifications, "New Act",
            "Say that a new act has begun.") with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyAbilities), Notifications, "Abilities and Crests",
            "Say who got an ability or a crest.") with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyUpgrades), Notifications, "Upgrades",
            "Say who got more masks or silk, a Silk Heart or a better needle.") with { Section = InTheChat },
        Switch(nameof(ServerSettings.NotifyTools), Notifications, "Tools",
            "Say who got a new tool or silk skill.") with { Section = InTheChat },

        Switch(nameof(ServerSettings.IsPvpEnabled), Pvp, "Players can hurt each other",
            "Your attacks hurt other players, and theirs hurt you."),
        Switch(nameof(ServerSettings.TeamsEnabled), Pvp, "Allow teams",
            "Players can pick a team with /team in the chat. Teammates can't hurt each other."),
        Damage(nameof(ServerSettings.NeedleDamage), "Needle", "a normal needle attack"),
        Damage(nameof(ServerSettings.NeedleStrikeDamage), "Needle Strike"),
        Damage(nameof(ServerSettings.SilkSpearDamage), "Silkspear"),
        Damage(nameof(ServerSettings.ThreadStormDamage), "Thread Storm"),
        Damage(nameof(ServerSettings.CrossStitchDamage), "Cross Stitch"),
        Damage(nameof(ServerSettings.SharpDartDamage), "Sharpdart"),
        Damage(nameof(ServerSettings.RuneRageDamage), "Rune Rage"),
        Damage(nameof(ServerSettings.PaleNailsDamage), "Pale Nails"),
        Extra(nameof(ServerSettings.VoltFilamentDamage), "Volt Filament"),
        Extra(nameof(ServerSettings.ShamanDamage), "Shaman Crest"),
        Damage(nameof(ServerSettings.StraightPinDamage), "Straight Pin", "a Straight Pin"),
        Damage(nameof(ServerSettings.ThreefoldPinDamage), "Threefold Pin", "a Threefold Pin"),
        Damage(nameof(ServerSettings.LongpinDamage), "Longpin", "a Longpin"),
        Damage(nameof(ServerSettings.TacksDamage), "Tacks"),
        Damage(nameof(ServerSettings.WardingBellDamage), "Warding Bell", "the burst of a Warding Bell"),
        Damage(nameof(ServerSettings.ClawMirrorDamage), "Claw Mirror", "the flash of a Claw Mirror"),
        Damage(nameof(ServerSettings.ClawMirrorUpgradedDamage), "Claw Mirrors (upgraded)",
            "the flash of the upgraded Claw Mirrors"),
        Damage(nameof(ServerSettings.SawtoothCircletDamage), "Sawtooth Circlet", "a Sawtooth Circlet"),
        Damage(nameof(ServerSettings.PoisonBrewDamage), "Poisoned Flea Brew", "a cloud of poisoned Flea Brew")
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

    private static SettingInfo Damage(string id, string name, string? what = null) =>
        Number(id, Pvp, name, $"Masks a player loses when hit by {what ?? name}.", 0, 255, 1,
            nameof(ServerSettings.IsPvpEnabled)) with { Section = DamageModifiers };

    private static SettingInfo Extra(string id, string name) =>
        Number(id, Pvp, name + " bonus",
            $"Half masks added to silk skills with the {name} equipped. Only full masks count in the end.", 0, 255, 1,
            nameof(ServerSettings.IsPvpEnabled)) with { Section = DamageModifiers };
}
