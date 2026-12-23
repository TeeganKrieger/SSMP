using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Ui;
using SSMP.Ui.Chat;
using SSMP.Util;
using TeamCherry.Localization;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The chat lines about bosses: who defeated one (for the players who were not there) and what this player received for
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
    }

    private readonly Dictionary<string, News> _news = new();
    private readonly Dictionary<string, float> _announced = new();

    public void Reset() {
        _news.Clear();
        _announced.Clear();
    }

    public void OnDefeat(string flag, string players, bool present) {
        if (!BossNames.ByFlag.TryGetValue(flag, out var boss)) {
            TestEventLog.Log("boss_message_unnamed", ("flag", flag));
            return;
        }

        if (present) return;

        var now = Time.unscaledTime;
        if (_announced.TryGetValue(boss.Name, out var last) && now - last < RepeatSeconds) return;
        _announced[boss.Name] = now;

        var news = Get(flag);
        news.Defeat = $"{players} {(boss.Won ? "won against" : "defeated")} {DisplayName(boss)}.";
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
        if (_news.Count == 0) return;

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

                    // Directly before the name, after its article
                    var start = name.StartsWith("the ", StringComparison.Ordinal) ? 4
                        : name.StartsWith("a ", StringComparison.Ordinal) ? 2 : 0;
                    names.Add(name.Insert(start, ChatBox.IconMarker.ToString()));
                    icons.Add(icon);
                }

                line = (line.Length > 0 ? line + " " : "") + $"You received {Join(names)}.";
            }

            UiManager.InternalChatBox.AddMessage(line, icons);
            TestEventLog.Log("boss_message", ("flag", flag), ("text", line.Replace(ChatBox.IconMarker.ToString(), "")), ("icons", icons.Count));
        }
    }

    private News Get(string flag) {
        if (!_news.TryGetValue(flag, out var news)) {
            _news[flag] = news = new News();
        }

        return news;
    }

    private static string Join(List<string> names) =>
        names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];

    /// <summary>The title of the game's title card in the player's language, else the name of the table.</summary>
    private static string DisplayName(BossNames.Entry boss) {
        if (boss.TitleKey.Length == 0) return boss.Name;

        try {
            var parts = new[] { "_SUPER", "_MAIN", "_SUB" }
                        .Select(suffix => boss.TitleKey + suffix)
                        .Where(key => Language.Has(key, "Titles"))
                        .Select(key => Language.Get(key, "Titles").Trim())
                        .Where(part => part.Length > 0)
                        .ToList();
            if (parts.Count > 0) return string.Join(" ", parts);
        } catch (Exception e) {
            Logger.Debug($"No boss title for {boss.TitleKey}: {e.Message}");
        }

        return boss.Name;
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
                    return "a Silk Heart";
                case "pd":
                    switch (name) {
                        case "hasNeedolin":
                            return "the Needolin";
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
