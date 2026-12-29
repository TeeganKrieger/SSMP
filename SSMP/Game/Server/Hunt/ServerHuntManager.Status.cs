// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Server.Hunt;

/// <summary>Who is told what, the end of a match and its recap.</summary>
internal partial class ServerHuntManager {
    /// <summary>The team of each player of the match. Replaced as a whole.</summary>
    private volatile Dictionary<ushort, HuntTeam> _teams = new();

    private volatile HashSet<ushort> _notPlaying = [];
    private volatile HashSet<ushort> _refused = [];

    /// <summary>Safe to call from any thread, as the two below. None outside of a match.</summary>
    public HuntTeam TeamOf(ushort id) => _teams.TryGetValue(id, out var team) ? team : HuntTeam.None;

    /// <summary>A waiting hunter, or a runner who is bound or out: in no room as far as others count.</summary>
    public bool IsDead(ushort id) => _notPlaying.Contains(id);

    /// <summary>A hunter in a boss room that they should not be in: what they do there counts for nobody.</summary>
    public bool IsRefused(ushort id) => _refused.Contains(id);

    /// <summary>Take the sides and roles as they are now.</summary>
    public void Refresh() {
        var teams = new Dictionary<ushort, HuntTeam>();
        var dead = new HashSet<ushort>();
        var refused = new HashSet<ushort>();
        if (InMatch) {
            foreach (var (peer, member) in Here()) {
                teams[peer.Id] = member.Team;
                if (member.Team == HuntTeam.Hunter && member.Role != HuntRole.Playing ||
                    member.Role is HuntRole.Bound or HuntRole.Out) {
                    dead.Add(peer.Id);
                }

                if (member.Team == HuntTeam.Hunter && _world.Locate(peer.Id) is { } place) {
                    var (closed, early, _) = ClosedFor(peer.Id);
                    // A room without a defeat field is only shut while a boss is seen there, which only games know
                    if (closed.Contains(place.Scene) &&
                        !(early.Contains(place.Scene) && HuntBossRooms.Find(place.Scene)?.Flag == null)) {
                        refused.Add(peer.Id);
                    }
                }
            }
        }

        _teams = teams;
        _notPlaying = dead;
        _refused = refused;
        NoteSpans();
    }

    /// <summary>Tell everybody how the match stands.</summary>
    public void Publish() {
        _sentAt = Now();
        _number++;
        Refresh();
        _shut = InMatch ? Shut() : "";
        var players = Here().Where(m => m.Peer.Ready).ToList();
        var stations = players.Any(m => m.Member is { Team: HuntTeam.Hunter, Role: HuntRole.Waiting, FirstSpawn: false })
            ? Stations()
            : null;

        foreach (var (peer, member) in players) {
            var hunter = InMatch && member.Team == HuntTeam.Hunter;
            var status = Common(players, peer.Id);
            status.CanManage = peer.CanManage;
            status.Prepared = hunter && _prepared.TryGetValue(peer.Key, out var promised) ? promised : null;
            status.Abilities = hunter ? State.Abilities.ToList() : [];
            status.Stations = hunter && member is { Role: HuntRole.Waiting, FirstSpawn: false } ? stations : null;
            if (hunter) (status.ClosedArenas, status.EarlyArenas, status.FullArenas) = ClosedFor(peer.Id);
            if (!InMatch && State.Recap is { } recap &&
                !(_recapSent.TryGetValue(peer.Id, out var had) && had == recap.Match)) {
                status.Recap = recap;
                _recapSent[peer.Id] = recap.Match;
            }

            _world.Send(peer.Id, new HuntMessage { Status = status });
        }
    }

    /// <summary>The state for somebody who manages the server without playing.</summary>
    public HuntStatus AdminStatus() {
        var status = Common(Here().Where(m => m.Peer.Ready).ToList(), null);
        status.CanManage = true;
        status.Recap = InMatch ? null : State.Recap;
        return status;
    }

    /// <summary>What everybody is told, with the character of <paramref name="own"/>.</summary>
    private HuntStatus Common(List<(HuntPeer Peer, HuntMember Member)> players, ushort? own) {
        var order = HunterOrder().ToList();
        return new HuntStatus {
            Number = _number,
            Phase = State.Phase,
            Match = State.Match,
            Rules = Rules.Clone(),
            Settings = InMatch ? null : _world.Settings,
            Clock = State.Clock,
            StartIn = State.Phase == HuntPhase.Loading && _startAt is { } start
                ? System.Math.Max(0, (start - Now()).TotalSeconds)
                : null,
            Decided = State.Decided,
            ResumeIn = _resumeAt is { } at ? System.Math.Max(0, (at - Now()).TotalSeconds) : null,
            PauseReason = State.Phase == HuntPhase.Paused ? _pauseReason : null,
            ResumeByHand = State.Phase == HuntPhase.Paused && _pausedByManager,
            TimeLimit = InMatch ? TimeLimit() : null,
            Players = players.Select(m => new HuntPlayer {
                Id = m.Peer.Id,
                Name = m.Member.Name,
                Team = m.Member.Team,
                Role = m.Member.Role,
                Character = m.Peer.Id == own && InMatch ? m.Member.Character : null,
                SpawnAt = m.Member.SpawnAt,
                FirstSpawn = m.Member.FirstSpawn,
                Lives = m.Member.Lives,
                IsHost = m.Peer.IsHost,
                Order = order.IndexOf(m.Peer.Key) + 1
            }).ToList(),
            StartRefusal = InMatch ? null : StartRefusal(),
            NextLifeline = State.NextLifeline,
            Abilities = [],
            ClosedArenas = []
        };
    }

    private void EndMatch(HuntEnd end, HuntTeam winner) {
        var state = State;
        AddEvent(HuntEventKind.Ended, "", null, end.ToString());
        foreach (var member in state.Members.Values) {
            // Who is still a runner lasted the whole match
            if (member.Team == HuntTeam.Runner && member.Role != HuntRole.Out) {
                member.Stats.Survived = (int) state.Clock;
            }
        }

        var recap = new HuntRecap {
            Match = state.Match,
            Started = state.Started,
            Length = (int) state.Clock,
            End = end,
            Winner = winner,
            Goal = Rules.HuntGoal,
            Events = state.Events.ToList(),
            Players = state.Members.Values.Where(m => m.TookPart).Select(m => new HuntRecapPlayer {
                Name = m.Name, Team = m.Turned ? HuntTeam.Runner : m.Team, Turned = m.Turned, Stats = m.Stats,
                RunnerStats = m.RunnerStats
            }).ToList()
        };
        FinishRecap(recap);
        recap.Highlights = Highlights(recap);
        state.Recap = recap;
        state.Decided = null;
        state.Phase = HuntPhase.Lobby;

        // The next match starts with the teams of this one
        foreach (var member in state.Members.Values) {
            if (member.Turned) member.Team = HuntTeam.Runner;
            member.Turned = false;
            member.Role = HuntRole.None;
        }

        ResetMatch();
        _world.SetRun(false);
        _world.NewGame(false);
        Refresh();
        _world.WriteRecap(recap);
        TestEventLog.Log("hunt_ended", ("end", end.ToString()), ("winner", winner.ToString()), ("length", recap.Length));
        _world.SidesChanged();
        _world.Changed(true);
        Publish();
    }

    private List<string> Highlights(HuntRecap recap) {
        var lines = new List<string>();
        static string Time(int seconds) => $"{seconds / 60}:{seconds % 60:00}";

        var first = recap.Events.FirstOrDefault(e => e.Kind == HuntEventKind.Kill);
        if (first != null) lines.Add(Texts.Get("manhunt.highlights.first_blood", ("by", first.By), ("player", first.Who), ("time", Time(first.At))));
        if (State.ChaseSeconds > 0) {
            lines.Add(Texts.Get("manhunt.highlights.longest_chase", ("chase", State.Chase), ("time", Time(State.ChaseSeconds))));
        }

        var killer = recap.Players.OrderByDescending(p => p.AllKills).FirstOrDefault();
        if (killer is { AllKills: > 0 }) lines.Add(Texts.Get("manhunt.highlights.most_kills", ("player", killer.Name), ("kills", killer.AllKills)));

        var runner = recap.Players.Where(p => p.Team == HuntTeam.Runner).OrderByDescending(p => p.AsRunner.Survived)
                          .FirstOrDefault();
        if (runner != null) lines.Add(Texts.Get("manhunt.highlights.lasted_longest", ("player", runner.Name), ("time", Time(runner.AsRunner.Survived))));
        return lines;
    }
}
