// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SSMP.Game.Server.Room;

/// <summary>
/// Which round each room is in, so that every game derives the same numbers for it without asking anybody (see
/// SceneSeeds). There are two rounds: <c>Fresh</c> goes up when the last player leaves a room, for what the game rolls
/// anew at every visit; <c>Kept</c> goes up as the game's scene seed changes: when the room is empty and nobody who was
/// in it can still come back to the same (they were in two other rooms since). No Unity or game code.
/// </summary>
internal class RoomRounds {
    /// <summary>Entries of other rooms after which a player's room is given up.</summary>
    private const int Held = 2;

    private readonly Dictionary<ushort, string> _at = new();
    private readonly Dictionary<ushort, Dictionary<string, int>> _holds = new();
    private readonly Dictionary<string, (int Kept, int Fresh)> _rounds = new();

    /// <summary>Rooms that somebody was in since their kept round last went up.</summary>
    private readonly HashSet<string> _used = [];

    /// <summary>The extra scenes that were loaded in a room: they go round with it.</summary>
    private readonly Dictionary<string, HashSet<string>> _extra = new();

    public void Clear() {
        _at.Clear();
        _holds.Clear();
        _rounds.Clear();
        _used.Clear();
        _extra.Clear();
    }

    public void Loaded(string room, string scene) {
        if (!_extra.TryGetValue(room, out var scenes)) _extra[room] = scenes = [];
        scenes.Add(scene);
    }

    /// <returns>The scenes whose round went up.</returns>
    public IReadOnlyList<string> Enter(ushort player, string room) {
        _at.TryGetValue(player, out var previous);
        if (!_holds.TryGetValue(player, out var holds)) _holds[player] = holds = new Dictionary<string, int>();

        if (!string.IsNullOrEmpty(previous) && previous != room) holds[previous!] = Held;

        foreach (var held in holds.Keys.ToList()) {
            if (--holds[held] <= 0) holds.Remove(held);
        }

        holds.Remove(room);
        if (room.Length > 0) {
            _at[player] = room;
            _used.Add(room);
        } else {
            _at.Remove(player);
        }

        var changed = new List<string>();
        if (!string.IsNullOrEmpty(previous) && previous != room && !_at.ContainsValue(previous!)) {
            Raise(previous!, 0, 1, changed);
        }

        Release(changed);
        return changed.Distinct().ToList();
    }

    /// <summary>A player who is gone comes back to nothing, as a game that was left.</summary>
    public IReadOnlyList<string> Leave(ushort player) {
        var changed = new List<string>();
        _holds.Remove(player);
        if (_at.TryGetValue(player, out var room)) {
            _at.Remove(player);
            if (!_at.ContainsValue(room)) Raise(room, 0, 1, changed);
        }

        Release(changed);
        return changed.Distinct().ToList();
    }

    private void Release(List<string> changed) {
        foreach (var room in _used.ToList()) {
            if (_at.ContainsValue(room) || _holds.Values.Any(h => h.ContainsKey(room))) continue;

            _used.Remove(room);
            Raise(room, 1, 0, changed);
        }
    }

    private void Raise(string room, int kept, int fresh, List<string> changed) {
        var scenes = _extra.TryGetValue(room, out var extra) ? extra.Prepend(room) : [room];
        foreach (var scene in scenes) {
            _rounds.TryGetValue(scene, out var round);
            _rounds[scene] = (round.Kept + kept, round.Fresh + fresh);
            changed.Add(scene);
        }
    }

    /// <summary>"session|scene:kept:fresh;..." for the given scenes, or for all that are past their first round.</summary>
    public IEnumerable<string> Messages(int session, IReadOnlyList<string>? scenes = null) {
        // A few per message, so that none gets huge
        const int perMessage = 40;

        var entries = (scenes ?? _rounds.Keys.ToList()).Select(s => {
            var round = _rounds[s];
            return string.Join(
                ":", s, round.Kept.ToString(CultureInfo.InvariantCulture),
                round.Fresh.ToString(CultureInfo.InvariantCulture)
            );
        }).ToList();

        var start = 0;
        do {
            yield return session.ToString(CultureInfo.InvariantCulture) + "|" +
                         string.Join(";", entries.Skip(start).Take(perMessage));
            start += perMessage;
        } while (start < entries.Count);
    }
}
