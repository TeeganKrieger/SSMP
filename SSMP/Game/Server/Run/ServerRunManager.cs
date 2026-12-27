// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Server.Run;

/// <summary>Where a player is, as far as the server knows.</summary>
internal record RunPlace(string Scene, float X, float Y, string Area);

/// <summary>What the server knew of a player at the moment they left.</summary>
/// <param name="Fighting">In a boss fight that was still to be won.</param>
/// <param name="Beaten">The boss of the fight they lay in was beaten already.</param>
internal record RunLeaving(RunPlace? Place, bool Fighting = false, bool Beaten = false);

/// <summary>A connected player: the ID of their character if they hold one.</summary>
internal record RunPeer(ushort Id, string? Character, bool IsHost, bool IsAdmin, bool Ready);

/// <summary>What the run needs of the world that is played. All of it is called while the world is locked.</summary>
internal interface IRunWorld {
    WorldSave Save { get; }

    /// <summary>The rules the run goes by. In a Manhunt world those of its runners.</summary>
    WorldRules Rules { get; }

    /// <summary>Whether this character takes part in the run: in a Manhunt world only those of the runners.</summary>
    bool Takes(string character);

    IReadOnlyList<RunPeer> Peers { get; }
    RunPlace? Locate(ushort id);

    /// <summary>Whether a boss fight runs that this player, or the room they are in, is part of.</summary>
    bool IsFighting(ushort id);

    /// <summary>The world changed. With <paramref name="now"/> it is written right away, not after the usual delay.</summary>
    void Changed(bool now);

    void Send(ushort id, RunStatus status);

    /// <summary>
    /// Who sees cocoons and bodies without taking part, the hunters of a match, and the room each looks at; empty where
    /// there is nothing to be seen by them.
    /// </summary>
    IReadOnlyList<(ushort Id, string Scene)> Onlookers { get; }

    /// <summary>The character of this player died: the fights and the scene hosts have to hear of it.</summary>
    void Died(ushort id);

    /// <summary>A revived player is awake again.</summary>
    void Woke(ushort id);
}

/// <summary>
/// The Steel Soul run of the open world (docs/design/gamemodes-and-settings.md, section 4): who lives, the cocoons and
/// who carries them, revivals, and when the run is over. It only changes <see cref="IRunWorld.Save"/> and tells everybody
/// with a <see cref="RunStatus"/>. Not safe for several threads: the world manager locks around it.
/// </summary>
internal class ServerRunManager(IRunWorld world) {
    /// <summary>The most silk that one message puts into a cocoon.</summary>
    public const int MaxFill = 5;

    /// <summary>The least time between two states that only differ in the silk of a cocoon.</summary>
    private static readonly TimeSpan SilkInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>How far from a body its cocoon can be bound into it: what the server knows may be a little old.</summary>
    private const float BindReach = 15f;

    /// <summary>How long somebody who left in a boss fight has to come back.</summary>
    internal TimeSpan ReturnTime = TimeSpan.FromMinutes(5);

    /// <summary>How long the game of a player who did not get up has to say that they died.</summary>
    internal TimeSpan DeathGrace = TimeSpan.FromSeconds(10);

    /// <summary>The characters that lie down in a boss fight, with its scene.</summary>
    private readonly Dictionary<string, string> _down = new();

    /// <summary>Characters that lay down in a fight that is over and does not get them up: dead, not yet reported.</summary>
    private readonly Dictionary<string, DateTime> _doomed = new();

    /// <summary>When the characters that left in a boss fight count as dead.</summary>
    private readonly Dictionary<string, DateTime> _due = new();

    /// <summary>The last place of each character that a cocoon can lie at.</summary>
    private readonly Dictionary<string, RunPlace> _places = new();

    // Goes up across restarts too
    private long _number = DateTime.UtcNow.Ticks;
    private DateTime _sentAt;
    private bool _silkDue;

    /// <summary>The players whose character is not in the game: Bound, Fallen or not awake yet. Replaced as a whole.</summary>
    private volatile HashSet<ushort> _dead = [];

    private volatile HashSet<ushort> _carriers = [];

    private WorldSave Save => world.Save;
    private WorldRules Rules => world.Rules;

    /// <summary>The characters that take part.</summary>
    private IEnumerable<KeyValuePair<string, WorldCharacter>> Characters => Save.Characters.Where(c => world.Takes(c.Key));

    /// <summary>The cocoons by the character they belong to, each with the place of its body.</summary>
    private Dictionary<string, CocoonState> Cocoons {
        get {
            var cocoons = Save.Cocoons ?? new Dictionary<string, CocoonState>();
            // A world from before there were bodies: it lies where its cocoon is now, and stays there
            foreach (var cocoon in cocoons.Values) {
                if (cocoon.Body != null) continue;

                cocoon.Body = new BodyPlace { Scene = cocoon.Scene, X = cocoon.X, Y = cocoon.Y };
                world.Changed(false);
            }

            return cocoons;
        }
    }

    /// <summary>Safe to call from any thread, as <see cref="IsCarrying"/>.</summary>
    public bool IsDead(ushort id) => _dead.Contains(id);

    public bool IsCarrying(ushort id) => _carriers.Contains(id);

    public RunCharacter? Describe(string id) =>
        Save.Characters.TryGetValue(id, out var c)
            ? new RunCharacter {
                Id = id, Name = c.Name, Player = HolderOf(id)?.Id, Life = c.Life, Deaths = c.Deaths,
                Revivals = c.Revivals, LostMasks = c.LostMasks, Wake = c.Wake
            }
            : null;

    public RunStatus Status() => new() {
        Number = _number,
        Over = Save.Meta.RunOver,
        WaitingFor = WaitingFor().Select(id => Save.Characters[id].Name).ToList(),
        Characters = Characters.Select(c => Describe(c.Key)!).ToList(),
        Cocoons = Cocoons.OrderBy(c => c.Value.PickedUp).Select(c => new RunCocoon {
            Character = c.Key,
            Name = Save.Characters.TryGetValue(c.Key, out var inside) ? inside.Name : "",
            Scene = c.Value.Scene, X = c.Value.X, Y = c.Value.Y, Area = c.Value.Area,
            Silk = c.Value.Silk, Needed = c.Value.Needed,
            Carrier = c.Value.Carrier == null ? null : HolderOf(c.Value.Carrier)?.Id,
            BodyScene = c.Value.Body!.Scene, BodyX = c.Value.Body.X, BodyY = c.Value.Body.Y
        }).ToList()
    };

    public void OnAction(ushort id, RunAction action) {
        var peer = world.Peers.FirstOrDefault(p => p.Id == id);
        if (peer?.Character == null || !Save.Characters.TryGetValue(peer.Character, out var character)) return;
        if (Save.Meta.RunOver) return;

        var self = peer.Character;
        var refusal = action.Kind switch {
            RunActionKind.Died => OnDied(peer, self, character, action),
            RunActionKind.PickUp => OnPickUp(peer, self, character, action),
            RunActionKind.PutDown => OnPutDown(peer, self, action),
            RunActionKind.Fill => OnFill(self, action),
            RunActionKind.Hit => OnHit(self),
            RunActionKind.Rest => OnRest(peer, self, action),
            RunActionKind.Bind => OnBind(peer, self, character, action),
            RunActionKind.Woke => OnWoke(id, character),
            RunActionKind.GiveUp => OnGiveUp(self, character),
            RunActionKind.EndRun => OnEndRun(peer),
            _ => "unknown"
        };
        // Hits and silk are too many for a line each
        if (refusal == null && action.Kind is RunActionKind.Fill or RunActionKind.Hit) return;

        TestEventLog.Log(
            "run_action", ("player", id), ("character", self), ("kind", action.Kind.ToString()), ("refused", refusal)
        );
    }

    private string? OnDied(RunPeer peer, string self, WorldCharacter character, RunAction action) {
        if (character.Life != LifeState.Alive || character.Wake != null) return "not_alive";

        // Never refused for the scene: the game of the player counts them as dead already
        var place = !string.IsNullOrEmpty(action.Scene)
            ? new RunPlace(action.Scene!, action.X, action.Y, action.Area ?? "")
            : world.Locate(peer.Id);
        Kill(self, place);
        return null;
    }

    private string? OnPickUp(RunPeer peer, string self, WorldCharacter character, RunAction action) {
        if (!CanAct(self, character)) return "not_alive";
        if (action.Character == null || !Cocoons.TryGetValue(action.Character, out var cocoon)) return "no_cocoon";
        if (cocoon.Carrier != null) return "carried";
        if (Carried(self).Count >= Rules.CocoonsCarried) return "hands_full";
        if (world.Locate(peer.Id)?.Scene != cocoon.Scene) return "other_scene";

        cocoon.Carrier = cocoon.TakenBy = self;
        cocoon.PickedUp = ++_pickUps;
        Publish(true);
        return null;
    }

    private string? OnPutDown(RunPeer peer, string self, RunAction action) {
        if (!Rules.CanDropCocoon) return "not_allowed";
        // The one taken last
        if (Carried(self).LastOrDefault() is not { } cocoon) return "carries_nothing";
        if (string.IsNullOrEmpty(action.Scene) || world.Locate(peer.Id)?.Scene != action.Scene) return "other_scene";

        if (!IsMemory(action.Scene!)) {
            cocoon.Scene = action.Scene!;
            cocoon.X = action.X;
            cocoon.Y = action.Y;
        }

        cocoon.Carrier = cocoon.TakenBy = null;
        // Otherwise it would be put down to heal, and taken again
        if (!cocoon.IsFull) cocoon.Silk -= cocoon.Silk * Rules.SilkLostByDrop / 100;
        TestEventLog.Log("run_put_down", ("character", self), ("silk", cocoon.Silk));
        Publish(true);
        return null;
    }

    private string? OnFill(string self, RunAction action) {
        var carried = Carried(self);
        if (carried.Count == 0) return "carries_nothing";

        var amount = System.Math.Max(0, System.Math.Min(action.Amount, MaxFill));
        if (amount == 0) return "nothing";

        // One after the other, in the order they were taken; what is too much for one goes into the next
        var filled = false;
        var open = false;
        foreach (var cocoon in carried.Where(c => !c.IsFull)) {
            open = true;
            if (Rules.SilkOnlyInArea && action.Area != cocoon.Area) continue;

            var part = System.Math.Min(amount, cocoon.Needed - cocoon.Silk);
            cocoon.Silk += part;
            amount -= part;
            filled |= cocoon.IsFull;
            if (amount == 0) break;
        }

        if (!open) return "full";
        if (amount == System.Math.Max(0, System.Math.Min(action.Amount, MaxFill))) return "other_area";

        SilkChanged(filled);
        return null;
    }

    private string? OnHit(string self) {
        var carried = Carried(self);
        if (carried.Count == 0) return "carries_nothing";
        // The one that is being filled. A full one is safe
        if (Rules.SilkSpilledPerHit == 0 || carried.LastOrDefault(c => !c.IsFull && c.Silk > 0) is not { } cocoon) {
            return "nothing";
        }

        cocoon.Silk = System.Math.Max(0, cocoon.Silk - Rules.SilkSpilledPerHit);
        SilkChanged(false);
        return null;
    }

    private string? OnRest(RunPeer peer, string self, RunAction action) {
        var carried = Carried(self);
        if (carried.Count == 0) return "carries_nothing";
        if (action.Wake is not { Scene.Length: > 0 } bench || world.Locate(peer.Id)?.Scene != bench.Scene) {
            return "other_scene";
        }

        var spilled = false;
        foreach (var cocoon in carried.Where(c => !c.IsFull)) {
            var silk = cocoon.Silk * (100 - Rules.SilkSpilledByRest) / 100;
            spilled |= silk != cocoon.Silk;
            cocoon.Silk = silk;
        }

        // Without that rule a full one goes back to its body
        var full = Cocoons.Where(c => Rules.BenchRevives && c.Value.Carrier == self && c.Value.IsFull)
                          .Select(c => c.Key).ToList();
        foreach (var revived in full) Revive(revived, self, bench);

        if (full.Count > 0) Publish(true);
        else if (spilled) SilkChanged(true);
        return null;
    }

    private string? OnBind(RunPeer peer, string self, WorldCharacter character, RunAction action) {
        if (!CanAct(self, character)) return "not_alive";
        if (action.Character == null || !Cocoons.TryGetValue(action.Character, out var cocoon)) return "no_cocoon";
        if (cocoon.Carrier != self) return "not_carried";
        if (!cocoon.IsFull) return "not_full";

        var body = cocoon.Body!;
        var place = world.Locate(peer.Id);
        if (body.Scene.Length == 0 || action.Scene != body.Scene || place?.Scene != body.Scene) return "other_scene";
        // A body without a known place in its room lies at the respawn point, which only the games know
        if (body.X != 0 || body.Y != 0) {
            var (x, y) = (place.X - body.X, place.Y - body.Y);
            if (x * x + y * y > BindReach * BindReach) return "too_far";
        }

        if (world.IsFighting(peer.Id)) return "boss_fight";

        Revive(action.Character, self, new WakePlace { Scene = body.Scene, X = body.X, Y = body.Y });
        Publish(true);
        return null;
    }

    private void Revive(string revived, string self, WakePlace at) {
        RemoveCocoon(revived);
        if (!Save.Characters.TryGetValue(revived, out var character)) return;

        character.Life = LifeState.Alive;
        character.Revivals++;
        // May be more than can be taken: the game of the player keeps the least masks
        character.LostMasks += Rules.MasksLost;
        character.Wake = at;
        TestEventLog.Log("run_revived", ("character", revived), ("by", self), ("revivals", character.Revivals));
    }

    private string? OnWoke(ushort id, WorldCharacter character) {
        if (character.Wake == null) return "not_revived";

        character.Wake = null;
        Publish(true);
        world.Woke(id);
        return null;
    }

    private string? OnGiveUp(string self, WorldCharacter character) {
        if (character.Life != LifeState.Bound) return "not_bound";

        character.Life = LifeState.Fallen;
        RemoveCocoon(self);
        CheckEnd();
        Publish(true);
        return null;
    }

    private string? OnEndRun(RunPeer peer) {
        // A server without a player as host is run by its admins
        if (!peer.IsHost && !(peer.IsAdmin && world.Peers.All(p => !p.IsHost))) return "not_allowed";
        if (WaitingFor().Count == 0) return "not_waiting";

        End("host");
        Publish(true);
        return null;
    }

    /// <summary>A player picked a character, or gave it back before picking again.</summary>
    public void OnPicked(string id) {
        // Back in time
        _due.Remove(id);
        if (Save.Characters.TryGetValue(id, out var character)) {
            // The server crashed while they lay there, and they are back before the next tick
            if (character.LeftFight is { Down: true } left && !_down.ContainsKey(id)) KillWhoLay(id, left);
            character.LeftFight = null;
            if (character.Life == LifeState.Alive) {
                foreach (var cocoon in Cocoons.Values.Where(c => c.Carrier == null && c.TakenBy == id)) {
                    cocoon.Carrier = id;
                    cocoon.PickedUp = ++_pickUps;
                }
            }
        }

        Publish(true);
    }

    /// <summary>A player leaves. Called while they still hold their character.</summary>
    public void OnLeaving(ushort id, RunLeaving leaving) {
        var self = world.Peers.FirstOrDefault(p => p.Id == id)?.Character;
        if (self == null || !Save.Characters.TryGetValue(self, out var character)) return;

        NotePlace(self, leaving.Place);
        foreach (var cocoon in Carried(self)) {
            MoveTo(cocoon, self);
            cocoon.Carrier = null;
        }

        var spared = leaving.Beaten && Rules.GetUpAfterBoss;
        var down = _down.Remove(self) && !spared;
        if (spared) NoteDown(self, null);
        if (_doomed.ContainsKey(self) || down) {
            // Quitting while down is a death
            Kill(self, leaving.Place, false);
        } else if (leaving.Fighting && character.Life == LifeState.Alive && character.Wake == null &&
                   !Save.Meta.RunOver) {
            var place = PlaceFor(self, leaving.Place);
            character.LeftFight = new LeftFight {
                Scene = place.Scene, X = place.X, Y = place.Y, Area = place.Area,
                Seconds = (int) System.Math.Ceiling(ReturnTime.TotalSeconds)
            };
            _due[self] = DateTime.UtcNow + ReturnTime;
            TestEventLog.Log("run_left_fight", ("character", self), ("seconds", character.LeftFight.Seconds));
        }
    }

    /// <summary>The player is gone: their character counts as away.</summary>
    public void OnLeft() {
        CheckEnd();
        Publish(true);
    }

    /// <summary>The player lies down in a boss fight.</summary>
    public void OnDown(ushort id, string scene) {
        if (HeldBy(id) is not { } self || Save.Characters[self].Life != LifeState.Alive) return;

        _down[self] = scene;
        NoteDown(self, PlaceFor(self, world.Locate(id)));
    }

    /// <summary>
    /// Write down that somebody lies there, or no longer does (null), for a server that ends without a word: a crash of
    /// the host must not get them up.
    /// </summary>
    private void NoteDown(string self, RunPlace? place) {
        if (!Save.Characters.TryGetValue(self, out var character)) return;
        if (place == null && character.LeftFight is not { Down: true }) return;

        character.LeftFight = place == null ? null : new LeftFight {
            Scene = place.Scene, X = place.X, Y = place.Y, Area = place.Area, Down = true
        };
        world.Changed(true);
    }

    private void KillWhoLay(string id, LeftFight left) =>
        Kill(id, left.Scene.Length == 0 ? null : new RunPlace(left.Scene, left.X, left.Y, left.Area), false);

    public void OnUp(ushort id) {
        if (HeldBy(id) is not { } self) return;

        _down.Remove(self);
        // Who did not get up in time to be spared is about to be counted as dead
        if (!_doomed.ContainsKey(self)) NoteDown(self, null);
    }

    /// <summary>A boss was beaten with these players there.</summary>
    public void OnBossWin(IEnumerable<ushort> players) {
        var changed = false;
        foreach (var id in players) {
            if (HeldBy(id) is not { } self || Save.Characters[self] is not { Life: LifeState.Alive, Counts: false } c) {
                continue;
            }

            c.Counts = true;
            changed = true;
        }

        if (!changed) return;

        world.Changed(true);
        Publish(true);
    }

    /// <summary>A boss fight is over. Whoever lies there and does not get up has died.</summary>
    public void OnFightOver(string scene, bool won, IReadOnlyCollection<ushort> members) {
        if (won) OnBossWin(members);

        var lying = _down.Where(d => d.Value == scene).Select(d => d.Key).ToList();
        foreach (var self in lying) {
            _down.Remove(self);
            if (won && Rules.GetUpAfterBoss) {
                NoteDown(self, null);
                continue;
            }

            _doomed[self] = DateTime.UtcNow + DeathGrace;
        }

        if (lying.Count == 0 || won && Rules.GetUpAfterBoss) return;

        CheckEnd();
        Publish(true);
    }

    /// <summary>A player changed rooms.</summary>
    public void OnMoved(ushort id) {
        if (HeldBy(id) is not { } self) return;

        NotePlace(self, world.Locate(id));
        var moved = false;
        foreach (var cocoon in Carried(self)) {
            var before = cocoon.Scene;
            MoveTo(cocoon, self);
            moved |= cocoon.Scene != before;
        }

        if (moved) Publish(false);
    }

    /// <summary>The server stops: who lies down dies.</summary>
    public void OnStopping(IReadOnlyDictionary<ushort, RunLeaving> players) {
        foreach (var (id, leaving) in players) {
            if (HeldBy(id) is not { } self) continue;

            NotePlace(self, leaving.Place);
            var spared = leaving.Beaten && Rules.GetUpAfterBoss;
            var down = _down.Remove(self) && !spared;
            if (spared) NoteDown(self, null);
            if (down || _doomed.ContainsKey(self)) Kill(self, leaving.Place, false);
        }
    }

    /// <summary>A character leaves the run for good: a runner who became a hunter.</summary>
    public void Retire(string id) {
        if (!Save.Characters.TryGetValue(id, out var character)) return;

        character.Life = LifeState.Fallen;
        character.Wake = null;
        character.LeftFight = null;
        RemoveCocoon(id);
        _down.Remove(id);
        _doomed.Remove(id);
        _due.Remove(id);
        foreach (var cocoon in Cocoons.Values.Where(c => c.Carrier == id || c.TakenBy == id)) cocoon.Carrier = cocoon.TakenBy = null;
    }

    /// <summary>Who lives now, and tell everybody.</summary>
    public void SendAll() {
        Refresh();
        Send();
    }

    /// <summary>A character was deleted.</summary>
    public void OnDeleted(string id) {
        RemoveCocoon(id);
        _down.Remove(id);
        _doomed.Remove(id);
        _due.Remove(id);
        foreach (var cocoon in Cocoons.Values.Where(c => c.Carrier == id || c.TakenBy == id)) cocoon.Carrier = cocoon.TakenBy = null;
        CheckEnd();
        Publish(false);
    }

    /// <summary>Take what only time and the positions change into the world, before it is written.</summary>
    public void BeforeSave() {
        foreach (var cocoon in Cocoons.Values) {
            if (cocoon.Carrier != null) MoveTo(cocoon, cocoon.Carrier);
        }

        foreach (var (id, due) in _due) {
            if (Save.Characters.TryGetValue(id, out var c) && c.LeftFight != null) {
                c.LeftFight.Seconds = System.Math.Max(0, (int) System.Math.Ceiling((due - DateTime.UtcNow).TotalSeconds));
            }
        }
    }

    public void Tick() {
        var now = DateTime.UtcNow;
        // Also those from before the server was restarted: the time runs while the world is played
        foreach (var (id, c) in Save.Characters) {
            if (c.LeftFight == null || _due.ContainsKey(id)) continue;
            // Lies there now, and somebody looks after that
            if (c.LeftFight.Down && (_down.ContainsKey(id) || _doomed.ContainsKey(id))) continue;

            _due[id] = now.AddSeconds(c.LeftFight.Seconds);
        }

        foreach (var id in _due.Where(d => d.Value <= now).Select(d => d.Key).ToList()) {
            _due.Remove(id);
            if (!Save.Characters.TryGetValue(id, out var c) || c.LeftFight is not { } left) continue;

            c.LeftFight = null;
            if (HolderOf(id) == null) Kill(id, new RunPlace(left.Scene, left.X, left.Y, left.Area));
        }

        foreach (var id in _doomed.Where(d => d.Value <= now).Select(d => d.Key).ToList()) {
            var holder = HolderOf(id);
            Kill(id, holder == null ? null : world.Locate(holder.Id));
        }

        if (_silkDue && now - _sentAt >= SilkInterval) Send();
    }

    /// <summary>Who is dead and who carries, as the players are now.</summary>
    public void Refresh() {
        var dead = new HashSet<ushort>();
        var carriers = new HashSet<ushort>();
        foreach (var peer in world.Peers) {
            if (peer.Character == null || !Save.Characters.TryGetValue(peer.Character, out var c)) continue;

            if (c.Life != LifeState.Alive || c.Wake != null || _doomed.ContainsKey(peer.Character)) dead.Add(peer.Id);
            if (Carried(peer.Character).Count > 0) carriers.Add(peer.Id);
        }

        _dead = dead;
        _carriers = carriers;
    }

    /// <param name="id">The character.</param>
    /// <param name="at">Where they died, null if unknown.</param>
    /// <param name="tell">Whether the fights and the rooms still have to hear of it: not for who leaves.</param>
    private void Kill(string id, RunPlace? at, bool tell = true) {
        var holder = tell ? HolderOf(id) : null;
        _doomed.Remove(id);
        _down.Remove(id);
        _due.Remove(id);
        if (Save.Meta.RunOver || !Save.Characters.TryGetValue(id, out var character) ||
            character.Life != LifeState.Alive) return;

        var place = PlaceFor(id, at);
        foreach (var carried in Carried(id)) {
            carried.Scene = place.Scene;
            carried.X = place.X;
            carried.Y = place.Y;
            carried.Silk /= 2;
            carried.Carrier = null;
        }

        foreach (var taken in Cocoons.Values.Where(c => c.TakenBy == id)) taken.TakenBy = null;

        character.Deaths++;
        character.Wake = null;
        character.LeftFight = null;
        if (Rules.CanBeRevived(character.Revivals)) {
            character.Life = LifeState.Bound;
            (Save.Cocoons ??= new Dictionary<string, CocoonState>())[id] = new CocoonState {
                Scene = place.Scene, X = place.X, Y = place.Y, Area = place.Area,
                Body = new BodyPlace { Scene = place.Scene, X = place.X, Y = place.Y },
                Needed = Rules.SilkNeeded(character.Deaths)
            };
        } else {
            character.Life = LifeState.Fallen;
            RemoveCocoon(id);
        }

        TestEventLog.Log(
            "run_death", ("character", id), ("life", character.Life.ToString()), ("deaths", character.Deaths),
            ("scene", place.Scene)
        );
        CheckEnd();
        Publish(true);
        if (holder != null) world.Died(holder.Id);
    }

    /// <summary>The characters of players who are away that keep the run going while everybody online is dead.</summary>
    private List<string> WaitingFor() {
        if (Save.Meta.RunOver || world.Peers.All(p => p.Character == null) || AnyAliveOnline()) return [];

        return AwayKeeping();
    }

    private bool AnyAliveOnline() => world.Peers.Any(
        p => p.Character != null && Save.Characters.TryGetValue(p.Character, out var c) && c.Life == LifeState.Alive &&
             !_doomed.ContainsKey(p.Character)
    );

    private List<string> AwayKeeping() {
        // Somebody who never beat a boss here could be parked to keep a run going
        var anyCounts = Characters.Any(c => c.Value.Counts);
        return Characters.Where(
            c => c.Value.Life == LifeState.Alive && !_doomed.ContainsKey(c.Key) && HolderOf(c.Key) == null &&
                 (!anyCounts || c.Value.Counts)
        ).Select(c => c.Key).ToList();
    }

    private void CheckEnd() {
        if (Save.Meta.RunOver || AnyAliveOnline() || AwayKeeping().Count > 0) return;
        // Nobody has died: there is no run that could be over
        if (_doomed.Count == 0 && Characters.All(c => c.Value.Life == LifeState.Alive)) return;

        End("nobody_alive");
    }

    private void End(string reason) {
        Save.Meta.RunOver = true;
        foreach (var (_, character) in Characters.ToList()) {
            character.Life = LifeState.Fallen;
            character.Wake = null;
            character.LeftFight = null;
        }

        Save.Cocoons = null;
        _down.Clear();
        _doomed.Clear();
        _due.Clear();
        TestEventLog.Log("run_over", ("reason", reason));
        world.Changed(true);
    }

    private bool CanAct(string self, WorldCharacter character) =>
        character.Life == LifeState.Alive && character.Wake == null && !_down.ContainsKey(self) &&
        !_doomed.ContainsKey(self);

    private RunPeer? HolderOf(string character) => world.Peers.FirstOrDefault(p => p.Character == character);

    private string? HeldBy(ushort id) {
        var self = world.Peers.FirstOrDefault(p => p.Id == id)?.Character;
        return self != null && Save.Characters.ContainsKey(self) ? self : null;
    }

    /// <summary>What somebody carries, in the order they took it.</summary>
    private List<CocoonState> Carried(string carrier) =>
        Cocoons.Values.Where(c => c.Carrier == carrier).OrderBy(c => c.PickedUp).ToList();

    private long _pickUps;

    private void RemoveCocoon(string id) {
        Save.Cocoons?.Remove(id);
        if (Save.Cocoons?.Count == 0) Save.Cocoons = null;
    }

    /// <summary>A memory cannot be walked into again: nothing is left there.</summary>
    private static bool IsMemory(string scene) => scene.StartsWith("Memory_", StringComparison.OrdinalIgnoreCase);

    private void NotePlace(string id, RunPlace? place) {
        if (place is { Scene.Length: > 0 } && !IsMemory(place.Scene)) _places[id] = place;
    }

    /// <summary>Where a cocoon of this character can lie: the place given, the last one known, or their bench.</summary>
    private RunPlace PlaceFor(string id, RunPlace? at) {
        NotePlace(id, at);
        if (at is { Scene.Length: > 0 } && !IsMemory(at.Scene)) return at;
        if (_places.TryGetValue(id, out var last)) return last;

        var bench = (string?) PlayerDataOf(Save.Characters[id])?["respawnScene"];
        return new RunPlace(bench ?? "", 0, 0, at?.Area ?? "");
    }

    /// <summary>A carried cocoon goes where its carrier was last.</summary>
    private void MoveTo(CocoonState cocoon, string carrier) {
        if (HolderOf(carrier) is { } holder) NotePlace(carrier, world.Locate(holder.Id));
        if (!_places.TryGetValue(carrier, out var place)) return;

        cocoon.Scene = place.Scene;
        cocoon.X = place.X;
        cocoon.Y = place.Y;
    }

    private static JObject? PlayerDataOf(WorldCharacter character) {
        if (character.Save == null) return null;

        try {
            return JObject.Parse(character.Save.ToString())["playerData"] as JObject;
        } catch (JsonException) {
            return null;
        }
    }

    private void SilkChanged(bool atOnce) {
        world.Changed(false);
        if (atOnce || DateTime.UtcNow - _sentAt >= SilkInterval) {
            Refresh();
            Send();
        } else {
            _silkDue = true;
        }
    }

    /// <summary>Something changed: write it, and tell everybody.</summary>
    private void Publish(bool now) {
        Refresh();
        world.Changed(now);
        Send();
    }

    private void Send() {
        _silkDue = false;
        _sentAt = DateTime.UtcNow;
        _number++;
        var status = Status();
        foreach (var peer in world.Peers.Where(p => p.Ready)) world.Send(peer.Id, status);
        Look();
    }

    #region Onlookers

    /// <summary>What each onlooker was told last, and whom they have seen something of in that room.</summary>
    private readonly Dictionary<ushort, (string Scene, HashSet<string> Seen, string Told)> _looks = new();

    /// <summary>Tell an onlooker again, also if nothing has changed.</summary>
    public void ForgetLook(ushort id) => _looks.Remove(id);

    /// <summary>
    /// Tell every onlooker whose view of their room has changed. Nothing of another room is in it: a changed game could
    /// read a place out of it.
    /// </summary>
    public void Look() {
        var onlookers = world.Onlookers;
        foreach (var gone in _looks.Keys.Where(id => onlookers.All(o => o.Id != id)).ToList()) _looks.Remove(gone);
        if (onlookers.Count == 0) return;

        var all = Status();
        foreach (var (id, scene) in onlookers) {
            var known = _looks.TryGetValue(id, out var before);
            var seen = known && before.Scene == scene ? before.Seen : [];
            var cocoons = scene.Length == 0
                ? []
                : all.Cocoons.Select(c => Sight(c, scene)).Where(c => c != null).Select(c => c!).ToList();
            seen.UnionWith(cocoons.Select(c => c.Character));
            var view = new RunStatus {
                Onlooking = true, Scene = scene, Cocoons = cocoons,
                // Also whose cocoon is gone, to see whether they got up
                Characters = all.Characters.Where(c => seen.Contains(c.Id)).Select(c => new RunCharacter {
                    Id = c.Id, Player = c.Player, Life = c.Life, Wake = c.Wake == null ? null : new WakePlace()
                }).ToList()
            };
            var told = JsonConvert.SerializeObject(view);
            if (known && before.Told == told) continue;

            _looks[id] = (scene, seen, told);
            view.Number = ++_number;
            world.Send(id, view);
        }
    }

    /// <summary>The part of a cocoon that is in this room: itself, its body or whoever carries it.</summary>
    private RunCocoon? Sight(RunCocoon cocoon, string scene) {
        var lies = cocoon.Carrier == null && cocoon.Scene == scene;
        var body = cocoon.BodyScene == scene;
        var carried = cocoon.Carrier is { } carrier && world.Locate(carrier)?.Scene == scene;
        if (!lies && !body && !carried) return null;

        return new RunCocoon {
            Character = cocoon.Character,
            Scene = lies ? scene : "", X = lies ? cocoon.X : 0, Y = lies ? cocoon.Y : 0,
            Silk = carried ? cocoon.Silk : 0, Needed = cocoon.Needed, Carrier = carried ? cocoon.Carrier : null,
            BodyScene = body ? scene : "", BodyX = body ? cocoon.BodyX : 0, BodyY = body ? cocoon.BodyY : 0
        };
    }

    #endregion
}
