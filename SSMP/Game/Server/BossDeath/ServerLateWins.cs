// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Server.BossDeath;

/// <summary>
/// The wins that are certain while their defeat flag is not written yet (<see cref="LateWins"/>). As long as somebody
/// stands in the room the game writes the flag itself, with all it does along the way. Once nobody does, or the server
/// stops, the server stores it. Every game that has the flag then gets what it lacks of the rewards, once.
/// </summary>
internal class ServerLateWins {
    /// <summary>A win that waits for its flag, with those who were in the room.</summary>
    public class Win {
        public string Scene = "";
        public string Flag = "";
        public ushort Reporter;
        public string Record = "";
        public readonly Dictionary<ushort, string> Room = new();
    }

    private readonly Func<IEnumerable<ServerPlayerData>> _getPlayers;
    private readonly Func<string, bool> _isStored;
    private readonly Action<Win> _store;
    private readonly Dictionary<string, Win> _waiting = new();
    private readonly HashSet<ushort> _downed = [];
    private readonly object _lock = new();

    public ServerLateWins(
        Func<IEnumerable<ServerPlayerData>> getPlayers, Func<string, bool> isStored, Action<Win> store
    ) {
        _getPlayers = getPlayers;
        _isStored = isStored;
        _store = store;
    }

    /// <summary>A player lies down, or is up again: who lies there writes no flag.</summary>
    public void SetDown(ushort id, bool down) {
        lock (_lock) {
            if (down) _downed.Add(id);
            else _downed.Remove(id);
        }
    }

    /// <summary>The scene host's boss is past the point where the fight can be lost. Told again and again.</summary>
    /// <returns>Whether it is news.</returns>
    public bool Report(ushort reporter, string scene, string record) {
        if (LateWins.FlagOf(scene) is not { } flag || _isStored(flag)) return false;

        lock (_lock) {
            var news = !_waiting.TryGetValue(scene, out var win);
            if (news) _waiting[scene] = win = new Win { Scene = scene, Flag = flag, Record = record };

            win!.Reporter = reporter;
            foreach (var player in _getPlayers().Where(p => p.CurrentScene == scene)) {
                win.Room[player.Id] = player.Username;
            }

            if (news) TestEventLog.Log("late_win_waiting", ("scene", scene), ("flag", flag));
            return news;
        }
    }

    /// <summary>Somebody left a room: store what nobody there can write any more.</summary>
    public void Check() => Settle(scene => !_getPlayers().Any(
        p => p.CurrentScene == scene && !_downed.Contains(p.Id)
    ), "nobody_left");

    /// <summary>The server stops.</summary>
    public void StoreAll() => Settle(_ => true, "server_stop");

    public void Reset() {
        lock (_lock) {
            _waiting.Clear();
            _downed.Clear();
        }
    }

    private void Settle(Func<string, bool> due, string reason) {
        List<Win> store = [];
        lock (_lock) {
            foreach (var win in _waiting.Values.ToList()) {
                if (!_isStored(win.Flag)) {
                    if (!due(win.Scene)) continue;

                    store.Add(win);
                }

                _waiting.Remove(win.Scene);
            }
        }

        // Outside the lock: it calls into the other managers
        foreach (var win in store) {
            TestEventLog.Log("late_win_stored", ("scene", win.Scene), ("flag", win.Flag), ("reason", reason));
            _store(win);
        }
    }
}
