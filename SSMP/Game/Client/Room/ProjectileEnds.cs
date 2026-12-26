// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Shots that every screen flies for itself and that end by touching a hero: a screen only ever sees its own hero
/// touch one, on every other screen it flies on (or stays lying, the goo of the Broodmother). The screen whose hero it
/// touched says which one and where, and the others end it there with its splat and without harm to their own hero.
/// </summary>
internal class ProjectileEnds {
    public const string PulseType = "shot";

    private const string HeroBoxTag = "HeroBox";
    private const string GoopEvent = "GOOPED";

    /// <summary>The state of the goo that splats without taking hold of anyone.</summary>
    private const string SplatState = "Cancel";

    private const float Reach = 1.5f;
    private const float SpeedReach = 0.5f;

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static readonly FieldInfo? BulletActive = typeof(EnemyBullet).GetField("active", Private);

    private readonly Func<bool> _shared;
    private readonly Action<string> _send;
    private readonly List<Hook> _hooks = [];

    /// <param name="shared">Whether others are in this room to tell of a shot.</param>
    /// <param name="send">Send a message to them.</param>
    public ProjectileEnds(Func<bool> shared, Action<string> send) {
        _shared = shared;
        _send = send;
    }

    public void RegisterHooks() {
        Add(typeof(EnemyBullet), "OnEnable", (Action<Action<EnemyBullet>, EnemyBullet>) OnBulletEnabled);
        Add(
            typeof(EnemyBullet), "OnTriggerEnter2D",
            (Action<Action<EnemyBullet, Collider2D>, EnemyBullet, Collider2D>) OnBulletTouched
        );
        Add(typeof(Trigger2dEvent), "OnEnter", (Action<Action<Trigger2dEvent>, Trigger2dEvent>) OnDetectorEntered);
        Add(
            typeof(Trigger2dEvent), "TriggerEnter2D",
            (Action<Action<Trigger2dEvent, Collider2D>, Trigger2dEvent, Collider2D>) OnDetectorTouched
        );
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
    }

    private void Add(Type type, string name, Delegate detour) {
        try {
            _hooks.Add(new Hook(type.GetMethod(name, Private | BindingFlags.Public), detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {type.Name}.{name} for the ends of shots: {e.Message}");
        }
    }

    private void OnBulletEnabled(Action<EnemyBullet> orig, EnemyBullet self) {
        orig(self);
        if (!self.heroBullet && _shared()) ShotTrail.Follow(self.gameObject);
    }

    private void OnBulletTouched(Action<EnemyBullet, Collider2D> orig, EnemyBullet self, Collider2D other) {
        if (!self.heroBullet && IsOwnHero(other) && IsLive(self.gameObject)) Report(self.gameObject);
        orig(self, other);
    }

    private void OnDetectorEntered(Action<Trigger2dEvent> orig, Trigger2dEvent self) {
        if (IsGoopDetector(self) && _shared()) ShotTrail.Follow(self.Fsm.GameObject);
        orig(self);
    }

    private void OnDetectorTouched(Action<Trigger2dEvent, Collider2D> orig, Trigger2dEvent self, Collider2D other) {
        // Before the event: the goo stands still once it has hold of the hero
        if (IsGoopDetector(self) && IsOwnHero(other)) Report(self.Fsm.GameObject);
        orig(self, other);
    }

    private static bool IsGoopDetector(Trigger2dEvent action) =>
        action.collideTag?.Value == HeroBoxTag && action.sendEvent?.Name == GoopEvent &&
        action.Fsm?.GameObject != null && action.Fsm.States.Any(s => s.Name == SplatState);

    private static bool IsOwnHero(Collider2D other) {
        var hero = HeroController.instance;
        return hero != null && other.CompareTag(HeroBoxTag) && other.transform.IsChildOf(hero.transform);
    }

    /// <summary>Whether this shot can still hit somebody.</summary>
    private static bool IsLive(GameObject shot) {
        var collider = shot.GetComponent<Collider2D>();
        if (collider == null || !collider.enabled) return false;

        var bullet = shot.GetComponent<EnemyBullet>();
        return bullet == null || BulletActive?.GetValue(bullet) is true;
    }

    private void Report(GameObject shot) {
        // A shot that is an entity is flown by the scene host alone
        if (!_shared() || !IsLive(shot) || RegisterRelay.IsSyncedEntity?.Invoke(shot) == true) return;

        var trail = shot.GetComponent<ShotTrail>();
        if (trail == null || trail.Ended) return;

        trail.Ended = true;

        var body = shot.GetComponent<Rigidbody2D>();
        var at = shot.transform.position;
        _send(string.Format(
            Invariant, "{0}|{1}|{2:0.###}|{3:0.###}|{4:0.###}", PulseType, shot.name, at.x, at.y,
            body == null ? 0f : body.linearVelocity.x
        ));
        TestEventLog.Log("shot_hit_hero", ("object", shot.name), ("x", at.x), ("y", at.y));
    }

    /// <summary>A shot touched the hero of another player: end the same one here.</summary>
    public void OnMessage(string[] parts) {
        if (parts.Length < 5) return;

        var at = new Vector2(float.Parse(parts[2], Invariant), float.Parse(parts[3], Invariant));
        var speed = float.Parse(parts[4], Invariant);

        // The one whose way went through that place: this screen may be a little ahead or behind
        ShotTrail? found = null;
        var best = Reach;
        foreach (var trail in ShotTrail.All) {
            if (trail == null || trail.Ended || trail.name != parts[1] || !IsLive(trail.gameObject)) continue;

            var distance = trail.Distance(at, speed, SpeedReach);
            if (distance > best) continue;

            found = trail;
            best = distance;
        }

        if (found == null) {
            TestEventLog.Log("shot_end_missed", ("object", parts[1]), ("x", at.x), ("y", at.y));
            return;
        }

        End(found, at);
        TestEventLog.Log("shot_ended", ("object", parts[1]), ("x", at.x), ("y", at.y), ("off", best));
    }

    private static void End(ShotTrail trail, Vector2 at) {
        trail.Ended = true;

        var shot = trail.gameObject;
        shot.transform.position = new Vector3(at.x, at.y, shot.transform.position.z);

        var bullet = shot.GetComponent<EnemyBullet>();
        if (bullet != null) {
            // Nothing of it may still hurt the hero here before it is gone
            BulletActive?.SetValue(bullet, false);
            shot.GetComponent<Collider2D>().enabled = false;
            if (bullet.damageCollider != null) bullet.damageCollider.SetActive(false);
            bullet.Break();
            return;
        }

        var fsm = shot.GetComponents<PlayMakerFSM>()
            .FirstOrDefault(f => f.FsmStates.Any(s => s.Name == SplatState));
        if (fsm != null) fsm.SetState(SplatState);
    }
}

/// <summary>Where a shot has been in its last moments.</summary>
internal class ShotTrail : MonoBehaviour {
    /// <summary>A little over half a second of physics steps: enough for the delay between two screens.</summary>
    private const int Length = 30;

    public static readonly HashSet<ShotTrail> All = [];

    private readonly Vector3[] _way = new Vector3[Length];
    private int _count;
    private Rigidbody2D? _body;

    /// <summary>Whether this shot has touched a hero somewhere.</summary>
    public bool Ended;

    public static void Follow(GameObject shot) {
        if (shot.GetComponent<ShotTrail>() == null) shot.AddComponent<ShotTrail>();
    }

    // Shots come from a pool and are used again
    private void OnEnable() {
        _body = GetComponent<Rigidbody2D>();
        _count = 0;
        Ended = false;
        All.Add(this);
    }

    private void OnDisable() => All.Remove(this);

    private void FixedUpdate() {
        var at = transform.position;
        _way[_count++ % Length] = new Vector3(at.x, at.y, _body == null ? 0f : _body.linearVelocity.x);
    }

    /// <summary>How close this shot came to a place while it moved sideways at about that speed.</summary>
    public float Distance(Vector2 at, float speed, float speedReach) {
        var best = float.MaxValue;
        var here = (Vector2) transform.position;
        if (Mathf.Abs((_body == null ? 0f : _body.linearVelocity.x) - speed) <= speedReach) {
            best = Vector2.Distance(here, at);
        }

        for (var i = 0; i < Mathf.Min(_count, Length); i++) {
            if (Mathf.Abs(_way[i].z - speed) <= speedReach) best = Mathf.Min(best, Vector2.Distance(_way[i], at));
        }

        return best;
    }
}
