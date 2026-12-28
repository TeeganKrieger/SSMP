// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace SSMP.Game.World;

/// <summary>Where a Manhunt world stands (docs/design/gamemodes-and-settings.md, 5).</summary>
internal enum HuntPhase : byte {
    /// <summary>Nobody is in the game. Teams and rules can be changed. The recap of the last match may be there.</summary>
    Lobby = 0,
    /// <summary>Started: the games load their characters. The clock stands until every runner is there.</summary>
    Loading = 1,
    Running = 2,
    /// <summary>The clock stands and nobody can act: by the host, or because a team has nobody online.</summary>
    Paused = 3
}

internal enum HuntTeam : byte { None = 0, Runner = 1, Hunter = 2 }

/// <summary>What a player of a match does now.</summary>
internal enum HuntRole : byte {
    /// <summary>Not in the match, or not loaded yet.</summary>
    None = 0,
    Playing = 1,
    /// <summary>A hunter before the first spawn or after a death: watches, until <see cref="HuntPlayer.SpawnAt"/>.</summary>
    Waiting = 2,
    /// <summary>A runner whose cocoon lies somewhere.</summary>
    Bound = 3,
    /// <summary>A runner who is out for good and watches the runners.</summary>
    Out = 4
}

internal enum HuntEnd : byte { None = 0, GoalReached = 1, RunnersDead = 2, TimeUp = 3, TeamGone = 4, Aborted = 5 }

internal enum HuntEventKind : byte {
    Started, HunterSpawned, Kill, Death, Revived, Turned, BossBeaten, AbilityGained, ActReached, Paused, Resumed,
    Lifeline, Left, Ended
}

/// <summary>
/// The match is decided: nothing takes it back. It ends some seconds later, after every game has shown it.
/// </summary>
internal class HuntDecision {
    [JsonProperty("end")]
    public HuntEnd End { get; set; }
    [JsonProperty("winner")]
    public HuntTeam Winner { get; set; }
    /// <summary>Of a goal reached by a kill: the boss's defeat flag.</summary>
    [JsonProperty("what", NullValueHandling = NullValueHandling.Ignore)]
    public string? What { get; set; }
}

/// <summary>One line of the match, for the notices and the recap.</summary>
internal class HuntEvent {
    [JsonProperty("at")]
    public int At { get; set; }
    [JsonProperty("kind")]
    public HuntEventKind Kind { get; set; }
    /// <summary>The name of who it is about, and of who did it if that is somebody else.</summary>
    [JsonProperty("who")]
    public string Who { get; set; } = "";
    [JsonProperty("by", NullValueHandling = NullValueHandling.Ignore)]
    public string? By { get; set; }
    /// <summary>A boss (its defeat flag), an ability (its field), an act, a cause.</summary>
    [JsonProperty("what", NullValueHandling = NullValueHandling.Ignore)]
    public string? What { get; set; }
    /// <summary>The map zone, as the game names it.</summary>
    [JsonProperty("area", NullValueHandling = NullValueHandling.Ignore)]
    public string? Area { get; set; }
}

/// <summary>What the server counts of a player during a match.</summary>
internal class HuntStats {
    [JsonProperty("survived")]
    public int Survived { get; set; }
    [JsonProperty("deaths")]
    public int Deaths { get; set; }
    [JsonProperty("kills")]
    public int Kills { get; set; }
    /// <summary>Hits by players of the other team: taken as a runner, landed as a hunter.</summary>
    [JsonProperty("hitsTaken")]
    public int HitsTaken { get; set; }
    [JsonProperty("hitsLanded")]
    public int HitsLanded { get; set; }
    [JsonProperty("bosses")]
    public int Bosses { get; set; }
    [JsonProperty("abilities")]
    public int Abilities { get; set; }
    [JsonProperty("rooms")]
    public int Rooms { get; set; }
    /// <summary>Seconds in the same room as somebody of the other team.</summary>
    [JsonProperty("chase")]
    public int Chase { get; set; }
    [JsonProperty("longestChase")]
    public int LongestChase { get; set; }
}

/// <summary>A player of the lobby or of a match. Stored by the hash that <see cref="WorldCharacter.CreatorKey"/> has.</summary>
internal class HuntMember {
    [JsonProperty("name")]
    public string Name { get; set; } = "";
    [JsonProperty("team")]
    public HuntTeam Team { get; set; }
    /// <summary>The team at the start, if they were turned.</summary>
    [JsonProperty("turned", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool Turned { get; set; }
    /// <summary>The character that the match gave them.</summary>
    [JsonProperty("character", NullValueHandling = NullValueHandling.Ignore)]
    public string? Character { get; set; }
    [JsonProperty("role")]
    public HuntRole Role { get; set; }
    /// <summary>The clock at which a waiting hunter may spawn.</summary>
    [JsonProperty("spawnAt")]
    public double SpawnAt { get; set; }
    /// <summary>Lives left (rule "lives").</summary>
    [JsonProperty("lives")]
    public int Lives { get; set; }
    /// <summary>The next spawn is at the start of the game, not at a chosen station.</summary>
    [JsonProperty("firstSpawn")]
    public bool FirstSpawn { get; set; } = true;
    [JsonProperty("stats")]
    public HuntStats Stats { get; set; } = new();
    /// <summary>What they counted as a runner, kept apart once they were turned.</summary>
    [JsonProperty("runnerStats", NullValueHandling = NullValueHandling.Ignore)]
    public HuntStats? RunnerStats { get; set; }
    /// <summary>The rooms of a runner, kept so that they count on after the world was opened again.</summary>
    [JsonProperty("rooms")]
    public HashSet<string> Rooms { get; set; } = [];

    /// <summary>
    /// Whether they are part of the latest match: there at its start or joined since. Who only belongs to the world
    /// keeps a team for the lobby and counts for nothing.
    /// </summary>
    [JsonIgnore]
    public bool TookPart => Character != null || Turned;
}

/// <summary>The recap of a match that is over. Also written to the folder "recaps" of the world.</summary>
internal class HuntRecap {
    [JsonProperty("match")]
    public int Match { get; set; }
    [JsonProperty("started")]
    public DateTime Started { get; set; }
    [JsonProperty("length")]
    public int Length { get; set; }
    [JsonProperty("end")]
    public HuntEnd End { get; set; }
    [JsonProperty("winner")]
    public HuntTeam Winner { get; set; }
    [JsonProperty("goal")]
    public int Goal { get; set; }
    [JsonProperty("events")]
    public List<HuntEvent> Events { get; set; } = [];
    [JsonProperty("players")]
    public List<HuntRecapPlayer> Players { get; set; } = [];
    /// <summary>Finished sentences such as "Longest chase: Anna by Ben, 3:12".</summary>
    [JsonProperty("highlights")]
    public List<string> Highlights { get; set; } = [];
}

internal class HuntRecapPlayer {
    [JsonProperty("name")]
    public string Name { get; set; } = "";
    [JsonProperty("team")]
    public HuntTeam Team { get; set; }
    [JsonProperty("turned")]
    public bool Turned { get; set; }
    [JsonProperty("stats")]
    public HuntStats Stats { get; set; } = new();
    /// <summary>Only of who turned: their time as a runner. <see cref="Stats"/> is what came after.</summary>
    [JsonProperty("runnerStats", NullValueHandling = NullValueHandling.Ignore)]
    public HuntStats? RunnerStats { get; set; }
    /// <summary>When they were in the game, as <see cref="HuntState.Spans"/>. Null in recaps from before.</summary>
    [JsonProperty("spans", NullValueHandling = NullValueHandling.Ignore)]
    public List<int>? Spans { get; set; }

    [JsonIgnore]
    public HuntStats AsRunner => RunnerStats ?? Stats;

    [JsonIgnore]
    public int AllKills => Stats.Kills + (RunnerStats?.Kills ?? 0);
}

/// <summary>The match as the world stores it (<see cref="WorldSave.Hunt"/>), so that it can go on another day.</summary>
internal class HuntState {
    [JsonProperty("phase")]
    public HuntPhase Phase { get; set; }
    [JsonProperty("match")]
    public int Match { get; set; }
    /// <summary>Seconds played, without pauses.</summary>
    [JsonProperty("clock")]
    public double Clock { get; set; }
    [JsonProperty("started")]
    public DateTime Started { get; set; }
    /// <summary>What deaths took from the time limit (rule "clock").</summary>
    [JsonProperty("timeLost")]
    public int TimeLost { get; set; }
    [JsonProperty("nextLifeline")]
    public double NextLifeline { get; set; }
    [JsonProperty("members")]
    public Dictionary<string, HuntMember> Members { get; set; } = new();
    /// <summary>The order of the hunters: keys of <see cref="Members"/>. Those missing come after them.</summary>
    [JsonProperty("order")]
    public List<string> Order { get; set; } = [];
    [JsonProperty("events")]
    public List<HuntEvent> Events { get; set; } = [];
    /// <summary>
    /// When each member was in the game in the match <see cref="SpanMatch"/>, for the timeline of the recap: pairs of
    /// clock seconds, the end of an open one is -1. By the keys of <see cref="Members"/>.
    /// </summary>
    [JsonProperty("spans")]
    public Dictionary<string, List<int>> Spans { get; set; } = new();
    [JsonProperty("spanMatch")]
    public int SpanMatch { get; set; }
    [JsonProperty("abilities")]
    public List<string> Abilities { get; set; } = [];
    /// <summary>Who was chased the longest and by whom, and for how long.</summary>
    [JsonProperty("chase")]
    public string Chase { get; set; } = "";
    [JsonProperty("chaseSeconds")]
    public int ChaseSeconds { get; set; }
    /// <summary>Set from the moment the match is decided until it has ended.</summary>
    [JsonProperty("decided", NullValueHandling = NullValueHandling.Ignore)]
    public HuntDecision? Decided { get; set; }
    [JsonProperty("recap", NullValueHandling = NullValueHandling.Ignore)]
    public HuntRecap? Recap { get; set; }
}

/// <summary>S: the match as one player may know it, with every change and at least every five seconds.</summary>
internal class HuntStatus {
    public long Number { get; set; }
    public HuntPhase Phase { get; set; }
    public int Match { get; set; }
    public WorldRules Rules { get; set; } = new();
    /// <summary>The server settings by ID, for the lobby. Null outside of it.</summary>
    public Dictionary<string, string>? Settings { get; set; }
    /// <summary>Seconds played. Clients count on from it while the phase is Running.</summary>
    public double Clock { get; set; }
    /// <summary>Seconds until a pause ends, null without a countdown.</summary>
    public double? ResumeIn { get; set; }
    /// <summary>Why it is paused, as a sentence.</summary>
    public string? PauseReason { get; set; }
    /// <summary>Paused until somebody who manages the match goes on: a pause for missing players ends by itself.</summary>
    public bool ResumeByHand { get; set; }
    /// <summary>The clock at which the time is up, null without a limit.</summary>
    public double? TimeLimit { get; set; }
    public List<HuntPlayer> Players { get; set; } = [];
    /// <summary>Whether the receiver may move players, change rules, start, pause and abort.</summary>
    public bool CanManage { get; set; }
    /// <summary>Why the match cannot be started now, null if it can.</summary>
    public string? StartRefusal { get; set; }
    /// <summary>The clock at which the hunters can use their lifeline again.</summary>
    public double NextLifeline { get; set; }
    /// <summary>To hunters: abilities they have by now (fields of the game's PlayerData).</summary>
    public List<string> Abilities { get; set; } = [];
    /// <summary>To a hunter who chooses where to spawn: the open stations outside of the runners' areas.</summary>
    public List<HuntStation>? Stations { get; set; }
    /// <summary>To hunters: rooms with an arena that is shut for them now.</summary>
    public List<string> ClosedArenas { get; set; } = [];
    /// <summary>To hunters: those of <see cref="ClosedArenas"/> in which no runner is yet.</summary>
    public List<string> EarlyArenas { get; set; } = [];
    /// <summary>To hunters: those of <see cref="ClosedArenas"/> in which enough hunters are.</summary>
    public List<string> FullArenas { get; set; } = [];
    /// <summary>In the lobby: the last match. Sent only with a changed <see cref="Match"/> or to who just came.</summary>
    public HuntRecap? Recap { get; set; }
    /// <summary>While loading: seconds until everybody starts together, null before that is known.</summary>
    public double? StartIn { get; set; }
    public HuntDecision? Decided { get; set; }
    /// <summary>
    /// To a waiting hunter: the station that the server has agreed to for the next spawn, "" for the start, null if
    /// none (<see cref="HuntActionKind.Prepare"/>).
    /// </summary>
    public string? Prepared { get; set; }
}

internal class HuntPlayer {
    public ushort Id { get; set; }
    public string Name { get; set; } = "";
    public HuntTeam Team { get; set; }
    public HuntRole Role { get; set; }
    /// <summary>The character to pick when the match has started. Only of the receiver.</summary>
    public string? Character { get; set; }
    public double SpawnAt { get; set; }
    /// <summary>The next spawn is the first one, at the start of the game.</summary>
    public bool FirstSpawn { get; set; }
    public int Lives { get; set; }
    public bool IsHost { get; set; }
    /// <summary>The place in the order of the hunters, from 1.</summary>
    public int Order { get; set; }
}

/// <summary>A Bellway station a hunter can spawn at.</summary>
internal class HuntStation {
    /// <summary>The PlayerData field that is true when it is open.</summary>
    public string Id { get; set; } = "";
    public string Scene { get; set; } = "";
    public string Area { get; set; } = "";
}

internal enum HuntActionKind : byte {
    /// <summary>Lobby. Take Team, or give it to Player (managers).</summary>
    SetTeam = 0,
    /// <summary>Lobby, managers: rule or setting Id gets Value.</summary>
    SetRule = 1,
    /// <summary>Lobby, managers: all rules of the preset Id.</summary>
    SetPreset = 2,
    /// <summary>Lobby, managers: Player gets the place Amount among the hunters.</summary>
    SetOrder = 3,
    Start = 4,
    /// <summary>Managers.</summary>
    Pause = 5,
    /// <summary>Managers: goes on after a countdown.</summary>
    Resume = 6,
    /// <summary>Managers: back to the lobby without a winner.</summary>
    Abort = 7,
    /// <summary>The own game has loaded the character and stands ready.</summary>
    Loaded = 8,
    /// <summary>A hunter whose time has come spawns at the station Id, or at the start if null.</summary>
    Spawn = 9,
    /// <summary>The own character died: By is the player whose hit it was, What the cause otherwise.</summary>
    Died = 10,
    /// <summary>A hunter asks for the lifeline.</summary>
    Lifeline = 11,
    /// <summary>A runner gained the ability or upgrade Id.</summary>
    Gained = 12,
    /// <summary>A runner finished the game with the ending Amount (the game's CompletedEndings flag).</summary>
    Ending = 13,
    /// <summary>The own hunter was hit by the player By; counted for the recap.</summary>
    HitTaken = 14,
    /// <summary>A Bound runner gives up.</summary>
    GiveUp = 15,
    /// <summary>
    /// A hunter whose time is near is about to spawn at the station Id, or at the start if null: once agreed to, the
    /// station is not refused at the spawn.
    /// </summary>
    Prepare = 16
}

/// <summary>C: something that a player did in the lobby or the match. The server checks it.</summary>
internal class HuntAction {
    public HuntActionKind Kind { get; set; }
    /// <summary>Counts the actions of a connection: one that arrives twice is ignored.</summary>
    public int Number { get; set; }
    public HuntTeam Team { get; set; }
    public ushort? Player { get; set; }
    public ushort? By { get; set; }
    public string? Id { get; set; }
    public string? Value { get; set; }
    public string? What { get; set; }
    public int Amount { get; set; }
    public string? Scene { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public string? Area { get; set; }
}

/// <summary>S: a line for everybody or a team, and where the runners are while a lifeline lasts.</summary>
internal class HuntNotice {
    public HuntEvent? Event { get; set; }
    /// <summary>What the receiver reads, null for something that is only shown on the map.</summary>
    public string? Text { get; set; }
    /// <summary>A warning sound: a hunter has entered the room.</summary>
    public bool Alarm { get; set; }
    /// <summary>To hunters during a lifeline: every runner's place, replacing the last one. Empty: over.</summary>
    public List<HuntSighting>? Sightings { get; set; }
}

internal class HuntSighting {
    public ushort Player { get; set; }
    public string Scene { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
}

/// <summary>S: one of the two, so that both keep their order on the way.</summary>
internal class HuntMessage {
    public HuntStatus? Status { get; set; }
    public HuntNotice? Notice { get; set; }
}
