// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SSMP.Logging;
using SSMP.Util;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Server;

/// <summary>
/// Gets Hornet's face from the game of one player, for the web page: the picture belongs to the game, so the server has
/// none of its own. It is asked for part by part, from one player at a time, and only kept in memory. What comes is not
/// trusted: nothing that was not asked for is taken, and <see cref="Check"/> decides about the whole.
/// </summary>
internal class PictureCollector {
    private const int MaxTries = 3;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);

    private readonly object _lock = new();

    /// <summary>How often each player was asked in vain, by their key.</summary>
    private readonly Dictionary<string, int> _tries = new();

    private readonly Action<ushort, int> _ask;

    private ServerPlayerData? _asked;
    private DateTime _lastPart;
    private MemoryStream _parts = new();
    private int _total;

    /// <summary>Who the picture is from.</summary>
    private string _from = "";

    /// <summary>The time, for tests.</summary>
    internal Func<DateTime> Now = () => DateTime.UtcNow;

    /// <summary>Returns the picture as it may be shown, or null if it is none.</summary>
    public Func<byte[], byte[]?>? Check { get; set; }

    /// <summary>The picture with a number that is another one for each picture.</summary>
    public (byte[] Bytes, int Version)? Picture { get; private set; }

    private int _version;

    /// <param name="ask">Asks the player with the ID for the part from an offset on.</param>
    public PictureCollector(Action<ushort, int> ask) => _ask = ask;

    /// <summary>
    /// Somebody looks at the web page: ask a player for the picture if there is none yet. May be called often.
    /// </summary>
    public void Want(IEnumerable<ServerPlayerData> players) {
        lock (_lock) {
            if (Picture != null || Check == null) return;

            var online = players.ToList();
            if (_asked != null) {
                if (online.Contains(_asked) && Now() - _lastPart < Patience) return;
                Fail("no answer", false);
            }

            // Whose place on the map is known has a map to take it from. Admins first, they are trusted already
            var next = online.Where(p => p.Whereabouts != null && Tries(p.AuthKey) < MaxTries)
                             .OrderBy(p => p.IsAuthorized ? 0 : 1).ThenBy(p => Tries(p.AuthKey)).FirstOrDefault();
            if (next == null) return;

            _asked = next;
            _parts = new MemoryStream();
            _total = 0;
            _lastPart = Now();
            _ask(next.Id, 0);
        }
    }

    /// <summary>
    /// A part arrived from a player.
    /// </summary>
    public void Receive(ServerPlayerData player, PicturePart part) {
        lock (_lock) {
            if (!ReferenceEquals(player, _asked) || part.Offset != _parts.Length) return;

            if (_total == 0) _total = part.Total;
            if (part.Total != _total || _total is <= 0 or > PicturePart.MaxTotal ||
                part.Data.Length is 0 or > PicturePart.MaxLength || _parts.Length + part.Data.Length > _total) {
                Fail(_total == 0 ? "has none" : "bad part", true);
                return;
            }

            _parts.Write(part.Data, 0, part.Data.Length);
            _lastPart = Now();
            if (_parts.Length < _total) {
                _ask(player.Id, (int) _parts.Length);
                return;
            }

            byte[]? picture = null;
            try {
                picture = Check?.Invoke(_parts.ToArray());
            } catch (Exception e) {
                Logger.Debug($"Picture of {player.Username} could not be checked: {e.Message}");
            }

            if (picture == null) {
                Fail("no good picture", true);
                return;
            }

            Picture = (picture, ++_version);
            _from = player.AuthKey;
            _asked = null;
            _parts = new MemoryStream();
            TestEventLog.Log("web_picture", ("player", player.Id), ("result", "taken"), ("bytes", picture.Length));
        }
    }

    /// <summary>
    /// Forget the picture if it is from this player, who was thrown out, and never ask them again.
    /// </summary>
    public void Distrust(string authKey) {
        lock (_lock) {
            _tries[authKey] = MaxTries;
            if (_asked?.AuthKey == authKey) _asked = null;
            if (_from != authKey) return;

            Picture = null;
            _from = "";
        }
    }

    private int Tries(string authKey) => _tries.TryGetValue(authKey, out var tries) ? tries : 0;

    private void Fail(string why, bool forGood) {
        var player = _asked!;
        _tries[player.AuthKey] = forGood ? MaxTries : Tries(player.AuthKey) + 1;
        _asked = null;
        _parts = new MemoryStream();
        TestEventLog.Log("web_picture", ("player", player.Id), ("result", why), ("bytes", 0));
    }
}
