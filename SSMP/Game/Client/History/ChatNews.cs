// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using SSMP.Game.Client.Ending;
using SSMP.Game.History;
using SSMP.Game.Settings;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Ui.Chat;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.History;

/// <summary>
/// The news in the chat: sends the player's own gains to the server and shows what it says, one line at a time, never in
/// the middle of a cutscene. Beaten bosses come from <see cref="Reward.BossNews"/>, which says its lines here.
/// </summary>
internal class ChatNews {
    /// <summary>Seconds between two lines. A line stays for 8.5 s, so that about five are seen at once.</summary>
    private const float Spacing = 1.7f;

    /// <summary>More waiting lines than this and the oldest are dropped.</summary>
    private const int MaxWaiting = 30;

    private readonly NetClient _netClient;
    private readonly ModSettings _modSettings;
    private readonly Queue<Func<(string Text, List<Sprite> Icons)?>> _waiting = new();
    private float _next;

    /// <summary>Rewards that the mod gave this player and that are not yet seen in the save.</summary>
    private readonly HashSet<string> _granted = [];

    public ChatNews(NetClient netClient, ModSettings modSettings) {
        _netClient = netClient;
        _modSettings = modSettings;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
    }

    /// <summary>Whether the player wants news.</summary>
    public bool Wanted => _modSettings.NewsInChat;

    public void Reset() {
        _waiting.Clear();
        _granted.Clear();
        _next = 0f;
    }

    /// <summary>
    /// The mod gave this player a reward (of a boss they were not at, or one they missed): the chat says "You received"
    /// to them, and it is nothing they did that others would be told of.
    /// </summary>
    public void NoteGranted(string rewardId) => _granted.Add(rewardId);

    /// <summary>A gain of this player's own.</summary>
    public void Report(NewsKind kind, string subject) {
        if (!_netClient.IsConnected || !NewsTables.IsReport(kind, subject)) return;
        if (kind == NewsKind.Tool && IsToolUpgrade(subject)) return;
        if (NewsTables.RewardId(kind, subject) is { } reward && _granted.Remove(reward)) {
            TestEventLog.Log("news_granted", ("kind", kind.ToString()), ("subject", subject));
            return;
        }

        _netClient.UpdateManager.AddNews(new NewsData { Kind = kind, Subject = subject });
        TestEventLog.Log("news_reported", ("kind", kind.ToString()), ("subject", subject));
    }

    /// <summary>Whether a tool is the better form of one the player had: that is no new tool.</summary>
    private static bool IsToolUpgrade(string name) {
        if (name.EndsWith(" Upgraded", StringComparison.Ordinal)) return true;

        try {
            var tool = ToolItemManager.GetToolByName(name);
            var replaces = typeof(ToolItem).GetField("getReplaces", BindingFlags.NonPublic | BindingFlags.Instance);
            return tool != null && replaces?.GetValue(tool) is ToolItem old && old != null;
        } catch (Exception e) {
            Logger.Debug($"Could not look at tool {name}: {e.Message}");
            return false;
        }
    }

    /// <summary>A bell shrine was rung, see <see cref="World.BellToll"/>: heard whether news are wanted or not.</summary>
    public Action<string>? Rung;

    public void OnNews(NewsData data) {
        if (data.Kind == NewsKind.Bell) {
            Rung?.Invoke(data.Subject);
            return;
        }

        if (!Wanted) return;

        // Worded when it is shown: by then the world has what it is about
        var (kind, subject, players) = (data.Kind, data.Subject, data.Players);
        Say(() => {
            if (HistoryText.News(kind, subject, players) is not { } news) return null;

            var icons = new List<Sprite>();
            if (news.Icon == null) return (news.Text.Replace(ChatBox.IconMarker.ToString(), ""), icons);

            icons.Add(news.Icon);
            return (news.Text, icons);
        });
    }

    /// <summary>Show a line when its turn comes.</summary>
    public void Say(Func<(string Text, List<Sprite> Icons)?> line) {
        while (_waiting.Count >= MaxWaiting) _waiting.Dequeue();
        _waiting.Enqueue(line);
    }

    private void OnUpdate() {
        if (_waiting.Count == 0 || Time.unscaledTime < _next || EndingSync.InSequence ||
            InGameCutsceneInfo.IsInCutscene ||
            // The game's own screen for a new ability, crest or tool is up: the line comes after it
            CollectableItemPickup.IsPickupPaused) return;

        var gameManager = global::GameManager.SilentInstance;
        if (gameManager == null || gameManager.GameState != GameState.PLAYING || gameManager.IsInSceneTransition ||
            HeroController.SilentInstance == null) return;

        try {
            var line = _waiting.Dequeue()();
            if (line is not { } shown) return;

            _next = Time.unscaledTime + Spacing;
            UiManager.InternalChatBox.AddMessage(shown.Text, shown.Icons);
            TestEventLog.Log(
                "news_shown", ("text", shown.Text.Replace(ChatBox.IconMarker.ToString(), "").Trim()),
                ("icons", shown.Icons.Count)
            );
        } catch (Exception e) {
            Logger.Warn($"Could not show news: {e.Message}");
        }
    }
}
