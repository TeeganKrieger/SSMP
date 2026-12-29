// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Ui.World;
using UnityEngine;
using UnityEngine.UI;
using W = SSMP.Ui.World.WorldWidgets;
using SSMP.Util;

namespace SSMP.Ui.Hunt;

/// <summary>
/// Two highlights of a recap side by side. All of a recap are written in one size, the largest at which each of them
/// fits its half.
/// </summary>
internal class RecapHighlights : IPageBlock {
    private const int Size = 36;
    private const float Inset = 70f;
    private const float Between = 40f;

    private readonly IReadOnlyList<string> _all;
    private readonly int _first;

    public RecapHighlights(IReadOnlyList<string> all, int first) {
        _all = all;
        _first = first;
    }

    public int Lines => 1;

    public void Draw(RectTransform box, bool focused, Font? font, Action<RectTransform, Func<bool>> target) {
        var width = box.sizeDelta.x;
        var half = (width - Inset * 2f - Between) / 2f;
        var size = Size;
        foreach (var highlight in _all) {
            var measure = W.Line(box, "", 0f, 0f, half, 50f, Size, Color.clear);
            if (font != null) measure.font = font;
            measure.text = highlight;
            var wide = measure.preferredWidth;
            if (wide > half) size = System.Math.Min(size, Mathf.FloorToInt(Size * half / wide));
            measure.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(measure.gameObject);
        }

        for (var i = 0; i < 2 && _first + i < _all.Count; i++) {
            var x = -width / 2f + Inset + half / 2f + i * (half + Between);
            WorldScreen.Label(box, _all[_first + i], x, 0f, half, 50f, size, focused ? W.Gold : W.Plain, font,
                TextAnchor.MiddleLeft);
        }
    }

    public bool Move(int x, int y) => false;

    public string Describe() => "    " + string.Join(" | ", _all.Skip(_first).Take(2));
}

/// <summary>
/// The timeline of a recap: who was in the game when and what they did, along the time of the match. One event is
/// selected, and its sentence stands under the timeline. Lives as long as its recap, so that the selection stays when
/// the page is drawn anew.
/// </summary>
internal class RecapView : IPageBlock {
    private const float LineStep = 64f;
    private const float VerdictHeight = 44f;
    private const float LabelRow = 28f;
    private const float LabelGap = 8f;
    private const float AxisHeight = 28f;
    private const float SentenceHeight = 46f;
    /// <summary>The lanes take no more than this together, so that the block fits on the page.</summary>
    private const float LanesRoom = 300f;
    /// <summary>From <see cref="Crowd"/> players on the lanes are lower, so that the highlights stay in view.</summary>
    private const float CrowdRoom = 228f;
    private const int Crowd = 6;
    private const float MostLane = 50f;
    private const float NameRoom = 230f;
    private const float Inset = 30f;
    private const float LabelLetter = 13f;

    private static readonly Color Track = new(1f, 1f, 1f, 0.1f);
    private static readonly Color Grid = new(1f, 1f, 1f, 0.13f);
    private static readonly Color Act = new(1f, 0.85f, 0.6f, 0.6f);
    private static readonly Color Dark = new(0.05f, 0.05f, 0.06f, 0.92f);
    /// <summary>Behind a death: the grey of the broken mask is lost on a dark disc.</summary>
    private static readonly Color Blood = new(0.45f, 0.08f, 0.08f, 0.96f);

    public static string HelpText => Texts.Get("manhunt.recap.events_help");

    public readonly int Match;

    private readonly HuntRecap _recap;
    private readonly Func<string, string> _area;
    private RecapLayout _layout;

    private int _row;
    private int _item;
    private int _event;

    public RecapView(HuntRecap recap, Func<string, string> area) {
        _recap = recap;
        _area = area;
        Match = recap.Match;
        _layout = Build(1100f, LaneHeight);
        (_row, _item) = _layout.Valid(0, 0);
    }

    private float LaneHeight => Mathf.Min(
        MostLane, (_recap.Players.Count >= Crowd ? CrowdRoom : LanesRoom) / System.Math.Max(1, _recap.Players.Count)
    );

    private float IconSize => IconFor(LaneHeight);

    private static float IconFor(float lane) => Mathf.Min(40f, lane - 1f);

    private float Height => VerdictHeight + LabelGap + LabelRow * RecapLayout.LabelRows + AxisHeight +
                            LaneHeight * _recap.Players.Count + SentenceHeight;

    public int Lines => Mathf.CeilToInt(Height / LineStep);

    private RecapLayout Build(float width, float lane) =>
        RecapLayout.Build(_recap, width, IconFor(lane) + 2f, label => label.Length * LabelLetter);

    public void Draw(RectTransform box, bool focused, Font? font, Action<RectTransform, Func<bool>> target) {
        var width = box.sizeDelta.x;
        var plot = width - NameRoom - Inset * 2f;
        if (System.Math.Abs(_layout.Width - plot) > 0.5f) {
            _layout = Build(plot, LaneHeight);
            (_row, _item) = _layout.Valid(_row, _item);
        }

        var lane = LaneHeight;
        var icon = IconSize;
        var top = box.sizeDelta.y / 2f;
        var left = -width / 2f + Inset + NameRoom;

        Text(box, HuntTexts.Verdict(_recap), 0f, top - VerdictHeight / 2f, width, 40f, 34, W.Gold, font);
        var labels = top - VerdictHeight - LabelGap;
        var lanes = labels - LabelRow * RecapLayout.LabelRows;
        var bottom = lanes - lane * _layout.Lanes.Count;
        // Below the lanes, so that no line of an act runs through a time
        var axis = bottom - AxisHeight / 2f;

        foreach (var tick in _layout.Ticks) {
            var x = left + tick.X;
            W.Box(box, "Tick", x, (lanes + bottom) / 2f, 2f, lanes - bottom, Grid);
            Text(box, HuntTexts.Time(tick.At), x, axis, 100f, AxisHeight, 24, W.Faint, font);
        }

        for (var i = 0; i < _layout.Lanes.Count; i++) {
            var data = _layout.Lanes[i];
            var y = lanes - lane * (i + 0.5f);
            var name = W.Line(box, data.Name, -width / 2f + Inset + (NameRoom - 20f) / 2f, y, NameRoom - 20f, lane,
                Mathf.RoundToInt(Mathf.Min(28f, lane - 6f)), HuntUi.ColorOf(data.Team), TextAnchor.MiddleLeft);
            if (font != null) name.font = font;
            W.Fit(name, data.Name, NameRoom - 20f);
            W.Box(box, "Track", left + plot / 2f, y, plot, 4f, Track);
            foreach (var bar in data.Bars) {
                var color = HuntUi.ColorOf(bar.Team);
                color.a = 0.55f;
                W.Box(box, "Bar", left + (bar.From + bar.To) / 2f, y, bar.To - bar.From, lane * 0.42f, color);
            }
        }

        foreach (var line in _layout.Lines) {
            var x = left + line.X;
            var selected = _row < 0 && _layout.Lines.Count > _item && _layout.Lines[_item] == line;
            var color = selected ? W.Gold : Act;
            var high = labels - LabelRow * line.Level;
            var from = line.Label.Length > 0 ? high - LabelRow : lanes;
            W.Box(box, "Line", x, (from + bottom) / 2f, selected ? 5f : 2f, from - bottom, color);
            if (line.Label.Length == 0) continue;

            var wide = line.Label.Length * LabelLetter;
            var at = Mathf.Clamp(x, left + wide / 2f, left + plot - wide / 2f);
            Text(box, line.Label, at, high - LabelRow / 2f, wide + 20f, LabelRow, 26, color, font);
        }

        // What two players took part in, such as a kill, is ringed on both lanes
        var chosen = _layout.Row(_row);
        var picked = _row >= 0 && _item < chosen.Count
            ? chosen[_item].Events[System.Math.Max(0, System.Math.Min(_event, chosen[_item].Events.Count - 1))]
            : -1;

        // Icons last, so that they lie over every line
        for (var row = -1; row < _layout.Lanes.Count; row++) {
            var items = _layout.Row(row);
            for (var i = 0; i < items.Count; i++) {
                var item = items[i];
                var at = row;
                var index = i;
                var y = lanes - lane * (row + 0.5f);
                var selected = row == _row && i == _item || row >= 0 && item.Events.Contains(picked);
                RectTransform mark;
                if (row < 0) {
                    // A line is pointed at by its label
                    var high = labels - LabelRow * item.Level - LabelRow / 2f;
                    mark = W.Empty(box, "Item", left + item.X, item.Label.Length > 0 ? high : lanes,
                        System.Math.Max(24f, item.Label.Length * LabelLetter), LabelRow);
                } else {
                    mark = Icon(box, item, left + item.X, y, icon, selected, font);
                }

                target(mark, () => {
                    if (_row == at && _item == index) return false;

                    (_row, _item, _event) = (at, index, 0);
                    return true;
                });
            }
        }

        var sentence = Text(box, Selected(), 0f, bottom - AxisHeight - SentenceHeight / 2f, width - Inset * 2f, 44f, 32,
            focused ? W.Gold : W.Plain, font);
        sentence.name = "Sentence";
    }

    private RectTransform Icon(Transform box, RecapItem item, float x, float y, float size, bool selected,
        Font? font) {
        var fill = item.Mark == RecapMark.Death ? Blood : Dark;
        // The selected one is larger and ringed, to be found on a small screen too
        if (selected) size += 6f;
        var back = Picture(box, "Item", x, y, size, RecapIcons.Disc, selected ? W.Gold : fill);
        if (selected) Picture(back, "Inner", 0f, 0f, size - 8f, RecapIcons.Disc, fill);

        var game = RecapIcons.Game(item.Mark, First(item));
        // The game's pictures have room around them in their rectangles, the drawn shapes too
        var share = game == null ? 0.74f : item.Mark == RecapMark.Boss ? 0.94f : 0.82f;
        Picture(back, "Mark", 0f, 0f, size * share, game != null ? game : RecapIcons.Of(item.Mark), W.Plain);
        if (item.Count < 2) return back;

        var count = Picture(back, "Count", size * 0.3f, -size * 0.22f, size * 0.62f, RecapIcons.Disc, W.Gold);
        Text(count, item.Count.ToString(), 0f, 0f, size, size * 0.62f, Mathf.RoundToInt(size * 0.48f), Dark,
            font);
        return back;
    }

    /// <summary>The first event of a bundle that is of the kind its icon shows, for the picture.</summary>
    private HuntEvent? First(RecapItem item) {
        var kind = item.Mark switch {
            RecapMark.Boss => HuntEventKind.BossBeaten,
            RecapMark.Ability => HuntEventKind.AbilityGained,
            _ => (HuntEventKind?) null
        };
        return kind == null ? null : item.Events.Select(i => _recap.Events[i]).FirstOrDefault(e => e.Kind == kind);
    }

    private static RectTransform Picture(Transform parent, string name, float x, float y, float size, Sprite sprite,
        Color color) {
        var rect = W.Box(parent, name, x, y, size, size, color);
        var image = rect.GetComponent<Image>();
        image.sprite = sprite;
        image.preserveAspect = true;
        return rect;
    }

    private static Text Text(Transform parent, string content, float x, float y, float width, float height, int size,
        Color color, Font? font) =>
        WorldScreen.Label(parent, content, x, y, width, height, size, color, font);

    /// <summary>The sentence of the selected event, with its time and place in its bundle.</summary>
    private string Selected() {
        var items = _layout.Row(_row);
        if (_item >= items.Count) return "";

        var events = items[_item].Events;
        var at = System.Math.Max(0, System.Math.Min(_event, events.Count - 1));
        var e = _recap.Events[events[at]];
        var of = events.Count > 1 ? Texts.Get("manhunt.recap.event_number", ("number", at + 1), ("count", events.Count)) : "";
        return $"{of}{HuntTexts.Time(e.At)}  {HuntTexts.Sentence(e, _area)}";
    }

    public bool Move(int x, int y) {
        if (_layout.Move(_row, _item, _event, x, y) is { } next) {
            (_row, _item, _event) = next;
            return true;
        }

        // Left and right never lead away from the timeline
        return x != 0;
    }

    public string Describe() {
        var lanes = _layout.Lanes.Select((l, i) =>
            $"    {l.Name} [{l.Team}{(l.Turned ? ", turned" : "")}] bars={l.Bars.Count} items=" +
            string.Join(" ", l.Items.Select(t => t.Count > 1 ? $"{t.Mark}x{t.Count}" : t.Mark.ToString())) +
            (i == _row ? " <" : ""));
        return $"    {HuntTexts.Verdict(_recap)}\n    lines={string.Join(" ", _layout.Lines.Select(l => l.Label))}\n" +
               string.Join("\n", lanes) + $"\n    selected={Selected()}";
    }
}
