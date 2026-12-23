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

    /// <summary>After this many rescues the body is made kinematic, so it cannot fall on until its FSM sets it up.</summary>
    private const int DynamicRescues = 2;

    private const int MaxLoggedRescues = 10;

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
        if (position.y >= 0f) {
            if (!falling) {
                _lastGood = position;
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
        _host.transform.position = _lastGood;
        if (_body != null) {
            _body.position = _lastGood;
            if (_rescues > DynamicRescues) {
                _body.bodyType = RigidbodyType2D.Kinematic;
            }

            _body.linearVelocity = Vector2.zero;
        }

        if (_rescues <= MaxLoggedRescues) {
            TestEventLog.Log(
                "promoted_boss_rescued",
                ("ssmpId", _id), ("object", _host.name), ("hp", _health.hp), ("count", _rescues),
                ("from", from.ToString()), ("to", _lastGood.ToString()),
                ("bodyType", _body != null ? _body.bodyType.ToString() : null)
            );
        }
    }
}
