// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Hunt;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Scene host, while an arena runs with a living player inside: its bosses and wave enemies are after players inside
/// only, and their bodies stay between its side doors. This goes by the fight, not by this player's own doors, which
/// stay open while this player stands outside (in the plain game nobody can, and no enemy can leave).
/// "Inside" is what the membership of the arena uses; an arena whose area is unknown is left as it is.
/// </summary>
internal partial class ArenaSync {
    /// <summary>The largest step in one frame that is movement, not a teleport, which the doors do not stop.</summary>
    private const float WallMaxStep = 5f;

    /// <summary>The widest half body that is kept clear of a door.</summary>
    private const float WallMaxExtent = 3f;

    /// <summary>A candidate has to be this much closer (squared) before the stand-in target changes.</summary>
    private const float StandInSwitchFactor = 0.7f;

    /// <summary>The terrain layer, which a closed door is solid on.</summary>
    private const int DoorLayer = 8;

    /// <summary>The inner face of a side door and the direction out of the arena through it.</summary>
    private readonly record struct SideDoor(Rect Gate, float Face, float Out);

    private sealed class Fighter {
        public Transform Transform = null!;
        public Rigidbody2D? Body;
        public Collider2D? Collider;
    }

    private sealed class TargetFight {
        public Rect Inside;
        public Rect? Trigger;
        public readonly List<Fighter> Fighters = [];
        public readonly List<SideDoor> Doors = [];

        /// <summary>The living players inside.</summary>
        public readonly List<GameObject> Living = [];

        /// <summary>Somebody is outside, so there is something to keep the enemies from.</summary>
        public bool Outsiders;

        public bool Contains(Vector2 position) => ArenaDoorPolicy.IsInside(Inside, Trigger, position);
    }

    private readonly List<TargetFight> _targetFights = [];
    private readonly Dictionary<int, float> _fighterX = new();
    /// <summary>
    /// Per running fight, the living enemies that are there and whether they appeared between its doors while it ran.
    /// Built anew each time, so a fight that ends is forgotten and so is an enemy that goes back to its pool.
    /// </summary>
    private Dictionary<object, Dictionary<int, (bool? Belongs, Transform? Parent)>> _helpers = new();
    private Dictionary<object, Dictionary<int, (bool? Belongs, Transform? Parent)>> _lastHelpers = new();

    /// <summary>The key of <see cref="_helpers"/> for a fight of gates that only FSMs drive.</summary>
    private static readonly object GateFightKey = new();
    private readonly Dictionary<int, GameObject> _standIns = new();

    /// <summary>Whether the local player is down (alive for the game, out of the fight for the others).</summary>
    public Func<bool>? LocalDown;

    /// <summary>Whether enemies of some arena are kept from a player outside right now.</summary>
    public static bool AnyShutOut =>
        _current is { } sync && sync._targetFights.Exists(f => f.Outsiders) || HuntFights.AnyUnaimed;

    /// <summary>Whether this enemy belongs to an arena that has a player outside to be kept from.</summary>
    public static bool Restricts(GameObject enemy) =>
        _current?.FightOf(enemy) != null || HuntFights.AnyUnaimed && HuntFights.IgnoresHunters(enemy);

    /// <summary>Whether this player is no target of this enemy, as the arena's fight goes on without them.</summary>
    public static bool ShutsOut(GameObject enemy, GameObject player) =>
        HuntFights.Unaimed(enemy, player) ||
        _current?.FightOf(enemy) is { } fight && !fight.Contains(player.transform.position);

    /// <summary>
    /// The target of an enemy: the approved one if it may be, else (with <paramref name="standIn"/>) a player inside.
    /// </summary>
    public static GameObject? TargetInArena(GameObject enemy, GameObject? approved, bool standIn) {
        if (_current is not { } sync || sync.FightOf(enemy) is not { } fight) {
            return Hunted(enemy, approved, standIn);
        }

        if (approved != null && fight.Contains(approved.transform.position) &&
            !HuntFights.Unaimed(enemy, approved) &&
            !PlayerTargetRegistry.IsPlayerDead(approved)) {
            return approved;
        }

        return standIn ? sync.StandIn(fight, enemy) : null;
    }

    /// <summary>
    /// Manhunt, outside of arenas: an enemy that leaves hunters alone and would be after one (with no target that is
    /// the own hero) gets the nearest runner.
    /// </summary>
    private static GameObject? Hunted(GameObject enemy, GameObject? approved, bool standIn) {
        if (!HuntFights.InMatch) return approved;

        var hero = HeroController.SilentInstance;
        var aimed = approved != null ? approved : hero != null ? hero.gameObject : null;
        if (aimed == null || !HuntFights.Unaimed(enemy, aimed) ||
            enemy.GetComponentInParent<HealthManager>(true) == null) return approved;
        if (!standIn) return null;

        GameObject? nearest = null;
        var best = float.PositiveInfinity;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player == null || !player.activeInHierarchy || PlayerTargetRegistry.IsPlayerDead(player) ||
                HuntFights.IsHunterObject(player)) continue;

            var distance = ((Vector2) player.transform.position - (Vector2) enemy.transform.position).sqrMagnitude;
            if (distance >= best) continue;

            best = distance;
            nearest = player;
        }

        return nearest;
    }

    private TargetFight? FightOf(GameObject enemy) {
        if (_targetFights.Count == 0) return null;

        var transform = enemy.transform;
        foreach (var fight in _targetFights) {
            if (!fight.Outsiders) continue;

            foreach (var fighter in fight.Fighters) {
                if (fighter.Transform != null && transform.IsChildOf(fighter.Transform)) return fight;
            }
        }

        return null;
    }

    private GameObject? StandIn(TargetFight fight, GameObject enemy) {
        var id = enemy.GetInstanceID();
        var position = (Vector2) enemy.transform.position;

        _standIns.TryGetValue(id, out var current);
        if (current != null && (!current.activeInHierarchy || !fight.Living.Contains(current))) current = null;

        var best = current != null
            ? ((Vector2) current.transform.position - position).sqrMagnitude * StandInSwitchFactor
            : float.PositiveInfinity;
        var target = current;
        foreach (var player in fight.Living) {
            if (player == null || player == current || HuntFights.Unaimed(enemy, player)) continue;

            var distance = ((Vector2) player.transform.position - position).sqrMagnitude;
            if (distance >= best) continue;

            best = distance;
            target = player;
        }

        if (target != null && target != current) {
            _standIns[id] = target;
            PlayerTargetRegistry.TryGetRemotePlayerInfo(target, out var playerId, out var name);
            TestEventLog.Log(
                "arena_target_restricted", ("scene", CurrentScene), ("object", enemy.name),
                ("targetPlayerId", string.IsNullOrEmpty(name) ? null : playerId),
                ("targetPlayer", string.IsNullOrEmpty(name) ? "local" : name)
            );
        }

        return target;
    }

    private void ClearTargetFights() {
        _targetFights.Clear();
        _fighterX.Clear();
        _helpers.Clear();
        _lastHelpers.Clear();
        _standIns.Clear();
    }

    /// <summary>Collect the running fights, their enemies and who is inside them.</summary>
    private void RefreshTargetFights() {
        _targetFights.Clear();
        (_helpers, _lastHelpers) = (_lastHelpers, _helpers);
        _helpers.Clear();
        var scene = CurrentScene;
        // A memory and a duel have their own rules
        if (!IsHost || _muted || Teleport.ClientTeleportManager.IsMemoryScene(scene) ||
            Room.DuelLossSync.Running.TryGetValue(scene, out var duel) && duel()) {
            return;
        }

        var battle = false;
        foreach (var arena in _arenas.Values) {
            if (arena.Scene == null || arena.Phase is not (ArenaPhase.Locked or ArenaPhase.Started)) continue;

            battle = true;
            if (arena.Gates.Count == 0 || arena.Inside is not { } inside) continue;

            var fight = new TargetFight { Inside = inside, Trigger = arena.Trigger };
            foreach (var wave in arena.Scene.waves) {
                if (wave == null || !wave.gameObject.activeInHierarchy) continue;

                foreach (var health in wave.GetComponentsInChildren<HealthManager>()) {
                    if (health.hp > 0 && !health.isDead) AddFighter(fight, health.transform);
                }
            }

            AddBosses(fight);
            AddHelpers(fight, arena);
            foreach (var gate in arena.Gates) AddSideDoor(fight, gate);
            AddFight(fight);
        }

        // Doors that only FSMs drive: the boss is the fight
        if (battle || _gateMember == ArenaMemberState.None || MemberArea() is not { } area) return;

        var gateFight = new TargetFight { Inside = area };
        foreach (var gate in _gates.Values) {
            if (gate.Fsm == null || gate.Footprint is not { } footprint) continue;

            var closed = _received.TryGetValue((ArenaDataKind.Gate, gate.Key), out var data)
                ? data.State == (byte) ArenaGateState.Closed
                : gate.WasClosed;
            if (closed) AddSideDoor(gateFight, footprint);
        }

        if (gateFight.Doors.Count == 0) return;

        AddBosses(gateFight);
        AddHelpers(gateFight, GateFightKey);
        AddFight(gateFight);
    }

    private void AddBosses(TargetFight fight) {
        foreach (var entity in _entityManager.ActiveEntities) {
            if (BossRegistry.IsLivingActiveBoss(entity, true)) AddFighter(fight, entity.Object.Host.transform);
        }
    }

    /// <summary>
    /// What a boss or a wave brings along need not be a child of either (Broodmother's flies are roots). An enemy that
    /// appears while the fight runs belongs to it from the first time it is between the doors, also on its way out;
    /// where it is first seen does not decide. Not one that was there when the fight started, unless it waited as a
    /// spawner's stock: parked outside the room, or in a folder that it is only then taken out of.
    /// </summary>
    private void AddHelpers(TargetFight fight, object key) {
        var running = _lastHelpers.TryGetValue(key, out var last);
        var now = _helpers[key] = new Dictionary<int, (bool? Belongs, Transform? Parent)>();

        foreach (var entity in _entityManager.ActiveEntities) {
            var enemy = entity.Object.Host;
            if (enemy == null || !enemy.activeInHierarchy) continue;

            var health = enemy.GetComponent<HealthManager>();
            if (health == null || health.hp <= 0 || health.isDead) continue;

            var id = enemy.GetInstanceID();
            var parent = enemy.transform.parent;
            // Null: appeared during the fight and not yet seen inside
            (bool? Belongs, Transform? Parent) seen = (running ? null : false, parent);
            if (last != null && last.TryGetValue(id, out var before)) seen = before;

            // A room starts at zero: whatever is left of or below it is parked stock, not an enemy standing outside
            var position = enemy.transform.position;
            if (seen.Belongs == false &&
                (position.x < 0f || position.y < 0f || (object?) seen.Parent != null && parent == null)) {
                seen.Belongs = null;
            }

            if (seen.Belongs == null && fight.Inside.Contains(enemy.transform.position)) {
                seen.Belongs = true;
                TestEventLog.Log("arena_helper_added", ("object", enemy.name));
            }

            now[id] = (seen.Belongs, parent);
            if (seen.Belongs == true) AddFighter(fight, enemy.transform);
        }
    }

    private static void AddFighter(TargetFight fight, Transform transform) {
        if (fight.Fighters.Exists(f => f.Transform == transform)) return;

        fight.Fighters.Add(
            new Fighter {
                Transform = transform,
                Body = transform.GetComponent<Rigidbody2D>(),
                Collider = transform.GetComponent<Collider2D>()
            }
        );
    }

    /// <summary>A door in a side wall of the area. Floors and ceilings are left alone.</summary>
    private static void AddSideDoor(TargetFight fight, Rect gate) {
        if (gate.height < gate.width) return;

        var reach = gate.width / 2f + 1f;
        if (Mathf.Abs(gate.center.x - fight.Inside.xMax) <= reach) {
            fight.Doors.Add(new SideDoor(gate, gate.xMin, 1f));
        } else if (Mathf.Abs(gate.center.x - fight.Inside.xMin) <= reach) {
            fight.Doors.Add(new SideDoor(gate, gate.xMax, -1f));
        }
    }

    private void AddFight(TargetFight fight) {
        if (fight.Fighters.Count == 0) return;

        var hero = HeroController.SilentInstance;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player == null || !player.activeInHierarchy) continue;

            // Manhunt: a hunter in the arena is no fighter of it
            if (!fight.Contains(player.transform.position)) {
                fight.Outsiders = true;
            } else if (HuntFights.IsHunterObject(player) && HuntLink.Current?.Rules.HuntBossesAimAtHunters != true) {
                fight.Outsiders = true;
            } else if (!PlayerTargetRegistry.IsPlayerDead(player) &&
                       !(hero != null && player == hero.gameObject && LocalDown?.Invoke() == true)) {
                fight.Living.Add(player);
            }
        }

        // Nobody inside who could fight: the players outside count again
        if (fight.Living.Count > 0) _targetFights.Add(fight);
    }

    /// <summary>
    /// A closed door stops a body. While this player's doors are open, do the same for the enemies of the fight: only
    /// what the door would stop (a moving solid body that goes through it), so entries from outside, teleports,
    /// burrowing and scripted flights stay as they are.
    /// </summary>
    private void TickSideDoors() {
        foreach (var fight in _targetFights) {
            foreach (var fighter in fight.Fighters) {
                if (fighter.Transform == null) continue;

                var id = fighter.Transform.GetInstanceID();
                var body = fighter.Body;
                var collider = fighter.Collider;
                if (body == null || collider == null || !body.simulated || body.bodyType != RigidbodyType2D.Dynamic ||
                    !collider.enabled || collider.isTrigger ||
                    Physics2D.GetIgnoreLayerCollision(fighter.Transform.gameObject.layer, DoorLayer)) {
                    _fighterX.Remove(id);
                    continue;
                }

                var position = fighter.Transform.position;
                var x = position.x;
                if (_fighterX.TryGetValue(id, out var last) && Mathf.Abs(x - last) < WallMaxStep) {
                    var extent = Mathf.Min(collider.bounds.extents.x, WallMaxExtent);
                    foreach (var door in fight.Doors) {
                        var limit = door.Face - door.Out * extent;
                        // Its middle was on the inner side, its body now goes into the door
                        if ((last - door.Face) * door.Out >= 0f || (x - limit) * door.Out <= 0.05f ||
                            position.y < door.Gate.yMin - 1f || position.y > door.Gate.yMax + 6f) continue;

                        x = limit;
                        fighter.Transform.position = new Vector3(x, position.y, position.z);
                        var velocity = body.linearVelocity;
                        if (velocity.x * door.Out > 0f) body.linearVelocity = new Vector2(0f, velocity.y);
                        NoteHeldInside(fighter.Transform.name, position.x, x);
                    }
                }

                _fighterX[id] = x;
            }
        }
    }

    private float _nextHeldEvent;

    private void NoteHeldInside(string name, float from, float to) {
        if (Time.unscaledTime < _nextHeldEvent) return;

        _nextHeldEvent = Time.unscaledTime + 5f;
        TestEventLog.Log(
            "arena_enemy_held_inside", ("scene", CurrentScene), ("object", name),
            ("from", System.Math.Round(from, 1)), ("to", System.Math.Round(to, 1))
        );
    }
}
