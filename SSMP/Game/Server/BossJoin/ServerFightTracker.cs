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
/// second everyone in the scene is a member. Contains no Unity or game code.
/// </summary>
internal class ServerFightTracker {
    /// <summary>The arena key of a fight without doors.</summary>
    private const string OpenArenaKey = "open";

    /// <summary>A fight without doors ends when nobody has seen a living boss for this long.</summary>
    private const double NoBossSeconds = 60;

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
            return _rooms.TryGetValue(scene, out var room) && room.Won;
        }
    }

    /// <summary>Whether a living boss belongs to what runs in the scene.</summary>
    public bool HasBoss(string scene) => IsOpen(scene) || _getPlayers().Any(p => p.CurrentScene == scene && _inBossFight(p));

    public IReadOnlyList<(ushort PlayerId, string Arena, ArenaMemberState State)> GetMembership(string scene) {
        lock (_lock) {
            if (!_rooms.TryGetValue(scene, out var room) || !room.Open) {
                return _arenas.GetMembership(scene);
            }

            return _getPlayers().Where(p => p.CurrentScene == scene).Select(p => (
                p.Id, OpenArenaKey, IsDead(room, p.Id) ? ArenaMemberState.Dead : ArenaMemberState.Inside
            )).ToList();
        }
    }

    /// <summary>
    /// The living members that can be joined, the starter first. In a fight without doors those near the boss.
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
                   .Where(id => room.Open
                       ? room.Players.TryGetValue(id, out var info) && info.Near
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

            return room.Open
                ? room.Players.TryGetValue(id, out var info) && info.Near
                : membership.Any(m => m.PlayerId == id && m.State != ArenaMemberState.Outside);
        }
    }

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

    /// <summary>A boss and a player hit each other: this starts a fight where no doors are known.</summary>
    public void OnHit(ushort id, BossJoinData data) {
        var scene = data.Scene;
        var started = false;
        lock (_lock) {
            var room = GetRoom(scene);
            room.HasDoors |= data.HasDoors;
            if (!room.Open && !room.HasDoors && !_arenas.HasArena(scene) && !IsDead(room, id) &&
                !scene.StartsWith("Memory_", StringComparison.OrdinalIgnoreCase)) {
                room.Open = started = true;
                room.Won = false;
                room.NoBossSince = null;
                room.Starter = id;
                TestEventLog.Log("boss_fight_running", ("scene", scene), ("source", "hit"), ("starter", Name(id)));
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
        lock (_lock) {
            var room = GetRoom(scene);
            GetInfo(room, id).Dead = true;
            open = room.Open;
        }

        Update(scene, open);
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
                    room.Starter ??= membership.First(m => m.State == ArenaMemberState.Inside).PlayerId;
                    TestEventLog.Log(
                        "boss_fight_running", ("scene", scene), ("source", "arena"),
                        ("starter", Name(room.Starter.Value))
                    );
                } else if (room.Arena && !running) {
                    room.Arena = false;
                    room.Starter = null;
                    ForgetPositions(room);
                    if (!room.Won) {
                        TestEventLog.Log("boss_fight_ended", ("scene", scene), ("reason", "arena_stopped"));
                    }
                }

                if (room.Open) {
                    string? reason = null;
                    if (room.HasDoors || _arenas.HasArena(scene)) {
                        reason = "doors_found";
                    } else if (players.All(p => IsDead(room, p.Id))) {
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
