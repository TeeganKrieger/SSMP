// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-29: The texts are in texts.json

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.Client.Reward;
using SSMP.Game.World;
using SSMP.Util;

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
        HuntTeam.Runner => Texts.Get("manhunt.teams.runner"),
        HuntTeam.Hunter => Texts.Get("manhunt.teams.hunter"),
        _ => Texts.Get("manhunt.teams.undecided")
    };

    public static string Teams(HuntTeam team) => team switch {
        HuntTeam.Runner => Texts.Get("manhunt.teams.runners"),
        HuntTeam.Hunter => Texts.Get("manhunt.teams.hunters"),
        _ => Texts.Get("manhunt.teams.undecided")
    };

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
        HuntTeam.Runner => Texts.Get("manhunt.recap.runners_won"),
        HuntTeam.Hunter => Texts.Get("manhunt.recap.hunters_won"),
        _ => Texts.Get("manhunt.recap.no_winner")
    };

    public static string How(HuntEnd end) => end switch {
        HuntEnd.GoalReached => Texts.Get("manhunt.recap.how_goal"),
        HuntEnd.RunnersDead => Texts.Get("manhunt.recap.how_runners"),
        HuntEnd.TimeUp => Texts.Get("manhunt.recap.how_time"),
        HuntEnd.TeamGone => Texts.Get("manhunt.recap.how_team_gone"),
        HuntEnd.Aborted => Texts.Get("manhunt.recap.how_aborted"),
        _ => ""
    };

    /// <summary>The line under the title of a recap: who won, why and after how long.</summary>
    public static string Verdict(HuntRecap recap) {
        var why = recap.End switch {
            HuntEnd.GoalReached => Texts.Get("manhunt.recap.why_goal"),
            HuntEnd.RunnersDead => Texts.Get("manhunt.recap.why_runners"),
            HuntEnd.TimeUp => Texts.Get("manhunt.recap.why_time"),
            HuntEnd.TeamGone => Texts.Get("manhunt.recap.why_team_gone"),
            HuntEnd.Aborted => Texts.Get("manhunt.recap.why_aborted"),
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
        return side == recap.Winner ? Texts.Get("manhunt.match.victory") : Texts.Get("manhunt.match.defeat");
    }

    private static readonly HashSet<string> Abilities = [
        "hasDash", "hasBrolly", "hasWalljump", "hasHarpoonDash", "hasDoubleJump", "hasSuperJump", "hasNeedolin", "hasChargeSlash"
    ];

    private static string Ability(string? field) => field != null && Abilities.Contains(field)
        ? Texts.Get($"manhunt.abilities.{field}")
        : Texts.Get("manhunt.timeline.new_ability");

    private static string Boss(string? flag) =>
        flag != null && BossNames.ByFlag.TryGetValue(flag, out var boss) && boss.Name.Length > 0
            ? boss.Name
            : Texts.Get("manhunt.timeline.a_boss");

    /// <summary>A map zone as a name, for where the game's own names cannot be asked.</summary>
    public static string PlainArea(string zone) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(zone.Replace('_', ' ').ToLowerInvariant());

    /// <summary>One line of the timeline.</summary>
    /// <param name="e">The event.</param>
    /// <param name="area">The name of a map zone, in the player's language if the game is there.</param>
    public static string Sentence(HuntEvent e, Func<string, string>? area = null) {
        var who = e.Who;
        var text = e.Kind switch {
            HuntEventKind.Started => Texts.Get("manhunt.timeline.started"),
            HuntEventKind.HunterSpawned => Texts.Get("manhunt.timeline.hunter_started", ("who", who)),
            HuntEventKind.Kill => string.IsNullOrEmpty(e.By)
                ? Texts.Get("manhunt.timeline.was_killed", ("who", who))
                : Texts.Get("manhunt.timeline.killed_by", ("by", e.By), ("who", who)),
            HuntEventKind.Death => Texts.Get("manhunt.timeline.died", ("who", who)),
            HuntEventKind.Revived => string.IsNullOrEmpty(e.By)
                ? Texts.Get("manhunt.timeline.was_revived", ("who", who))
                : Texts.Get("manhunt.timeline.revived_by", ("by", e.By), ("who", who)),
            HuntEventKind.Turned => Texts.Get("manhunt.timeline.turned", ("who", who)),
            HuntEventKind.BossBeaten => Texts.Get("manhunt.timeline.boss_beaten", ("who", who), ("boss", Boss(e.What))),
            HuntEventKind.AbilityGained => Texts.Get("manhunt.timeline.ability", ("who", who), ("ability", Ability(e.What))),
            HuntEventKind.ActReached => ActReached(e.What, who),
            HuntEventKind.Paused => Texts.Get("manhunt.timeline.paused"),
            HuntEventKind.Resumed => Texts.Get("manhunt.timeline.resumed"),
            HuntEventKind.Lifeline => Texts.Get("manhunt.timeline.lifeline"),
            HuntEventKind.Left => Texts.Get("manhunt.timeline.left", ("who", who)),
            HuntEventKind.Ended => Texts.Get("manhunt.timeline.ended"),
            _ => who
        };
        return string.IsNullOrEmpty(e.Area)
            ? text
            : Texts.Get("manhunt.timeline.in_area", ("event", text), ("area", (area ?? PlainArea)(e.Area!)));
    }

    private static string ActReached(string? what, string who) => int.TryParse(what, out var act)
        ? who.Length == 0
            ? Texts.Get("manhunt.timeline.act", ("act", act))
            : Texts.Get("manhunt.timeline.act_by", ("act", act), ("who", who))
        : who.Length == 0
            ? Texts.Get("manhunt.timeline.goal")
            : Texts.Get("manhunt.timeline.goal_by", ("who", who));

    /// <summary>What the short heads of the recap's tables stand for, where it is not plain.</summary>
    public static string Legend => Texts.Get("manhunt.recap.legend");

    private static readonly (string Head, Func<HuntStats, string> Value)[] RunnerColumns = [
        ("alive", s => Time(s.Survived)), ("deaths", s => Number(s.Deaths)), ("taken", s => Number(s.HitsTaken)),
        ("bosses", s => Number(s.Bosses)), ("skills", s => Number(s.Abilities)), ("rooms", s => Number(s.Rooms)),
        ("near", s => Time(s.Chase)), ("chase", s => Time(s.LongestChase))
    ];

    private static readonly (string Head, Func<HuntStats, string> Value)[] HunterColumns = [
        ("kills", s => Number(s.Kills)), ("deaths", s => Number(s.Deaths)), ("hits", s => Number(s.HitsLanded)),
        ("near", s => Time(s.Chase)), ("chase", s => Time(s.LongestChase))
    ];

    /// <summary>The teams that a recap has a table for.</summary>
    public static readonly HuntTeam[] Sides = [HuntTeam.Runner, HuntTeam.Hunter];

    /// <summary>The heads of the table of a team: only what applies to it.</summary>
    public static string[] Heads(HuntTeam team) =>
        (team == HuntTeam.Runner ? RunnerColumns : HunterColumns)
        .Select(c => Texts.Get("manhunt.recap.columns." + c.Head)).ToArray();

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
