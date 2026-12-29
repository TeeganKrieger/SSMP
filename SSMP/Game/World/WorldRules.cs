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

    /// <summary>How many cocoons one player can carry at once.</summary>
    [JsonProperty("cocoonsCarried")]
    public int CocoonsCarried { get; set; } = 1;

    /// <summary>Whether a carrier can put the cocoon down. Otherwise it stays with them until its player is back.</summary>
    [JsonProperty("canDropCocoon")]
    public bool CanDropCocoon { get; set; }

    /// <summary>The percentage of its silk that a cocoon loses when it is put down before it is full.</summary>
    [JsonProperty("silkLostByDrop")]
    public int SilkLostByDrop { get; set; } = 100;

    /// <summary>Whether a rest with a full cocoon revives too, not only bringing it to the body.</summary>
    [JsonProperty("benchRevives")]
    public bool BenchRevives { get; set; }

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


    // Manhunt (docs/design/gamemodes-and-settings.md, 5.8). Times are in seconds.
    public int HuntGoal { get; set; }
    public int HuntLoseBy { get; set; }
    public int HuntTimeLimit { get; set; }
    public int HuntTimeLostPerDeath { get; set; } = 420;
    public int HuntTeamPick { get; set; }
    public int HuntRandomRunners { get; set; } = 1;
    public int HuntFirstHunter { get; set; } = 90;
    public int HuntNextHunters { get; set; }
    public int HuntOrder { get; set; }
    public int HuntLives { get; set; } = 3;
    public int HuntRevivals { get; set; } = 1;
    public int HuntSilkBase { get; set; } = 15;
    public int HuntSilkPerDeath { get; set; } = 15;
    public int HuntCocoonsCarried { get; set; } = 1;
    public bool HuntCanDropCocoon { get; set; }
    public int HuntSilkLostByDrop { get; set; } = 100;
    public bool HuntBenchRevives { get; set; }
    public bool HuntGetUpAfterBoss { get; set; }
    public int HuntOutRunners { get; set; }
    public int HuntTurnAfter { get; set; } = 180;
    public int HuntRespawnPerTurned { get; set; } = 15;
    public int HuntCurrencyPercent { get; set; } = 200;
    public int HuntRunnerDifficulty { get; set; }
    public int HuntRespawnTime { get; set; } = 90;
    public int HuntHunterMasks { get; set; } = 4;
    public bool HuntShareAbilities { get; set; } = true;
    public int HuntHunterDifficulty { get; set; }
    public bool HuntFriendlyFire { get; set; }
    public bool HuntEnemiesIgnoreHunters { get; set; }
    public int HuntHuntersPerFight { get; set; } = 2;
    public int HuntArenasBefore { get; set; }
    public int HuntFollowDelay { get; set; } = 5;
    public bool HuntBossesAimAtHunters { get; set; }
    public bool HuntNoticeBosses { get; set; } = true;
    public bool HuntNoticeTravel { get; set; } = true;
    public bool HuntNoticeProgress { get; set; } = true;
    public int HuntLifelineEvery { get; set; } = 300;
    public int HuntLifelineLasts { get; set; } = 15;
    public int HuntBenchesHeal { get; set; } = 1;
    public int HuntMostDamage { get; set; } = 1;

    /// <summary>
    /// The rules by which the runners of a match play Steel Soul: the same code runs both.
    /// </summary>
    public WorldRules ForRunners() {
        var rules = Clone();
        rules.SilkBase = HuntSilkBase;
        rules.SilkPerDeath = HuntSilkPerDeath;
        rules.CocoonsCarried = HuntCocoonsCarried;
        rules.CanDropCocoon = HuntCanDropCocoon;
        rules.SilkLostByDrop = HuntSilkLostByDrop;
        rules.BenchRevives = HuntBenchRevives;
        rules.Revivals = HuntRevivals;
        rules.SilkOnlyInArea = false;
        rules.MasksLost = 0;
        rules.BindPenalty = false;
        rules.GetUpAfterBoss = HuntGetUpAfterBoss;
        rules.EasiestDifficulty = 0;
        return rules;
    }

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

    /// <summary>A number of seconds, shown as minutes and seconds.</summary>
    public bool IsTime { get; init; }

    /// <summary>Whether it has a meaning beside these other rules. The menus leave it out where not.</summary>
    public Func<WorldRules, bool> Applies { get; init; } = _ => true;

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
        0 when Id == nameof(WorldRules.HuntTimeLimit) => "Off",
        int seconds when IsTime => $"{seconds / 60}:{seconds % 60:00}",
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
            "Off: a cocoon takes over your silk. You hold no more than 3 and cannot use Bind until its player is back."),
        Number(nameof(WorldRules.CocoonsCarried), Reviving, "Cocoons carried at once",
            "How many one player can carry. They fill one after another.", 1, 8, 1),
        Switch(nameof(WorldRules.CanDropCocoon), Reviving, "Allow dropping cocoon",
            "Off: whoever takes a cocoon keeps it until its player is revived. On: double tap Taunt puts it down.")
            with { Applies = rules => rules.Revivals != 0 },
        Number(nameof(WorldRules.SilkLostByDrop), Reviving, "Silk lost when dropping (%)",
            "What a cocoon loses when its carrier puts it down. A full one keeps its silk.", 0, 100, 10)
            with { Applies = rules => rules.Revivals != 0 && rules.CanDropCocoon },
        Switch(nameof(WorldRules.BenchRevives), Reviving, "Benches revive too",
            "Off: a full cocoon has to be brought back to the body of its player. On: resting at any bench does it as well.")
            with { Applies = rules => rules.Revivals != 0 },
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
            "Characters cannot be created with an easier difficulty than this.", 0, 3, 1, ["Any", "Assist", "Easy", "Normal"]),

        // Manhunt
        new(nameof(WorldRules.HuntGoal), Gamemode.Manhunt, "Match", "Goal",
            "What the runners have to do.", 0, 2, 1, ["Reach the Citadel (act 1)", "Finish act 2", "Finish act 3"]),
        new(nameof(WorldRules.HuntLoseBy), Gamemode.Manhunt, "Match", "Runners lose by",
            "Steel Soul: when no runner is alive. Lives: when none has a life left. Clock: only when the time is up.", 0, 2, 1, ["Steel Soul", "Lives", "Clock"]),
        new(nameof(WorldRules.HuntTimeLimit), Gamemode.Manhunt, "Match", "Time limit (minutes)",
            "The hunters win when it is over. 0 is no limit; with \"Clock\" that means 120.", 0, 600, 10, null),
        new(nameof(WorldRules.HuntTimeLostPerDeath), Gamemode.Manhunt, "Match", "Time lost per runner death",
            "Taken from what is left. Only with \"Clock\".", 0, 1800, 30, null) { IsTime = true },
        new(nameof(WorldRules.HuntTeamPick), Gamemode.Manhunt, "Teams", "How teams are picked",
            "Whether players choose, only the host does, or the start draws them.", 0, 2, 1, ["Players choose", "Host decides", "Random"]),
        new(nameof(WorldRules.HuntRandomRunners), Gamemode.Manhunt, "Teams", "Runners, for random teams",
            "", 1, 20, 1, null),
        new(nameof(WorldRules.HuntFirstHunter), Gamemode.Manhunt, "Teams", "First hunter after",
            "The head start of the runners.", 0, 600, 15, null) { IsTime = true },
        new(nameof(WorldRules.HuntNextHunters), Gamemode.Manhunt, "Teams", "Next hunters after",
            "0: all hunters start together. Otherwise one after another with this much time between them.", 0, 300, 15, null) { IsTime = true },
        new(nameof(WorldRules.HuntOrder), Gamemode.Manhunt, "Teams", "Order of the hunters",
            "", 0, 1, 1, ["Random", "Host decides"]),
        new(nameof(WorldRules.HuntLives), Gamemode.Manhunt, "Runners", "Lives per runner",
            "Only with \"Lives\".", 1, 10, 1, null),
        new(nameof(WorldRules.HuntRevivals), Gamemode.Manhunt, "Runners", "Revivals per runner",
            "How often the others can bring a runner back. Only with \"Steel Soul\".", -1, 20, 1, null),
        new(nameof(WorldRules.HuntSilkBase), Gamemode.Manhunt, "Runners", "Silk for a revival",
            "Silk that a runner has to put into the cocoon.", 0, 500, 5, null),
        new(nameof(WorldRules.HuntSilkPerDeath), Gamemode.Manhunt, "Runners", "More silk per further death",
            "", 0, 500, 5, null),
        new(nameof(WorldRules.HuntCocoonsCarried), Gamemode.Manhunt, "Runners", "Cocoons carried at once",
            "How many one runner can carry. They fill one after another.", 1, 8, 1, null),
        new(nameof(WorldRules.HuntCanDropCocoon), Gamemode.Manhunt, "Runners", "Allow dropping cocoon",
            "Off: a runner who takes a cocoon keeps it until its player is revived. On: double tap Taunt puts it down.", 0, 1, 1, null) {
            Applies = rules => rules.ForRunners().Revivals != 0
        },
        new(nameof(WorldRules.HuntSilkLostByDrop), Gamemode.Manhunt, "Runners", "Silk lost when dropping (%)",
            "What a cocoon loses when a runner puts it down. A full one keeps its silk.", 0, 100, 10, null) {
            Applies = rules => rules.ForRunners() is { Revivals: not 0, CanDropCocoon: true }
        },
        new(nameof(WorldRules.HuntBenchRevives), Gamemode.Manhunt, "Runners", "Benches revive too",
            "Off: a full cocoon has to be brought back to the body of its runner. On: resting at any bench does it as well.", 0, 1, 1, null) {
            Applies = rules => rules.ForRunners().Revivals != 0
        },
        new(nameof(WorldRules.HuntGetUpAfterBoss), Gamemode.Manhunt, "Runners", "Get up after a won boss fight",
            "A runner who falls in a boss fight gets up if the other runners win it. Only with \"Steel Soul\".", 0, 1, 1, null),
        new(nameof(WorldRules.HuntOutRunners), Gamemode.Manhunt, "Runners", "Runners who are out",
            "They watch the rest, or become hunters.", 0, 1, 1, ["Spectate", "Infection"]),
        new(nameof(WorldRules.HuntTurnAfter), Gamemode.Manhunt, "Runners", "Infection: time to be revived",
            "A runner who is not revived by then becomes a hunter.", 0, 600, 15, null) { IsTime = true },
        new(nameof(WorldRules.HuntRespawnPerTurned), Gamemode.Manhunt, "Runners", "Infection: longer respawn per turned runner",
            "Added to the respawn time of all hunters.", 0, 60, 5, null) { IsTime = true },
        new(nameof(WorldRules.HuntCurrencyPercent), Gamemode.Manhunt, "Runners", "Runners' rosaries and shards (%)",
            "", 100, 500, 50, null),
        new(nameof(WorldRules.HuntRunnerDifficulty), Gamemode.Manhunt, "Runners", "Difficulty of the runners",
            "", 0, 3, 1, ["Normal", "Easy", "Assist", "Story"]),
        new(nameof(WorldRules.HuntRespawnTime), Gamemode.Manhunt, "Hunters", "Hunter respawn time",
            "", 0, 300, 15, null) { IsTime = true },
        new(nameof(WorldRules.HuntHunterMasks), Gamemode.Manhunt, "Hunters", "Hunter starting masks",
            "", 1, 10, 1, null),
        new(nameof(WorldRules.HuntShareAbilities), Gamemode.Manhunt, "Hunters", "Hunters gain the runners' abilities",
            "Every ability a runner gains goes to all hunters.", 0, 1, 1, null),
        new(nameof(WorldRules.HuntHunterDifficulty), Gamemode.Manhunt, "Hunters", "Difficulty of the hunters",
            "", 0, 3, 1, ["Normal", "Easy", "Assist", "Story"]),
        new(nameof(WorldRules.HuntFriendlyFire), Gamemode.Manhunt, "Hunters", "Hunters can hurt each other",
            "", 0, 1, 1, null),
        new(nameof(WorldRules.HuntEnemiesIgnoreHunters), Gamemode.Manhunt, "Hunters", "Enemies ignore hunters",
            "", 0, 1, 1, null),
        new(nameof(WorldRules.HuntHuntersPerFight), Gamemode.Manhunt, "Boss rooms", "Hunters in one boss fight",
            "How many may be inside at once.", -1, 7, 1, null),
        new(nameof(WorldRules.HuntArenasBefore), Gamemode.Manhunt, "Boss rooms", "Boss rooms before a runner arrives",
            "Closed: hunters cannot go in. Report: the runners are told. Open: no limit.", 0, 2, 1, ["Closed", "Report", "Open"]),
        new(nameof(WorldRules.HuntFollowDelay), Gamemode.Manhunt, "Boss rooms", "Hunters may follow into an arena after",
            "", 0, 30, 5, null) { IsTime = true },
        new(nameof(WorldRules.HuntBossesAimAtHunters), Gamemode.Manhunt, "Boss rooms", "Bosses aim at hunters",
            "", 0, 1, 1, null),
        new(nameof(WorldRules.HuntNoticeBosses), Gamemode.Manhunt, "Notices", "Notices of beaten bosses",
            "", 0, 1, 1, null),
        new(nameof(WorldRules.HuntNoticeTravel), Gamemode.Manhunt, "Notices", "Notices of travel",
            "Bellway and Ventrica rides, with the area.", 0, 1, 1, null),
        new(nameof(WorldRules.HuntNoticeProgress), Gamemode.Manhunt, "Notices", "Notices of progress",
            "Abilities, purchases, levers, bell shrines and fleas.", 0, 1, 1, null),
        new(nameof(WorldRules.HuntLifelineEvery), Gamemode.Manhunt, "Notices", "Hunters can look for the runners every",
            "The map shows where they are. 0 is never.", 0, 3600, 60, null) { IsTime = true },
        new(nameof(WorldRules.HuntLifelineLasts), Gamemode.Manhunt, "Notices", "How long they see them",
            "", 5, 60, 5, null) { IsTime = true },
        new(nameof(WorldRules.HuntBenchesHeal), Gamemode.Manhunt, "Fair play", "Benches heal",
            "", 0, 2, 1, ["Everyone", "Runners", "Nobody"]),
        new(nameof(WorldRules.HuntMostDamage), Gamemode.Manhunt, "Fair play", "Most masks one hit between players takes",
            "", -1, 5, 1, null)
    ];

    private static readonly RulePreset[] SteelSoulPresets = [
        new("standard", "Balanced", "Two revivals per player. Each one costs a mask for good.", () => new WorldRules()),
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

    private static readonly RulePreset[] ManhuntPresets = [
        new("standard", "Classic", "Each runner can be revived once. The hunters win when no runner is alive.", () => new WorldRules()),
        new("staggered", "One by one", "As Classic, but the hunters start one after another.", () => new WorldRules { HuntNextHunters = 90 }),
        new("infection", "Infection", "No revivals: a runner who dies becomes a hunter.", () => new WorldRules {
            HuntRevivals = 0, HuntOutRunners = 1, HuntTurnAfter = 0
        }),
        new("clock", "Against the clock", "Runners always come back, but every death costs them seven minutes of two hours.", () => new WorldRules {
            HuntLoseBy = 2, HuntTimeLimit = 120
        })
    ];

    /// <summary>The first one is the default. None for a gamemode without rules.</summary>
    public static IReadOnlyList<RulePreset> Presets(Gamemode mode) => mode switch {
        Gamemode.SteelSoul => SteelSoulPresets,
        Gamemode.Manhunt => ManhuntPresets,
        _ => []
    };

    public static IEnumerable<RuleInfo> Of(Gamemode mode) => All.Where(r => r.Gamemode == mode);

    /// <summary>Those that have a meaning beside the others.</summary>
    public static IEnumerable<RuleInfo> Of(Gamemode mode, WorldRules rules) => Of(mode).Where(r => r.Applies(rules));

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
        return easier ? $"This world does not allow anything easier than {Find(nameof(WorldRules.EasiestDifficulty))!.Describe(rules)}." : null;
    }

    /// <summary>What stays open in Steel Soul. Everything else is locked, also a setting that is added later.</summary>
    private static readonly HashSet<string> OpenInSteelSoul = [
        nameof(ServerSettings.TeamsEnabled), nameof(ServerSettings.AlwaysShowMapIcons),
        nameof(ServerSettings.OnlyBroadcastMapIconWithCompass), nameof(ServerSettings.DisplayNames),
        nameof(ServerSettings.AllowSkins), nameof(ServerSettings.EnforceVersion)
    ];

    /// <summary>What a match decides. In the lobby everything else is open, during a match it is locked.</summary>
    private static readonly HashSet<string> FixedInManhunt = [
        nameof(ServerSettings.BossDeathMode), nameof(ServerSettings.IsPvpEnabled), nameof(ServerSettings.TeamsEnabled),
        nameof(ServerSettings.AlwaysShowMapIcons), nameof(ServerSettings.OnlyBroadcastMapIconWithCompass),
        nameof(ServerSettings.ReviveInBossFights), nameof(ServerSettings.CatchUpMode),
        nameof(ServerSettings.CatchUpWho), nameof(ServerSettings.GoDownEverywhere)
    ];

    /// <summary>
    /// What can be changed in every world at any time: what the chat tells. A match has it among its rules: chosen in
    /// the lobby, off unless chosen.
    /// </summary>
    private static readonly HashSet<string> AlwaysOpen = SettingCatalog.All
        .Where(s => s.Group == SettingCatalog.Notifications).Select(s => s.Id).ToHashSet();

    /// <param name="inLobby">Whether it is a Manhunt world whose match has not started.</param>
    public static SettingLock LockOf(Gamemode mode, string settingId, bool inLobby = false) => mode switch {
        _ when AlwaysOpen.Contains(settingId) && (mode != Gamemode.Manhunt || inLobby) => SettingLock.Open,
        Gamemode.Manhunt when FixedInManhunt.Contains(settingId) => SettingLock.Fixed,
        Gamemode.Manhunt when !inLobby => SettingLock.Locked,
        Gamemode.SteelSoul when settingId is nameof(ServerSettings.BossDeathMode)
            or nameof(ServerSettings.ReviveInBossFights) or nameof(ServerSettings.CatchUpMode)
            or nameof(ServerSettings.CatchUpWho) or nameof(ServerSettings.GoDownEverywhere) => SettingLock.Fixed,
        Gamemode.SteelSoul when !OpenInSteelSoul.Contains(settingId) => SettingLock.Locked,
        _ => SettingLock.Open
    };

    /// <summary>Give the settings that the gamemode decides their value.</summary>
    public static void ApplyFixed(Gamemode mode, ServerSettings settings) {
        if (mode is Gamemode.SteelSoul or Gamemode.Manhunt) {
            settings.BossDeathMode = (byte) BossDeathMode.Downed;
            // Their own way of bringing somebody back, or none
            settings.ReviveInBossFights = false;
            settings.CatchUpMode = (byte) CatchUpMode.Off;
            settings.GoDownEverywhere = false;
        }

        if (mode != Gamemode.Manhunt) return;

        settings.IsPvpEnabled = true;
        settings.TeamsEnabled = false;
        // The server decides who sees whom on the map
        settings.AlwaysShowMapIcons = true;
        SettingCatalog.Find(nameof(ServerSettings.OnlyBroadcastMapIconWithCompass))?.Write(settings, "false");
    }

    /// <summary>
    /// The settings that have their own default in a gamemode, for a world that is being made: that default, or what
    /// the host has where the gamemode has none of its own.
    /// </summary>
    public static void ApplyModeDefaults(Gamemode mode, ServerSettings into, ServerSettings host) {
        foreach (var setting in SettingCatalog.All.Where(s => AlwaysOpen.Contains(s.Id))) {
            setting.Write(into, mode == Gamemode.Manhunt ? setting.DefaultFor(mode) : setting.Read(host));
        }
    }

    /// <summary>All settings by their ID, as a world stores them.</summary>
    public static Dictionary<string, string> Store(ServerSettings settings) =>
        SettingCatalog.All.ToDictionary(s => s.Id, s => s.Read(settings));

    /// <summary>The stored settings of a world. What it does not know, or no longer fits, keeps the value it has.</summary>
    public static void Restore(IReadOnlyDictionary<string, string> stored, Gamemode mode, ServerSettings into) {
        foreach (var setting in SettingCatalog.All) {
            if (stored.TryGetValue(setting.Id, out var value)) setting.Write(into, value);
            // A world from before notifications could be chosen has what a new one of its gamemode has
            else if (AlwaysOpen.Contains(setting.Id)) setting.Write(into, setting.DefaultFor(mode));
        }

        // A world from before the falloff: Standard takes it, without the cap that was the default then. The rules of the
        // others were made with the world and stay as they were
        if (!stored.ContainsKey(nameof(ServerSettings.HealthScalingFalloffPercent))) {
            if (mode != Gamemode.Standard) into.HealthScalingFalloffPercent = 0;
            else if (into.EnemyHealthScalingMaxPlayers == ServerSettings.OldDefaultHealthCap) {
                into.EnemyHealthScalingMaxPlayers = 0;
            }
        }

        ApplyFixed(mode, into);
    }

    private static RuleInfo Switch(string id, string group, string name, string help) =>
        new(id, Gamemode.SteelSoul, group, name, help, 0, 1, 1, null);

    private static RuleInfo Number(string id, string group, string name, string help, int min, int max, int step) =>
        new(id, Gamemode.SteelSoul, group, name, help, min, max, step, null);
}
