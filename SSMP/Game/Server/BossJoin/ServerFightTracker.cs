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
/// second everyone in the scene is a member. Where doors are known but none closes although the hits go on, the second
/// starts late and hands over to the arena should it run after all. Contains no Unity or game code.
/// <para>
/// Lock order: nothing is called in the arena manager and no event is raised while the own lock is held.
/// </para>
/// </summary>
internal class ServerFightTracker {
    /// <summary>The arena key of a fight without doors.</summary>
    private const string OpenArenaKey = "open";

    /// <summary>A fight without doors ends when nobody has seen a living boss for this long.</summary>
    private const double NoBossSeconds = 60;

    /// <summary>With doors in the scene, hits have to go on this long without any of them closing.</summary>
    private const double DoorWaitSeconds = 8;

    /// <summary>A longer pause between two hits starts that wait again.</summary>
    private const double HitGapSeconds = 6;

    private class Info {
        public bool Near;
        public bool Dead;
        public Vector2? Grounded;
    }

    private class Room {
        public readonly Dictionary<ushort, Info> Players = new();
        /// <summary>A fight without doors runs.</summary>
        public bool Open;
        /// <summary>The boss of the fight died.</summary>
        public bool Won;
        /// <summary>A running arena had a player inside and a living boss; kept until the arena stops running.</summary>
        public bool Arena;
        /// <summary>A client saw an arena with doors here.</summary>
        public bool HasDoors;
        public ushort? Starter;
        public DateTime? NoBossSince;
        /// <summary>An arena here has no known bounds: being near the boss counts for joining.</summary>
        public bool BoundsUnknown;
        /// <summary>Who died in the fight that runs, also after leaving the scene.</summary>
        public readonly HashSet<ushort> Died = [];
        /// <summary>Members of a fight without doors that the arena which took over has not heard of yet.</summary>
        public readonly HashSet<ushort> Carried = [];
        /// <summary>The hits that wait for the doors: since when, the last one and who was first.</summary>
        public (DateTime First, DateTime Last, ushort Starter)? DoorHits;
        /// <summary>What was last announced.</summary>
        public (bool, bool) Announced;
    }

    private readonly ServerArenaManager _arenas;
    private readonly Func<IEnumerable<ServerPlayerData>> _getPlayers;
    private readonly Func<ServerPlayerData, bool> _inBossFight;

    private readonly object _lock = new();
    private readonly Dictionary<string, Room> _rooms = new();

    /// <summary>Raised when the members of a fight may have changed (for the death modes).</summary>
    public event Action<string>? MembershipChanged;

    /// <summary>Raised when a fight starts or ends in a scene.</summary>
    public event Action<string>? FightChanged;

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

    /// <summary>Whether a living boss belongs to what runs in the scene.</summary>
    public bool HasBoss(string scene) => IsOpen(scene) || _getPlayers().Any(p => p.CurrentScene == scene && _inBossFight(p));

    public IReadOnlyList<(ushort PlayerId, string Arena, ArenaMemberState State)> GetMembership(string scene) {
        var arenas = _arenas.GetMembership(scene);
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room) || !room.Open && room.Carried.Count == 0) {
                return arenas;
            }

            var players = _getPlayers().Where(p => p.CurrentScene == scene).Select(p => p.Id).ToList();
            if (room.Open) {
                return players.Select(id => (
                    id, OpenArenaKey, IsDead(room, id) ? ArenaMemberState.Dead : ArenaMemberState.Inside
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
    /// those near the boss.
    /// </summary>
    public List<ushort> JoinTargets(string scene, ushort requester) {
        var membership = _arenas.GetMembership(scene);
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room)) {
                return [];
            }

            return _getPlayers()
                   .Where(p => p.CurrentScene == scene && p.Id != requester && !IsDead(room, p.Id))
                   .Select(p => p.Id)
                   .Where(id => UsesNear(room)
                       ? IsNear(room, id)
                       : membership.Any(m => m.PlayerId == id && m.State == ArenaMemberState.Inside) &&
                         membership.All(m => m.PlayerId != id || m.State != ArenaMemberState.Dead))
                   .OrderByDescending(id => id == room.Starter)
                   .ThenBy(id => id)
                   .ToList();
        }
    }

    /// <summary>Whether the player is in the fight already (or dead): nothing to join.</summary>
    public bool IsMember(string scene, ushort id) {
        var membership = _arenas.GetMembership(scene);
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room)) {
                return false;
            }

            if (IsDead(room, id)) {
                return true;
            }

            return UsesNear(room)
                ? IsNear(room, id)
                : membership.Any(m => m.PlayerId == id && m.State != ArenaMemberState.Outside);
        }
    }

    /// <summary>Whether the player died in the fight that runs in the scene.</summary>
    public bool HasDied(string scene, ushort id) {
        lock (_lock) {
            return _rooms.TryGetValue(scene, out var room) && room.Died.Contains(id);
        }
    }

    private static bool UsesNear(Room room) => room.Open || room.BoundsUnknown;

    private static bool IsNear(Room room, ushort id) => room.Players.TryGetValue(id, out var info) && info.Near;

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
        lock (_lock) {
            var room = GetRoom(scene);
            var info = GetInfo(room, id);
            info.Near = data.Near;
            if (data.HasPosition) {
                info.Grounded = data.Position;
            }

            room.HasDoors |= data.HasDoors;
            room.BoundsUnknown |= data.BoundsUnknown;
            if (data.BossDead && !room.Won && (room.Open || room.Arena)) {
                room.Won = true;
                openEnded = room.Open;
                End(scene, room, "boss_dead");
            } else if (!data.BossDead && room.Won && !room.Open && _getPlayers().Any(
                           p => p.Id == id && _inBossFight(p)
                       )) {
                // The next boss of the same arena
                room.Won = false;
            }
        }

        Update(scene, openEnded);
    }

    /// <summary>
    /// A boss and a player hit each other: this starts a fight where no doors are known, or where they stay open while
    /// the hits go on.
    /// </summary>
    public void OnHit(ushort id, BossJoinData data) {
        var scene = data.Scene;
        var hasArena = _arenas.HasArena(scene);
        var running = _arenas.IsRunning(scene);
        var started = false;
        lock (_lock) {
            var room = GetRoom(scene);
            room.HasDoors |= data.HasDoors;
            if (running) {
                room.DoorHits = null;
            } else if (!room.Open && !IsDead(room, id) &&
                       !scene.StartsWith("Memory_", StringComparison.OrdinalIgnoreCase)) {
                var starter = id;
                var waited = true;
                if (room.HasDoors || hasArena) {
                    var now = DateTime.UtcNow;
                    var hits = room.DoorHits;
                    if (hits == null || (now - hits.Value.Last).TotalSeconds > HitGapSeconds) {
                        hits = (now, now, id);
                    }

                    room.DoorHits = (hits.Value.First, now, hits.Value.Starter);
                    starter = hits.Value.Starter;
                    waited = (now - hits.Value.First).TotalSeconds >= DoorWaitSeconds;
                }

                if (waited) {
                    room.Open = started = true;
                    room.Won = false;
                    room.NoBossSince = null;
                    room.DoorHits = null;
                    room.Starter = starter;
                    TestEventLog.Log(
                        "boss_fight_running", ("scene", scene), ("source", "hit"), ("starter", Name(starter))
                    );
                }
            }
        }

        Update(scene, started);
    }

    public void OnBossStatus(string scene) => Update(scene, false);

    public void OnPlayerDeath(ushort id, string scene) {
        if (string.IsNullOrEmpty(scene)) {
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

    /// <summary>In a fight without doors a player who enters the scene is a member.</summary>
    public void OnPlayerEnterScene(ServerPlayerData player) {
        var scene = player.CurrentScene;
        bool open;
        lock (_lock) {
            open = _rooms.TryGetValue(scene, out var room) && room.Open;
            room?.Players.Remove(player.Id);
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
            var players = _getPlayers().Where(p => p.CurrentScene == scene).ToList();
            if (players.Count == 0) {
                changed = _rooms.TryGetValue(scene, out var empty) && empty.Announced.Item1;
                _rooms.Remove(scene);
            } else {
                var room = GetRoom(scene);
                var boss = players.Any(_inBossFight);
                if (!room.Arena && running && boss && membership.Any(m => m.State == ArenaMemberState.Inside)) {
                    room.Arena = true;
                    room.Won = false;
                    room.DoorHits = null;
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
                    room.BoundsUnknown = false;
                    room.Died.Clear();
                    room.Carried.Clear();
                    ForgetPositions(room);
                    if (!room.Won) {
                        TestEventLog.Log("boss_fight_ended", ("scene", scene), ("reason", "arena_stopped"));
                    }
                }

                room.Carried.RemoveWhere(id => membership.Any(m => m.PlayerId == id));

                if (room.Open) {
                    string? reason = null;
                    if (players.All(p => IsDead(room, p.Id))) {
                        reason = "nobody_alive";
                    } else if (boss) {
                        room.NoBossSince = null;
                    } else if (room.NoBossSince == null) {
                        room.NoBossSince = DateTime.UtcNow;
                        Task.Delay(TimeSpan.FromSeconds(NoBossSeconds + 0.5))
                            .ContinueWith(_ => Update(scene, false));
                    } else if ((DateTime.UtcNow - room.NoBossSince.Value).TotalSeconds >= NoBossSeconds) {
                        reason = "no_boss";
                    }

                    if (reason != null) {
                        End(scene, room, reason);
                        openChanged = true;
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
    }

    private void End(string scene, Room room, string reason) {
        room.Open = false;
        room.NoBossSince = null;
        ForgetPositions(room);
        room.Died.Clear();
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
