// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SSMP.Game.Server.BossJoin;
using SSMP.Game.Settings;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;
using SSMP.Util;

namespace SSMP.Game.Server.BossDeath;

/// <summary>
/// Server side of the boss fight death modes (experiment, see docs/design/boss-death.md). What counts as a boss
/// fight comes from the <see cref="ServerFightTracker"/>. The server keeps who has been inside, who is still alive in it,
/// who is locked out and who spectates, decides when the fight is won or wiped and resets a wiped scene that does not
/// empty by itself. With <see cref="BossDeathMode.Normal"/> it keeps nothing. Contains no Unity or game code.
/// </summary>
internal partial class ServerBossDeathManager {
    /// <summary>A living member who is outside the arena bounds for this long counts as gone.</summary>
    internal static double OutsideSeconds = 8;

    /// <summary>A wiped scene is reset even if a member has not left it by then.</summary>
    private const double ResetWaitSeconds = 30;

    /// <summary>
    /// A fight without doors is lost when its dead are left alone this long. Not shorter: a boss that dives or flies off
    /// for a while must not end a fight.
    /// </summary>
    private const double AloneLimit = 20;

    /// <summary>
    /// Khann's memory is a climb through chambers with an arena each, and nothing runs in between. The fight is the
    /// whole climb: won with the boss's death, lost with nobody alive left in the scene.
    /// </summary>
    private const string ClimbScene = "Memory_Coral_Tower";

    /// <summary>
    /// The rooms of the Silk Heart bosses keep their doors shut until the heart is taken: the fight is won with the
    /// boss's death all the same, so that watching and lying down end there.
    /// </summary>
    private static readonly HashSet<string> HeartRooms = ["Bone_05", "Song_Tower_01", "Ward_02"];

    private class Member {
        /// <summary>In the fight. Not so for who died, but also for who walked out.</summary>
        public bool Alive;
        /// <summary>Not in the fight any more because of a death, and still in the scene.</summary>
        public bool Died;
        /// <summary>The death was reported, the arena membership does not say so yet.</summary>
        public bool DeathPending;
        public DateTime? OutsideSince;
        /// <summary>Out because their game ended the arena while no boss lived: they neither fell nor left.</summary>
        public bool ArenaEnded;
        /// <summary>Got up by a revive, their game has not said so yet.</summary>
        public DateTime? RevivedAt;
    }

    private class Fight {
        public BossFightPhase Phase = BossFightPhase.Running;
        public readonly Dictionary<ushort, Member> Members = new();
        public readonly Dictionary<ushort, string> Names = new();
        public readonly HashSet<ushort> Locked = [];
        /// <summary>Members who lie down (docs/design/downed.md).</summary>
        public readonly HashSet<ushort> Downed = [];
        public readonly HashSet<string> Arenas = [];
        /// <summary>Members that still have to leave the wiped scene, null when no reset is due.</summary>
        public HashSet<ushort>? Leaving;
        public DateTime WipedAt;
        /// <summary>Its arena completed while the boss still lived.</summary>
        public bool BossAfterArena;
        /// <summary>A check of the fight being left alone is due.</summary>
        public bool AloneCheck;
        /// <summary>No boss of the fight lives any more, as of the last look with a living member there.</summary>
        public bool BossDead;
        /// <summary>The defeat flag of its boss was set: that is never taken back.</summary>
        public bool FlagSet;
        /// <summary>Its script is past the point where it can be lost (LateWins).</summary>
        public bool Decided;
        /// <summary>The time that those who lie down have left after the win is running.</summary>
        public bool LimitDue;
        /// <summary>An enemy of a running wave lives, as the scene host last said.</summary>
        public bool WaveAlive;
        /// <summary>Since when nothing fights a dead boss while somebody lies there, null while that is not so.</summary>
        public DateTime? QuietSince;
        /// <summary>The boss counts as beaten: whatever ends the fight now, it is no loss.</summary>
        public bool Beaten => BossDead || FlagSet || Decided;
    }

    private readonly NetServer _netServer;
    private readonly ServerSettings _settings;
    private readonly ServerFightTracker _fightSource;
    private readonly Func<IEnumerable<ServerPlayerData>> _getPlayers;
    private readonly Action<string> _resetEntities;

    /// <summary>Whether a player's character is dead in a Steel Soul world: no fighter, whatever their game says.</summary>
    private readonly Func<ushort, bool> _isDead;

    /// <summary>
    /// A fight ended: the scene, whether it was won, and its members. Raised inside the lock: a listener must not wait.
    /// </summary>
    public event Action<string, bool, IReadOnlyCollection<ushort>>? FightOver;

    /// <summary>
    /// Whether the player is part of a running fight, standing or lying, and whether its boss is beaten already.
    /// </summary>
    public (bool Fighting, bool Beaten) FightOf(ushort id) {
        lock (_lock) {
            var fight = _fights.Values.FirstOrDefault(f =>
                f.Phase == BossFightPhase.Running && f.Members.TryGetValue(id, out var m) &&
                (m.Alive || f.Downed.Contains(id))
            );
            return fight == null ? (false, false) : (true, fight.Beaten);
        }
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, Fight> _fights = new();
    private readonly HashSet<ushort> _spectators = [];
    private uint _sequence;
    private BossDeathMode _lastMode;

    /// <summary>Wiped scenes to reset once the lock is released: the reset calls into the fight tracker.</summary>
    private readonly List<(string Scene, List<ServerPlayerData> Players)> _resets = [];

    public ServerBossDeathManager(
        NetServer netServer,
        ServerSettings settings,
        ServerFightTracker fightSource,
        Func<IEnumerable<ServerPlayerData>> getPlayers,
        Action<string> resetEntities,
        Func<ushort, bool>? isDead = null
    ) {
        _isDead = isDead ?? (_ => false);
        _netServer = netServer;
        _settings = settings;
        _fightSource = fightSource;
        _getPlayers = getPlayers;
        _resetEntities = resetEntities;
        _lastMode = Mode;

        // First of all: the others judge the fight by it
        _fightSource.Heard += NoteBeaten;
        _fightSource.MembershipChanged += Evaluate;
        _fightSource.Heard += CheckAlone;
        _fightSource.Heard += CheckClimbWon;
    }

    private BossDeathMode Mode =>
        Enum.IsDefined(typeof(BossDeathMode), _settings.BossDeathMode)
            ? (BossDeathMode) _settings.BossDeathMode
            : BossDeathMode.Normal;

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterServerUpdatePacketHandler<BossDeathData>(ServerUpdatePacketId.BossDeath, OnData);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.BossDeath);
    }

    public void Reset() {
        lock (_lock) {
            _fights.Clear();
            _spectators.Clear();
            _lying.Clear();
            _out.Clear();
        }
    }

    /// <summary>
    /// Whether the player is dead in a fight that still runs or spectates one: not a good scene host.
    /// </summary>
    public bool IsOut(ushort id) {
        lock (_lock) {
            return _spectators.Contains(id) || _out.ContainsKey(id) || _fights.Values.Any(f =>
                f.Phase == BossFightPhase.Running && f.Members.TryGetValue(id, out var m) && m.Died
            );
        }
    }

    /// <summary>
    /// Whether the player may not get back into the fight that runs in the scene.
    /// </summary>
    public bool IsLockedOut(ushort id, string scene) {
        lock (_lock) {
            return _fights.TryGetValue(scene, out var fight) && fight.Phase == BossFightPhase.Running &&
                   fight.Locked.Contains(id);
        }
    }

    public void OnSettingsChanged() {
        lock (_lock) {
            DropOutside();
            var mode = Mode;
            if (mode == _lastMode) {
                return;
            }

            TestEventLog.Log("boss_death_mode_changed", ("from", _lastMode.ToString()), ("to", mode.ToString()));
            _lastMode = mode;

            // Everything of the old mode is released; a running fight starts over under the new one
            foreach (var scene in _fights.Keys.ToList()) {
                _fights[scene].Phase = BossFightPhase.None;
                Broadcast(scene, _fights[scene]);
            }

            _fights.Clear();
            _spectators.Clear();
            // Every scene with a player: Normal keeps no records, so a fight that already runs is unknown so far
            var scenes = _getPlayers().Select(p => p.CurrentScene).Where(s => !string.IsNullOrEmpty(s)).Distinct();
            foreach (var scene in scenes.ToList()) {
                Evaluate(scene);
            }
        }

        FlushResets();
    }

    /// <summary>
    /// A player reported a change of its boss fight status.
    /// </summary>
    public void OnBossStatus(string scene) => Evaluate(scene);

    /// <summary>
    /// Called before the scene host is handed over, so that the dead player counts as out.
    /// </summary>
    public void OnPlayerDeath(ushort id, string scene) {
        lock (_lock) {
            if (_out.Remove(id)) TellOutside(id, scene, false, false);
            if (!_fights.TryGetValue(scene, out var fight) || fight.Phase != BossFightPhase.Running ||
                !fight.Members.TryGetValue(id, out var member) || !member.Alive) {
                // Also a player who left the fight and died outside: a normal death
                return;
            }

            // The wipe is decided when the arena membership follows (or the player leaves the scene): the stored
            // membership may still say Inside here
            Die(fight, id, member);
            member.DeathPending = true;
        }

        // Between two chambers no arena follows that would say so
        if (scene == ClimbScene && !_fightSource.IsRunning(scene)) {
            Evaluate(scene);
        }
    }

    public void OnPlayerEnterScene(ServerPlayerData player) {
        lock (_lock) {
            SendOutside(player);
            if (_fights.TryGetValue(player.CurrentScene, out var fight)) {
                Send(player, player.CurrentScene, fight);
            }
        }
    }

    /// <summary>
    /// A player left a scene by any means (transition, respawn, disconnect).
    /// </summary>
    public void OnPlayerLeaveScene(ushort id, string scene) {
        lock (_lock) {
            var spectated = _spectators.Remove(id);
            _lying.Remove(id);
            if (_out.Remove(id)) TellOutside(id, scene, false, false);
            if (_fights.TryGetValue(scene, out var left)) left.Downed.Remove(id);
            Evaluate(scene);
            if (_fights.TryGetValue(scene, out var fight)) {
                if (fight.Members.TryGetValue(id, out var member)) {
                    member.Died = false;
                    member.DeathPending = false;
                }

                if (spectated && fight.Phase == BossFightPhase.Running) {
                    Broadcast(scene, fight);
                }

                fight.Leaving?.Remove(id);
                CheckReset(scene);
            }
        }

        FlushResets();
    }

    /// <summary>
    /// The player died by the blow that started the fight: they are a member who fell in it.
    /// </summary>
    public void OnFirstBlowDeath(ushort id, string scene) {
        lock (_lock) {
            if (!_fights.TryGetValue(scene, out var fight) || fight.Phase != BossFightPhase.Running) return;

            if (!fight.Members.TryGetValue(id, out var member)) {
                fight.Members[id] = member = new Member();
                fight.Names[id] = _getPlayers().FirstOrDefault(p => p.Id == id)?.Username ?? "";
            } else if (member.Died) {
                return;
            }

            Die(fight, id, member);
            member.DeathPending = true;
            Broadcast(scene, fight);
        }
    }

    private void OnData(ushort id, BossDeathData data) {
        if (data.Kind == BossDeathKind.Down) {
            if (data.Spectating) GoDown(id, data.Scene, true);
            else GetUp(id);
            return;
        }

        if (data.Kind == BossDeathKind.Revive) {
            Revive(id, data.Scene, data.Target, data.Health);
            return;
        }

        if (data.Kind == BossDeathKind.Everywhere) {
            OnFellForGood(id);
            return;
        }

        if (data.Kind == BossDeathKind.Wave) {
            OnWaveReport(id, data.Scene, data.Spectating);
            return;
        }

        if (data.Kind == BossDeathKind.Decided) {
            OnDecidedReport(id, data.Scene);
            return;
        }

        lock (_lock) {
            var player = _getPlayers().FirstOrDefault(p => p.Id == id);
            if (player == null || data.Kind != BossDeathKind.Spectate) {
                return;
            }

            if (!(data.Spectating ? _spectators.Add(id) : _spectators.Remove(id))) {
                return;
            }

            if (_fights.TryGetValue(player.CurrentScene, out var fight)) {
                Broadcast(player.CurrentScene, fight);
            }
        }
    }

    private void Die(Fight fight, ushort id, Member member) {
        member.Alive = false;
        member.Died = true;
        member.RevivedAt = null;
        if (Mode == BossDeathMode.RespawnOutside) {
            fight.Locked.Add(id);
        }
    }

    /// <summary>
    /// Bring the fight of a scene up to date with the arena membership and decide whether it is over.
    /// </summary>
    private void Evaluate(string scene) {
        EvaluateLocked(scene);
        FlushResets();
    }

    private void EvaluateLocked(string scene) {
        lock (_lock) {
            if (Mode == BossDeathMode.Normal) {
                CheckLeftRoom(scene);
                return;
            }

            var running = _fightSource.IsRunning(scene);
            var membership = _fightSource.GetMembership(scene);
            var players = _getPlayers().Where(p => p.CurrentScene == scene).ToList();

            if (!_fights.TryGetValue(scene, out var fight)) {
                if (!running || membership.All(m => m.State != ArenaMemberState.Inside) ||
                    !_fightSource.HasBoss(scene)) {
                    return;
                }

                _fights[scene] = fight = new Fight();
                TestEventLog.Log("boss_fight_started", ("scene", scene), ("mode", Mode.ToString()));
            }

            if (fight.Phase != BossFightPhase.Running) {
                if (!running && fight.Leaving == null) {
                    _fights.Remove(scene);
                }

                return;
            }

            var changed = UpdateBeaten(scene, fight);
            var states = new Dictionary<ushort, ArenaMemberState>();
            foreach (var (id, arena, state) in membership) {
                fight.Arenas.Add(arena);
                // Dead wins over Inside, Inside over Outside
                if (!states.TryGetValue(id, out var known) || state > known) {
                    states[id] = state;
                }
            }

            foreach (var pair in states) {
                var known = fight.Members.TryGetValue(pair.Key, out var member);
                if (pair.Value == ArenaMemberState.Dead && known) {
                    member!.DeathPending = false;
                }

                if (pair.Value == ArenaMemberState.Inside) {
                    // Who went down here before the fight began is no fighter of it
                    if (fight.Locked.Contains(pair.Key) || _spectators.Contains(pair.Key) || _isDead(pair.Key) ||
                        _out.ContainsKey(pair.Key) || member is { DeathPending: true }) {
                        continue;
                    }

                    if (!known) {
                        fight.Members[pair.Key] = member = new Member();
                        fight.Names[pair.Key] = players.FirstOrDefault(p => p.Id == pair.Key)?.Username ?? "";
                    }

                    changed |= !member!.Alive;
                    member.Alive = true;
                    member.Died = false;
                    member.OutsideSince = null;
                    member.ArenaEnded = false;
                    member.RevivedAt = null;
                } else if (pair.Value == ArenaMemberState.Dead && known && member!.Alive && !IsRising(member)) {
                    Die(fight, pair.Key, member);
                    changed = true;
                }
            }

            var now = DateTime.UtcNow;
            foreach (var pair in fight.Members.Where(p => p.Value.Alive).ToList()) {
                var member = pair.Value;
                var reported = states.TryGetValue(pair.Key, out var state);
                if (players.All(p => p.Id != pair.Key)) {
                    // Left the scene
                    member.Alive = false;
                    changed = true;
                } else if (reported && state == ArenaMemberState.Outside && _fightSource.IsShutOut(scene, pair.Key)) {
                    // Behind doors that shut others in: out at once, so that the last one inside falling is the wipe
                    member.Alive = false;
                    changed = true;
                } else if (!reported && running || reported && state == ArenaMemberState.Outside) {
                    // Without a report they are in between two: a player leaves one arena of the room and is inside the
                    // next one (the waves end, the doors stay shut) with two reports, one after the other
                    if (member.OutsideSince == null) {
                        member.OutsideSince = now;
                        Task.Delay(TimeSpan.FromSeconds(OutsideSeconds + 0.5)).ContinueWith(_ => Evaluate(scene));
                    } else if ((now - member.OutsideSince.Value).TotalSeconds >= OutsideSeconds) {
                        // No report at all from somebody who is still here: their game has ended the arena, often
                        // before anything here says that the boss is beaten. While a boss lives they stay a fighter;
                        // the news that none does brings this up again
                        if (!reported && _fightSource.HasBoss(scene)) continue;

                        member.Alive = false;
                        member.ArenaEnded = !reported;
                        changed = true;
                    }
                }
            }

            // Waves can end with the doors still shut and the boss of the room to come (Karmelita): the same fight goes
            // on. With the doors open the completed arena decides as it is
            var climb = scene == ClimbScene;
            var completed = !climb && fight.Arenas.Any(a => _fightSource.IsCompleted(scene, a));
            var bossToCome = completed && running && _fightSource.HasBoss(scene);
            if (bossToCome && !fight.BossAfterArena) {
                fight.BossAfterArena = true;
                TestEventLog.Log("boss_fight_after_arena", ("scene", scene));
            }

            var bossEnds = climb || !running || HeartRooms.Contains(scene) && !_fightSource.HasBoss(scene);
            var nobody = fight.Members.Values.All(m => !m.Alive);
            // The arena is over for who was left of the fight and no boss lives: nobody lost. So it is when its
            // doors open and none lives, also before anything else says that the boss is beaten
            var arenaOver = (nobody && fight.Members.Values.Any(m => m.ArenaEnded) ||
                             !running && !climb && fight.Arenas.Any(a => a != ServerFightTracker.OpenArenaKey)) &&
                            !_fightSource.HasBoss(scene);
            if (completed && !bossToCome || bossEnds && _fightSource.IsBossDefeated(scene) ||
                // The last one left or fell after the boss: the fight was won, not lost
                nobody && fight.Beaten || arenaOver) {
                fight.Phase = BossFightPhase.Won;
            } else if (nobody) {
                fight.Phase = BossFightPhase.Wiped;
            } else if (!running && !climb) {
                // Ended by a rule of its own (quiet, no boss seen) after the win: that is the win
                fight.Phase = fight.Beaten ? BossFightPhase.Won : BossFightPhase.Ended;
            }

            if (fight.Phase == BossFightPhase.Running) {
                if (changed || states.Count > 0) {
                    Broadcast(scene, fight);
                }

                return;
            }

            TestEventLog.Log("boss_fight_over", ("scene", scene), ("result", fight.Phase.ToString()));
            Broadcast(scene, fight);
            NoteOver(scene, fight);

            if (fight.Phase == BossFightPhase.Wiped) {
                Wipe(scene, fight, players, now);
            } else if (!running) {
                _fights.Remove(scene);
            }
        }
    }

    /// <summary>The boss of the climb or of a heart room can die with no arena to report it.</summary>
    private void CheckClimbWon(string scene) {
        if ((scene == ClimbScene || HeartRooms.Contains(scene)) && _fightSource.IsBossDefeated(scene)) {
            Evaluate(scene);
        }
    }

    /// <summary>
    /// Somebody who is far from the boss and does not fight keeps nobody watching: the fight is lost as after a wipe.
    /// </summary>
    private void CheckAlone(string scene) {
        lock (_lock) {
            if (Mode == BossDeathMode.Normal || !_fights.TryGetValue(scene, out var fight) ||
                fight.Phase != BossFightPhase.Running || fight.Beaten || fight.Members.Values.All(m => !m.Died) ||
                _fightSource.AloneSeconds(scene) is not { } alone) {
                return;
            }

            if (alone < AloneLimit) {
                if (fight.AloneCheck) return;

                fight.AloneCheck = true;
                Task.Delay(TimeSpan.FromSeconds(AloneLimit - alone + 0.2)).ContinueWith(_ => {
                    lock (_lock) {
                        fight.AloneCheck = false;
                    }

                    CheckAlone(scene);
                });
                return;
            }

            foreach (var member in fight.Members.Values) {
                member.Alive = false;
            }

            fight.Phase = BossFightPhase.Wiped;
            TestEventLog.Log("boss_fight_left_alone", ("scene", scene), ("seconds", alone));
            TestEventLog.Log("boss_fight_over", ("scene", scene), ("result", fight.Phase.ToString()));
            Broadcast(scene, fight);
            NoteOver(scene, fight);
            Wipe(scene, fight, _getPlayers().Where(p => p.CurrentScene == scene).ToList(), DateTime.UtcNow);
        }

        FlushResets();
    }

    /// <summary>Called inside the lock.</summary>
    private void Wipe(string scene, Fight fight, List<ServerPlayerData> players, DateTime now) {
        TestEventLog.Log(
            "boss_wipe",
            ("scene", scene), ("mode", Mode.ToString()), ("members", fight.Names.Values.ToList())
        );
        fight.WipedAt = now;
        // Only the dead leave by themselves; who walked out and stands outside would keep the room waiting
        fight.Leaving = [
            ..fight.Members.Where(p => p.Value.Died && !_isDead(p.Key) && players.Any(o => o.Id == p.Key))
                  .Select(p => p.Key)
        ];
        Task.Delay(TimeSpan.FromSeconds(ResetWaitSeconds + 0.5)).ContinueWith(_ => {
            CheckReset(scene);
            FlushResets();
        });
        CheckReset(scene);
    }

    /// <summary>
    /// After a wipe: once the members have left, an empty scene has reset by itself. Players who were no members and
    /// are still in it keep the arena alive, so the scene is reset and they load it again.
    /// </summary>
    private void CheckReset(string scene) {
        lock (_lock) {
            if (!_fights.TryGetValue(scene, out var fight) || fight.Leaving == null) {
                return;
            }

            if (fight.Leaving.Count > 0 && (DateTime.UtcNow - fight.WipedAt).TotalSeconds < ResetWaitSeconds) {
                return;
            }

            fight.Leaving = null;
            _fights.Remove(scene);

            // Somebody who was no member (any more) went on and won meanwhile: never take a victory back
            if (!_fightSource.HasBoss(scene) && (_fightSource.IsBossDefeated(scene) ||
                                                 fight.Arenas.Any(a => _fightSource.IsCompleted(scene, a)))) {
                TestEventLog.Log("boss_reset", ("scene", scene), ("kind", "skipped_defeated"));
                return;
            }

            // The dead watch: nothing of theirs has to load again
            var others = _getPlayers().Where(p => p.CurrentScene == scene && !_isDead(p.Id)).ToList();
            if (others.Count == 0) {
                TestEventLog.Log("boss_reset", ("scene", scene), ("kind", "natural"));
                return;
            }

            _resets.Add((scene, others));
        }
    }

    /// <summary>
    /// Carry out the due resets, unless this thread still holds the lock (then the outer caller does it).
    /// </summary>
    private void FlushResets() {
        if (Monitor.IsEntered(_lock)) {
            return;
        }

        List<(string Scene, List<ServerPlayerData> Players)> due;
        lock (_lock) {
            due = [.._resets];
            _resets.Clear();
        }

        foreach (var (scene, players) in due) {
            _resetEntities(scene);
            _fightSource.ResetScene(scene);
            foreach (var player in players) {
                uint sequence;
                lock (_lock) {
                    sequence = ++_sequence;
                }

                _netServer.GetUpdateManagerForClient(player.Id)?.AddBossDeathData(
                    new BossDeathData { Kind = BossDeathKind.Reload, Scene = scene, Sequence = sequence }
                );
            }

            TestEventLog.Log(
                "boss_reset", ("scene", scene), ("kind", "forced"), ("players", players.Select(p => p.Username).ToList())
            );
        }
    }

    private void NoteOver(string scene, Fight fight) =>
        FightOver?.Invoke(scene, fight.Phase == BossFightPhase.Won, fight.Members.Keys.ToList());

    private void Broadcast(string scene, Fight fight) {
        foreach (var player in _getPlayers()) {
            Send(player, scene, fight);
        }
    }

    private void Send(ServerPlayerData player, string scene, Fight fight) {
        _netServer.GetUpdateManagerForClient(player.Id)?.AddBossDeathData(
            new BossDeathData {
                Kind = BossDeathKind.Fight,
                Scene = scene,
                Phase = fight.Phase,
                Participant = fight.Members.TryGetValue(player.Id, out var member) && (member.Alive || member.Died),
                LockedOut = fight.Locked.Contains(player.Id),
                Alive = fight.Members
                             .Where(p => p.Value.Alive && p.Key != player.Id && !_fightSource.IsShutOut(scene, p.Key))
                             .Select(p => p.Key).ToList(),
                Spectators = _spectators.Where(id => id != player.Id).ToList(),
                Beaten = fight.Beaten,
                Down = fight.Downed.Contains(player.Id),
                Downed = fight.Downed.Where(id => id != player.Id).ToList(),
                Sequence = ++_sequence
            }
        );
    }
}
