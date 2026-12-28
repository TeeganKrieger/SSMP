// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;

namespace SSMP.Game.Server.Hunt;

/// <summary>What the timeline of the recap needs beyond the events of the match.</summary>
internal partial class ServerHuntManager {
    /// <summary>Note who is in the game now. Called with every change of the roles.</summary>
    private void NoteSpans() {
        if (!InMatch) return;

        var state = State;
        if (state.SpanMatch != state.Match) {
            state.SpanMatch = state.Match;
            state.Spans = new Dictionary<string, List<int>>();
        }

        var playing = Here().Where(m => m.Member.Role == HuntRole.Playing).Select(m => m.Peer.Key).ToHashSet();
        var at = (int) state.Clock;
        foreach (var key in state.Members.Keys) {
            if (!state.Spans.TryGetValue(key, out var spans)) state.Spans[key] = spans = [];

            var open = spans.Count > 0 && spans[^1] < 0;
            if (playing.Contains(key) == open) continue;

            if (open) spans[^1] = at;
            else spans.AddRange([at, -1]);
        }
    }

    /// <summary>Give the recap the times of its players, and name who completed the goal.</summary>
    private void FinishRecap(HuntRecap recap) {
        var state = State;
        var current = state.SpanMatch == state.Match;
        var runners = new List<string>();
        foreach (var (key, member) in state.Members) {
            if (!member.TookPart) continue;

            var player = recap.Players.FirstOrDefault(p => p.Name == member.Name && p.Spans == null);
            if (player == null) continue;

            var spans = current && state.Spans.TryGetValue(key, out var noted) ? noted : null;
            if (spans != null) player.Spans = spans.ToList();
            if (member.Team == HuntTeam.Runner && member.Role == HuntRole.Playing) runners.Add(member.Name);
        }

        foreach (var reached in recap.Events.Where(e => e.Kind == HuntEventKind.ActReached && e.Who.Length == 0)) {
            reached.Who = string.Join(", ", runners);
        }
    }
}
