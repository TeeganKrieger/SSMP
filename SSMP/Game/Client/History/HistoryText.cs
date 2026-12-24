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
                    HistoryMark.Away => " while you were away",
                    HistoryMark.BeforeYouJoined => " before you joined",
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

                var name = boss.Shown(JournalName?.Invoke(null, [entry.Record]) as string);
                return name.Length == 0 ? null : $"{players} {(boss.Won ? "won against" : "defeated")} {name}.";
            }
            case HistoryKind.World when entry.Subject == World.Act3Personal.ActFlag:
                return players.Length == 0 ? "Act 3 began." : $"{players} brought on Act 3.";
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
                return name.Length == 0 ? null
                    : $"{(players.Length == 0 ? "You" : players)} completed the wish \"{name}\".";
            }
            default:
                return null;
        }
    }

    private static string? Received(string name) => string.IsNullOrEmpty(name) ? null : $"You received {name}.";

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

        var map = global::GameManager.instance.gameMap;
        var icon = map == null ? null : map.compassIcon;
        if (icon == null) return null;

        var definition = icon.GetComponentsInChildren<tk2dBaseSprite>(true)
            .Select(s => s.GetCurrentSpriteDef()).FirstOrDefault(d => d?.positions?.Length > 0);
        return _hornet = definition == null ? null : Draw(definition);
    }

    /// <summary>
    /// A sprite from one of the game's own sprite format. It can lie turned in its atlas, so it is drawn, not cut out.
    /// </summary>
    private static Sprite? Draw(tk2dSpriteDefinition definition) {
        const int size = 128;
        var material = definition.materialInst != null ? definition.materialInst : definition.material;
        if (material == null) return null;

        var bounds = new Bounds(definition.positions[0], Vector3.zero);
        foreach (var position in definition.positions) bounds.Encapsulate(position);
        var side = Mathf.Max(bounds.size.x, bounds.size.y);
        if (side <= 0f) return null;

        var target = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
        var before = RenderTexture.active;
        try {
            RenderTexture.active = target;
            GL.Clear(true, true, Color.clear);
            GL.PushMatrix();
            GL.LoadOrtho();
            material.SetPass(0);
            GL.Begin(GL.TRIANGLES);
            GL.Color(Color.white);
            foreach (var index in definition.indices) {
                var at = (definition.positions[index] - bounds.center) / side;
                GL.TexCoord(definition.uvs[index]);
                GL.Vertex3(at.x + 0.5f, at.y + 0.5f, 0f);
            }

            GL.End();
            GL.PopMatrix();

            var texture = new Texture2D(size, size, TextureFormat.ARGB32, false) { name = "SSMP Hornet" };
            texture.ReadPixels(new Rect(0f, 0f, size, size), 0, 0);
            texture.Apply();
            return Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), size);
        } finally {
            RenderTexture.active = before;
            RenderTexture.ReleaseTemporary(target);
        }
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
