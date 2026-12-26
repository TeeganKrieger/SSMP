// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Game.History;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Client.History;

/// <summary>
/// The entries the History page shows: the shared ones as the server sends them, and the player's own, kept in a file
/// per save slot.
/// </summary>
internal class HistoryBook {
    private const int MaxEntries = 500;

    private class Stored {
        public List<HistoryEntry> Entries { get; set; } = [];
    }

    private readonly Dictionary<uint, HistoryEntry> _shared = new();
    private Stored _personal = new();
    private string? _path;

    /// <summary>Goes up with every change.</summary>
    public int Version { get; private set; }

    public bool HasEntries => _shared.Count > 0 || _personal.Entries.Count > 0;

    public IEnumerable<HistoryEntry> All => _shared.Values.Concat(_personal.Entries);

    /// <summary>
    /// Read the file of a slot. Entries from a later play time than the save has are dropped: that save never got them,
    /// or the slot holds another character now.
    /// </summary>
    public void Load(string path, float playTime) {
        _path = path;
        _personal = HistoryFile.Read<Stored>(path) ?? new Stored();
        _personal.Entries ??= [];
        var dropped = _personal.Entries.RemoveAll(e => e == null || (playTime > 0f && e.Play > playTime + 60f));
        Version++;
        TestEventLog.Log("history_loaded", ("entries", _personal.Entries.Count), ("dropped", dropped), ("path", path));
    }

    /// <summary>Forget the loaded slot, without touching its file.</summary>
    public void Unload() {
        _path = null;
        _personal = new Stored();
        Version++;
    }

    public void ClearShared() {
        _shared.Clear();
        Version++;
    }

    public void OnShared(HistoryData data) {
        if (data.First) _shared.Clear();

        if (data.Entry.Kind == HistoryKind.Removed) {
            _shared.Remove(data.Entry.Id);
        } else {
            _shared[data.Entry.Id] = data.Entry;
        }

        Version++;
    }

    /// <summary>Note something the player got. Each thing is noted once.</summary>
    public void Add(HistoryKind kind, string subject, long time, float playTime, string players = "") {
        if (_path == null || _personal.Entries.Any(e => e.Kind == kind && e.Subject == subject)) return;

        _personal.Entries.Add(
            new HistoryEntry { Kind = kind, Subject = subject, Time = time, Play = playTime, Players = players }
        );
        _personal.Entries.RemoveRange(0, System.Math.Max(0, _personal.Entries.Count - MaxEntries));
        HistoryFile.Write(_path, _personal);
        Version++;
        TestEventLog.Log("history_recorded", ("kind", kind.ToString()), ("subject", subject));
    }
}
