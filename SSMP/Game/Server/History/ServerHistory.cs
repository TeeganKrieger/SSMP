// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: Rescued fleas
// 2026-12-29: Bell shrines rung

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SSMP.Game.History;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Server;
using SSMP.Util;

namespace SSMP.Game.Server.History;

/// <summary>
/// The shared part of the History page: defeated bosses, stations opened, players coming and going. Sends the whole
/// list to a player who joins and every new entry to the others. The in-game host keeps it in a file beside its save
/// slot; a standalone server keeps it while it runs, as it does its world. Contains no game code.
/// </summary>
internal class ServerHistory {
    private const int MaxEntries = 500;

    /// <summary>Joins and leaves are the least interesting: fewer of them are kept.</summary>
    private const int MaxComings = 60;

    /// <summary>The newest entries a joining player gets: the list goes into reliable packets.</summary>
    private const int MaxSent = 200;

    /// <summary>Seconds in which a player who comes back was never gone, and a boss is not defeated a second time.</summary>
    private const long RepeatSeconds = 600;

    internal class Stored : HistoryEntry {
        /// <summary>Players in the room, and players on the server, by <see cref="KeyOf"/>.</summary>
        public List<string> Present { get; set; } = [];

        public List<string> Online { get; set; } = [];

        /// <summary>The player a join or leave is about.</summary>
        public string Who { get; set; } = "";
    }

    internal class State {
        public uint NextId { get; set; } = 1;

        public List<Stored> Entries { get; set; } = [];

        /// <summary>What the chat news told that is told only once.</summary>
        public HashSet<string> Announced { get; set; } = [];

        /// <summary>When each player was first on this server.</summary>
        public Dictionary<string, long> FirstSeen { get; set; } = new();
    }

    private readonly NetServer _netServer;
    private readonly Func<IEnumerable<ServerPlayerData>> _players;
    private readonly object _lock = new();

    /// <summary>Players that have the list since they connected.</summary>
    private readonly HashSet<ushort> _listSent = [];

    private State _state = new();
    private string? _path;
    private bool _closed;

    /// <summary>Whether nothing goes into the history now (a match): what was done is still told as news.</summary>
    public Func<bool>? IsQuiet { get; set; }

    /// <summary>Whether this player is no part of the world: a hunter of a match.</summary>
    public Func<ushort, bool> IsOutsider { get; set; } = _ => false;

    /// <summary>The play time of the hosted save.</summary>
    public Func<float> PlayTime { get; set; } = () => 0f;

    /// <summary>A rescued flea or an opened way was noted.</summary>
    public event Action<HistoryEntry>? Noted;

    public ServerHistory(NetServer netServer, Func<IEnumerable<ServerPlayerData>> players) {
        _netServer = netServer;
        _players = players;
    }

    /// <summary>Start a session: with the file of the hosted save, or with an empty list in memory.</summary>
    public void Open(string? path) {
        lock (_lock) {
            _closed = false;
            _path = path;
            _listSent.Clear();
            _state = (path == null ? null : HistoryFile.Read<State>(path)) ?? new State();
            _state.Entries ??= [];
            _state.Announced ??= [];
            _state.FirstSeen ??= new Dictionary<string, long>();
            _state.Entries.RemoveAll(e => e == null);

            // What happened after the last save of this character did not happen for it
            var play = PlayTime();
            var removed = play > 0f ? _state.Entries.RemoveAll(e => e.Play > play + 60f) : 0;
            if (path != null) {
                TestEventLog.Log("history_server_loaded", ("entries", _state.Entries.Count), ("dropped", removed));
            }
        }
    }

    /// <summary>The session ends: players leaving from now on are not news.</summary>
    public void Close() {
        lock (_lock) {
            _closed = true;
            _listSent.Clear();
        }
    }

    /// <summary>The hosted save slot got a new character.</summary>
    public void Clear() {
        lock (_lock) {
            _state = new State();
        }
    }

    public void OnBossDefeated(string flag, string record, string names, ICollection<ushort> present) {
        if (IsQuiet?.Invoke() == true) return;

        lock (_lock) {
            var now = Now();
            if (_state.Entries.Any(e => e.Kind == HistoryKind.Boss && now - e.Time < RepeatSeconds &&
                                        (e.Subject == flag || (record.Length > 0 && e.Record == record)))) {
                return;
            }

            Add(new Stored {
                Kind = HistoryKind.Boss, Subject = flag, Record = record, Players = names,
                Present = _players().Where(p => present.Contains(p.Id)).Select(p => KeyOf(p.AuthKey)).ToList()
            });
        }
    }

    public void OnWorldOpened(string flag, ushort by) {
        if (IsQuiet?.Invoke() == true) {
            Tell(HistoryKind.World, flag, _players().FirstOrDefault(p => p.Id == by));
            return;
        }

        lock (_lock) {
            if (_state.Entries.Any(e => e.Kind == HistoryKind.World && e.Subject == flag)) return;

            var player = _players().FirstOrDefault(p => p.Id == by);
            if (player == null) return;

            Add(new Stored {
                Kind = HistoryKind.World, Subject = flag, Players = player.Username,
                Present = [KeyOf(player.AuthKey)]
            });
        }
    }

    /// <summary>
    /// A bell shrine's flag became true in the world. As with the fleas only from a player in the shrine, so that a
    /// flag from before makes no entry. Names all who are in the room, the one who rang first.
    /// </summary>
    public void OnBellRung(string flag, ushort by) {
        var scene = NewsTables.BellShrines.FirstOrDefault(s => s.Value == flag).Key;
        var player = _players().FirstOrDefault(p => p.Id == by);
        if (scene == null || player == null || player.CurrentScene != scene || IsOutsider(by)) return;

        var there = _players().Where(p => p.CurrentScene == scene && !IsOutsider(p.Id))
                              .OrderBy(p => p.Id == by ? 0 : 1).ThenBy(p => p.Id).ToList();
        var names = there.Select(p => p.Username).ToList();
        var all = names.Count == 1
            ? names[0]
            : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];

        if (IsQuiet?.Invoke() == true) {
            Noted?.Invoke(new HistoryEntry { Kind = HistoryKind.World, Subject = flag, Players = all });
            return;
        }

        lock (_lock) {
            if (_state.Entries.Any(e => e.Kind == HistoryKind.World && e.Subject == flag)) return;

            Add(new Stored {
                Kind = HistoryKind.World, Subject = flag, Players = all,
                Present = there.Select(p => KeyOf(p.AuthKey)).ToList()
            });
        }
    }

    /// <summary>
    /// A flea's flag became true in the world. Only from a player in its room: a flag that a joining player brings
    /// from before is no news.
    /// </summary>
    public void OnFleaRescued(string flag, ushort by) {
        if (!WorldEvents.Fleas.TryGetValue(flag, out var flea)) return;

        if (IsQuiet?.Invoke() == true) {
            var rescuer = _players().FirstOrDefault(p => p.Id == by);
            if (rescuer != null && rescuer.CurrentScene.StartsWith(flea.Scene, StringComparison.Ordinal)) {
                Tell(HistoryKind.Flea, flag, rescuer);
            }

            return;
        }

        lock (_lock) {
            if (_state.Entries.Any(e => e.Kind == HistoryKind.Flea && e.Subject == flag)) return;

            var player = _players().FirstOrDefault(p => p.Id == by);
            if (player == null || !player.CurrentScene.StartsWith(flea.Scene, StringComparison.Ordinal)) return;

            Add(new Stored {
                Kind = HistoryKind.Flea, Subject = flag, Players = player.Username,
                Present = _players().Where(p => p.CurrentScene == player.CurrentScene).Select(p => KeyOf(p.AuthKey))
                                    .ToList()
            });
        }
    }

    /// <summary>Tell of something that is not noted.</summary>
    private void Tell(HistoryKind kind, string flag, ServerPlayerData? player) {
        if (player != null) Noted?.Invoke(new HistoryEntry { Kind = kind, Subject = flag, Players = player.Username });
    }

    /// <summary>Note something that is told once; false where it was noted before.</summary>
    public bool Claim(string key) {
        lock (_lock) {
            if (!_state.Announced.Add(key)) return false;

            Save();
            return true;
        }
    }

    public void OnJoin(ServerPlayerData player) {
        lock (_lock) {
            if (_closed) return;

            var key = KeyOf(player.AuthKey);
            var now = Now();
            if (!_state.FirstSeen.ContainsKey(key)) _state.FirstSeen[key] = now;

            var left = _state.Entries.LastOrDefault(e => e.Kind == HistoryKind.Left && e.Who == key);
            if (left != null && now - left.Time < RepeatSeconds) {
                _state.Entries.Remove(left);
                Send(new HistoryEntry { Id = left.Id, Kind = HistoryKind.Removed });
                Save();
                return;
            }

            Add(new Stored { Kind = HistoryKind.Joined, Players = player.Username, Who = key });
        }
    }

    public void OnLeave(ServerPlayerData player) {
        lock (_lock) {
            _listSent.Remove(player.Id);
            if (_closed) return;

            Add(new Stored { Kind = HistoryKind.Left, Players = player.Username, Who = KeyOf(player.AuthKey) });
        }
    }

    /// <summary>Send the list once the player is in the game (its handler is registered then).</summary>
    public void OnEnterScene(ushort id) {
        lock (_lock) {
            var player = _players().FirstOrDefault(p => p.Id == id);
            var manager = _netServer.GetUpdateManagerForClient(id);
            if (_closed || player == null || manager == null || !_listSent.Add(id)) return;

            var key = KeyOf(player.AuthKey);
            var first = true;
            // Who came and went before the reader's own first visit is of no interest to them
            var news = _state.Entries
                             .Where(e => e.Who != key && !(IsComing(e) && For(e, key).Mark == HistoryMark.BeforeYouJoined))
                             .ToList();
            foreach (var entry in news.Skip(System.Math.Max(0, news.Count - MaxSent))) {
                manager.AddHistory(new HistoryData { Entry = For(entry, key), First = first });
                first = false;
            }

            TestEventLog.Log("history_list_sent", ("player", player.Username), ("entries", _state.Entries.Count));
        }
    }

    private void Add(Stored entry) {
        entry.Id = _state.NextId++;
        entry.Time = Now();
        entry.Play = PlayTime();
        entry.Online = _players().Select(p => KeyOf(p.AuthKey)).ToList();
        _state.Entries.Add(entry);

        var comings = _state.Entries.Where(IsComing).ToList();
        foreach (var old in comings.Take(System.Math.Max(0, comings.Count - MaxComings))) _state.Entries.Remove(old);
        _state.Entries.RemoveRange(0, System.Math.Max(0, _state.Entries.Count - MaxEntries));

        Save();
        Send(entry);
        if (entry.Kind is HistoryKind.Flea or HistoryKind.World) Noted?.Invoke(entry);
        TestEventLog.Log(
            "history_server_recorded",
            ("kind", entry.Kind.ToString()), ("subject", entry.Subject), ("players", entry.Players)
        );
    }

    private static bool IsComing(Stored entry) => entry.Kind is HistoryKind.Joined or HistoryKind.Left;

    private void Save() {
        if (_path != null) HistoryFile.Write(_path, _state);
    }

    private void Send(HistoryEntry entry) {
        foreach (var player in _players()) {
            if (!_listSent.Contains(player.Id)) continue;

            var key = KeyOf(player.AuthKey);
            if (entry is Stored stored && stored.Who == key) continue;

            var data = entry is Stored s ? For(s, key) : entry;
            _netServer.GetUpdateManagerForClient(player.Id)?.AddHistory(new HistoryData { Entry = data });
        }
    }

    /// <summary>The entry as one player gets it.</summary>
    private HistoryEntry For(Stored entry, string key) => new() {
        Id = entry.Id,
        Time = entry.Time,
        Kind = entry.Kind,
        Subject = entry.Subject,
        Players = entry.Players,
        Record = entry.Record,
        Mark = _state.FirstSeen.TryGetValue(key, out var first) && entry.Time < first ? HistoryMark.BeforeYouJoined
            : entry.Present.Contains(key) ? HistoryMark.Here
            : entry.Online.Contains(key) ? HistoryMark.Elsewhere
            : HistoryMark.Away
    };

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>A name for a player that stays, without putting the authentication key into the file.</summary>
    private static string KeyOf(string authKey) {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(authKey ?? "")), 0, 8);
    }
}
