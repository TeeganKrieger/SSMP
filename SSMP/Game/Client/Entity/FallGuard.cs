// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Arena;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Safety net for a boss or arena enemy that took over as scene host: if it falls out of the bottom of the room, the
/// game kills it below y -400 (<c>HealthManager.Update</c>), which would save the boss as defeated although nobody beat
/// it. Put it back to the last good position and let the fight go on. Logs <c>promoted_boss_rescued</c> and
/// <c>promoted_boss_death_blocked</c>.
/// </summary>
internal class FallGuard {
    /// <summary>Rooms start at y 0: a body this far below it and still falling has left the room.</summary>
    private const float FallLine = -15f;

    /// <summary>Below this it is rescued whatever its body does, before the kill line of the game.</summary>
    private const float LastLine = -300f;

    /// <summary>The kill line of the game.</summary>
    private const float KillLine = -400f;

    /// <summary>Downward speed (units/s) that counts as falling.</summary>
    private const float FallSpeed = 5f;

    /// <summary>After this many rescues the body is held for a moment, so its FSM can set it up where it is.</summary>
    private const int DynamicRescues = 2;

    /// <summary>
    /// How long it is held. Not for good: a jump of a kinematic body has no gravity to end it, and the boss rises out of
    /// the room.
    /// </summary>
    private const float HoldTime = 1.5f;

    /// <summary>A grounded spot this far below the height at the takeover is another floor, not one to go back to.</summary>
    private const float LowerFloor = 8f;

    /// <summary>This far below the last good spot, with every player this far above it, it fell through.</summary>
    private const float DropDepth = 12f;

    /// <summary>This far above the last good spot, with every player far below, it is out of reach.</summary>
    private const float OutOfReach = 60f;

    private const float LostTime = 2f;

    private const int MaxLoggedRescues = 10;

    /// <summary>Grounded spots no further apart in height than this are the same floor.</summary>
    private const float SameFloor = 1.5f;

    /// <summary>How long an arena enemy has to hang motionless outside before it is brought back.</summary>
    private const float OutsideTime = 10f;

    /// <summary>One closer than this to a living player is within reach and stays where it is.</summary>
    private const float NearPlayer = 20f;

    private const int MaxReturns = 2;

    /// <summary>How long after the takeover a boss that ended up under the floor is lifted out.</summary>
    private const float FloorWatchTime = 12f;

    /// <summary>How long it has to sit still there: scripted moves through the floor keep moving.</summary>
    private const float FloorStuckTime = 1.5f;

    private readonly ushort _id;
    private readonly GameObject _host;
    private readonly HealthManager? _health;
    private readonly Rigidbody2D? _body;

    private Vector3 _lastGood;

    /// <summary>The spots it was seen standing on, one for every unit of x and y.</summary>
    private readonly Dictionary<Vector2Int, Vector3> _grounded = new();
    private float _heldUntil;
    private float _lostSince = -1f;
    private int _rescues;

    /// <summary>The height the previous scene host had it at.</summary>
    private readonly float _takeoverY;
    private readonly float _floorWatchEnd;
    private readonly Renderer? _renderer;
    private readonly Collider2D? _collider;
    private Vector3 _stillAt;
    private float _stillSince;

    private readonly bool _inArena;
    private Vector3? _lastInside;
    private Vector3 _outsideAt;
    private float _outsideSince = -1f;
    private float _nextOutsideCheck;
    private int _returns;

    public FallGuard(ushort id, GameObject host) {
        _id = id;
        _host = host;
        _health = host.GetComponent<HealthManager>();
        _body = host.GetComponent<Rigidbody2D>();
        // Where the previous scene host had it
        _lastGood = host.transform.position;

        _takeoverY = _lastGood.y;
        _floorWatchEnd = Time.time + FloorWatchTime;
        _renderer = host.GetComponent<Renderer>();
        _collider = host.GetComponent<Collider2D>();
        _inArena = host.GetComponentInParent<BattleWave>(true) != null;
        LiftOutOfTerrain();
    }

    /// <summary>
    /// A solid body that takes over with its middle inside the floor would be thrown out of it or fall through: stand it
    /// on top, at rest.
    /// </summary>
    private void LiftOutOfTerrain() {
        if (_body == null || _body.bodyType != RigidbodyType2D.Dynamic || _collider == null || !_collider.enabled ||
            _collider.isTrigger || !_host.activeInHierarchy) {
            return;
        }

        var mask = LayerMask.GetMask("Terrain");
        Vector2 center = _collider.bounds.center;
        var terrain = Physics2D.OverlapPoint(center, mask);
        if (terrain == null) {
            return;
        }

        var from = _host.transform.position;
        var lift = terrain.bounds.max.y + 0.05f - _collider.bounds.min.y;
        // A wall or a whole tilemap: its top says nothing about where to stand
        if (lift <= 0f || lift > 10f) {
            return;
        }

        var target = from + new Vector3(0f, lift, 0f);
        _host.transform.position = target;
        _body.position = target;
        _body.linearVelocity = Vector2.zero;
        Stood(target);
        TestEventLog.Log(
            "promoted_boss_floor_rescued",
            ("ssmpId", _id), ("object", _host.name), ("from", from.ToString()), ("to", target.ToString())
        );
    }

    private void Stood(Vector3 position) {
        _lastGood = position;
        _grounded[new Vector2Int(Mathf.RoundToInt(position.x), Mathf.RoundToInt(position.y))] = position;
    }

    /// <summary>
    /// Where to put it back: the spot in the middle of what it was seen standing on of the last floor. The last spot
    /// itself is the edge it went over, and one that walks would go over it again at once.
    /// </summary>
    private Vector3 ReturnSpot() {
        var floor = _grounded.Values.Where(p => Mathf.Abs(p.y - _lastGood.y) < SameFloor).ToList();
        if (floor.Count == 0) {
            return _lastGood;
        }

        var middle = (floor.Min(p => p.x) + floor.Max(p => p.x)) / 2f;
        return floor.OrderBy(p => Mathf.Abs(p.x - middle)).First();
    }

    /// <summary>Whether terrain is right under the body.</summary>
    private bool IsGrounded() {
        if (_collider == null || !_collider.enabled) {
            return false;
        }

        var bounds = _collider.bounds;
        var mask = LayerMask.GetMask("Terrain");
        return Physics2D.Raycast(new Vector2(bounds.center.x, bounds.min.y + 0.1f), Vector2.down, 0.4f, mask);
    }

    /// <summary>Whether it is where no player can get to it: fallen through a floor or gone up and away.</summary>
    private bool IsLost(Vector3 position) {
        // Flyers have no gravity; burrowers and the like go under the floor as kinematic bodies on purpose
        if (_body == null || _body.gravityScale <= 0f) {
            return false;
        }

        var below = _body.bodyType == RigidbodyType2D.Dynamic && position.y < _lastGood.y - DropDepth;
        var above = position.y > _lastGood.y + OutOfReach;
        if (!below && !above) {
            return false;
        }

        var players = PlayerTargetRegistry.GetTrackedPlayers()
            .Where(p => !PlayerTargetRegistry.IsPlayerDead(p))
            .Select(p => p.transform.position.y)
            .ToList();
        return players.Count > 0 &&
               players.All(y => below ? y > position.y + DropDepth : y < position.y - DropDepth * 2f);
    }

    /// <summary>Called every frame while the entity is simulated by this client.</summary>
    public void Tick() {
        if (_host == null || !_host.activeInHierarchy) {
            return;
        }

        var position = _host.transform.position;
        CheckOutside(position);
        if (Time.time < _floorWatchEnd) {
            CheckUnderFloor(position);
        }

        var falling = _body != null && _body.bodyType == RigidbodyType2D.Dynamic &&
                      _body.linearVelocity.y < -FallSpeed;
        if (_heldUntil > 0f && Time.time >= _heldUntil) {
            _heldUntil = 0f;
            if (_body != null) {
                _body.linearVelocity = Vector2.zero;
                _body.bodyType = RigidbodyType2D.Dynamic;
            }
        }

        if (!IsLost(position)) {
            _lostSince = -1f;
        } else if (_lostSince < 0f) {
            _lostSince = Time.time;
        } else if (Time.time - _lostSince >= LostTime) {
            _lostSince = -1f;
            Rescue();
            return;
        }

        if (position.y >= 0f) {
            // Only a spot it stands on: a slow fall through a floor would else become the place to go back to
            if (!falling && position.y > _takeoverY - LowerFloor && IsGrounded()) {
                Stood(position);
            }

            return;
        }

        // Below the room on purpose is parked, not falling, and one that was never inside has nowhere to go back to
        if (_lastGood.y >= 0f && (position.y < LastLine || position.y < FallLine && falling)) {
            Rescue();
        }
    }

    /// <summary>
    /// An enemy of an arena that left it (a door that was open for a moment, a move through a wall) and hangs there
    /// keeps the wave from ending: put it back where it last was with the players.
    /// </summary>
    private void CheckOutside(Vector3 position) {
        if (Time.time < _nextOutsideCheck) {
            return;
        }

        _nextOutsideCheck = Time.time + 0.5f;

        if (!_inArena || _returns >= MaxReturns || _health == null || _health.isDead || _health.hp <= 0 ||
            _renderer != null && !_renderer.enabled || _collider != null && !_collider.enabled) {
            _outsideSince = -1f;
            return;
        }

        if (!IsOutside(position)) {
            _lastInside = position;
            _outsideSince = -1f;
            return;
        }

        if (_lastInside == null || _outsideSince < 0f || (position - _outsideAt).sqrMagnitude > 0.25f) {
            _outsideAt = position;
            _outsideSince = Time.time;
            return;
        }

        if (Time.time - _outsideSince < OutsideTime) {
            return;
        }

        var target = _lastInside.Value;
        _returns++;
        _outsideSince = -1f;
        _host.transform.position = target;
        if (_body != null) {
            _body.position = target;
            _body.linearVelocity = Vector2.zero;
        }

        TestEventLog.Log(
            "promoted_enemy_returned",
            ("ssmpId", _id), ("object", _host.name), ("from", position.ToString()), ("to", target.ToString())
        );
    }

    /// <summary>
    /// Far from every living player and on the other side of the arena's doors; where the doors are not known, with
    /// terrain between it and every one of them.
    /// </summary>
    private bool IsOutside(Vector3 position) {
        var players = PlayerTargetRegistry.GetTrackedPlayers()
            .Where(p => !PlayerTargetRegistry.IsPlayerDead(p))
            .Select(p => (Vector2) p.transform.position)
            .ToList();
        if (players.Count == 0 || players.Any(p => Vector2.Distance(p, position) < NearPlayer)) {
            return false;
        }

        if (ArenaSync.FightArea() is { } area) {
            return !area.Contains((Vector2) position);
        }

        var mask = LayerMask.GetMask("Terrain");
        return players.All(p => Physics2D.Linecast(position, p, mask));
    }

    /// <summary>
    /// A kinematic body that sits still under the floor it was above at the takeover stays there for the rest of the
    /// fight (nothing pushes it out): move it up to that height again, once.
    /// </summary>
    private void CheckUnderFloor(Vector3 position) {
        if (position.y > _takeoverY - 1f || _takeoverY < 0f || _body == null ||
            _body.bodyType != RigidbodyType2D.Kinematic || _renderer != null && !_renderer.enabled ||
            (position - _stillAt).sqrMagnitude > 0.04f) {
            _stillAt = position;
            _stillSince = Time.time;
            return;
        }

        if (Time.time - _stillSince < FloorStuckTime) {
            return;
        }

        _stillSince = Time.time;

        var mask = LayerMask.GetMask("Terrain");
        Vector2 center = _collider != null && _collider.enabled ? _collider.bounds.center : position;
        // A floor between its old height and here, and it is inside that floor or has nothing under it: not just
        // standing on lower ground
        if (!Physics2D.Linecast(new Vector2(center.x, _takeoverY), center, mask) ||
            !Physics2D.OverlapPoint(center, mask) && Physics2D.Raycast(center, Vector2.down, 50f, mask)) {
            return;
        }

        var target = new Vector3(position.x, _takeoverY, position.z);
        _host.transform.position = target;
        _body.position = target;
        _body.linearVelocity = Vector2.zero;
        TestEventLog.Log(
            "promoted_boss_floor_rescued",
            ("ssmpId", _id), ("object", _host.name), ("from", position.ToString()), ("to", target.ToString())
        );
    }

    /// <summary>
    /// Whether a Die call is only the game's out-of-room kill, which must not happen. A death by players has no hp left
    /// or happens inside the room.
    /// </summary>
    public bool BlockFallDeath(HealthManager health) {
        if (health.hp <= 0 || health.transform.position.y >= KillLine) {
            return false;
        }

        TestEventLog.Log(
            "promoted_boss_death_blocked",
            ("ssmpId", _id), ("object", health.name), ("hp", health.hp),
            ("y", System.Math.Round(health.transform.position.y, 1))
        );
        Rescue();
        return true;
    }

    private void Rescue() {
        if (_health == null || _health.isDead || _health.hp <= 0) {
            return;
        }

        var from = _host.transform.position;
        _rescues++;
        var target = ReturnSpot();
        _host.transform.position = target;
        if (_body != null) {
            _body.position = target;
            if (_rescues > DynamicRescues && _body.bodyType == RigidbodyType2D.Dynamic) {
                _body.bodyType = RigidbodyType2D.Kinematic;
                _heldUntil = Time.time + HoldTime;
            }

            _body.linearVelocity = Vector2.zero;
        }

        if (_rescues <= MaxLoggedRescues) {
            TestEventLog.Log(
                "promoted_boss_rescued",
                ("ssmpId", _id), ("object", _host.name), ("hp", _health.hp), ("count", _rescues),
                ("from", from.ToString()), ("to", target.ToString()),
                ("bodyType", _body != null ? _body.bodyType.ToString() : null)
            );
        }
    }
}
