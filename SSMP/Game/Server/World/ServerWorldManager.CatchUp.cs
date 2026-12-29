// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Server.World;

/// <summary>
/// The catch-up of players who are behind (docs/design/catch-up.md) and the admin commands on a player's own values,
/// which only that player's game holds. All on the world thread; the server stores nothing of them.
/// </summary>
internal partial class ServerWorldManager {
    private readonly Dictionary<int, (ushort Player, Action<string> Reply)> _asked = new();
    private int _askNumber;

    /// <summary>What the character gets when it is picked, null for nothing.</summary>
    private List<string>? CatchUpOnPick(string id, WorldCharacter character) =>
        // A character without a save was never played
        Settings?.CatchUpWho == (byte) CatchUpWho.NewCharacters && character.Save != null ? null : CatchUpOf(id);

    /// <summary>What most of the others have, null for nothing.</summary>
    private List<string>? CatchUpOf(string id, CatchUpMode? mode = null) {
        if (_save == null || _save.Meta.Gamemode != Gamemode.Standard) return null;

        var grants = CatchUp.Compute(
            _save.Characters.Where(c => c.Key != id && c.Value.Save != null).Select(c => c.Value.Save!.ToString()),
            mode ?? (CatchUpMode) (Settings?.CatchUpMode ?? (byte) CatchUpMode.Everything)
        );
        return grants.Count > 0 ? grants : null;
    }

    /// <summary>
    /// Send a command to the game of a player. The answer, or why there is none, goes to <paramref name="reply"/>.
    /// </summary>
    public void Ask(ushort player, PersonalRequest request, Action<string> reply) => Post(() => {
        if (_save == null || !_peers.TryGetValue(player, out var peer) || peer.Character == null) {
            _effects.Enqueue(() => reply("That player has not picked a character of a world yet"));
            return;
        }

        request.Number = ++_askNumber;
        _asked[request.Number] = (player, reply);
        Send(peer, WorldMessageKind.PersonalRequest, request);
    });

    /// <summary>The catch-up for a player who is playing, on the word of an admin.</summary>
    public void CatchUpNow(ushort player, string by, Action<string> reply) => Post(() => {
        if (_save == null || !_peers.TryGetValue(player, out var peer) || peer.Character == null) {
            _effects.Enqueue(() => reply("That player has not picked a character of a world yet"));
            return;
        }

        if (_save.Meta.Gamemode != Gamemode.Standard) {
            _effects.Enqueue(() => reply("There is no catch-up in Steel Soul and Manhunt"));
            return;
        }

        // The setting limits what joiners get by themselves; asked for by hand, "off" means everything
        var mode = Settings?.CatchUpMode == (byte) CatchUpMode.Abilities ? CatchUpMode.Abilities : CatchUpMode.Everything;
        if (CatchUpOf(peer.Character, mode) is not { } grants) {
            _effects.Enqueue(() => reply("There is nothing that most of the other characters have"));
            return;
        }

        TestEventLog.Log("catchup_command", ("player", peer.Name), ("by", by), ("grants", grants.Count));
        Ask(player, new PersonalRequest { Grants = grants, By = by }, reply);
    });

    private void OnPersonalAnswer(Peer peer, PersonalAnswer answer) {
        if (!_asked.TryGetValue(answer.Number, out var asked) || asked.Player != peer.Id) return;

        _asked.Remove(answer.Number);
        var text = answer.Text.Length > 500 ? answer.Text.Substring(0, 500) : answer.Text;
        _effects.Enqueue(() => asked.Reply(text));
    }

    private void ForgetAsked(ushort player) {
        foreach (var (number, asked) in _asked.Where(a => a.Value.Player == player).ToList()) {
            _asked.Remove(number);
            _effects.Enqueue(() => asked.Reply("The player left before their game answered"));
        }
    }
}
