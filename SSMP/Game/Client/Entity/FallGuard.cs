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

    private readonly ushort _id;
    private readonly GameObject _host;
    private readonly HealthManager? _health;
    private readonly Rigidbody2D? _body;

    private Vector3 _lastGood;
    private int _rescues;

    public FallGuard(ushort id, GameObject host) {
        _id = id;
        _host = host;
        _health = host.GetComponent<HealthManager>();
        _body = host.GetComponent<Rigidbody2D>();
        // Where the previous scene host had it
        _lastGood = host.transform.position;
    }

    /// <summary>Called every frame while the entity is simulated by this client.</summary>
    public void Tick() {
        if (_host == null || !_host.activeInHierarchy) {
            return;
        }

        var position = _host.transform.position;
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
