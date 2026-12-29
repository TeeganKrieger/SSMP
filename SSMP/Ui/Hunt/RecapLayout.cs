// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Ui.Hunt;

/// <summary>What an icon on the timeline of a recap stands for; the higher one stands for a bundle.</summary>
internal enum RecapMark { Lifeline, Left, Spawn, Ability, Revival, Turned, Boss, Death, Kill }

/// <summary>A tick of the time axis.</summary>
internal record RecapTick(int At, float X);

/// <summary>A stretch during which a player was in the game, on the side they had then.</summary>
internal record RecapBar(float From, float To, HuntTeam Team);

/// <summary>One thing that can be selected: an icon on a lane, or a line through all of them.</summary>
internal class RecapItem {
    public float X;
    public RecapMark Mark;
    /// <summary>Of a line: its label, empty if the one before it has to speak for it too.</summary>
    public string Label = "";
    /// <summary>Of a line: in which row of labels it stands.</summary>
    public int Level;
    /// <summary>The places of its events in the recap, in the order of time.</summary>
    public List<int> Events = [];
    /// <summary>
    /// The number on a bundle. A hunter's return is not counted beside other things, or a death and the spawn after it
    /// would read as two deaths.
    /// </summary>
    public int Count;
}

internal class RecapLane {
    public string Name = "";
    public HuntTeam Team;
    public bool Turned;
    public List<RecapBar> Bars = [];
    public List<RecapItem> Items = [];
}

/// <summary>
/// Where everything of the timeline of a recap stands: times as places from 0 to the width. No Unity, so that it can
/// be tested.
/// </summary>
internal class RecapLayout {
    /// <summary>The steps of the time axis, in seconds.</summary>
    private static readonly int[] Steps = [15, 30, 60, 120, 300, 600, 900, 1800, 3600];

    /// <summary>The least room between two ticks.</summary>
    private const float TickRoom = 110f;

    public const int LabelRows = 1;

    public int Length;
    public float Width;
    public List<RecapTick> Ticks = [];
    public List<RecapLane> Lanes = [];
    /// <summary>What happened to all: an act completed, a pause.</summary>
    public List<RecapItem> Lines = [];

    public float X(double seconds) => (float) (System.Math.Max(0, System.Math.Min(Length, seconds)) / Length * Width);

    /// <param name="recap">The match.</param>
    /// <param name="width">The width of the time axis.</param>
    /// <param name="icon">The width of an icon: two closer than this are bundled.</param>
    /// <param name="labelWidth">The width of the label of a line.</param>
    public static RecapLayout Build(HuntRecap recap, float width, float icon, Func<string, float> labelWidth) {
        var last = recap.Events.Count == 0 ? 0 : recap.Events.Max(e => e.At);
        var layout = new RecapLayout { Width = width, Length = System.Math.Max(1, System.Math.Max(recap.Length, last)) };

        var step = Steps.FirstOrDefault(s => (float) layout.Length / s * TickRoom <= width);
        if (step == 0) step = Steps[^1] * (int) System.Math.Ceiling(layout.Length * TickRoom / width / Steps[^1]);
        for (var at = 0; at <= layout.Length; at += step) layout.Ticks.Add(new RecapTick(at, layout.X(at)));

        var names = recap.Players.Select(p => p.Name).ToList();
        var order = Enumerable.Range(0, recap.Events.Count).OrderBy(i => recap.Events[i].At).ToList();
        foreach (var player in HuntTexts.Ordered(recap)) {
            var lane = new RecapLane { Name = player.Name, Team = player.Team, Turned = player.Turned };
            lane.Bars = layout.Bars(recap, player);
            var marks = new List<(int Event, RecapMark Mark)>();
            foreach (var i in order) {
                if (MarkOf(recap.Events[i], player.Name, names) is { } mark) marks.Add((i, mark));
            }

            layout.Bundle(recap, lane, marks, icon);
            layout.Lanes.Add(lane);
        }

        layout.AddLines(recap, order, labelWidth);
        return layout;
    }

    private static RecapMark? MarkOf(HuntEvent e, string name, List<string> names) => e.Kind switch {
        HuntEventKind.Kill when e.Who == name => RecapMark.Death,
        HuntEventKind.Kill when e.By == name => RecapMark.Kill,
        HuntEventKind.Death when e.Who == name => RecapMark.Death,
        HuntEventKind.Revived when e.Who == name => RecapMark.Revival,
        HuntEventKind.Turned when e.Who == name => RecapMark.Turned,
        HuntEventKind.BossBeaten when Among(e.Who, names).Contains(name) => RecapMark.Boss,
        HuntEventKind.AbilityGained when e.Who == name => RecapMark.Ability,
        HuntEventKind.HunterSpawned when e.Who == name => RecapMark.Spawn,
        HuntEventKind.Left when e.Who == name => RecapMark.Left,
        HuntEventKind.Lifeline when e.Who == name => RecapMark.Lifeline,
        _ => null
    };

    /// <summary>
    /// The players that a list such as "Anna, Ben" names. The known names are taken whole, so that one with a comma in
    /// it is not cut.
    /// </summary>
    public static List<string> Among(string list, IReadOnlyCollection<string> names) {
        var found = new List<string>();
        var longest = names.Where(n => n.Length > 0).Distinct().OrderByDescending(n => n.Length).ToList();
        var at = 0;
        while (at < list.Length) {
            var name = longest.FirstOrDefault(n => string.CompareOrdinal(list, at, n, 0, n.Length) == 0 &&
                                                   (at + n.Length == list.Length ||
                                                    string.CompareOrdinal(list, at + n.Length, ", ", 0, 2) == 0));
            if (name != null) {
                found.Add(name);
                at += name.Length + 2;
                continue;
            }

            // Somebody unknown: on to the next comma
            var next = list.IndexOf(", ", at, StringComparison.Ordinal);
            if (next < 0) break;

            at = next + 2;
        }

        return found;
    }

    private List<RecapBar> Bars(HuntRecap recap, HuntRecapPlayer player) {
        var turned = player.Turned
            ? recap.Events.FirstOrDefault(e => e.Kind == HuntEventKind.Turned && e.Who == player.Name)?.At
            : null;

        var spans = new List<(int From, int To)>();
        if (player.Spans is { Count: > 0 } pairs) {
            for (var i = 0; i + 1 < pairs.Count; i += 2) {
                spans.Add((pairs[i], pairs[i + 1] < 0 ? Length : pairs[i + 1]));
            }
        } else if (player.Spans == null) {
            // A recap from before the times were noted: a runner from the start, a hunter from the first spawn
            var from = player.Team == HuntTeam.Runner
                ? 0
                : recap.Events.FirstOrDefault(e => e.Kind == HuntEventKind.HunterSpawned && e.Who == player.Name)?.At;
            if (from is { } start) spans.Add((start, Length));
        }

        var bars = new List<RecapBar>();
        foreach (var (from, to) in spans) {
            if (turned is { } at && from < at && to > at) {
                Add(from, at, HuntTeam.Runner);
                Add(at, to, HuntTeam.Hunter);
            } else {
                Add(from, to, turned is { } since && from >= since ? HuntTeam.Hunter : player.Team);
            }
        }

        return bars;

        void Add(int from, int to, HuntTeam team) {
            var start = X(from);
            // A moment in the game still shows
            var end = System.Math.Max(X(to), System.Math.Min(Width, start + 2f));
            bars.Add(new RecapBar(start, end, team));
        }
    }

    private void Bundle(HuntRecap recap, RecapLane lane, List<(int Event, RecapMark Mark)> marks, float icon) {
        RecapItem? open = null;
        foreach (var (index, mark) in marks) {
            var x = System.Math.Max(icon / 2f, System.Math.Min(Width - icon / 2f, X(recap.Events[index].At)));
            if (open == null || x - open.X >= icon) {
                open = new RecapItem { X = x, Mark = mark };
                lane.Items.Add(open);
            } else if (mark > open.Mark) {
                open.Mark = mark;
            }

            open.Events.Add(index);
            if (mark != RecapMark.Spawn) open.Count++;
        }

        // Spawns alone
        foreach (var item in lane.Items.Where(i => i.Count == 0)) item.Count = item.Events.Count;
    }

    private void AddLines(HuntRecap recap, List<int> order, Func<string, float> labelWidth) {
        var ends = new float[LabelRows];
        for (var i = 0; i < ends.Length; i++) ends[i] = float.MinValue;

        foreach (var index in order) {
            var e = recap.Events[index];
            var label = e.Kind switch {
                HuntEventKind.ActReached => int.TryParse(e.What, out var act) ? Texts.Get("manhunt.recap.act_label", ("act", act)) : Texts.Get("manhunt.recap.goal_label"),
                HuntEventKind.Paused => Texts.Get("manhunt.recap.pause_label"),
                _ => null
            };
            if (label == null) continue;

            var x = X(e.At);
            var wide = labelWidth(label);
            var left = System.Math.Max(0f, System.Math.Min(Width - wide, x - wide / 2f));
            var level = Array.FindIndex(ends, end => left >= end + 6f);
            var before = Lines.LastOrDefault();
            // Two at one place are one; with no room for another label, the line before speaks for both
            if (before != null && (x - before.X < 8f || level < 0 && x - before.X < wide)) {
                before.Events.Add(index);
                continue;
            }

            var item = new RecapItem { X = x, Events = [index] };
            if (level >= 0) {
                item.Label = label;
                item.Level = level;
                ends[level] = left + wide;
            }

            Lines.Add(item);
        }
    }

    #region Selection

    /// <summary>Row -1 is the lines through all, the others are the lanes.</summary>
    public List<RecapItem> Row(int row) =>
        row < 0 ? Lines : row < Lanes.Count ? Lanes[row].Items : [];

    /// <summary>The same place, or the nearest one that there is.</summary>
    public (int Row, int Item) Valid(int row, int item) {
        if (Row(row).Count > 0) return (row, System.Math.Max(0, System.Math.Min(item, Row(row).Count - 1)));

        for (var r = -1; r < Lanes.Count; r++) {
            if (Row(r).Count > 0) return (r, 0);
        }

        return (0, 0);
    }

    /// <summary>
    /// Left and right along a row, through every event of a bundle, up and down to the next row that has something, to
    /// what stands nearest in time. Null where there is nothing further, so that the page moves on.
    /// </summary>
    public (int Row, int Item, int Event)? Move(int row, int item, int @event, int x, int y) {
        var items = Row(row);
        if (items.Count == 0) return null;

        if (x != 0) {
            if (@event + x >= 0 && @event + x < items[item].Events.Count) return (row, item, @event + x);
            if (item + x < 0 || item + x >= items.Count) return null;

            return (row, item + x, x > 0 ? 0 : items[item + x].Events.Count - 1);
        }

        var from = items[item].X;
        for (var next = row + y; next >= -1 && next < Lanes.Count; next += y) {
            var there = Row(next);
            if (there.Count == 0) continue;

            var best = 0;
            for (var i = 1; i < there.Count; i++) {
                if (System.Math.Abs(there[i].X - from) < System.Math.Abs(there[best].X - from)) best = i;
            }

            return (next, best, 0);
        }

        return null;
    }

    #endregion
}
