// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: Lines for rescued fleas; the news of the chat
// 2026-12-29: Lines for rung bell shrines; no line for the offer of a wish

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using SSMP.Game.Client.Reward;
using SSMP.Game.History;
using SSMP.Ui.Chat;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using SSMP.Util;

namespace SSMP.Game.Client.History;

/// <summary>
/// The History page as lines: newest first, under a heading per day, each entry as one sentence in the player's words.
/// An entry whose thing has no name is left out; a flag or object name is never shown.
/// </summary>
internal static class HistoryText {
    /// <summary>The white signs of the inventory's panes, for lines without a picture of their own.</summary>
    internal enum Sign {
        Inventory,
        Tools,
        Tasks,
        Journal,
        Map
    }

    internal class Line {
        public bool Heading;
        public string Text = "";
        public string Time = "";

        /// <summary>The thing's own picture, looked for only when the line comes into view. Null: the sign.</summary>
        public Lazy<Sprite?>? Icon;

        public Sign Sign;
    }

    /// <summary>Seconds in which two entries that read the same are one (a boss with two flags).</summary>
    private const long SameSeconds = 120;

    /// <summary>The boss messages' own look-up of the game's journal, so that both say the same name.</summary>
    private static readonly MethodInfo? JournalName =
        typeof(BossNews).GetMethod("JournalName", BindingFlags.NonPublic | BindingFlags.Static);

    public static List<Line> Build(IEnumerable<HistoryEntry> entries, DateTime now) {
        var lines = new List<Line>();
        var day = DateTime.MinValue;
        var last = "";
        string? lastComing = null;
        var lastTime = 0L;

        foreach (var entry in entries.OrderByDescending(e => e.Time).ThenByDescending(e => e.Id)) {
            Line line;
            try {
                var sentence = Sentence(entry);
                if (sentence == null) continue;

                if (sentence == last && lastTime - entry.Time < SameSeconds) continue;
                last = sentence;
                lastTime = entry.Time;

                var when = DateTimeOffset.FromUnixTimeSeconds(entry.Time).ToLocalTime().DateTime;
                if (when.Date != day) {
                    day = when.Date;
                    lines.Add(new Line { Heading = true, Text = Day(day, now.Date) });
                }

                // Somebody who comes and goes several times in a row is one line, the latest
                var coming = entry.Kind is HistoryKind.Joined or HistoryKind.Left;
                if (coming && lines.Count > 0 && !lines[^1].Heading && lastComing == entry.Players) continue;

                lastComing = coming ? entry.Players : null;

                var note = coming ? "" : entry.Mark switch {
                    HistoryMark.Away => Texts.Get("history.away"),
                    HistoryMark.BeforeYouJoined => Texts.Get("history.before_joined"),
                    _ => ""
                };
                // The text mesh takes the smaller alpha of the tag and the text, so the note fades with the page
                if (note.Length > 0) sentence += $" <color=#9A9A9A>{note.Trim()}</color>";

                line = new Line {
                    Text = sentence, Time = when.ToString("HH:mm", CultureInfo.InvariantCulture),
                    Icon = new Lazy<Sprite?>(() => Icon(entry)), Sign = SignOf(entry.Kind)
                };
            } catch (Exception e) {
                Logger.Debug($"History entry {entry.Kind} {entry.Subject} left out: {e.Message}");
                continue;
            }

            lines.Add(line);
        }

        return lines;
    }

    /// <summary>A name in a line of the news, with the place of its picture before it.</summary>
    private static string M(string name) => NewsTables.Marked(name, ChatBox.IconMarker);

    /// <summary>
    /// A line of the chat news and its picture: the same names and pictures as on the page. The line has
    /// <see cref="ChatBox.IconMarker"/> before the name that the picture belongs to. Null where the thing has no name
    /// here.
    /// </summary>
    public static (string Text, Sprite? Icon)? News(NewsKind kind, string subject, string players) {
        players = players.Replace("<", "").Replace(">", "");
        var icon = new HistoryEntry { Subject = subject };
        try {
            switch (kind) {
                case NewsKind.Flea: {
                    if (!WorldEvents.Fleas.TryGetValue(subject, out var flea)) return null;

                    var count = FleaCount(subject);
                    var word = M(Texts.Get("chat_news.word_flea"));
                    var text = count is not { } c
                        ? Texts.Get("chat_news.flea", ("players", players), ("flea", word), ("area", flea.Area))
                        : Texts.Get(c.Saved >= c.Total ? "chat_news.flea_last" : "chat_news.flea_count",
                            ("players", players), ("flea", word), ("area", flea.Area), ("saved", c.Saved), ("total", c.Total));
                    icon.Kind = HistoryKind.Flea;
                    return (text, Icon(icon) ?? PaneSign(InventoryPaneList.PaneTypes.Inv));
                }
                case NewsKind.World when NewsTables.BellPlaces.TryGetValue(subject, out var shrine):
                    return (Texts.Get("chat_news.bell", ("players", players), ("bell_shrine", M(Texts.Get("chat_news.word_bell_shrine"))), ("shrine", shrine)),
                        PaneSign(InventoryPaneList.PaneTypes.Map));
                case NewsKind.World:
                    return WorldEvents.Opened.TryGetValue(subject, out var place)
                        ? (Texts.Get("chat_news.opened", ("players", players), ("place", M(place))), PaneSign(InventoryPaneList.PaneTypes.Map))
                        : null;
                case NewsKind.Act:
                    return NewsTables.Acts.TryGetValue(subject, out var act)
                        ? (M(act), PaneSign(InventoryPaneList.PaneTypes.Map))
                        : null;
                case NewsKind.Gauntlet:
                    return NewsTables.Areas.TryGetValue(subject.Substring(subject.IndexOf('|') + 1), out var area)
                        ? (Texts.Get("chat_news.gauntlet", ("players", players), ("gauntlet", M(Texts.Get("chat_news.word_gauntlet"))), ("area", area)), PaneSign(InventoryPaneList.PaneTypes.Journal))
                        : null;
                case NewsKind.Wish: {
                    string? name = Wish(subject)?.DisplayName;
                    if (string.IsNullOrEmpty(name)) return null;

                    icon.Kind = HistoryKind.Wish;
                    return (Texts.Get("chat_news.wish", ("players", players), ("wish", M($"\"{name}\""))),
                        Icon(icon) ?? PaneSign(InventoryPaneList.PaneTypes.Quests));
                }
                case NewsKind.Ability: {
                    if (!NewsTables.Abilities.TryGetValue(subject, out var ability)) return null;

                    return (Texts.Get("chat_news.got", ("players", players), ("thing", M(ability))),
                        RewardIcons.For("pd:" + subject) ?? PaneSign(InventoryPaneList.PaneTypes.Inv));
                }
                case NewsKind.Crest: {
                    var crest = ToolItemManager.GetCrestByName(subject);
                    string? name = crest == null ? null : crest.DisplayName;
                    if (string.IsNullOrEmpty(name)) return null;

                    return (Texts.Get("chat_news.crest", ("players", players), ("crest", M(name))),
                        RewardIcons.For("crest:" + subject) ?? PaneSign(InventoryPaneList.PaneTypes.Tools));
                }
                case NewsKind.Tool: {
                    var tool = ToolItemManager.GetToolByName(subject);
                    string? name = tool == null ? null : tool.GetPopupName();
                    if (string.IsNullOrEmpty(name)) return null;

                    return (Texts.Get("chat_news.got", ("players", players), ("thing", M(name))),
                        RewardIcons.For("tool:" + subject) ?? PaneSign(InventoryPaneList.PaneTypes.Tools));
                }
                case NewsKind.Upgrade: {
                    var what = subject.Split(':')[0];
                    var text = what switch {
                        "masks" => Texts.Get("chat_news.mask", ("players", players), ("mask", M(Texts.Get("chat_news.word_mask")))),
                        "spool" => Texts.Get("chat_news.spool", ("players", players), ("silk_spool", M(Texts.Get("chat_news.word_silk_spool")))),
                        "heart" => Texts.Get("chat_news.heart", ("players", players), ("silk_heart", M(Texts.Get("chat_news.word_silk_heart")))),
                        "needle" => Texts.Get("chat_news.needle", ("players", players), ("needle", M(Texts.Get("chat_news.word_needle")))),
                        _ => null
                    };
                    if (text == null) return null;

                    icon.Kind = HistoryKind.Upgrade;
                    return (text, Icon(icon) ?? PaneSign(InventoryPaneList.PaneTypes.Tools));
                }
                default:
                    return null;
            }
        } catch (Exception e) {
            Logger.Debug($"News {kind} {subject} left out: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// The fleas saved and all there are, by the game's own counter, with the one of this flag counted as saved. Null
    /// where the game does not tell.
    /// </summary>
    private static (int Saved, int Total)? FleaCount(string flag) {
        var counter = GlobalSettings.Gameplay.FleasCollectedCounter;
        var counts = counter?.GetType().GetMethod("GetCounts", BindingFlags.NonPublic | BindingFlags.Instance);
        if (counts == null || PlayerData.instance == null) return null;

        var values = new object[] { 0, 0 };
        counts.Invoke(counter, values);
        var saved = (int) values[0] + (PlayerData.instance.GetBool(flag) ? 0 : 1);
        var total = (int) values[1];
        return total > 0 ? (System.Math.Min(saved, total), total) : null;
    }

    /// <summary>The white sign of one of the inventory's panes.</summary>
    public static Sprite? PaneSign(InventoryPaneList.PaneTypes type) {
        var list = InventoryPaneList._instance;
        var pane = list == null ? null : list.GetPane(type);
        return pane == null ? null : pane.ListIcon;
    }

    private static string Day(DateTime day, DateTime today) {
        if (day == today) return Texts.Get("history.today");
        if (day == today.AddDays(-1)) return Texts.Get("history.yesterday");
        return day.ToString(day.Year == today.Year ? "dddd d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture);
    }

    private static string? Sentence(HistoryEntry entry) {
        // Player names are free text and must not act as formatting
        var players = entry.Players.Replace("<", "").Replace(">", "");

        switch (entry.Kind) {
            case HistoryKind.Boss: {
                if (!BossNames.ByFlag.TryGetValue(entry.Subject, out var boss)) return null;

                var name = boss.Shown(JournalName?.Invoke(null, [entry.Record]) as string);
                if (name.Length == 0) return null;

                return boss.Won
                    ? Texts.Get("history.won_against", ("players", players), ("boss", name))
                    : Texts.Get("history.defeated", ("players", players), ("boss", name));
            }
            case HistoryKind.World when entry.Subject == World.Act3Personal.ActFlag:
                return players.Length == 0 ? Texts.Get("history.act_three") : Texts.Get("history.act_three_by", ("players", players));
            case HistoryKind.World when NewsTables.BellPlaces.TryGetValue(entry.Subject, out var shrine):
                return Texts.Get("history.bell", ("players", players), ("shrine", shrine));
            case HistoryKind.World:
                return WorldEvents.Opened.TryGetValue(entry.Subject, out var place)
                    ? Texts.Get("history.opened", ("players", players), ("place", place))
                    : null;
            case HistoryKind.Flea:
                return WorldEvents.Fleas.TryGetValue(entry.Subject, out var flea)
                    ? Texts.Get("history.flea", ("players", players), ("area", flea.Area))
                    : null;
            case HistoryKind.CaughtUp:
                return entry.Subject.Replace("<", "").Replace(">", "") + ".";
            case HistoryKind.Joined:
                return Texts.Get("history.joined", ("players", players));
            case HistoryKind.Left:
                return Texts.Get("history.left", ("players", players));
            case HistoryKind.Tool: {
                var tool = ToolItemManager.GetToolByName(entry.Subject);
                return tool == null ? null : Received(tool.GetPopupName());
            }
            case HistoryKind.Crest: {
                var crest = ToolItemManager.GetCrestByName(entry.Subject);
                if (crest == null) return null;

                string name = crest.DisplayName;
                return name.Length == 0 ? null : Texts.Get("history.crest", ("crest", name));
            }
            case HistoryKind.Item: {
                var item = CollectableItemManager.GetItemByName(entry.Subject);
                return item == null ? null : Received(item.GetPopupName());
            }
            case HistoryKind.Ability:
                return PersonalTracker.Abilities.TryGetValue(entry.Subject, out var ability)
                    ? Received(ability)
                    : null;
            case HistoryKind.Upgrade:
                return entry.Subject.Split(':')[0] switch {
                    "masks" => Texts.Get("history.masks"),
                    "shard" => Texts.Get("history.shard"),
                    "spool" => Texts.Get("history.spool"),
                    "fragment" => Texts.Get("history.fragment"),
                    "heart" => Received(Texts.Get("items.silk_heart")),
                    "needle" => Texts.Get("history.needle"),
                    "pouch" => Texts.Get("history.pouch"),
                    "kit" => Texts.Get("history.kit"),
                    _ => null
                };
            // Books written before have the offer of a wish beside the wish
            case HistoryKind.Wish when Game.World.QuestTable.IsOfferStage(entry.Subject):
                return null;
            case HistoryKind.Wish: {
                var wish = Wish(entry.Subject);
                if (wish == null) return null;

                string name = wish.DisplayName;
                if (name.Length == 0) return null;

                return players.Length == 0
                    ? Texts.Get("history.your_wish", ("wish", name))
                    : Texts.Get("history.wish", ("players", players), ("wish", name));
            }
            default:
                return null;
        }
    }

    private static string? Received(string name) =>
        string.IsNullOrEmpty(name) ? null : Texts.Get("history.received", ("thing", name));

    private static FullQuestBase? Wish(string name) =>
        QuestManager.GetAllQuests().OfType<FullQuestBase>().FirstOrDefault(q => q != null && q.name == name);

    private static Sign SignOf(HistoryKind kind) => kind switch {
        HistoryKind.Boss => Sign.Journal,
        HistoryKind.World => Sign.Map,
        HistoryKind.Tool or HistoryKind.Crest or HistoryKind.Upgrade => Sign.Tools,
        HistoryKind.Wish => Sign.Tasks,
        _ => Sign.Inventory
    };

    /// <summary>
    /// The game's own picture of the thing, null where it has none at hand. A boss has none on purpose: the journal's
    /// portraits are square pictures, and not every boss has one.
    /// </summary>
    private static Sprite? Icon(HistoryEntry entry) {
        try {
            return entry.Kind switch {
                HistoryKind.Flea => GlobalSettings.Gameplay.FleasCollectedCounter?.GetPopupIcon(),
                HistoryKind.Tool => RewardIcons.For("tool:" + entry.Subject),
                HistoryKind.Crest => RewardIcons.For("crest:" + entry.Subject),
                HistoryKind.Item => RewardIcons.For("item:" + entry.Subject),
                HistoryKind.Ability when entry.Subject == "hasNeedolin" => RewardIcons.For("pd:hasNeedolin"),
                HistoryKind.Upgrade => entry.Subject.Split(':')[0] switch {
                    "heart" => RewardIcons.For(SilkHearts.RewardId),
                    "masks" => InventoryPicture("Heart Pieces/Pieces 4"),
                    "shard" => InventoryPicture("Heart Pieces/Pieces 4"),
                    "spool" => InventoryPicture("Spool Pieces/Full"),
                    "fragment" => InventoryPicture("Spool Pieces/Full"),
                    _ => null
                },
                HistoryKind.Wish => Wish(entry.Subject)?.QuestType?.Icon,
                HistoryKind.Joined or HistoryKind.Left => HornetPicture(),
                _ => null
            };
        } catch (Exception e) {
            Logger.Debug($"No history icon for {entry.Kind} {entry.Subject}: {e.Message}");
            return null;
        }
    }

    /// <summary>The picture of <see cref="HornetPicture"/>, made once.</summary>
    private static Sprite? _hornet;

    /// <summary>Hornet's face, as the map shows where she is.</summary>
    private static Sprite? HornetPicture() {
        if (_hornet != null) return _hornet;

        var definition = HornetFace.Find();
        var texture = definition == null ? null : HornetFace.Draw(definition, Color.clear);
        return _hornet = texture == null ? null : Sprite.Create(
            texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), texture.width
        );
    }

    /// <summary>A picture the inventory pane holds, also while it shows none of it. Only read.</summary>
    private static Sprite? InventoryPicture(string name) {
        var list = InventoryPaneList._instance;
        if (list == null) return null;

        var part = list.GetPane(InventoryPaneList.PaneTypes.Inv).transform.Find("Inv_Items/Needle Shift/" + name);
        var renderer = part == null ? null : part.GetComponent<SpriteRenderer>();
        return renderer == null ? null : renderer.sprite;
    }
}
