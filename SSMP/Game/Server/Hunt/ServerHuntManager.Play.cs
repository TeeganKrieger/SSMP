// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Server.Hunt;

/// <summary>What happens while a match runs: spawns, deaths, the goal and what the hunters are told.</summary>
internal partial class ServerHuntManager {
    /// <summary>The hit of a player and the death that the run noted are one within this time.</summary>
    private const double SameDeathSeconds = 5;

    /// <summary>
    /// A runner who is out turns after this long: their death is seen to its end, and who did it may be told after the
    /// run has noted the death.
    /// </summary>
    private const double LastDeathSeconds = 6;

    /// <summary>How long before their time a hunter may have their station promised.</summary>
    private const double PrepareSeconds = 8;

    /// <summary>A hunter who stays this long in a boss room without a runner is reported.</summary>
    private const double LoiterSeconds = 30;

    /// <summary>How long the game of a player who turned may take to be back.</summary>
    private const double RejoinSeconds = 90;

    private const int MostEvents = 1000;
    private const int MostAbilities = 200;

    private class Death {
        public double At;
        public HuntEvent Event = null!;
    }

    /// <summary>The latest death of each runner.</summary>
    private readonly Dictionary<string, Death> _deaths = new();

    /// <summary>What the run had of each runner when last looked: deaths and revivals.</summary>
    private readonly Dictionary<string, (int Deaths, int Revivals)> _seen = new();

    /// <summary>The latest hit of the other team that each player took.</summary>
    private readonly Dictionary<string, (HuntMember By, double At)> _lastHit = new();

    private readonly Dictionary<string, string> _lastRoom = new();
    private readonly Dictionary<string, int> _chase = new();

    /// <summary>Since when a hunter is in their room, and whether they were reported.</summary>
    private readonly Dictionary<string, (string Scene, double Since, bool Reported)> _hunterIn = new();

    private double _lifelineUntil;

    /// <summary>The station that each waiting hunter has been promised: "" for the start.</summary>
    private readonly Dictionary<string, string> _prepared = new();

    /// <summary>The kills that reach the goal of act 1: the Last Judge, and Phantom on the other way up.</summary>
    private static readonly HashSet<string> Act1Bosses = ["defeatedLastJudge", "defeatedPhantom"];

    private void ResetPlay() {
        _deaths.Clear();
        _seen.Clear();
        _lastHit.Clear();
        _lastRoom.Clear();
        _chase.Clear();
        _shut = "";
        _hunterIn.Clear();
        _lifelineUntil = 0;
        _prepared.Clear();
        _second = 0;
    }

    private double RespawnTime() =>
        Rules.HuntRespawnTime + State.Members.Values.Count(m => m.Turned) * Rules.HuntRespawnPerTurned;

    private void Wait(HuntMember member, double seconds) {
        member.Role = HuntRole.Waiting;
        member.SpawnAt = State.Clock + seconds;
        member.FirstSpawn = false;
        var key = State.Members.FirstOrDefault(m => m.Value == member).Key;
        if (key != null) _prepared.Remove(key);
    }

    /// <summary>The members who are connected, with their keys.</summary>
    private IEnumerable<(HuntPeer Peer, HuntMember Member)> Here() {
        foreach (var peer in _world.Peers) {
            if (State.Members.TryGetValue(peer.Key, out var member)) yield return (peer, member);
        }
    }

    private IEnumerable<(HuntPeer Peer, HuntMember Member)> Playing(HuntTeam team) =>
        Here().Where(m => m.Member.Team == team && m.Member.Role == HuntRole.Playing);

    private string AreaOf(ushort id) {
        var (zone, mapZone) = _world.Zones(id);
        return zone is "" or "NONE" ? mapZone : zone;
    }

    private HuntEvent AddEvent(HuntEventKind kind, string who, string? by = null, string? what = null, string? area = null) {
        var happened = new HuntEvent { At = (int) State.Clock, Kind = kind, Who = who, By = by, What = what, Area = area };
        if (State.Events.Count < MostEvents) State.Events.Add(happened);
        return happened;
    }

    private void Notify(HuntTeam? team, HuntNotice notice) {
        foreach (var (peer, member) in Here()) {
            if (peer.Ready && (team == null || member.Team == team)) {
                _world.Send(peer.Id, new HuntMessage { Notice = notice });
            }
        }
    }

    private void Notify(HuntTeam? team, HuntEvent happened, string text) =>
        Notify(team, new HuntNotice { Event = happened, Text = text });

    /// <summary>The sentence with the place in it where the place has a name.</summary>
    private static string InPlace(string without, string with, string? area) =>
        HuntPlaces.ZoneName(area).Length == 0 ? without : with;

    /// <summary>A hunter asks for their station some seconds ahead, to load it before their time.</summary>
    private string? OnPrepare(HuntPeer peer, HuntMember member, HuntAction action) {
        if (State.Phase != HuntPhase.Running || State.Decided != null) return "not_running";
        if (member.Team != HuntTeam.Hunter || member.Role != HuntRole.Waiting) return "not_waiting";
        if (peer.Character != member.Character) return "not_picked";
        if (State.Clock < member.SpawnAt - PrepareSeconds) return "too_early";
        if (action.Id != null && (member.FirstSpawn || Stations().All(s => s.Id != action.Id))) return "no_station";

        _prepared[peer.Key] = action.Id ?? "";
        TestEventLog.Log("hunt_prepare", ("player", peer.Id), ("station", action.Id));
        return Stored();
    }

    private string? OnSpawn(HuntPeer peer, HuntMember member, HuntAction action) {
        if (State.Phase != HuntPhase.Running || State.Decided != null) return "not_running";
        if (member.Team != HuntTeam.Hunter || member.Role != HuntRole.Waiting) return "not_waiting";
        if (peer.Character != member.Character) return "not_picked";
        // The clocks of the games run a little ahead or behind
        if (State.Clock < member.SpawnAt - 0.5) return "too_early";

        // A station that was promised stays theirs, also with a runner on the way there by now
        var prepared = _prepared.TryGetValue(peer.Key, out var promised) && promised == (action.Id ?? "");
        if (!prepared && action.Id != null &&
            (member.FirstSpawn || Stations().All(s => s.Id != action.Id))) return "no_station";

        _prepared.Remove(peer.Key);
        member.Role = HuntRole.Playing;
        member.FirstSpawn = false;
        var happened = AddEvent(HuntEventKind.HunterSpawned, member.Name);
        Refresh();
        _world.Woke(peer.Id);
        Notify(null, happened, Texts.Get("manhunt.notices.on_the_hunt", ("player", member.Name)));
        // Who was loading there is in the room already, and brings no news of a move
        if (prepared && _world.Locate(peer.Id)?.Scene is { Length: > 0 } scene) Warn(member, scene);
        return Stored();
    }

    /// <summary>The open stations outside of the areas of the runners.</summary>
    private List<HuntStation> Stations() {
        var taken = new HashSet<string>();
        foreach (var (peer, member) in Here()) {
            if (member.Team != HuntTeam.Runner || member.Role == HuntRole.Out) continue;

            var (zone, mapZone) = _world.Zones(peer.Id);
            taken.Add(zone);
            taken.Add(mapZone);
            if (_world.Locate(peer.Id) is { } place) taken.Add(place.Scene);
        }

        return HuntPlaces.Stations
                         .Where(s => _world.IsSet(s.Id) && !taken.Contains(s.Area) && !taken.Contains(s.Scene))
                         .Select(s => new HuntStation { Id = s.Id, Scene = s.Scene, Area = s.Area })
                         .ToList();
    }

    private string? OnDied(HuntPeer peer, HuntMember member, HuntAction action) {
        if (!InMatch) return "no_match";
        // After the decision only who did it is still news
        if (State.Decided != null && !_deaths.ContainsKey(peer.Key)) return "decided";

        var killer = Here().FirstOrDefault(m => m.Peer.Id == action.By && m.Member.Team != member.Team).Member;
        var area = string.IsNullOrEmpty(action.Area) ? AreaOf(peer.Id) : action.Area;
        if (member.Team == HuntTeam.Hunter) {
            if (member.Role != HuntRole.Playing || State.Decided != null) return "not_alive";

            var happened = Died(member, killer, action.What, area);
            Wait(member, RespawnTime());
            Refresh();
            _world.Died(peer.Id);
            Notify(null, happened, DeathText(happened));
            return Stored();
        }

        if (member.Team != HuntTeam.Runner) return "no_team";

        // The run may have heard of this death already: then only who did it is new
        if (_deaths.TryGetValue(peer.Key, out var death) && State.Clock - death.At < SameDeathSeconds) {
            if (killer == null || death.Event.By != null) return "known";

            Credit(death.Event, killer, action.What);
            return Stored();
        }

        if (State.Decided != null) return "decided";

        if (member.Role is HuntRole.Out or HuntRole.Bound) return "not_alive";

        var runnerDeath = Died(member, killer ?? HitBy(peer.Key), action.What, area);
        _deaths[peer.Key] = new Death { At = State.Clock, Event = runnerDeath };
        Notify(null, runnerDeath, DeathText(runnerDeath));

        if (SteelSoul) {
            _world.Run?.OnAction(peer.Id, new RunAction {
                Kind = RunActionKind.Died, Scene = action.Scene, X = action.X, Y = action.Y, Area = action.Area
            });
            SyncRunners();
            return null;
        }

        if (Rules.HuntLoseBy == 1) {
            member.Lives = System.Math.Max(0, member.Lives - 1);
            if (member.Lives == 0) Out(member);
        } else {
            State.TimeLost += Rules.HuntTimeLostPerDeath;
        }

        CheckEnd();
        return Stored();
    }

    private HuntMember? HitBy(string key) =>
        _lastHit.TryGetValue(key, out var hit) && State.Clock - hit.At < SameDeathSeconds ? hit.By : null;

    /// <summary>Count a death and make its line.</summary>
    private HuntEvent Died(HuntMember member, HuntMember? killer, string? cause, string? area) {
        member.Stats.Deaths++;
        var happened = AddEvent(HuntEventKind.Death, member.Name, null, cause, area);
        if (killer != null) Credit(happened, killer, cause);
        return happened;
    }

    private static void Credit(HuntEvent death, HuntMember killer, string? cause) {
        death.Kind = HuntEventKind.Kill;
        death.By = killer.Name;
        death.What ??= cause;
        killer.Stats.Kills++;
    }

    private static string DeathText(HuntEvent death) =>
        death.By == null ? Texts.Get("manhunt.notices.died", ("player", death.Who)) : Texts.Get("manhunt.notices.killed_by", ("by", death.By), ("player", death.Who));

    /// <summary>
    /// Take the roles of the runners from their characters, and in a Steel Soul match the deaths and revivals that the
    /// run has noted.
    /// </summary>
    public void SyncRunners() {
        if (!InMatch || State.Decided != null) return;

        var changed = false;
        foreach (var (key, member) in State.Members.ToList()) {
            if (member.Team != HuntTeam.Runner || member.Character == null ||
                !Save.Characters.TryGetValue(member.Character, out var character)) continue;

            var peer = _world.Peers.FirstOrDefault(p => p.Key == key);
            var before = _seen.TryGetValue(key, out var seen) ? seen : (Deaths: 0, Revivals: 0);
            _seen[key] = (character.Deaths, character.Revivals);

            if (character.Deaths > before.Deaths &&
                !(_deaths.TryGetValue(key, out var death) && State.Clock - death.At < SameDeathSeconds)) {
                var happened = Died(member, HitBy(key), null, peer == null ? null : AreaOf(peer.Id));
                _deaths[key] = new Death { At = State.Clock, Event = happened };
                Notify(null, happened, DeathText(happened));
                changed = true;
            }

            if (character.Revivals > before.Revivals) {
                Notify(null, AddEvent(HuntEventKind.Revived, member.Name), Texts.Get("manhunt.notices.revived", ("player", member.Name)));
                changed = true;
            }

            var role = character.Life switch {
                _ when member.Role == HuntRole.Out => HuntRole.Out,
                LifeState.Bound => HuntRole.Bound,
                LifeState.Fallen => HuntRole.Out,
                _ => peer != null && peer.Character == member.Character && character.Wake == null
                    ? HuntRole.Playing
                    : HuntRole.None
            };
            if (role == member.Role) continue;

            changed = true;
            member.Role = role;
            if (role == HuntRole.Bound) member.SpawnAt = State.Clock + Rules.HuntTurnAfter;
            if (role == HuntRole.Out) Out(member);
        }

        CheckEnd();
        if (!changed || !InMatch || State.Decided != null) return;

        Refresh();
        _world.Changed(true);
        Publish();
    }

    /// <summary>A runner is out for good.</summary>
    private void Out(HuntMember member) {
        member.Role = HuntRole.Out;
        member.Stats.Survived = (int) State.Clock;
    }

    /// <summary>
    /// In an infection match whoever is out becomes a hunter, but not at once: their death is seen first, and the hit
    /// and the hunter that caused it may be told after it. The last one ends the match, there is nothing left to hunt.
    /// </summary>
    private void TurnRunners() {
        if (!Infection) return;

        foreach (var (key, member) in State.Members.ToList()) {
            if (member is not { Team: HuntTeam.Runner, Role: HuntRole.Out, Turned: false } || !AnyRunnerLeft()) continue;
            if (_deaths.TryGetValue(key, out var death) && State.Clock - death.At < LastDeathSeconds) continue;

            Turn(key, member);
            Refresh();
            _world.Changed(true);
            Publish();
        }
    }

    private void Turn(string key, HuntMember member) {
        var peer = _world.Peers.FirstOrDefault(p => p.Key == key);
        if (member.Character != null && _world.Run is { } run) {
            run.Retire(member.Character);
            run.SendAll();
        }

        member.Turned = true;
        // From here on a hunter's counts
        member.RunnerStats = member.Stats;
        member.Stats = new HuntStats();
        _away.Remove(key);
        Notify(null, AddEvent(HuntEventKind.Turned, member.Name), Texts.Get("manhunt.notices.now_hunter", ("player", member.Name)));
        if (peer == null) {
            // The character of a hunter is made when they are back
            member.Team = HuntTeam.None;
            member.Character = null;
        } else {
            member.Team = HuntTeam.Hunter;
            member.Character = CreateCharacter(key, member);
            // Their game goes to the menu and joins again for the new character
            _rejoins[key] = Now().AddSeconds(RejoinSeconds);
            Wait(member, RespawnTime());
            Refresh();
            _world.Died(peer.Id);
        }

        _world.SidesChanged();
    }

    private string? OnGiveUp(HuntPeer peer, HuntMember member) {
        if (member.Team != HuntTeam.Runner || member.Role != HuntRole.Bound) return "not_bound";

        _world.Run?.OnAction(peer.Id, new RunAction { Kind = RunActionKind.GiveUp });
        SyncRunners();
        return null;
    }

    /// <summary>A runner is a runner as long as they are not out.</summary>
    private bool AnyRunnerLeft() =>
        State.Members.Values.Any(m => m.TookPart && m.Team == HuntTeam.Runner && m.Role != HuntRole.Out);

    private double? TimeLimit() {
        var minutes = Rules.HuntTimeLimit == 0 && Rules.HuntLoseBy == 2 ? 120 : Rules.HuntTimeLimit;
        return minutes == 0 ? null : System.Math.Max(0, minutes * 60 - State.TimeLost);
    }

    private void CheckEnd() {
        if (!InMatch) return;

        if (SteelSoul && Save.Meta.RunOver || Rules.HuntLoseBy != 2 && !AnyRunnerLeft()) {
            Decide(HuntEnd.RunnersDead, HuntTeam.Hunter);
        } else if (TimeLimit() is { } limit && State.Clock >= limit) {
            Decide(HuntEnd.TimeUp, HuntTeam.Hunter);
        }
    }

    /// <summary>
    /// The match has a winner: everybody is told at once, and it ends a little later. The first decision counts.
    /// </summary>
    private void Decide(HuntEnd end, HuntTeam winner, string? what = null) {
        if (!InMatch || State.Decided != null) return;

        State.Decided = new HuntDecision { End = end, Winner = winner, What = what };
        State.Phase = HuntPhase.Running;
        _resumeAt = _startAt = null;
        _prepared.Clear();
        _decidedEndAt = Now().AddSeconds(DecidedSeconds);
        TestEventLog.Log("hunt_decided", ("end", end.ToString()), ("winner", winner.ToString()), ("what", what));
        Refresh();
        Stored();
    }

    private string? OnLifeline(HuntMember member) {
        if (State.Phase != HuntPhase.Running || State.Decided != null) return "not_running";
        if (member.Team != HuntTeam.Hunter) return "not_a_hunter";
        if (Rules.HuntLifelineEvery == 0) return "off";
        if (State.Clock < State.NextLifeline) return "too_early";

        State.NextLifeline = State.Clock + Rules.HuntLifelineEvery;
        _lifelineUntil = State.Clock + Rules.HuntLifelineLasts;
        var happened = AddEvent(HuntEventKind.Lifeline, member.Name);
        Notify(HuntTeam.Hunter, happened, Texts.Get("manhunt.notices.looking", ("player", member.Name)));
        Notify(HuntTeam.Runner, happened, Texts.Get("manhunt.notices.seen"));
        SendSightings();
        return Stored();
    }

    private void SendSightings() {
        var sightings = new List<HuntSighting>();
        foreach (var (peer, member) in Here()) {
            if (member.Team != HuntTeam.Runner || member.Role == HuntRole.Out) continue;
            if (_world.Locate(peer.Id) is not { } place) continue;

            sightings.Add(new HuntSighting { Player = peer.Id, Scene = place.Scene, X = place.X, Y = place.Y });
        }

        Notify(HuntTeam.Hunter, new HuntNotice { Sightings = sightings });
    }

    private string? OnGained(HuntMember member, HuntAction action) {
        if (member.Team != HuntTeam.Runner || member.Role == HuntRole.Out) return "not_a_runner";

        var id = action.Id;
        if (id is not { Length: > 0 and <= 64 } || id.Any(c => !char.IsLetterOrDigit(c) && c is not ('_' or ':'))) {
            return "unknown";
        }

        // A game that joins again tells of everything once more
        if (State.Events.Any(e => e.Kind == HuntEventKind.AbilityGained && e.What == id && e.Who == member.Name) ||
            State.Abilities.Count >= MostAbilities) return "known";

        member.Stats.Abilities++;
        var peer = Here().FirstOrDefault(m => m.Member == member).Peer;
        var area = peer == null ? null : AreaOf(peer.Id);
        var happened = AddEvent(HuntEventKind.AbilityGained, member.Name, null, id, area);
        if (Rules.HuntShareAbilities && !State.Abilities.Contains(id)) State.Abilities.Add(id);
        if (Rules.HuntNoticeProgress) {
            Notify(HuntTeam.Hunter, happened, InPlace(Texts.Get("manhunt.notices.gained", ("player", member.Name)), Texts.Get("manhunt.notices.gained_in", ("player", member.Name), ("area", HuntPlaces.ZoneName(area))), area));
        }

        return Stored();
    }

    private string? OnEnding(HuntMember member, HuntAction action) {
        if (State.Phase != HuntPhase.Running || State.Decided != null) return "not_running";
        if (member.Team != HuntTeam.Runner || member.Role != HuntRole.Playing) return "not_a_runner";

        var act2 = Rules.HuntGoal == 1 && (action.Amount & 7) != 0 && _world.IsSet("act2Started");
        var act3 = Rules.HuntGoal == 2 && (action.Amount & 8) != 0 && _world.IsSet("blackThreadWorld");
        if (!act2 && !act3) return "not_the_goal";

        GoalReached();
        return null;
    }

    private void GoalReached(string? boss = null) {
        AddEvent(HuntEventKind.ActReached, "", null, (Rules.HuntGoal + 1).ToString());
        Decide(HuntEnd.GoalReached, HuntTeam.Runner, boss);
    }

    /// <summary>
    /// A boss is past losing, its flag still to come: for the goal this is the kill, and the slow motion belongs to it.
    /// </summary>
    public void OnBossFelled(string flag, IReadOnlyCollection<ushort> players) {
        if (State.Phase != HuntPhase.Running || Rules.HuntGoal != 0 || !Act1Bosses.Contains(flag)) return;

        OnBossBeaten(flag, players);
    }

    private string? OnHitTaken(HuntMember member, HuntAction action) {
        if (State.Phase != HuntPhase.Running) return "not_running";

        var other = Here().FirstOrDefault(m => m.Peer.Id == action.By).Member;
        if (other == null || other.Team == member.Team) return "unknown_player";

        member.Stats.HitsTaken++;
        other.Stats.HitsLanded++;
        var (key, _) = State.Members.FirstOrDefault(m => m.Value == member);
        _lastHit[key] = (other, State.Clock);
        // The death may have arrived before the hit that caused it
        if (_deaths.TryGetValue(key, out var death) && State.Clock - death.At < 1 && death.Event.By == null) {
            Credit(death.Event, other, null);
            _world.Changed(false);
        }

        return null;
    }

    /// <summary>A boss was beaten, with these players there.</summary>
    public void OnBossBeaten(string flag, IReadOnlyCollection<ushort> players) {
        if (!InMatch || State.Decided != null) return;

        var there = Here().Where(m => m.Member.Team == HuntTeam.Runner && players.Contains(m.Peer.Id)).ToList();
        if (there.Count == 0) return;

        foreach (var (_, member) in there) member.Stats.Bosses++;
        var names = string.Join(", ", there.Select(m => m.Member.Name));
        var area = AreaOf(there[0].Peer.Id);
        var happened = AddEvent(HuntEventKind.BossBeaten, names, null, flag, area);
        if (Rules.HuntNoticeBosses) Notify(HuntTeam.Hunter, happened, InPlace(Texts.Get("manhunt.notices.beat_boss", ("players", names)), Texts.Get("manhunt.notices.beat_boss_in", ("players", names), ("area", HuntPlaces.ZoneName(area))), area));
        _world.Changed(true);
        UpdateArenas();
        if (Rules.HuntGoal == 0 && Act1Bosses.Contains(flag)) GoalReached(flag);
    }

    /// <summary>A runner opened something of the world, described by <paramref name="what"/>.</summary>
    public void OnOpened(ushort id, string what) {
        if (!InMatch || !Rules.HuntNoticeProgress) return;

        var runner = Here().FirstOrDefault(m => m.Peer.Id == id && m.Member.Team == HuntTeam.Runner);
        if (runner.Member == null) return;

        var area = AreaOf(id);
        Notify(HuntTeam.Hunter, new HuntNotice { Text = InPlace(Texts.Get("manhunt.notices.opened", ("player", runner.Member.Name), ("what", what)), Texts.Get("manhunt.notices.opened_in", ("player", runner.Member.Name), ("what", what), ("area", HuntPlaces.ZoneName(area))), area) });
    }

    /// <summary>A player changed rooms.</summary>
    public void OnMoved(ushort id) {
        if (!InMatch) return;

        var (peer, member) = Here().FirstOrDefault(m => m.Peer.Id == id);
        if (member == null || _world.Locate(id)?.Scene is not { Length: > 0 } scene) return;

        _lastRoom.TryGetValue(peer.Key, out var before);
        _lastRoom[peer.Key] = scene;
        if (member.Team == HuntTeam.Runner) {
            member.Rooms.Add(scene);
            member.Stats.Rooms = member.Rooms.Count;

            // From one station straight to another: a ride
            if (Rules.HuntNoticeTravel && before != scene && IsStation(before) && IsStation(scene)) {
                Notify(HuntTeam.Hunter, new HuntNotice {
                    Text = InPlace(Texts.Get("manhunt.notices.bellway", ("player", member.Name)), Texts.Get("manhunt.notices.bellway_in", ("player", member.Name), ("area", HuntPlaces.ZoneName(AreaOf(id)))), AreaOf(id))
                });
            }
        }

        if (member.Role == HuntRole.Playing && before != scene) Warn(member, scene);
        UpdateArenas();
    }

    private static bool IsStation(string? scene) => HuntPlaces.Stations.Any(s => s.Scene == scene);

    /// <summary>A hunter who comes into the room of a runner sounds an alarm for them, or is reported in a boss room.</summary>
    private void Warn(HuntMember member, string scene) {
        var runners = Playing(HuntTeam.Runner).ToList();
        if (member.Team == HuntTeam.Hunter) {
            foreach (var (runner, _) in runners.Where(r => _world.Locate(r.Peer.Id)?.Scene == scene)) {
                _world.Send(runner.Id, new HuntMessage { Notice = new HuntNotice { Alarm = true } });
            }
        }
    }

    /// <summary>Whether the room has a boss that is known to be unbeaten.</summary>
    private bool UnbeatenBoss(string scene) {
        var room = HuntBossRooms.Find(scene);
        var flag = room?.Act3Flag != null && _world.IsSet("blackThreadWorld") ? room.Act3Flag : room?.Flag;
        return flag != null && !_world.IsSet(flag);
    }

    private bool RunnerIn(string scene) => Playing(HuntTeam.Runner).Any(r => _world.Locate(r.Peer.Id)?.Scene == scene);

    /// <summary>Once a second while the match runs, and after every move.</summary>
    private void TickPlay(double passed) {
        if (State.Phase != HuntPhase.Running) return;

        foreach (var (key, member) in State.Members.ToList()) {
            var turns = Infection && member is { Team: HuntTeam.Runner, Role: HuntRole.Bound } &&
                        State.Clock >= member.SpawnAt;
            var gone = _away.TryGetValue(key, out var at) && State.Clock >= at;
            if (!turns && !gone) continue;

            _away.Remove(key);
            Out(member);
            CheckEnd();
            if (!InMatch || State.Decided != null) return;

            Refresh();
            _world.Changed(true);
            Publish();
        }

        TurnRunners();
        CheckEnd();
        if (!InMatch || State.Decided != null) return;

        if (Rules.HuntGoal == 0 && _world.IsSet("act2Started")) {
            GoalReached();
            return;
        }

        _second += passed;
        if (_second < 1) return;

        var seconds = (int) _second;
        _second -= seconds;

        CountChases(seconds);
        if (_lifelineUntil > 0) {
            if (State.Clock < _lifelineUntil) {
                SendSightings();
            } else {
                _lifelineUntil = 0;
                Notify(HuntTeam.Hunter, new HuntNotice { Sightings = [] });
            }
        }

        // A boss flag or the wait after a runner went in may have changed it
        UpdateArenas();
        ReportLoiterers();
    }

    private void CountChases(int seconds) {
        var hunters = Playing(HuntTeam.Hunter)
                      .Select(h => (h.Member, Scene: _world.Locate(h.Peer.Id)?.Scene))
                      .Where(h => h.Scene != null).ToList();
        var chasing = new HashSet<HuntMember>();
        foreach (var (peer, member) in Playing(HuntTeam.Runner)) {
            var scene = _world.Locate(peer.Id)?.Scene;
            var near = hunters.Where(h => h.Scene == scene).Select(h => h.Member).ToList();
            if (near.Count == 0) {
                _chase.Remove(peer.Key);
                continue;
            }

            var length = (_chase.TryGetValue(peer.Key, out var was) ? was : 0) + seconds;
            _chase[peer.Key] = length;
            member.Stats.Chase += seconds;
            member.Stats.LongestChase = System.Math.Max(member.Stats.LongestChase, length);
            foreach (var hunter in near) {
                if (chasing.Add(hunter)) hunter.Stats.Chase += seconds;
                hunter.Stats.LongestChase = System.Math.Max(hunter.Stats.LongestChase, length);
            }

            if (length > State.ChaseSeconds) {
                State.Chase = Texts.Get("manhunt.highlights.chase",
                    ("runner", member.Name),
                    ("hunters", string.Join(Texts.Get("manhunt.highlights.and"), near.Select(h => h.Name))));
                State.ChaseSeconds = length;
            }
        }
    }

    private void ReportLoiterers() {
        foreach (var (peer, member) in Playing(HuntTeam.Hunter)) {
            var scene = _world.Locate(peer.Id)?.Scene ?? "";
            if (!_hunterIn.TryGetValue(peer.Key, out var stay) || stay.Scene != scene ||
                !UnbeatenBoss(scene) || RunnerIn(scene)) {
                _hunterIn[peer.Key] = (scene, State.Clock, false);
            } else if (!stay.Reported && State.Clock - stay.Since >= LoiterSeconds) {
                _hunterIn[peer.Key] = (scene, stay.Since, true);
                Notify(HuntTeam.Runner, new HuntNotice { Text = InPlace(Texts.Get("manhunt.notices.waits_at_boss"), Texts.Get("manhunt.notices.waits_at_boss_in", ("area", HuntPlaces.ZoneName(AreaOf(peer.Id)))), AreaOf(peer.Id)) });
            }
        }
    }

    #region Boss rooms

    /// <summary>What each hunter was last told is shut, to tell of changes only.</summary>
    private string _shut = "";

    /// <summary>The boss rooms that are shut for this hunter, and why (the arenas decide, see ServerHuntArenas).</summary>
    private (List<string> Closed, List<string> Early, List<string> Full) ClosedFor(ushort id) {
        var early = new List<string>();
        var full = new List<string>();
        return (_world.ClosedFor(id, Rules, early, full), early, full);
    }

    private string Shut() => string.Join(";", Here().Where(m => m.Member.Team == HuntTeam.Hunter).Select(m => {
        var (closed, early, _) = ClosedFor(m.Peer.Id);
        return $"{m.Peer.Id}:{string.Join("|", closed)}/{early.Count}";
    }));

    /// <summary>Tell the hunters if what is shut for them changed. Also who is refused now.</summary>
    public void UpdateArenas() {
        if (!InMatch) return;

        if (Shut() == _shut) Refresh();
        else Publish();
    }

    /// <summary>A player came into the boss area of a room, or left it.</summary>
    public void OnPresence(ushort id, string scene, bool inside) {
        var (_, member) = Here().FirstOrDefault(m => m.Peer.Id == id);
        if (inside && member?.Team == HuntTeam.Hunter && member.Role == HuntRole.Playing &&
            Rules.HuntArenasBefore == 1 && UnbeatenBoss(scene) && !RunnerIn(scene)) {
            Notify(HuntTeam.Runner, new HuntNotice { Text = InPlace(Texts.Get("manhunt.notices.at_boss"), Texts.Get("manhunt.notices.at_boss_in", ("area", HuntPlaces.ZoneName(AreaOf(id)))), AreaOf(id)) });
        }

        UpdateArenas();
    }

    #endregion
}
