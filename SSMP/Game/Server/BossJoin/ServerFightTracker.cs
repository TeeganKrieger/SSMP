// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SSMP.Game.Server.Arena;
using SSMP.Math;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Server.BossJoin;

/// <summary>
/// The one place that says whether a boss fight runs in a scene, for every death mode (see docs/design/boss-join.md).
/// Two sources: a running arena with a living boss, and, only where no arena with doors is known, a fight that starts
/// with the first hit between a boss and a player and ends when the boss is dead or everyone died or left. In the
/// second everyone in the scene is a member. It counts from the first hit, also where doors may still shut: it hands
/// over to the arena should that run. Where walls that are not gates shut the arena (the Bell Eater's own body), such
/// a fight also starts once they stand, and who is between them is inside, everyone else outside.
/// Contains no Unity or game code.
/// <para>
/// Lock order: nothing is called in the arena manager and no event is raised while the own lock is held.
/// </para>
/// </summary>
internal partial class ServerFightTracker {
    /// <summary>The arena key of a fight without doors.</summary>
    internal const string OpenArenaKey = "open";

    /// <summary>
    /// A fight without doors ends when nobody has seen a living boss and no hit was dealt for this long. A boss that
    /// is away or untouchable for a phase comes back sooner.
    /// </summary>
    internal static double NoBossSeconds = 60;

    /// <summary>
    /// It also ends after this long without a hit: a boss that went back to sleep or turned friendly. Fighting what is
    /// around the boss counts as much, see <see cref="OnBusy"/>.
    /// </summary>
    internal static double QuietSeconds = 180;

    /// <summary>Hits that were under way when the boss died start nothing for this long.</summary>
    private const double DeadSeconds = 10;

    /// <summary>Seconds between two checks of those times.</summary>
    internal static double CheckSeconds = 10;

    /// <summary>Bosses that are one wave of a fight that goes on (Last Claw in Karmelita's memory).</summary>
    private static readonly HashSet<string> WaveBosses = ["LastClaw"];

    /// <summary>
    /// Bosses of which a room has several that have nothing to do with each other: each win ends the fight and is
    /// passed on, and the next one can be fought right away. The client has the same list (BossWinWatch).
    /// </summary>
    private static readonly HashSet<string> OwnBodies = ["GargantGloom"];

    private class Info {
        public bool Near;
        /// <summary>
        /// The player's game knows no bounds of the arena at the moment: being near the boss counts for joining. Kept
        /// per player and only while it is so, the player's offer goes by the same.
        /// </summary>
        public bool BoundsUnknown;
        public bool Dead;
        /// <summary>The player's last report: they saw the boss and none lives any more.</summary>
        public bool SawDeath;
        /// <summary>Between the walls that are not gates.</summary>
        public bool Inside;
        /// <summary>The area behind doors that are shut on them in their game, null if none are.</summary>
        public (Vector2 Min, Vector2 Max)? Shut;
        /// <summary>Shut out as of their last report: a change brings the fight up to date.</summary>
        public bool Out;
        public Vector2? Grounded;
    }

    private class Room {
        public readonly Dictionary<ushort, Info> Players = new();
        /// <summary>A fight without doors runs.</summary>
        public bool Open;
        /// <summary>Walls that are not gates shut the arena: membership goes by <see cref="Info.Inside"/>.</summary>
        public bool Walled;
        /// <summary>The boss of the fight died.</summary>
        public bool Won;
        /// <summary>A running arena had a player inside and a living boss; kept until the arena stops running.</summary>
        public bool Arena;
        public ushort? Starter;
        public DateTime? NoBossSince;
        /// <summary>
        /// A boss without a defeat flag was beaten for good. Its parts may look alive and its walls may stand for a
        /// while (the Bell Eater), so only the scene host, who knows a dying boss from a living one, starts a new fight
        /// here, until the room was empty.
        /// </summary>
        public bool Finished;
        /// <summary>Who died in the fight that runs, also after leaving the scene.</summary>
        public readonly HashSet<ushort> Died = [];
        /// <summary>Members of a fight without doors that the arena which took over has not heard of yet.</summary>
        public readonly HashSet<ushort> Carried = [];
        /// <summary>The last hit between a boss and a player in a fight without doors.</summary>
        public DateTime LastHit;
        /// <summary>
        /// Who was at the fight that runs, without doors: saw the boss near, hit or was hit. They stay in it for as
        /// long as they are in the room, however far a flying or roaming boss gets.
        /// </summary>
        public readonly HashSet<ushort> Engaged = [];
        /// <summary>Somebody died, and since then no living player of the fight is in the room. Without walls only.</summary>
        public DateTime? AloneSince;
        public DateTime? BossDiedAt;
        public bool CheckPending;
        /// <summary>Journal records of the bosses seen since the room was last empty.</summary>
        public readonly HashSet<string> Records = [];
        /// <summary>Entity types of the bosses seen since then, for the flag that a win may belong to.</summary>
        public readonly HashSet<string> Bosses = [];
        /// <summary>Bosses without a defeat flag whose defeat was passed on, by entity type.</summary>
        public readonly HashSet<string> Beaten = [];
        /// <summary>
        /// Bosses whose defeat flag was set, or is certain, since the room was last empty: what they leave behind
        /// still hurts in their death show, and starts no fight.
        /// </summary>
        public readonly HashSet<string> Defeated = [];
        /// <summary>What was last announced.</summary>
        public (bool, bool) Announced;
    }

    private readonly ServerArenaManager _arenas;
    private readonly Func<IEnumerable<ServerPlayerData>> _getPlayers;
    private readonly Func<ServerPlayerData, bool> _inBossFight;

    /// <summary>Who is in a room without counting for its fight: the hunters of Manhunt.</summary>
    public Func<ushort, bool> Outsider = _ => false;

    private IEnumerable<ServerPlayerData> Fighters() => _getPlayers().Where(p => !Outsider(p.Id));

    private readonly object _lock = new();
    private readonly Dictionary<string, Room> _rooms = new();

    /// <summary>Raised when the members of a fight may have changed (for the death modes).</summary>
    public event Action<string>? MembershipChanged;

    /// <summary>Raised whenever something was heard of a scene: who can be joined there may have changed.</summary>
    public event Action<string>? Heard;

    /// <summary>Raised when a fight starts or ends in a scene.</summary>
    public event Action<string>? FightChanged;

    /// <summary>
    /// Raised once when a boss without a defeat flag is beaten: the reporting player, its entity type and its journal
    /// record. A fight that can be had again raises it again, once the room was empty.
    /// </summary>
    public event Action<ushort, string, string>? BossWon;

    /// <summary>
    /// Raised when the killing blow of a boss started a fight without doors: the player and the scene. Their death was
    /// heard before the fight existed.
    /// </summary>
    public event Action<ushort, string>? FirstBlowDeath;

    public ServerFightTracker(
        ServerArenaManager arenas,
        Func<IEnumerable<ServerPlayerData>> getPlayers,
        Func<ServerPlayerData, bool> inBossFight
    ) {
        _arenas = arenas;
        _getPlayers = getPlayers;
        _inBossFight = inBossFight;

        _arenas.MembershipChanged += scene => {
            Update(scene, false);
            MembershipChanged?.Invoke(scene);
        };
    }

    public void Reset() {
        lock (_lock) {
            _rooms.Clear();
            _wins.Clear();
        }
    }

    /// <summary>Whether an arena runs or a fight without doors.</summary>
    public bool IsRunning(string scene) => _arenas.IsRunning(scene) || IsOpen(scene);

    /// <summary>Whether a boss fight runs that others can join.</summary>
    public bool IsFightRunning(string scene) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && (room.Open || room.Arena && !room.Won);
        }
    }

    public bool IsOpen(string scene) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && room.Open;
        }
    }

    public bool IsCompleted(string scene, string key) {
        if (key != OpenArenaKey) {
            return _arenas.IsCompleted(scene, key);
        }

        lock (_lock) {
            // Once an arena took over, its own completion decides
            return _rooms.TryGetValue(scene, out var room) && room.Won && !room.Arena;
        }
    }

    /// <summary>
    /// Whether the boss of the last fight in the scene died. An arena that only shuts doors has no completion of its own.
    /// </summary>
    public bool IsBossDefeated(string scene) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && room.Won;
        }
    }

    /// <summary>Whether the flag is the one of a boss that was seen in the scene.</summary>
    public bool FlagFits(string scene, string flag) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && Client.Reward.BossNames.CanBe(room.Bosses, flag) == true;
        }
    }

    /// <summary>Whether a living boss belongs to what runs in the scene.</summary>
    public bool HasBoss(string scene) => IsOpen(scene) || _getPlayers().Any(p => p.CurrentScene == scene && _inBossFight(p));

    public IReadOnlyList<(ushort PlayerId, string Arena, ArenaMemberState State)> GetMembership(string scene) {
        var arenas = _arenas.GetMembership(scene);
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room) || !room.Open && room.Carried.Count == 0) {
                return arenas;
            }

            var players = Fighters().Where(p => p.CurrentScene == scene).Select(p => p.Id).ToList();
            if (room.Open) {
                return players.Select(id => (
                    id, OpenArenaKey,
                    IsDead(room, id) ? ArenaMemberState.Dead :
                    (room.Walled ? IsInside(room, id) : !ShutOut(room, id))
                        ? ArenaMemberState.Inside
                        : ArenaMemberState.Outside
                )).ToList();
            }

            // Not gone at once: outside until their own report follows
            return arenas.Concat(players
                .Where(id => room.Carried.Contains(id) && arenas.All(m => m.PlayerId != id))
                .Select(id => (
                    id, OpenArenaKey, IsDead(room, id) ? ArenaMemberState.Dead : ArenaMemberState.Outside
                ))
            ).ToList();
        }
    }

    /// <summary>
    /// The living members that can be joined, the starter first. In a fight without doors (or with unknown bounds)
    /// those near the boss. Between walls that are not gates, those inside.
    /// </summary>
    public List<ushort> JoinTargets(string scene, ushort requester) {
        var membership = _arenas.GetMembership(scene);
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room)) {
                return [];
            }

            return Fighters()
                   .Where(p => p.CurrentScene == scene && p.Id != requester && !IsDead(room, p.Id))
                   .Select(p => p.Id)
                   .Where(id => !ShutOut(room, id))
                   .Where(id => room.Open && room.Walled ? IsInside(room, id) : UsesNear(room, id)
                       ? IsNear(room, id)
                       : membership.Any(m => m.PlayerId == id && m.State == ArenaMemberState.Inside) &&
                         membership.All(m => m.PlayerId != id || m.State != ArenaMemberState.Dead))
                   .OrderByDescending(id => id == room.Starter)
                   .ThenBy(id => id)
                   .ToList();
        }
    }

    /// <summary>
    /// Whether somebody else is alive in the fight of the scene: in a fight without doors everybody in the room.
    /// </summary>
    public bool HasOtherFighter(string scene, ushort except) {
        var membership = _arenas.GetMembership(scene);
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room)) return false;

            return Fighters().Any(p => p.CurrentScene == scene && p.Id != except && !IsDead(room, p.Id) && (
                room.Open
                    // Once the dead are left alone, who stands elsewhere in the room is nobody to join
                    ? room.Walled ? IsInside(room, p.Id) : room.AloneSince == null && !ShutOut(room, p.Id)
                    : membership.Any(m => m.PlayerId == p.Id && m.State == ArenaMemberState.Inside) &&
                      membership.All(m => m.PlayerId != p.Id || m.State != ArenaMemberState.Dead) ||
                      UsesNear(room, p.Id) && IsNear(room, p.Id)
            ));
        }
    }

    /// <summary>
    /// Whether the player stands outside doors that are shut on another one: in a fight without doors that the server
    /// knows of, but no fighter of it, as outside an arena's doors.
    /// </summary>
    public bool IsShutOut(string scene, ushort id) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && ShutOut(room, id);
        }
    }

    private bool ShutOut(Room room, ushort id) {
        if (!room.Open || room.Walled || room.Players.TryGetValue(id, out var own) && own.Shut != null ||
            room.Players.Values.All(i => i.Shut == null) ||
            _getPlayers().FirstOrDefault(p => p.Id == id)?.Position is not { } at) return false;

        return !room.Players.Values.Any(i => i.Shut is { } area && at.X >= area.Min.X && at.X <= area.Max.X &&
                                             at.Y >= area.Min.Y && at.Y <= area.Max.Y);
    }

    /// <summary>
    /// Seconds for which the dead of a fight without doors have been left alone: no living player of the fight in the
    /// room and no hit. Null while somebody fights.
    /// </summary>
    public double? AloneSeconds(string scene) {
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room) || !room.Open || room.AloneSince is not { } since) return null;

            return (DateTime.UtcNow - (room.LastHit > since ? room.LastHit : since)).TotalSeconds;
        }
    }

    /// <summary>
    /// Whether the player lies dead in the scene: nothing to join. Who is near the fight or inside it may still ask,
    /// their game offers it only while they have not joined.
    /// </summary>
    public bool IsFallen(string scene, ushort id) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && IsDead(room, id);
        }
    }

    /// <summary>Whether anybody died in the fight that runs in the scene.</summary>
    public bool HasAnyDied(string scene) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && room.Died.Count > 0;
        }
    }

    /// <summary>Whether the player died in the fight that runs in the scene.</summary>
    public bool HasDied(string scene, ushort id) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && room.Died.Contains(id);
        }
    }

    /// <summary>Verdania (Clover) is a memory too.</summary>
    private static bool IsMemoryRoom(string scene) =>
        scene.StartsWith("Memory_", StringComparison.OrdinalIgnoreCase) ||
        scene.EndsWith("_Memory", StringComparison.OrdinalIgnoreCase) ||
        scene.StartsWith("Clover_", StringComparison.OrdinalIgnoreCase);

    private static bool UsesNear(Room room, ushort id) =>
        room.Open || room.Players.TryGetValue(id, out var info) && info.BoundsUnknown;

    private static bool IsNear(Room room, ushort id) => room.Players.TryGetValue(id, out var info) && info.Near;

    private static bool IsInside(Room room, ushort id) =>
        room.Players.TryGetValue(id, out var info) && info.Inside;

    public Vector2? GroundedPosition(string scene, ushort id) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && room.Players.TryGetValue(id, out var info)
                ? info.Grounded
                : null;
        }
    }

    public void OnReport(ushort id, BossJoinData data) {
        var scene = data.Scene;
        var openEnded = false;
        var membershipChanged = false;
        lock (_lock) {
            var room = GetRoom(scene);
            var info = GetInfo(room, id);
            // A hunter's report only tells what their game sees of the boss, as scene host also that it died
            if (Outsider(id)) {
                data.Near = data.Inside = data.ShutIn = false;
            }

            info.Near = data.Near;
            if (data.HasPosition) {
                info.Grounded = data.Position;
            }

            info.BoundsUnknown = data.BoundsUnknown;
            var shutChanged = info.Shut.HasValue != data.ShutIn;
            info.Shut = data.ShutIn ? (data.ShutMin, data.ShutMax) : null;
            // Known from the geometry of the scene, so any report tells it
            if (room.Open && data.Near) room.Engaged.Add(id);
            membershipChanged = room.Open && (shutChanged || data.Walled && (!room.Walled || info.Inside != data.Inside));
            room.Walled |= data.Walled;
            info.Inside = data.Inside;
            // Only the change: a refresh after the winners have gone on must not add who came since
            if (data.BossDead && !info.SawDeath) NoteWinners(scene);
            info.SawDeath = data.BossDead;
            // Walked in or out of what is shut on the others: their own doors need not tell it
            var shutOut = ShutOut(room, id);
            membershipChanged |= shutOut != info.Out;
            info.Out = shutOut;
            if (data.BossDead && !room.Won && (room.Open || room.Arena)) {
                room.Won = true;
                room.BossDiedAt = DateTime.UtcNow;
                openEnded = room.Open;
                End(scene, room, "boss_dead");
            } else if (!data.BossDead && room.Won && !room.Finished && !room.Open && _getPlayers().Any(
                           p => p.Id == id && _inBossFight(p)
                       )) {
                // The next boss of the same arena
                room.Won = false;
            }
        }

        Update(scene, openEnded || membershipChanged);
    }

    /// <summary>What the scene host says about a boss of its scene. A beaten one ends the fight.</summary>
    public void OnBoss(ushort id, BossJoinData data) {
        var scene = data.Scene;
        bool won;
        var ended = false;
        lock (_lock) {
            var room = GetRoom(scene);
            if (data.Record.Length > 0) {
                room.Records.Add(data.Record);
            }

            room.Bosses.Add(data.Boss);

            won = data.Won && (OwnBodies.Contains(data.Boss) || room.Beaten.Add(data.Boss));
            if (won && !WaveBosses.Contains(data.Boss)) {
                room.Finished = !OwnBodies.Contains(data.Boss);
                ended = room.Open || room.Arena && !room.Won;
                room.Won = true;
                room.BossDiedAt = DateTime.UtcNow;
                NoteWinners(scene);
                if (ended) {
                    End(scene, room, "boss_won");
                }
            }
        }

        if (!won) return;

        TestEventLog.Log("boss_won", ("scene", scene), ("boss", data.Boss), ("by", Name(id)));
        BossWon?.Invoke(id, data.Boss, data.Record);
        if (ended) {
            Update(scene, true);
        }
    }

    /// <summary>
    /// The journal record of the boss of the scene; empty when none was seen, or several, so none can be picked.
    /// </summary>
    public string RecordOf(string scene) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && room.Records.Count == 1 ? room.Records.First() : "";
        }
    }

    /// <summary>A boss of the room is beaten by its flag: which of those seen there, its name says.</summary>
    public void NoteDefeated(string scene, string flag) {
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room)) return;

            foreach (var boss in room.Bosses) {
                if (Client.Reward.BossNames.CanBe([boss], flag) == true) room.Defeated.Add(boss);
            }
        }
    }

    /// <summary>The boss is beaten but nothing has ended its fight without doors: end it, with those who are there.</summary>
    public void EndBeaten(string scene) {
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room) || !room.Open) return;

            room.Won = room.Finished = true;
            room.BossDiedAt = DateTime.UtcNow;
            NoteWinners(scene);
            End(scene, room, "beaten_limit");
        }

        Update(scene, true);
    }

    /// <summary>A fight without doors that nobody won is over (a lost duel): there is nothing to join.</summary>
    public void OnOver(string scene) {
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room) || !room.Open) return;

            End(scene, room, "over");
        }

        Update(scene, true);
    }

    /// <summary>
    /// A boss and a player hit each other, or walls that are not gates stand (<see cref="BossJoinData.Walled"/>): this
    /// starts a fight unless an arena runs, and keeps one alive. Walls only do so while somebody alive is between them.
    /// </summary>
    public void OnHit(ushort id, BossJoinData data) {
        // A boss that hits a hunter, or walls that a hunter's game reports, start and keep no fight
        if (Outsider(id) && !data.Walled) return;

        var scene = data.Scene;
        var running = _arenas.IsRunning(scene);
        var started = false;
        var byHost = _getPlayers().Any(p => p.Id == id && p.IsSceneHost);
        var firstBlow = false;
        lock (_lock) {
            var room = GetRoom(scene);
            var now = DateTime.UtcNow;
            var starter = id;
            var counts = !IsDead(room, id);
            // The boss killed them before anybody hit it: its fight has begun all the same, if somebody is left for it
            var killed = data.Fatal && !counts &&
                         Fighters().Any(p => p.Id != id && p.CurrentScene == scene && !IsDead(room, p.Id));
            counts |= killed;
            if (!room.Open && room.Defeated.Contains(data.Boss)) counts = false;
            if (data.Walled) {
                room.Walled = true;
                var inside = room.Players.Where(p => p.Value.Inside && !p.Value.Dead).Select(p => p.Key).ToList();
                counts = inside.Count > 0;
                if (counts && !inside.Contains(id)) {
                    starter = inside.Min();
                }
            }

            if (room.Open) {
                if (!data.Walled || counts) {
                    room.LastHit = now;
                }
                if (!data.Walled) room.Engaged.Add(id);
            } else if (!running && counts && (!room.Finished || byHost) &&
                       !((now - room.BossDiedAt)?.TotalSeconds < DeadSeconds) &&
                       !scene.StartsWith("Memory_", StringComparison.OrdinalIgnoreCase)) {
                room.Open = started = true;
                // The boss is back after a win without the room having been empty: the new fight has its own win
                if (room.Finished) {
                    room.Finished = false;
                    room.Beaten.Clear();
                }

                room.Won = false;
                room.NoBossSince = null;
                room.LastHit = now;
                room.Starter = starter;
                Engage(room, starter, id);
                TestEventLog.Log(
                    "boss_fight_running", ("scene", scene), ("source", data.Walled ? "walls" : "hit"),
                    ("starter", Name(starter))
                );
                if (killed) {
                    firstBlow = true;
                    room.Died.Add(id);
                }
            }
        }

        Update(scene, started);
        if (firstBlow) FirstBlowDeath?.Invoke(id, scene);
    }

    /// <summary>
    /// A living player is still at the fight without hitting the boss (its minions, a part with the boss dormant or
    /// away): counts like a hit for the fight that runs, never starts one.
    /// </summary>
    public void OnBusy(ushort id, string scene) {
        if (Outsider(id)) return;

        var back = false;
        lock (_lock) {
            if (_rooms.TryGetValue(scene, out var room) && room.Open && !IsDead(room, id)) {
                room.LastHit = DateTime.UtcNow;
                room.Engaged.Add(id);
                back = room.AloneSince != null;
            }
        }

        if (back) Update(scene, false);
    }

    /// <summary>
    /// The scene host's boss is acting near a living player: a fight that nobody happens to hit is one all the same.
    /// Who only stands in the room does not count, and it starts no fight.
    /// </summary>
    public void OnActing(string scene) {
        lock (_lock) {
            if (_rooms.TryGetValue(scene, out var room) && room.Open && Fighters().Any(
                    p => p.CurrentScene == scene && !IsDead(room, p.Id) &&
                         (room.Engaged.Contains(p.Id) || IsNear(room, p.Id))
                )) {
                room.LastHit = DateTime.UtcNow;
            }
        }
    }

    /// <summary>A new fight without doors: who is at it from the start.</summary>
    private static void Engage(Room room, params ushort[] ids) {
        room.Engaged.Clear();
        room.Engaged.UnionWith(ids);
        room.Engaged.UnionWith(room.Players.Where(p => p.Value.Near).Select(p => p.Key));
    }

    /// <summary>
    /// A boss without doors woke and fights: the fight counts before the first hit, so that who dies to the room first
    /// watches, and who comes in can join. Only with somebody alive near it, never a boss that is beaten.
    /// </summary>
    public void OnAwake(string scene) {
        var running = _arenas.IsRunning(scene);
        lock (_lock) {
            var room = GetRoom(scene);
            var now = DateTime.UtcNow;
            var near = room.Players.Where(p => p.Value.Near && !IsDead(room, p.Key)).Select(p => p.Key).ToList();
            if (running || room.Open || room.Finished || near.Count == 0 ||
                (now - room.BossDiedAt)?.TotalSeconds < DeadSeconds ||
                scene.StartsWith("Memory_", StringComparison.OrdinalIgnoreCase)) return;

            room.Open = true;
            room.Won = false;
            room.NoBossSince = null;
            room.LastHit = now;
            room.Starter = near.Min();
            Engage(room, near.ToArray());
            TestEventLog.Log(
                "boss_fight_running", ("scene", scene), ("source", "awake"), ("starter", Name(room.Starter.Value))
            );
        }

        Update(scene, true);
    }

    public void OnBossStatus(string scene) => Update(scene, false);

    public void OnPlayerDeath(ushort id, string scene) {
        if (string.IsNullOrEmpty(scene) || Outsider(id)) {
            return;
        }

        bool open;
        bool counted;
        lock (_lock) {
            var room = GetRoom(scene);
            GetInfo(room, id).Dead = true;
            open = room.Open;
            counted = (room.Open || room.Arena) && room.Died.Add(id);
        }

        Update(scene, open);
        // The player is told, so that nothing brings them back by itself
        if (counted) {
            FightChanged?.Invoke(scene);
        }
    }

    /// <summary>A downed player got up: alive again without having left the scene.</summary>
    public void OnPlayerRevived(ushort id, string scene) {
        if (string.IsNullOrEmpty(scene)) return;

        bool open;
        lock (_lock) {
            var room = GetRoom(scene);
            GetInfo(room, id).Dead = false;
            room.Died.Remove(id);
            open = room.Open;
        }

        Update(scene, open);
        FightChanged?.Invoke(scene);
    }

    /// <summary>In a fight without doors a player who enters the scene is a member.</summary>
    public void OnPlayerEnterScene(ServerPlayerData player) {
        var scene = player.CurrentScene;
        bool open;
        lock (_lock) {
            open = _rooms.TryGetValue(scene, out var room) && room.Open;
            room?.Players.Remove(player.Id);
            room?.Engaged.Remove(player.Id);
        }

        Update(scene, open);
    }

    /// <summary>A player left a scene by any means; called after the arenas heard of it.</summary>
    public void OnPlayerLeaveScene(ushort id, string scene, bool sceneEmpty) {
        var open = false;
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room)) {
                return;
            }

            open = room.Open;
            room.Players.Remove(id);
            room.Engaged.Remove(id);
            if (sceneEmpty) {
                if (room.Open || room.Arena) {
                    TestEventLog.Log("boss_fight_ended", ("scene", scene), ("reason", "scene_empty"));
                }

                _rooms.Remove(scene);
            }
        }

        Update(scene, open);
    }

    /// <summary>A wiped scene is reset.</summary>
    public void ResetScene(string scene) {
        lock (_lock) {
            _rooms.Remove(scene);
        }

        _arenas.ResetScene(scene);
        FightChanged?.Invoke(scene);
    }

    /// <summary>
    /// Bring the fight of a scene up to date and announce a change.
    /// </summary>
    /// <param name="scene">The scene.</param>
    /// <param name="openChanged">The members of a fight without doors changed.</param>
    private void Update(string scene, bool openChanged) {
        var changed = false;
        var membership = _arenas.GetMembership(scene);
        var running = _arenas.IsRunning(scene);
        lock (_lock) {
            var present = _getPlayers().Where(p => p.CurrentScene == scene).ToList();
            var players = present.Where(p => !Outsider(p.Id)).ToList();
            if (present.Count == 0) {
                changed = _rooms.TryGetValue(scene, out var empty) && empty.Announced.Item1;
                _rooms.Remove(scene);
            } else {
                var room = GetRoom(scene);
                var boss = present.Any(_inBossFight);
                if (!room.Arena && !room.Finished && running && boss && membership.Any(m => m.State == ArenaMemberState.Inside)) {
                    room.Arena = true;
                    room.Won = false;
                    if (room.Open) {
                        // The doors closed after all: the arena takes over, members and starter stay
                        room.Open = false;
                        room.NoBossSince = null;
                        room.Carried.UnionWith(players.Select(p => p.Id));
                        openChanged = true;
                        TestEventLog.Log("boss_fight_handover", ("scene", scene));
                    }

                    room.Starter ??= membership.First(m => m.State == ArenaMemberState.Inside).PlayerId;
                    TestEventLog.Log(
                        "boss_fight_running", ("scene", scene), ("source", "arena"),
                        ("starter", Name(room.Starter.Value))
                    );
                } else if (room.Arena && !running) {
                    room.Arena = false;
                    room.Starter = null;
                    room.Died.Clear();
                    room.Carried.Clear();
                    ForgetPositions(room);
                    if (!room.Won) {
                        TestEventLog.Log("boss_fight_ended", ("scene", scene), ("reason", "arena_stopped"));
                    }
                }

                room.Carried.RemoveWhere(id => membership.Any(m => m.PlayerId == id));

                // Not in a memory, where walking and climbing are part of the way to the boss
                var alone = room.Open && !room.Walled && room.Died.Count > 0 && !IsMemoryRoom(scene) &&
                            !players.Any(p => !IsDead(room, p.Id) &&
                                              (room.Engaged.Contains(p.Id) || IsNear(room, p.Id)));
                room.AloneSince = alone ? room.AloneSince ?? DateTime.UtcNow : null;

                if (room.Open) {
                    var time = DateTime.UtcNow;
                    if (boss) {
                        room.NoBossSince = null;
                    } else {
                        room.NoBossSince ??= time;
                    }

                    var quiet = (time - room.LastHit).TotalSeconds;
                    string? reason = null;
                    if (players.All(p => IsDead(room, p.Id))) {
                        reason = "nobody_alive";
                    } else if ((time - room.NoBossSince)?.TotalSeconds >= NoBossSeconds && quiet >= NoBossSeconds) {
                        reason = "no_boss";
                    } else if (quiet >= QuietSeconds) {
                        reason = "quiet";
                    }

                    if (reason != null) {
                        End(scene, room, reason);
                        openChanged = true;
                    } else if (!room.CheckPending) {
                        room.CheckPending = true;
                        Task.Delay(TimeSpan.FromSeconds(CheckSeconds)).ContinueWith(_ => {
                            lock (_lock) {
                                room.CheckPending = false;
                            }

                            Update(scene, false);
                        });
                    }
                }

                var now = (room.Open || room.Arena && !room.Won, room.Open);
                changed = now != room.Announced;
                room.Announced = now;
            }
        }

        if (openChanged) {
            MembershipChanged?.Invoke(scene);
        }

        if (changed) {
            FightChanged?.Invoke(scene);
        }

        Heard?.Invoke(scene);
    }

    private void End(string scene, Room room, string reason) {
        room.Open = false;
        room.NoBossSince = null;
        ForgetPositions(room);
        room.Died.Clear();
        room.Engaged.Clear();
        if (!room.Arena) {
            room.Starter = null;
        }

        TestEventLog.Log("boss_fight_ended", ("scene", scene), ("reason", reason));
    }

    /// <summary>The next fight must not land anybody where somebody stood in this one.</summary>
    private static void ForgetPositions(Room room) {
        foreach (var info in room.Players.Values) {
            info.Grounded = null;
        }
    }

    private Room GetRoom(string scene) {
        if (!_rooms.TryGetValue(scene, out var room)) {
            _rooms[scene] = room = new Room();
        }

        return room;
    }

    private static Info GetInfo(Room room, ushort id) {
        if (!room.Players.TryGetValue(id, out var info)) {
            room.Players[id] = info = new Info();
        }

        return info;
    }

    private static bool IsDead(Room room, ushort id) => room.Players.TryGetValue(id, out var info) && info.Dead;

    private string Name(ushort id) => _getPlayers().FirstOrDefault(p => p.Id == id)?.Username ?? id.ToString();
}
