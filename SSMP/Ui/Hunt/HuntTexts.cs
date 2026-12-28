// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.Client.Reward;
using SSMP.Game.World;

namespace SSMP.Ui.Hunt;

/// <summary>
/// The texts of a Manhunt match, for the menus, the HUD and the web page. Uses no game code, a standalone server
/// reads it too.
/// </summary>
internal static class HuntTexts {
    /// <summary>
    /// The colours of the teams: blue and orange, which stay apart with every kind of colour blindness. Teams are
    /// also always named in words.
    /// </summary>
    public const string RunnerColor = "#66C2FF";

    public const string HunterColor = "#FF9A3C";

    public static string Team(HuntTeam team) => team switch {
        HuntTeam.Runner => "Runner",
        HuntTeam.Hunter => "Hunter",
        _ => "Undecided"
    };

    public static string Teams(HuntTeam team) => team == HuntTeam.None ? "Undecided" : Team(team) + "s";

    /// <summary>"3:07", or "1:02:09" from an hour on.</summary>
    public static string Time(double seconds) {
        var all = (int) System.Math.Max(0, seconds);
        return all >= 3600
            ? $"{all / 3600}:{all / 60 % 60:00}:{all % 60:00}"
            : $"{all / 60}:{all % 60:00}";
    }

    /// <summary>For countdowns: rounded up, so that it never shows 0:00 while it still waits.</summary>
    public static string Left(double seconds) => Time(System.Math.Ceiling(System.Math.Max(0, seconds)));

    public static string Goal(WorldRules rules) =>
        RuleCatalog.Find(nameof(WorldRules.HuntGoal))?.Describe(rules) ?? "";

    public static string Winner(HuntRecap recap) => recap.Winner switch {
        HuntTeam.Runner => "The runners have won",
        HuntTeam.Hunter => "The hunters have won",
        _ => "No winner"
    };

    public static string How(HuntEnd end) => end switch {
        HuntEnd.GoalReached => "The goal was reached.",
        HuntEnd.RunnersDead => "No runner is left.",
        HuntEnd.TimeUp => "The time is up.",
        HuntEnd.TeamGone => "A team was gone for too long.",
        HuntEnd.Aborted => "The match was ended early.",
        _ => ""
    };

    /// <summary>The line under the title of a recap: who won, why and after how long.</summary>
    public static string Verdict(HuntRecap recap) {
        var why = recap.End switch {
            HuntEnd.GoalReached => "the goal was reached",
            HuntEnd.RunnersDead => "all runners fell",
            HuntEnd.TimeUp => "the time is up",
            HuntEnd.TeamGone => "a team was gone for too long",
            HuntEnd.Aborted => "the match was ended early",
            _ => ""
        };
        return string.Join(" - ", new[] { Winner(recap), why, Time(recap.Length) }.Where(p => p.Length > 0));
    }

    /// <summary>
    /// "VICTORY" or "DEFEAT" for the player of this name, a turned runner being a hunter. Who had no part in the match,
    /// or a match without a winner, reads who won.
    /// </summary>
    public static string Title(HuntRecap recap, string? name) {
        var own = recap.Players.FirstOrDefault(p => p.Name == name);
        if (recap.Winner == HuntTeam.None || own == null || own.Team == HuntTeam.None) return Winner(recap);

        var side = own.Turned ? HuntTeam.Hunter : own.Team;
        return side == recap.Winner ? "VICTORY" : "DEFEAT";
    }

    private static readonly Dictionary<string, string> Abilities = new() {
        ["hasDash"] = "Swift Step",
        ["hasBrolly"] = "Drifter's Cloak",
        ["hasWalljump"] = "Cling Grip",
        ["hasHarpoonDash"] = "Clawline",
        ["hasDoubleJump"] = "Faydown Cloak",
        ["hasSuperJump"] = "Silk Soar",
        ["hasNeedolin"] = "Needolin",
        ["hasChargeSlash"] = "Needle Strike"
    };

    private static string Ability(string? field) =>
        field != null && Abilities.TryGetValue(field, out var name) ? name : "a new ability";

    private static string Boss(string? flag) =>
        flag != null && BossNames.ByFlag.TryGetValue(flag, out var boss) && boss.Name.Length > 0
            ? boss.Name
            : "a boss";

    /// <summary>A map zone as a name, for where the game's own names cannot be asked.</summary>
    public static string PlainArea(string zone) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(zone.Replace('_', ' ').ToLowerInvariant());

    /// <summary>One line of the timeline.</summary>
    /// <param name="e">The event.</param>
    /// <param name="area">The name of a map zone, in the player's language if the game is there.</param>
    public static string Sentence(HuntEvent e, Func<string, string>? area = null) {
        var who = e.Who;
        var text = e.Kind switch {
            HuntEventKind.Started => "The match started",
            HuntEventKind.HunterSpawned => $"{who} started hunting",
            HuntEventKind.Kill => string.IsNullOrEmpty(e.By) ? $"{who} was killed" : $"{e.By} killed {who}",
            HuntEventKind.Death => $"{who} died",
            HuntEventKind.Revived => string.IsNullOrEmpty(e.By) ? $"{who} was revived" : $"{e.By} revived {who}",
            HuntEventKind.Turned => $"{who} became a hunter",
            HuntEventKind.BossBeaten => $"{who} beat {Boss(e.What)}",
            HuntEventKind.AbilityGained => $"{who} got {Ability(e.What)}",
            HuntEventKind.ActReached => (int.TryParse(e.What, out var act) ? $"Act {act} completed" : "Goal reached") +
                                        (who.Length == 0 ? "" : $" by {who}"),
            HuntEventKind.Paused => "Paused",
            HuntEventKind.Resumed => "Resumed",
            HuntEventKind.Lifeline => "The hunters looked for the runners",
            HuntEventKind.Left => $"{who} left",
            HuntEventKind.Ended => "The match ended",
            _ => who
        };
        return string.IsNullOrEmpty(e.Area) ? text : $"{text} ({(area ?? PlainArea)(e.Area!)})";
    }

    /// <summary>What the short heads of the recap's tables stand for, where it is not plain.</summary>
    public const string Legend = "Near: time beside the other team. Chase: longest chase.";

    private static readonly (string Head, Func<HuntStats, string> Value)[] RunnerColumns = [
        ("Alive", s => Time(s.Survived)), ("Deaths", s => Number(s.Deaths)), ("Taken", s => Number(s.HitsTaken)),
        ("Bosses", s => Number(s.Bosses)), ("Skills", s => Number(s.Abilities)), ("Rooms", s => Number(s.Rooms)),
        ("Near", s => Time(s.Chase)), ("Chase", s => Time(s.LongestChase))
    ];

    private static readonly (string Head, Func<HuntStats, string> Value)[] HunterColumns = [
        ("Kills", s => Number(s.Kills)), ("Deaths", s => Number(s.Deaths)), ("Hits", s => Number(s.HitsLanded)),
        ("Near", s => Time(s.Chase)), ("Chase", s => Time(s.LongestChase))
    ];

    /// <summary>The teams that a recap has a table for.</summary>
    public static readonly HuntTeam[] Sides = [HuntTeam.Runner, HuntTeam.Hunter];

    /// <summary>The heads of the table of a team: only what applies to it.</summary>
    public static string[] Heads(HuntTeam team) =>
        (team == HuntTeam.Runner ? RunnerColumns : HunterColumns).Select(c => c.Head).ToArray();

    /// <summary>A player's line of that table.</summary>
    public static string[] Values(HuntTeam team, HuntRecapPlayer player) =>
        (team == HuntTeam.Runner ? RunnerColumns : HunterColumns).Select(c => c.Value(team == HuntTeam.Runner ? player.AsRunner : player.Stats))
            .ToArray();

    /// <summary>The players of a table: who turned stands in both.</summary>
    public static List<HuntRecapPlayer> Members(HuntRecap recap, HuntTeam team) =>
        Ordered(recap).Where(p => p.Team == team || p.Turned).ToList();

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Recap players: runners first, the best of each team first.</summary>
    public static IEnumerable<HuntRecapPlayer> Ordered(HuntRecap recap) => recap.Players
        .OrderBy(p => p.Team)
        .ThenByDescending(p => p.AllKills)
        .ThenByDescending(p => p.AsRunner.Survived);
}
