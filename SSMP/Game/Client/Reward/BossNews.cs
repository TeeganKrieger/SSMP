// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Ui;
using SSMP.Ui.Chat;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The chat lines about bosses: who defeated one (for everybody, unless the news are off) and what this player received for
/// it, in one line where both are known together. Lines wait until the game is played, so that none is lost on a
/// loading screen.
/// </summary>
internal class BossNews {
    /// <summary>Seconds a defeat line waits for the rewards that belong into it.</summary>
    private const float DefeatWait = 3f;

    /// <summary>Seconds a reward waits for the defeat line of its boss, or for further rewards.</summary>
    private const float RewardWait = 3f;

    /// <summary>Seconds in which the same boss is not announced again (several flags, several witnesses).</summary>
    private const float RepeatSeconds = 60f;

    private class News {
        public string Defeat = "";
        public readonly List<string> Received = [];
        public readonly Dictionary<string, Sprite> Icons = new();
        public float Due;
        public string Record = "";
    }

    private readonly Dictionary<string, News> _news = new();
    private readonly Dictionary<string, float> _announced = new();

    public History.ChatNews? Chat { get; set; }

    public void Reset() {
        _news.Clear();
        _announced.Clear();
    }

    public void OnDefeat(string flag, string players, bool present, string record) {
        // No names: the server's settings keep bosses out of the chat. What was received is still said
        if (players.Length == 0 || Chat is { Wanted: false }) return;

        // The game's own name of the boss in the player's language, else the one of the table
        var listed = BossNames.ByFlag.TryGetValue(flag, out var boss);
        var name = !listed ? "" : boss.Shown(JournalName(record));
        if (name.Length == 0) {
            TestEventLog.Log("boss_message_unnamed", ("flag", flag), ("record", record));
            return;
        }

        var now = Time.unscaledTime;
        if (_announced.TryGetValue(name, out var last) && now - last < RepeatSeconds) return;
        _announced[name] = now;

        var news = Get(flag);
        news.Record = record;
        news.Defeat = $"{players.Replace("<", "").Replace(">", "")} {(boss.Won ? "won against" : "defeated")} {Marked(name)}.";
        news.Due = now + DefeatWait;
    }

    public void OnReceived(string flag, string rewardId) {
        var name = RewardName(rewardId);
        if (name == null) return;

        var news = Get(flag);
        if (!news.Received.Contains(name)) news.Received.Add(name);
        var icon = RewardIcons.For(rewardId);
        if (icon != null) news.Icons[name] = icon;
        if (news.Defeat.Length == 0) news.Due = Time.unscaledTime + RewardWait;
    }

    /// <summary>Called a few times a second.</summary>
    public void Update() {
        // Nothing lands in the middle of the ending of Lost Lace
        if (_news.Count == 0 || Ending.EndingSync.InSequence) return;

        var gameManager = global::GameManager.SilentInstance;
        if (gameManager == null || gameManager.GameState != GameState.PLAYING || gameManager.IsInSceneTransition ||
            HeroController.SilentInstance == null) return;

        foreach (var (flag, news) in _news.Where(n => Time.unscaledTime >= n.Value.Due).ToList()) {
            _news.Remove(flag);
            var line = news.Defeat;
            var icons = new List<Sprite>();
            if (news.Received.Count > 0) {
                var names = new List<string>();
                foreach (var name in news.Received) {
                    // The game may have unloaded the picture since
                    if (!news.Icons.TryGetValue(name, out var icon) || icon == null) {
                        names.Add(name);
                        continue;
                    }

                    names.Add(Marked(name));
                    icons.Add(icon);
                }

                line = (line.Length > 0 ? line + " " : "") + Texts.Get("rewards.received", ("items", Join(names)));
            }

            if (news.Defeat.Length > 0) {
                if (BossPicture(news.Record) is { } picture) {
                    icons.Insert(0, picture);
                } else {
                    line = line.Remove(line.IndexOf(ChatBox.IconMarker), 1);
                }
            }

            var text = line;
            if (Chat != null) Chat.Say(() => (text, icons));
            else UiManager.InternalChatBox.AddMessage(text, icons);
            TestEventLog.Log("boss_message", ("flag", flag), ("text", line.Replace(ChatBox.IconMarker.ToString(), "")), ("icons", icons.Count));
        }
    }

    private News Get(string flag) {
        if (!_news.TryGetValue(flag, out var news)) {
            _news[flag] = news = new News();
        }

        return news;
    }

    private static string Marked(string name) => Game.History.NewsTables.Marked(name, ChatBox.IconMarker);

    private static string Join(List<string> names) =>
        names.Count == 1
            ? names[0]
            : Texts.Get("items.last_of_list",
                ("list", string.Join(", ", names.Take(names.Count - 1))), ("last", names[names.Count - 1]));

    /// <summary>The boss's small picture in the journal's list, else the journal's sign.</summary>
    private static Sprite? BossPicture(string record) {
        try {
            var entry = record.Length == 0 ? null : EnemyJournalManager.GetAllEnemies().FirstOrDefault(e => e.name == record);
            var icon = entry == null ? null : entry.IconSprite;
            if (icon != null) return Round(icon);
        } catch (Exception e) {
            Logger.Debug($"No journal picture for {record}: {e.Message}");
        }

        return History.HistoryText.PaneSign(InventoryPaneList.PaneTypes.Journal);
    }

    private const int RoundSize = 64;

    private static readonly Dictionary<Sprite, Sprite> Rounded = new();

    /// <summary>The journal's pictures are squares with a background: beside text they are cut round.</summary>
    internal static Sprite Round(Sprite square) {
        if (Rounded.TryGetValue(square, out var made) && made != null) return made;

        var target = RenderTexture.GetTemporary(RoundSize, RoundSize, 0, RenderTextureFormat.ARGB32);
        var before = RenderTexture.active;
        try {
            var source = square.texture;
            var area = square.textureRect;
            Graphics.Blit(
                source, target, new Vector2(area.width / source.width, area.height / source.height),
                new Vector2(area.x / source.width, area.y / source.height)
            );
            RenderTexture.active = target;
            var texture = new Texture2D(RoundSize, RoundSize, TextureFormat.ARGB32, false);
            texture.ReadPixels(new Rect(0f, 0f, RoundSize, RoundSize), 0, 0);
            var pixels = texture.GetPixels();
            var middle = (RoundSize - 1) / 2f;
            for (var y = 0; y < RoundSize; y++) {
                for (var x = 0; x < RoundSize; x++) {
                    var away = Mathf.Sqrt((x - middle) * (x - middle) + (y - middle) * (y - middle));
                    // Two pixels of soft edge
                    pixels[y * RoundSize + x].a *= Mathf.Clamp01((RoundSize / 2f - away) / 2f);
                }
            }

            texture.SetPixels(pixels);
            texture.Apply();
            made = Sprite.Create(
                texture, new Rect(0f, 0f, RoundSize, RoundSize), new Vector2(0.5f, 0.5f), RoundSize
            );
            Rounded[square] = made;
            return made;
        } catch (Exception e) {
            // A tightly packed sprite has no rectangle of its own
            Logger.Debug($"Could not round a boss picture: {e.Message}");
            return square;
        } finally {
            RenderTexture.active = before;
            RenderTexture.ReleaseTemporary(target);
        }
    }

    internal static string? JournalName(string record) {
        if (record.Length == 0) return null;

        try {
            var entry = EnemyJournalManager.GetAllEnemies().FirstOrDefault(e => e.name == record);
            if (entry != null && !entry.DisplayName.IsEmpty) return entry.DisplayName;
        } catch (Exception e) {
            Logger.Debug($"No journal name for {record}: {e.Message}");
        }

        return null;
    }

    /// <summary>
    /// The name of a reward in the player's language, null for one that is not said (a flag that only goes with another
    /// reward, or a name that is not known).
    /// </summary>
    private static string? RewardName(string id) {
        var split = id.IndexOf(':');
        var kind = id.Substring(0, split);
        var name = id.Substring(split + 1);
        try {
            switch (kind) {
                case "tool":
                    return ToolItemManager.GetToolByName(name).GetPopupName();
                case "crest":
                    return ToolItemManager.GetCrestByName(name).DisplayName;
                case "item":
                    return CollectableItemManager.GetItemByName(name).GetPopupName();
                case "pdint" when id == SilkHearts.RewardId:
                    return Texts.Get("items.silk_heart");
                case "spool":
                    return Texts.Get("items.spool_fragment");
                case "pd":
                    switch (name) {
                        case "BelltownHouseUnlocked":
                            return Texts.Get("items.bellhome_key");
                        case "hasNeedolin":
                            return Texts.Get("news.abilities.hasNeedolin");
                        case "hasChargeSlash":
                            return Texts.Get("news.abilities.hasChargeSlash");
                        case "hasSuperJump":
                            return Texts.Get("news.abilities.hasSuperJump");
                        case "hasNeedolinMemoryPowerup":
                            return Texts.Get("news.abilities.hasNeedolinMemoryPowerup");
                        case "HasMelodyArchitect":
                            return Texts.Get("news.abilities.HasMelodyArchitect");
                        case "HasMelodyConductor":
                            return Texts.Get("news.abilities.HasMelodyConductor");
                        case "HasMelodyLibrarian":
                            return Texts.Get("news.abilities.HasMelodyLibrarian");
                        // The skill tool of the same ability, so both count as one name
                        case "hasParry":
                            return ToolItemManager.GetToolByName("Parry").GetPopupName();
                        case "hasSilkBomb":
                            return ToolItemManager.GetToolByName("Silk Bomb").GetPopupName();
                        case "hasSilkSpecial" or "tamedGiantFlea" or "uncagedGiantFlea":
                            return null;
                    }

                    break;
            }
        } catch (Exception e) {
            Logger.Debug($"No name for reward {id}: {e.Message}");
        }

        TestEventLog.Log("boss_reward_unnamed", ("reward", id));
        return null;
    }
}
