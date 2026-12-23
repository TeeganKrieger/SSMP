using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using SSMP.Game.Client.Reward;
using SSMP.Game.History;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.History;

/// <summary>
/// The History page as lines: newest first, under a heading per day, each entry as one sentence in the player's words.
/// An entry whose thing has no name is left out; a flag or object name is never shown.
/// </summary>
internal static class HistoryText {
    internal class Line {
        public bool Heading;
        public string Text = "";
        public string Time = "";

        /// <summary>Looked for only when the line comes into view.</summary>
        public Lazy<Sprite?>? Icon;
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

                var note = entry.Mark switch {
                    HistoryMark.Away => " while you were away",
                    HistoryMark.BeforeYouJoined => " before you joined",
                    _ => ""
                };
                // Smaller, not coloured: a colour tag has its own alpha and would not fade with the page
                if (note.Length > 0) sentence += $" <size=80%>({note.Trim()})</size>";

                line = new Line {
                    Text = sentence, Time = when.ToString("HH:mm", CultureInfo.InvariantCulture),
                    Icon = new Lazy<Sprite?>(() => Icon(entry))
                };
            } catch (Exception e) {
                Logger.Debug($"History entry {entry.Kind} {entry.Subject} left out: {e.Message}");
                continue;
            }

            lines.Add(line);
        }

        return lines;
    }

    private static string Day(DateTime day, DateTime today) {
        if (day == today) return "Today";
        if (day == today.AddDays(-1)) return "Yesterday";
        return day.ToString(day.Year == today.Year ? "dddd d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture);
    }

    private static string? Sentence(HistoryEntry entry) {
        // Player names are free text and must not act as formatting
        var players = entry.Players.Replace("<", "").Replace(">", "");

        switch (entry.Kind) {
            case HistoryKind.Boss: {
                if (!BossNames.ByFlag.TryGetValue(entry.Subject, out var boss)) return null;

                var name = JournalName?.Invoke(null, [entry.Record]) as string ?? boss.Name;
                return name.Length == 0 ? null : $"{players} {(boss.Won ? "won against" : "defeated")} {name}.";
            }
            case HistoryKind.World:
                return WorldEvents.Opened.TryGetValue(entry.Subject, out var place)
                    ? $"{players} opened {place}."
                    : null;
            case HistoryKind.Joined:
                return $"{players} joined.";
            case HistoryKind.Left:
                return $"{players} left.";
            case HistoryKind.Tool: {
                var tool = ToolItemManager.GetToolByName(entry.Subject);
                return tool == null ? null : Received(tool.GetPopupName());
            }
            case HistoryKind.Crest: {
                var crest = ToolItemManager.GetCrestByName(entry.Subject);
                if (crest == null) return null;

                string name = crest.DisplayName;
                return name.Length == 0 ? null : $"You received the {name} crest.";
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
                    "masks" => "Your masks grew by one.",
                    "shard" => "You found a Mask Shard.",
                    "spool" => "Your silk spool grew.",
                    "fragment" => "You found a Spool Fragment.",
                    "heart" => Received("a Silk Heart"),
                    "needle" => "Your needle grew stronger.",
                    "pouch" => "Your tool pouch grew.",
                    "kit" => "Your crafting kit got better.",
                    _ => null
                };
            case HistoryKind.Wish: {
                var wish = Wish(entry.Subject);
                if (wish == null) return null;

                string name = wish.DisplayName;
                return name.Length == 0 ? null : $"You completed the wish \"{name}\".";
            }
            default:
                return null;
        }
    }

    private static string? Received(string name) => string.IsNullOrEmpty(name) ? null : $"You received {name}.";

    private static FullQuestBase? Wish(string name) =>
        QuestManager.GetAllQuests().OfType<FullQuestBase>().FirstOrDefault(q => q != null && q.name == name);

    /// <summary>The game's own picture of the thing, null where it has none at hand.</summary>
    private static Sprite? Icon(HistoryEntry entry) {
        try {
            return entry.Kind switch {
                HistoryKind.Tool => RewardIcons.For("tool:" + entry.Subject),
                HistoryKind.Crest => RewardIcons.For("crest:" + entry.Subject),
                HistoryKind.Item => RewardIcons.For("item:" + entry.Subject),
                HistoryKind.Ability when entry.Subject == "hasNeedolin" => RewardIcons.For("pd:hasNeedolin"),
                HistoryKind.Upgrade when entry.Subject.StartsWith("heart:") => RewardIcons.For(SilkHearts.RewardId),
                HistoryKind.Wish => Wish(entry.Subject)?.QuestType?.Icon,
                HistoryKind.Boss when entry.Record.Length > 0 =>
                    EnemyJournalManager.GetAllEnemies().FirstOrDefault(e => e.name == entry.Record)?.IconSprite,
                _ => null
            };
        } catch (Exception e) {
            Logger.Debug($"No history icon for {entry.Kind} {entry.Subject}: {e.Message}");
            return null;
        }
    }
}
