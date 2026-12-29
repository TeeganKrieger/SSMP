// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.History;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Server.History;

/// <summary>
/// The tolls of a bell shrine for everybody: the three small rings and the last one, each passed on once, at the moment
/// it sounds. Told only live, so nobody who joins later hears it, and not for a shrine that was rung before. Contains no
/// game code.
/// </summary>
internal class ServerBells {
    /// <summary>Seconds after its flag turned true in which the ring of a shrine still counts as its first.</summary>
    internal const double FreshSeconds = 60;

    /// <summary>The rings before the last one.</summary>
    internal const int SmallRings = 3;

    /// <summary>What is sent for a ring: the flag alone for the last one, with its number for a small one.</summary>
    internal static string Subject(string flag, int ring) => ring == 0 ? flag : $"{flag}#{ring}";

    /// <summary>The reverse of <see cref="Subject"/>; false for what is no ring.</summary>
    internal static bool TryParse(string subject, out string flag, out int ring) {
        var at = subject.IndexOf('#');
        flag = at < 0 ? subject : subject.Substring(0, at);
        ring = 0;
        return at < 0 || int.TryParse(subject.Substring(at + 1), out ring) && ring is >= 1 and <= SmallRings;
    }

    private readonly Func<IEnumerable<ServerPlayerData>> _players;
    private readonly Action<ushort, NewsData> _send;
    private readonly object _lock = new();
    private readonly Dictionary<string, DateTime> _set = new();

    /// <summary>Note something that is told once per world; false where it was before.</summary>
    public Func<string, bool> Claim { get; set; }

    /// <summary>Whether this player's ring is nothing of the world: a hunter of a match.</summary>
    public Func<ushort, bool> IsOutsider { get; set; } = _ => false;

    /// <summary>Whether the world has this flag set.</summary>
    public Func<string, bool> IsRung { get; set; } = _ => false;

    /// <summary>Whether a player, in the given room or not, may hear of this shrine's ring.</summary>
    public Func<ServerPlayerData, string, bool> MayHear { get; set; } = (_, _) => true;

    internal Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    public ServerBells(Func<IEnumerable<ServerPlayerData>> players, Action<ushort, NewsData> send) {
        _players = players;
        _send = send;
        var told = new HashSet<string>();
        Claim = told.Add;
    }

    public void Reset() {
        lock (_lock) {
            _set.Clear();
        }
    }

    /// <summary>A shrine's flag turned true just now.</summary>
    public void NoteSet(string flag) {
        lock (_lock) {
            _set[flag] = Now();
        }
    }

    /// <summary>A player's game heard the bell of a shrine ring.</summary>
    public void OnRing(ushort id, string subject) {
        if (!TryParse(subject, out var flag, out var ring)) return;

        var scene = NewsTables.BellShrines.FirstOrDefault(s => s.Value == flag).Key;
        var player = _players().FirstOrDefault(p => p.Id == id);
        if (scene == null || player == null || player.CurrentScene != scene || IsOutsider(id)) return;

        lock (_lock) {
            var fresh = _set.TryGetValue(flag, out var at) && (Now() - at).TotalSeconds < FreshSeconds;
            // The others in the room hear it too and say so: the claim lets one of them through
            if (IsRung(flag) && !fresh || !Claim("bell:" + subject)) return;
        }

        var to = _players().Where(p => p.Id != id && MayHear(p, scene)).Select(p => p.Id).ToList();
        foreach (var other in to) _send(other, new NewsData { Kind = NewsKind.Bell, Subject = subject });

        TestEventLog.Log("bell_sent", ("flag", flag), ("ring", ring), ("player", player.Username), ("to", to.Count));
    }
}
