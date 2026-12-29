// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Server.Run;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Server.Hunt;

/// <summary>A connected player of a Manhunt world. The key is the hash that the world stores them by.</summary>
internal record HuntPeer(ushort Id, string Key, string Name, bool IsHost, bool CanManage, bool Ready, string? Character);

/// <summary>What the match needs of the world that is played. All of it is called while the world is locked.</summary>
internal interface IHuntWorld {
    WorldSave Save { get; }
    IReadOnlyList<HuntPeer> Peers { get; }
    RunPlace? Locate(ushort id);

    /// <summary>The map zone of the player's room and that of the map which has it, both as the game names them.</summary>
    (string Zone, string MapZone) Zones(ushort id);

    /// <summary>Whether a value of the world is set.</summary>
    bool IsSet(string playerData);

    /// <summary>The boss rooms that are shut for a hunter, and among them those without a runner and the full.</summary>
    List<string> ClosedFor(ushort id, WorldRules rules, List<string> early, List<string> full);

    /// <summary>The run of the runners by Steel Soul rules, null if they do not lose that way.</summary>
    ServerRunManager? Run { get; }

    /// <summary>Set up (or with false drop) <see cref="Run"/> for the rules as they are.</summary>
    void SetRun(bool on);

    /// <summary>
    /// Empty the world, with the same name, rules and players. With <paramref name="characters"/> the characters go
    /// too: a new game. Without, only what was done in the world, so that whoever joins again finds it fresh.
    /// </summary>
    void NewGame(bool characters);

    /// <summary>The server settings by ID as they are now.</summary>
    Dictionary<string, string>? Settings { get; }

    /// <summary>Change a server setting in the lobby. Null, or why not.</summary>
    string? SetSetting(string id, string value);

    void WriteRecap(HuntRecap recap);

    /// <summary>The world changed. With <paramref name="now"/> it is written right away.</summary>
    void Changed(bool now);

    void Send(ushort id, HuntMessage message);

    /// <summary>A player is out of the game now: the fights and the scene hosts have to hear of it.</summary>
    void Died(ushort id);

    /// <summary>A player plays again.</summary>
    void Woke(ushort id);

    /// <summary>The match started or ended, or somebody changed sides: who sees whom on the map changed.</summary>
    void SidesChanged();
}

/// <summary>
/// The lobby and the match of a Manhunt world (docs/design/gamemodes-and-settings.md, 5; manhunt-build.md): teams, the
/// clock, spawns, deaths, the goal, what hunters know, and the recap. It only changes <see cref="IHuntWorld.Save"/> and
/// tells everybody with a <see cref="HuntStatus"/>. Not safe for several threads, but for what says so.
/// </summary>
internal partial class ServerHuntManager {
    /// <summary>How long the loading of the runners is waited for.</summary>
    private const double LoadingSeconds = 90;

    /// <summary>The hunters' games are waited for this long after those of the runners are there.</summary>
    private const double HunterLoadingSeconds = 15;

    /// <summary>The countdown to the shared start.</summary>
    private const double StartSeconds = 7;

    /// <summary>From the decision of a match to its end: the games show it, a late "who did it" still counts.</summary>
    private const double DecidedSeconds = 5;

    /// <summary>The countdown after a pause.</summary>
    private const double ResumeSeconds = 5;

    /// <summary>A team with nobody online loses after this long, as a runner in an infection match is out.</summary>
    private const double GoneSeconds = 300;

    /// <summary>The longest time between two states.</summary>
    private const double StatusSeconds = 5;

    /// <summary>How often the clock alone is worth a write of the world.</summary>
    private const double ClockSaveSeconds = 30;

    private readonly IHuntWorld _world;

    /// <summary>The time and chance, which tests set.</summary>
    internal Func<DateTime> Now = () => DateTime.UtcNow;

    internal Random Random = new();

    private long _number = DateTime.UtcNow.Ticks;
    private DateTime _last;
    private DateTime _sentAt;
    private DateTime _savedAt;
    private double _second;

    private DateTime _loadingUntil;
    private DateTime? _runnersLoadedAt;
    private DateTime? _startAt;
    private DateTime _decidedEndAt;
    private DateTime? _resumeAt;
    private string _pauseReason = "";
    /// <summary>Somebody paused on purpose: no team loses by being away.</summary>
    private bool _pausedByManager;

    /// <summary>More names than this do not fit on the line of a pause.</summary>
    private const int NamesShown = 3;
    private DateTime? _goneSince;
    private HuntTeam _gone;

    /// <summary>The players whose game has loaded and stands ready.</summary>
    private readonly HashSet<string> _loaded = [];

    /// <summary>When a runner who is away counts as out (infection).</summary>
    private readonly Dictionary<string, double> _away = new();

    /// <summary>
    /// Players whose game leaves and joins again by itself (a runner who turned): until then this is no leaving.
    /// </summary>
    private readonly Dictionary<string, DateTime> _rejoins = new();

    /// <summary>The recap of which match each player has.</summary>
    private readonly Dictionary<ushort, int> _recapSent = new();

    public ServerHuntManager(IHuntWorld world) {
        _world = world;
    }

    private WorldSave Save => _world.Save;
    private HuntState State => Save.Hunt ??= new HuntState();
    private WorldRules Rules => Save.Rules ??= new WorldRules();

    public HuntPhase Phase => State.Phase;

    private bool InMatch => State.Phase != HuntPhase.Lobby;

    /// <summary>Whether the runners play Steel Soul.</summary>
    private bool SteelSoul => Rules.HuntLoseBy == 0;

    private bool Infection => Rules.HuntOutRunners == 1 && Rules.HuntLoseBy != 2;

    /// <summary>The world was opened: a match that ran goes on only when somebody says so.</summary>
    public void Opened() {
        _last = Now();
        if (!InMatch) return;

        // What was decided stays decided
        if (State.Decided is { } decided) {
            _world.SetRun(SteelSoul);
            ResetMatch();
            EndMatch(decided.End, decided.Winner);
            return;
        }

        State.Phase = HuntPhase.Paused;
        _world.SetRun(SteelSoul);
        ResetMatch();
        _pausedByManager = true;
        _pauseReason = Texts.Get("manhunt.answers.saved");
        foreach (var (key, member) in State.Members) {
            if (member.Team == HuntTeam.Hunter && member.Role == HuntRole.Playing) Wait(member, 0);
            if (member.Team == HuntTeam.Runner && member.Role == HuntRole.Playing) member.Role = HuntRole.None;
            if (member.Character != null && Save.Characters.TryGetValue(member.Character, out var character)) {
                _seen[key] = (character.Deaths, character.Revivals);
            }
        }

        Refresh();
    }

    /// <summary>A player has everything of the login.</summary>
    public void OnReady(HuntPeer peer) {
        if (!State.Members.TryGetValue(peer.Key, out var member)) {
            member = State.Members[peer.Key] = new HuntMember { Name = peer.Name };
        }

        member.Name = peer.Name;
        _away.Remove(peer.Key);
        _rejoins.Remove(peer.Key);
        _recapSent.Remove(peer.Id);
        if (InMatch) Join(peer, member);
        _world.Changed(false);
        Publish();
    }

    /// <summary>A player has another name, which the server only allows between matches.</summary>
    public void OnRenamed(string key, string name) {
        if (!State.Members.TryGetValue(key, out var member)) return;

        member.Name = name;
        _world.Changed(false);
        Publish();
    }

    /// <summary>A player joins a match that runs.</summary>
    private void Join(HuntPeer peer, HuntMember member) {
        // Who was not there at the start becomes a hunter, whatever they chose in an earlier lobby, and so does a runner
        // who was out while away (infection)
        if (member.Team == HuntTeam.None || !member.TookPart) {
            member.Team = HuntTeam.Hunter;
            member.FirstSpawn = true;
            member.SpawnAt = System.Math.Max(State.Clock, Rules.HuntFirstHunter);
            member.Role = HuntRole.Waiting;
        }

        if (member.Character == null || !Save.Characters.ContainsKey(member.Character)) {
            member.Character = CreateCharacter(peer.Key, member);
            if (member.Team == HuntTeam.Hunter && member.Role != HuntRole.Waiting) Wait(member, 0);
            if (member.Team == HuntTeam.Runner) member.Lives = Rules.HuntLives;
        }

        Refresh();
        _world.SidesChanged();
    }

    /// <summary>A player left, and is no longer in <see cref="IHuntWorld.Peers"/>.</summary>
    public void OnLeft(string key) {
        if (State.Members.TryGetValue(key, out var member) && InMatch) {
            _loaded.Remove(key);
            if (member.Team == HuntTeam.Hunter && member.Role == HuntRole.Playing) {
                // As after a death, so that leaving is no way to get somewhere else
                Wait(member, RespawnTime());
            } else if (member.Team == HuntTeam.Runner && member.Role == HuntRole.Playing) {
                member.Role = HuntRole.None;
            }

            if (member.Team == HuntTeam.Runner && member.Role != HuntRole.Out && Infection) {
                _away[key] = State.Clock + GoneSeconds;
            }

            if (!Rejoins(key)) AddEvent(HuntEventKind.Left, member.Name);
            _world.Changed(true);
        }

        Publish();
    }

    #region Actions

    public void OnAction(ushort id, HuntAction action) {
        var peer = _world.Peers.FirstOrDefault(p => p.Id == id);
        if (peer is not { Ready: true } || !State.Members.TryGetValue(peer.Key, out var member)) return;

        var refusal = Handle(peer, member, action);
        if (refusal == null && action.Kind == HuntActionKind.HitTaken) return;

        TestEventLog.Log("hunt_action", ("player", id), ("kind", action.Kind.ToString()), ("refused", refusal));
    }

    /// <summary>An action of somebody who manages the server without playing, from its web page.</summary>
    /// <returns>Null, or a sentence on why it was refused.</returns>
    public string? Manage(HuntAction action, string by) {
        if (action.Kind is not (HuntActionKind.SetTeam or HuntActionKind.SetRule or HuntActionKind.SetPreset or
            HuntActionKind.SetOrder or HuntActionKind.Start or HuntActionKind.Pause or HuntActionKind.Resume or
            HuntActionKind.Abort)) return Texts.Get("manhunt.answers.only_players");

        if (action.Kind == HuntActionKind.SetTeam && action.Player == null) return Texts.Get("manhunt.answers.choose_player");

        var peer = new HuntPeer(ushort.MaxValue, "", by, false, true, true, null);
        var refusal = Handle(peer, new HuntMember(), action);
        TestEventLog.Log("hunt_action", ("by", by), ("kind", action.Kind.ToString()), ("refused", refusal));
        return refusal switch {
            null => null,
            "match_runs" => Texts.Get("manhunt.answers.match_runs"),
            "no_match" => Texts.Get("manhunt.answers.no_match"),
            "not_paused" => Texts.Get("manhunt.answers.not_paused"),
            "team_missing" => Texts.Get("manhunt.answers.team_missing"),
            "unknown_player" => Texts.Get("manhunt.answers.player_offline"),
            "unknown_preset" or "unknown" => Texts.Get("manhunt.answers.unknown_choice"),
            "locked" => Texts.Get("manhunt.answers.locked"),
            _ => refusal
        };
    }

    private string? Handle(HuntPeer peer, HuntMember member, HuntAction action) =>
        action.Kind switch {
            HuntActionKind.SetTeam => OnSetTeam(peer, member, action),
            HuntActionKind.SetRule => OnSetRule(peer, action),
            HuntActionKind.SetPreset => OnSetPreset(peer, action),
            HuntActionKind.SetOrder => OnSetOrder(peer, action),
            HuntActionKind.Start => OnStart(peer),
            HuntActionKind.Pause => OnPause(peer),
            HuntActionKind.Resume => OnResume(peer),
            HuntActionKind.Abort => OnAbort(peer),
            HuntActionKind.Loaded => OnLoaded(peer, member),
            HuntActionKind.Spawn => OnSpawn(peer, member, action),
            HuntActionKind.Died => OnDied(peer, member, action),
            HuntActionKind.Lifeline => OnLifeline(member),
            HuntActionKind.Gained => OnGained(member, action),
            HuntActionKind.Ending => OnEnding(member, action),
            HuntActionKind.HitTaken => OnHitTaken(member, action),
            HuntActionKind.GiveUp => OnGiveUp(peer, member),
            HuntActionKind.Prepare => OnPrepare(peer, member, action),
            _ => "unknown"
        };

    private string? OnSetTeam(HuntPeer peer, HuntMember member, HuntAction action) {
        if (InMatch) return "match_runs";
        if (action.Team > HuntTeam.Hunter) return "unknown";

        var whom = member;
        if (action.Player is { } other && other != peer.Id) {
            if (!peer.CanManage) return "not_allowed";

            var key = _world.Peers.FirstOrDefault(p => p.Id == other)?.Key;
            if (key == null || !State.Members.TryGetValue(key, out whom)) return "unknown_player";
        } else if (!peer.CanManage && Rules.HuntTeamPick != 0) {
            return "not_allowed";
        }

        whom.Team = action.Team;
        return Stored();
    }

    private string? OnSetRule(HuntPeer peer, HuntAction action) {
        if (InMatch) return "match_runs";
        if (!peer.CanManage || action.Id == null) return "not_allowed";

        if (RuleCatalog.Find(action.Id) is { Gamemode: Gamemode.Manhunt } rule) {
            if (rule.Write(Rules, action.Value) is { } error) return error;
        } else if (_world.SetSetting(action.Id, action.Value ?? "") is { } refusal) {
            return refusal;
        }

        Save.Meta.Preset = RuleCatalog.PresetOf(Gamemode.Manhunt, Rules);
        return Stored();
    }

    private string? OnSetPreset(HuntPeer peer, HuntAction action) {
        if (InMatch) return "match_runs";
        if (!peer.CanManage) return "not_allowed";

        var preset = RuleCatalog.Presets(Gamemode.Manhunt).FirstOrDefault(p => p.Id == action.Id);
        if (preset == null) return "unknown_preset";

        Save.Rules = preset.Create();
        Save.Meta.Preset = preset.Id;
        return Stored();
    }

    private string? OnSetOrder(HuntPeer peer, HuntAction action) {
        if (InMatch) return "match_runs";
        if (!peer.CanManage) return "not_allowed";

        var key = _world.Peers.FirstOrDefault(p => p.Id == action.Player)?.Key;
        if (key == null) return "unknown_player";

        var order = HunterOrder().ToList();
        order.Remove(key);
        order.Insert(System.Math.Max(0, System.Math.Min(action.Amount - 1, order.Count)), key);
        State.Order = order;
        return Stored();
    }

    private string? Stored() {
        _world.Changed(true);
        Publish();
        return null;
    }

    #endregion

    /// <summary>The hunters of the lobby or match in their order.</summary>
    private IEnumerable<string> HunterOrder() {
        var hunters = State.Members.Where(m => m.Value.Team == HuntTeam.Hunter).Select(m => m.Key).ToList();
        var ordered = State.Order.Where(hunters.Contains).Distinct().ToList();
        return ordered.Concat(hunters.Except(ordered));
    }

    /// <summary>Why a match cannot be started now, null if it can.</summary>
    private string? StartRefusal() {
        if (InMatch) return Texts.Get("manhunt.answers.already_runs");

        var online = _world.Peers.Where(p => p.Ready && State.Members.ContainsKey(p.Key))
                           .Select(p => State.Members[p.Key]).ToList();
        if (Rules.HuntTeamPick == 2) {
            return online.Count >= 2 ? null : Texts.Get("manhunt.answers.too_few");
        }

        if (online.All(m => m.Team != HuntTeam.Runner)) return Texts.Get("manhunt.answers.no_runner");

        // Who has not chosen becomes a hunter
        return online.Any(m => m.Team != HuntTeam.Runner) ? null : Texts.Get("manhunt.answers.no_hunter");
    }

    private void Shuffle<T>(IList<T> list) {
        for (var i = list.Count - 1; i > 0; i--) {
            var other = Random.Next(i + 1);
            (list[i], list[other]) = (list[other], list[i]);
        }
    }

    private string CreateCharacter(string key, HuntMember member) {
        var difficulty = member.Team == HuntTeam.Runner ? Rules.HuntRunnerDifficulty : Rules.HuntHunterDifficulty;
        DifficultyProfile.TryCreateFromPreset(
            difficulty switch { 1 => "easy", 2 => "assist", 3 => "story", _ => "normal" }, out var profile
        );
        var id = Guid.NewGuid().ToString("N");
        _seen.Remove(key);
        Save.Characters[id] = new WorldCharacter {
            Name = member.Name, CreatedBy = member.Name, CreatorKey = key, Difficulty = profile,
            LastPlayedBy = member.Name, LastPlayed = Now()
        };
        return id;
    }

    private string? OnStart(HuntPeer peer) {
        if (!peer.CanManage) return "not_allowed";
        if (StartRefusal() is { } refusal) return refusal;

        var online = _world.Peers.Where(p => p.Ready && State.Members.ContainsKey(p.Key)).ToList();
        if (Rules.HuntTeamPick == 2) {
            var drawn = online.Select(p => p.Key).ToList();
            Shuffle(drawn);
            var runners = System.Math.Max(1, System.Math.Min(Rules.HuntRandomRunners, drawn.Count - 1));
            foreach (var member in State.Members.Values) member.Team = HuntTeam.None;
            for (var i = 0; i < drawn.Count; i++) {
                State.Members[drawn[i]].Team = i < runners ? HuntTeam.Runner : HuntTeam.Hunter;
            }
        } else {
            foreach (var p in online) {
                if (State.Members[p.Key].Team == HuntTeam.None) State.Members[p.Key].Team = HuntTeam.Hunter;
            }
        }

        var order = HunterOrder().ToList();
        if (Rules.HuntOrder == 0) Shuffle(order);

        _world.NewGame(true);
        var state = State;
        state.Order = order;
        state.Match++;
        state.Phase = HuntPhase.Loading;
        state.Clock = 0;
        state.Started = Now();
        state.TimeLost = 0;
        state.NextLifeline = 0;
        state.Events = [];
        state.Abilities = [];
        state.Chase = "";
        state.ChaseSeconds = 0;
        state.Recap = null;
        state.Decided = null;
        ResetMatch();

        foreach (var member in state.Members.Values) {
            member.Turned = false;
            member.Character = null;
            member.Role = HuntRole.None;
            member.SpawnAt = 0;
            member.FirstSpawn = true;
            member.Lives = Rules.HuntLives;
            member.Stats = new HuntStats();
            member.RunnerStats = null;
            member.Rooms = [];
        }

        var place = 0;
        var ids = online.Select(p => p.Key).ToHashSet();
        foreach (var key in order.Where(ids.Contains)) {
            var member = state.Members[key];
            member.Role = HuntRole.Waiting;
            member.SpawnAt = Rules.HuntFirstHunter + place++ * Rules.HuntNextHunters;
        }

        foreach (var p in online) state.Members[p.Key].Character = CreateCharacter(p.Key, state.Members[p.Key]);

        _loadingUntil = Now().AddSeconds(LoadingSeconds);
        _world.SetRun(SteelSoul);
        AddEvent(HuntEventKind.Started, "");
        Refresh();
        _world.SidesChanged();
        return Stored();
    }

    /// <summary>Forget what only holds while a match runs.</summary>
    private void ResetMatch() {
        _resumeAt = null;
        _runnersLoadedAt = _startAt = null;
        _pausedByManager = false;
        _pauseReason = "";
        _goneSince = null;
        _gone = HuntTeam.None;
        _loaded.Clear();
        _away.Clear();
        _rejoins.Clear();
        ResetPlay();
    }

    private string? OnPause(HuntPeer peer) {
        if (!peer.CanManage) return "not_allowed";
        if (!InMatch) return "no_match";
        if (State.Decided != null) return "decided";

        _pausedByManager = true;
        _goneSince = null;
        Pause(Texts.Get("manhunt.notices.paused_by", ("player", peer.Name)));
        return Stored();
    }

    private void Pause(string reason) {
        if (State.Phase != HuntPhase.Paused) AddEvent(HuntEventKind.Paused, "");
        State.Phase = HuntPhase.Paused;
        _resumeAt = _startAt = null;
        _pauseReason = reason;
    }

    private string? OnResume(HuntPeer peer) {
        if (!peer.CanManage) return "not_allowed";
        if (State.Phase != HuntPhase.Paused) return "not_paused";
        if (MissingTeam() != HuntTeam.None) return "team_missing";

        _pausedByManager = false;
        _resumeAt ??= Now().AddSeconds(ResumeSeconds);
        return Stored();
    }

    /// <summary>The team without anybody online, None if both are there.</summary>
    private HuntTeam MissingTeam() {
        var here = _world.Peers.Where(p => p.Ready).Select(p => p.Key)
                         .Concat(_rejoins.Keys.Where(Rejoins))
                         .Select(key => State.Members.TryGetValue(key, out var m) ? m.Team : HuntTeam.None).ToList();
        return !here.Contains(HuntTeam.Runner) ? HuntTeam.Runner
            : !here.Contains(HuntTeam.Hunter) ? HuntTeam.Hunter
            : HuntTeam.None;
    }

    /// <summary>Who would let the match go on by coming back.</summary>
    private string WaitingFor(HuntTeam team) {
        var names = State.Members.Values.Where(m => m.TookPart && m.Team == team).Select(m => m.Name)
                         .ToList();
        if (names.Count == 0) {
            return team == HuntTeam.Runner
                ? Texts.Get("manhunt.waiting.no_runner")
                : Texts.Get("manhunt.waiting.no_hunter");
        }

        var shown = string.Join(Texts.Get("manhunt.waiting.or"), names.Take(NamesShown));
        return names.Count > NamesShown
            ? Texts.Get("manhunt.waiting.for_or_others", ("players", shown))
            : Texts.Get("manhunt.waiting.for", ("players", shown));
    }

    /// <summary>Whether this player's game is on its way back right now.</summary>
    private bool Rejoins(string key) => _rejoins.TryGetValue(key, out var until) && Now() < until;

    private string? OnAbort(HuntPeer peer) {
        if (!peer.CanManage) return "not_allowed";
        if (!InMatch) return "no_match";
        if (State.Decided != null) return "decided";

        EndMatch(HuntEnd.Aborted, HuntTeam.None);
        return null;
    }

    private string? OnLoaded(HuntPeer peer, HuntMember member) {
        if (!InMatch) return "no_match";
        if (member.Character == null || peer.Character != member.Character) return "not_picked";
        var news = _loaded.Add(peer.Key);
        if (member.Team == HuntTeam.Runner) SyncRunners();
        if (!InMatch) return null;

        TryStart(Now());
        return news || member.Team == HuntTeam.Runner ? Stored() : null;
    }

    /// <summary>
    /// Say when everybody starts, once the runners are there and the hunters are or have had their time. Whatever
    /// happens, not later than the limit of the loading.
    /// </summary>
    private void TryStart(DateTime now) {
        if (State.Phase != HuntPhase.Loading || _startAt != null || State.Decided != null) return;
        if (now < _loadingUntil && !RunnersLoaded()) return;

        _runnersLoadedAt ??= now;
        var all = Here().All(m => _loaded.Contains(m.Peer.Key));
        if (!all && now < _loadingUntil && now < _runnersLoadedAt.Value.AddSeconds(HunterLoadingSeconds)) return;

        _startAt = now.AddSeconds(StartSeconds);
        TestEventLog.Log("hunt_start_countdown", ("all", all), ("seconds", StartSeconds));
        Publish();
    }

    private bool RunnersLoaded() => _world.Peers.All(
        p => !State.Members.TryGetValue(p.Key, out var m) || m.Team != HuntTeam.Runner || _loaded.Contains(p.Key)
    );

    /// <summary>Move the match on. Called several times a second.</summary>
    public void Tick() {
        var now = Now();
        var passed = System.Math.Max(0, (now - _last).TotalSeconds);
        _last = now;
        if (!InMatch) return;

        // Nothing but the end happens to a match that is decided
        if (State.Decided is { } decided) {
            if (now >= _decidedEndAt) EndMatch(decided.End, decided.Winner);
            else if ((now - _sentAt).TotalSeconds >= StatusSeconds) Publish();
            return;
        }

        if (CheckGone(now)) return;

        TryStart(now);
        if (State.Phase == HuntPhase.Loading && now >= _startAt) {
            _startAt = null;
            State.Phase = HuntPhase.Running;
            // The clock starts now, not with the tick before
            passed = 0;
            Stored();
        }

        if (State.Phase == HuntPhase.Paused && _resumeAt is { } at && now >= at) {
            _resumeAt = null;
            // Loading may have been cut short by the pause
            State.Phase = HuntPhase.Running;
            _pauseReason = "";
            AddEvent(HuntEventKind.Resumed, "");
            Stored();
        }

        if (State.Phase == HuntPhase.Running) {
            State.Clock += passed;
            SyncRunners();
            if (!InMatch || State.Decided != null) return;
            TickPlay(passed);
            if (!InMatch || State.Decided != null) return;
        }

        if ((now - _savedAt).TotalSeconds >= ClockSaveSeconds) {
            _savedAt = now;
            _world.Changed(false);
        }

        if ((now - _sentAt).TotalSeconds >= StatusSeconds) Publish();
    }

    /// <summary>A team with nobody online pauses the match, and loses it after a while.</summary>
    /// <returns>True if the match is over.</returns>
    private bool CheckGone(DateTime now) {
        var missing = MissingTeam();
        if (missing == HuntTeam.None) {
            if (_goneSince == null) return false;

            // They are back
            _goneSince = null;
            _gone = HuntTeam.None;
            _resumeAt = now.AddSeconds(ResumeSeconds);
            _pauseReason = "";
            Publish();
            return false;
        }

        if (_pausedByManager) return false;

        if (_goneSince == null || _gone != missing) {
            _goneSince = now;
            _gone = missing;
            Pause(WaitingFor(missing));
            Stored();
            return false;
        }

        // With nobody of either team there is nobody to give it to
        var others = missing == HuntTeam.Runner ? HuntTeam.Hunter : HuntTeam.Runner;
        if ((now - _goneSince.Value).TotalSeconds < GoneSeconds || !_world.Peers.Any(
                p => State.Members.TryGetValue(p.Key, out var m) && m.Team == others
            )) {
            return false;
        }

        EndMatch(HuntEnd.TeamGone, others);
        return true;
    }
}
