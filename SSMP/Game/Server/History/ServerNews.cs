// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SSMP.Game.Client.Hunt;
using SSMP.Game.History;
using SSMP.Game.World;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Server.History;

/// <summary>What the notices of a match tell the hunters (see ServerHuntManager).</summary>
internal static class HuntNotices {
    /// <summary>Whether a boss line goes to a player: always to a runner, to a hunter only where no notice says it.</summary>
    public static bool BossLineGoesTo(bool hunter, bool bossesWanted, bool noticed) => !hunter || bossesWanted && !noticed;

    /// <summary>Whether the notices of progress say this: a way opened, an ability, a mask or a needle of a runner.</summary>
    public static bool Cover(WorldRules rules, NewsKind kind, string subject) => rules.HuntNoticeProgress && kind switch {
        NewsKind.World => true,
        NewsKind.Ability => HuntRules.Abilities.Contains(subject),
        NewsKind.Upgrade => subject is "masks" or "needle",
        _ => false
    };
}

/// <summary>
/// The news of the chat (beaten bosses are told by their reward packets). Says who did what to every player in the game:
/// no list for who joins later, so nothing old is ever told. Contains no game code.
/// </summary>
internal class ServerNews {
    /// <summary>
    /// Seconds after a player's first room in which their game's reports are not news: what a character brings along
    /// and what it is given on joining turns up then.
    /// </summary>
    internal const double JoinGraceSeconds = 15;

    /// <summary>Reports of one player in <see cref="RateSeconds"/> that are taken.</summary>
    internal const int RateCount = 5;

    internal const double RateSeconds = 60;

    /// <summary>Seconds a report waits for others who got the same, so that they share one line.</summary>
    internal const double MergeSeconds = 4;

    /// <summary>Seconds after a boss of a room in which a gauntlet of that room is no news of its own.</summary>
    private const double BossSeconds = 90;

    private readonly Func<IEnumerable<ServerPlayerData>> _players;
    private readonly Action<ushort, NewsData> _send;
    private readonly object _lock = new();

    private readonly Dictionary<ushort, DateTime> _ready = new();
    private readonly Dictionary<ushort, List<DateTime>> _reports = new();
    private readonly HashSet<(ushort, int, NewsKind, string)> _told = [];
    private readonly Dictionary<(NewsKind, string), List<string>> _pending = new();
    private readonly Dictionary<string, DateTime> _bosses = new();

    /// <summary>
    /// Whether what this player does is no news: a hunter of a match, who is given what the runners got.
    /// </summary>
    public Func<ushort, bool> IsOutsider { get; set; } = _ => false;

    /// <summary>Whether this player has the thing told by a notice of the match already: then no line beside it.</summary>
    public Func<ushort, NewsKind, string, bool> HasNotice { get; set; } = (_, _, _) => false;

    /// <summary>The number of the match, 0 outside of one: in a new match the same is news again.</summary>
    public Func<int> Match { get; set; } = () => 0;

    /// <summary>Whether this reward is one that every player gets from a boss: its message says it already.</summary>
    public Func<string, bool> IsShared { get; set; } = _ => false;

    /// <summary>A bell shrine that was rung, see <see cref="ServerBells"/>.</summary>
    public Action<ushort, string> Rung { get; set; } = (_, _) => { };

    /// <summary>Whether the server's settings want this kind told.</summary>
    public Func<NewsKind, bool> IsWanted { get; set; } = _ => true;

    /// <summary>Note something that is told once per world; false where it was before.</summary>
    public Func<string, bool> Claim { get; set; } = _ => true;

    internal Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    internal Action<double, Action> Later { get; set; } =
        (seconds, action) => Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ => action());

    public ServerNews(Func<IEnumerable<ServerPlayerData>> players, Action<ushort, NewsData> send) {
        _players = players;
        _send = send;
    }

    public void Reset() {
        lock (_lock) {
            _ready.Clear();
            _reports.Clear();
            _told.Clear();
            _pending.Clear();
            _bosses.Clear();
        }
    }

    /// <summary>The player is in the game, its handler is registered.</summary>
    public void OnEnterScene(ushort id) {
        lock (_lock) {
            if (!_ready.ContainsKey(id)) _ready[id] = Now();
        }
    }

    public void OnLeave(ushort id) {
        lock (_lock) {
            _ready.Remove(id);
            _reports.Remove(id);
            _told.RemoveWhere(t => t.Item1 == id);
        }
    }

    /// <summary>A boss of this room was beaten.</summary>
    public void NoteBoss(string scene) {
        lock (_lock) {
            _bosses[scene] = Now();
        }
    }

    /// <summary>Whether the player is past the time in which everything of theirs is old.</summary>
    public bool IsSettled(ushort id) {
        lock (_lock) {
            return _ready.TryGetValue(id, out var since) && (Now() - since).TotalSeconds >= JoinGraceSeconds;
        }
    }

    /// <summary>A player's game reports a gain.</summary>
    public void OnReport(ushort id, NewsData data) {
        var subject = data.Subject ?? "";
        // No line of news and not limited as one: the toll has its own rules
        if (data.Kind == NewsKind.Bell) {
            Rung(id, subject);
            return;
        }

        // Asked first: what is switched off takes nothing from the player's rate
        if (IsOutsider(id) || !IsWanted(data.Kind) || !NewsTables.IsReport(data.Kind, subject)) return;

        var player = _players().FirstOrDefault(p => p.Id == id);
        if (player == null || !IsSettled(id)) return;

        lock (_lock) {
            if (!_told.Add((id, Match(), data.Kind, subject))) return;

            if (!_reports.TryGetValue(id, out var times)) _reports[id] = times = [];
            var now = Now();
            times.RemoveAll(t => (now - t).TotalSeconds >= RateSeconds);
            if (times.Count >= RateCount) {
                TestEventLog.Log("news_rate_limited", ("player", player.Username), ("subject", subject));
                return;
            }

            times.Add(now);
        }

        var names = new List<string> { player.Username };
        switch (data.Kind) {
            case NewsKind.Act:
                if (Claim("act:" + subject)) Say(data.Kind, subject, "");
                return;
            case NewsKind.Gauntlet: {
                var scene = subject.Substring(0, subject.IndexOf('|'));
                if (player.CurrentScene != scene) return;

                lock (_lock) {
                    if (_bosses.TryGetValue(scene, out var at) && (Now() - at).TotalSeconds < BossSeconds) return;
                }

                if (!Claim("gauntlet:" + scene)) return;

                names = _players().Where(p => p.CurrentScene == scene && !IsOutsider(p.Id))
                                  .Select(p => p.Username).ToList();
                Say(data.Kind, subject, Join(names));
                return;
            }
        }

        // The pieces of one player's mask are told apart, two players' masks are one line
        var key = (Kind: data.Kind, Subject: data.Kind == NewsKind.Upgrade ? subject.Substring(0, subject.IndexOf(':')) : subject);
        var reward = NewsTables.RewardId(data.Kind, subject);
        lock (_lock) {
            if (_pending.TryGetValue(key, out var waiting)) {
                if (!waiting.Contains(player.Username)) waiting.Add(player.Username);
                return;
            }

            _pending[key] = names;
        }

        Later(MergeSeconds, () => {
            lock (_lock) {
                if (!_pending.TryGetValue(key, out var waiting) || waiting != names) return;

                _pending.Remove(key);
            }

            // Looked at only now: the word of the reward may come after that of the gain
            if (reward != null && IsShared(reward)) {
                TestEventLog.Log("news_shared_reward", ("subject", key.Subject));
                return;
            }

            Say(key.Kind, key.Subject, Join(names));
        });
    }

    /// <summary>A flea or an opened way, as the history noted it.</summary>
    public void OnNoted(HistoryEntry entry) {
        if (entry.Kind == HistoryKind.Flea) Say(NewsKind.Flea, entry.Subject, entry.Players);
        else if (entry.Kind == HistoryKind.World) Say(NewsKind.World, entry.Subject, entry.Players);
    }

    /// <summary>A wish of the world was completed by the players named.</summary>
    public void OnWish(string quest, ushort by, IReadOnlyList<string> names) {
        if (!IsSettled(by) || names.Count == 0 || !Claim("wish:" + quest)) return;

        Say(NewsKind.Wish, quest, Join(names));
    }

    /// <summary>
    /// The offer of a wish is a quest of its own with the wish's title, which ends along with the wish: told as well,
    /// the same line would stand in the chat twice.
    /// </summary>
    private static bool IsOfferStage(string quest) =>
        quest.EndsWith(" Pre", StringComparison.Ordinal) && QuestTable.ByName.TryGetValue(quest, out var offer) &&
        QuestTable.ByName.Any(q => q.Key != quest && q.Value.Title == offer.Title);

    private void Say(NewsKind kind, string subject, string players) {
        if (kind == NewsKind.Wish && IsOfferStage(subject)) return;

        if (!IsWanted(kind)) {
            TestEventLog.Log("news_off", ("kind", kind.ToString()), ("subject", subject));
            return;
        }

        List<ushort> to;
        lock (_lock) {
            to = _players().Select(p => p.Id).Where(id => _ready.ContainsKey(id) && !HasNotice(id, kind, subject)).ToList();
        }

        foreach (var id in to) _send(id, new NewsData { Kind = kind, Subject = subject, Players = players });

        TestEventLog.Log("news_sent", ("kind", kind.ToString()), ("subject", subject), ("players", players));
    }

    private static string Join(IReadOnlyList<string> names) => names.Count == 1
        ? names[0]
        : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];
}
