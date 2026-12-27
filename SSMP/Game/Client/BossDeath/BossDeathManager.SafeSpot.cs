// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using SSMP.Game.Client.Teleport;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// Where somebody gets up after being down, and what becomes of them should that place still hurt: they get up with 1
/// health, so it has to be ground that nothing kills on (docs/design/downed.md).
/// </summary>
internal partial class BossDeathManager {
    /// <summary>The game's layers that a hero stands on, and the solid one of them.</summary>
    private const int GroundMask = 1 << 8 | 1 << 13;

    private const int TerrainMask = 1 << 8;

    /// <summary>How far below a hero's middle the ground may be for them to count as standing.</summary>
    private const float StandsWithin = 2f;

    /// <summary>What hurts may not be closer to the side than this, nor further below the feet.</summary>
    private const float HazardBeside = 0.25f;

    private const float HazardBelow = 0.5f;

    /// <summary>Health that the next hazard may take whole.</summary>
    private const int LastHealth = 2;

    private static readonly MethodInfo? DieFromHazardMethod = typeof(HeroController).GetMethod(
        "DieFromHazard", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );

    private static readonly FieldInfo? SaltAmountField = typeof(HeroController).GetField(
        "saltAmount", BindingFlags.Instance | BindingFlags.NonPublic
    );

    /// <summary>The newest safe place a living player of the fight stood at while this player lay.</summary>
    private Vector3 _livingSpot;

    private string _livingScene = "";

    /// <summary>That living player stood at a way out of the room: not at the fight.</summary>
    private bool _livingAway;

    /// <summary>Where the fight was when this player went down, if it has doors to tell it by.</summary>
    private Rect? _fightArea;

    /// <summary>Units searched along the floor for a safe place away from a way out.</summary>
    private const int InwardSteps = 16;

    private const float GroundLookSeconds = 0.25f;

    /// <summary>A broken platform that is not back after this long is taken to be gone.</summary>
    private const float ReformSeconds = 12f;

    private float? _floorGoneSince;

    /// <summary>How far below a broken floor other ground is still the same place.</summary>
    private const float GroundReach = 20f;

    /// <summary>What the lying hero lies on.</summary>
    private List<Collider2D> _lyingFloor = [];

    private float _nextGroundLook;

    private string _risenScene = "";
    private float _risenUntil;

    /// <summary>Whether a hero whose position is here stands: ground under both sides, room, nothing that hurts.</summary>
    private static bool IsSafeStand(HeroController hero, Vector3 at) => StandsOnGround(hero, at) && !AtExit(hero, at);

    private static bool AtExit(HeroController hero, Vector3 at) {
        var box = hero.GetComponent<BoxCollider2D>();
        if (box == null) return false;

        var scale = hero.transform.lossyScale;
        var factor = new Vector2(Mathf.Abs(scale.x), Mathf.Abs(scale.y));
        var size = Vector2.Scale(box.size, factor);
        var center = (Vector2) at + Vector2.Scale(box.offset, factor);
        var exits = TransitionPoint.TransitionPoints
                                   .Where(p => p != null && p.isActiveAndEnabled)
                                   .Select(p => p.GetComponent<Collider2D>())
                                   .Where(c => c != null && c.enabled)
                                   .Select(c => (c.bounds.min.x, c.bounds.min.y, c.bounds.max.x, c.bounds.max.y));
        var gameManager = global::GameManager.instance;
        return RoomExits.IsAt(
            (center.x - size.x / 2f, center.y - size.y / 2f, center.x + size.x / 2f, center.y + size.y / 2f), exits, gameManager == null ? 0f : gameManager.sceneWidth
        );
    }

    private static bool StandsOnGround(HeroController hero, Vector3 at) {
        var box = hero.GetComponent<BoxCollider2D>();
        if (box == null) return false;

        var scale = hero.transform.lossyScale;
        var factor = new Vector2(Mathf.Abs(scale.x), Mathf.Abs(scale.y));
        var size = Vector2.Scale(box.size, factor);
        var center = (Vector2) at + Vector2.Scale(box.offset, factor);
        // Half over an edge is over what is below it
        foreach (var side in new[] { -0.45f, 0f, 0.45f }) {
            var from = center + new Vector2(side * size.x, 0f);
            if (!Helper.IsRayHittingNoTriggers(from, Vector2.down, size.y / 2f + 0.3f, GroundMask, out _)) {
                return false;
            }
        }

        if (Physics2D.OverlapBoxAll(center + new Vector2(0f, 0.1f), size * 0.9f, 0f, TerrainMask)
                     .Any(c => !c.isTrigger)) return false;

        var area = new Vector2(size.x + 2f * HazardBeside, size.y + HazardBelow);
        return !Physics2D.OverlapBoxAll(center - new Vector2(0f, HazardBelow / 2f), area, 0f).Any(Hurts);
    }

    /// <summary>Spikes, pits, acid, void and water: what a hero is put back from, or sinks in.</summary>
    private static bool Hurts(Collider2D collider) =>
        collider.GetComponentInParent<SurfaceWaterRegion>() != null ||
        collider.GetComponentInParent<SilkAcidRegion>() != null ||
        collider.GetComponent<DamageHero>() is { } damage && damage != null && IsHazard(damage.hazardType);

    private static bool IsHazard(HazardType type) =>
        type is not (HazardType.NON_HAZARD or HazardType.ENEMY or HazardType.EXPLOSION);

    /// <summary>
    /// The safe place on the ground below a point, if the ground is within reach of it and safe. At a way out of the
    /// room it is the nearest such place further inside.
    /// </summary>
    internal static Vector3? SafeStandBelow(HeroController hero, Vector3 from, float reach) {
        if (GroundSpot(hero, from, reach) is { } spot && IsSafeStand(hero, spot)) return spot;
        if (!AtExit(hero, from)) return null;

        var gameManager = global::GameManager.instance;
        var inward = gameManager != null && from.x > gameManager.sceneWidth / 2f ? -1f : 1f;
        for (var step = 1; step <= InwardSteps; step++) {
            // Towards the middle of the room first; a way out in the floor or ceiling has room on both sides
            foreach (var side in new[] { inward, -inward }) {
                var beside = from + new Vector3(side * step, 1f, 0f);
                if (GroundSpot(hero, beside, reach + 2f) is { } inside && IsSafeStand(hero, inside)) return inside;
            }
        }

        return null;
    }

    private static Vector3? GroundSpot(HeroController hero, Vector3 from, float reach) {
        if (!Helper.IsRayHittingNoTriggers(from, Vector2.down, reach, GroundMask, out _)) return null;

        var ground = hero.FindGroundPoint(from, true);
        return new Vector3(ground.x, ground.y, hero.transform.position.z);
    }

    /// <summary>A few times a second while down: a living player may be over anything when the fight ends.</summary>
    private void NoteLivingSpots(BossDeathData fight) {
        var hero = HeroController.SilentInstance;
        if (hero == null) return;

        var atFight = false;
        foreach (var id in fight.Alive) {
            var player = PlayerTargetRegistry.GetRemotePlayerObject(id);
            if (player is not { activeInHierarchy: true } ||
                SafeStandBelow(hero, player.transform.position, StandsWithin) is not { } spot) continue;

            var away = AtExit(hero, player.transform.position) ||
                       _fightArea is { } area && !area.Contains(player.transform.position);
            // Somebody at the fight says more than somebody at the door
            if (away && atFight) continue;

            atFight |= !away;
            _livingAway = away;
            _livingSpot = spot;
            _livingScene = SceneUtil.GetCurrentSceneName();
        }
    }

    /// <summary>Looked at again: the floor there may have broken away since.</summary>
    private Vector3? BesideTheLiving() {
        if (CurrentFight is { } fight) NoteLivingSpots(fight);
        var hero = HeroController.SilentInstance;
        return hero != null && _livingScene == SceneUtil.GetCurrentSceneName() && IsSafeStand(hero, _livingSpot)
            ? _livingSpot
            : null;
    }

    /// <summary>
    /// Where who took a cocoon lies down: on the ground below, else close by with nothing solid between, else where
    /// they last stood, else where a hazard would put them.
    /// </summary>
    internal (Vector3 At, string Way) SpotAfterTaking(HeroController hero) {
        var at = hero.transform.position;
        if (StandNear(hero, at) is { } close) return close;

        if (OwnSafeSpot(hero) is { } own) return (own, "own");

        return RespawnSpot(hero) is { } respawn && InRoom(respawn) ? (respawn, "respawn") : (at, "none");
    }

    private static bool InRoom(Vector3 at) {
        var gameManager = global::GameManager.instance;
        return gameManager == null || at.x > 0f && at.x < gameManager.sceneWidth && at.y > 0f;
    }

    private Vector3? OwnSafeSpot(HeroController hero) =>
        _safeScene == SceneUtil.GetCurrentSceneName() && IsSafeStand(hero, _safeSpot) ? _safeSpot : null;

    /// <summary>The last resort: where the game puts the hero back after a hazard, else a way into the room.</summary>
    private static Vector3? RespawnSpot(HeroController hero) {
        var at = PlayerData.instance == null ? Vector3.zero : PlayerData.instance.hazardRespawnLocation;
        if (at == Vector3.zero) {
            var entrance = TransitionPoint.TransitionPoints.FirstOrDefault(p => p != null && p.respawnMarker != null);
            if (entrance == null) return null;

            at = entrance.respawnMarker.transform.position;
        }

        // Its floor may have broken away
        at = LastingGround.Arrival(at, "respawn_spot");

        var ground = hero.FindGroundPoint(at, true);
        var spot = new Vector3(ground.x, ground.y, hero.transform.position.z);
        // The entrance's marker can be right at its door
        return AtExit(hero, spot) ? SafeStandBelow(hero, spot + Vector3.up, StandsWithin + 1f) ?? spot : spot;
    }

    /// <summary>The place for a hazard respawn at where somebody gets up: not on ground that may be gone later.</summary>
    internal static Vector3 RespawnAt(Vector3 at, string use) {
        var spot = LastingGround.Respawn(at, use);
        return new Vector3(spot.x, spot.y, at.z);
    }

    /// <summary>
    /// The floor under a lying hero can break away (Under_10): the body has no weight and would hang over nothing. It
    /// is moved to where one can still lie, and be reached to be revived.
    /// </summary>
    private void KeepLyingOnGround() {
        var hero = HeroController.SilentInstance;
        if (!_placed || Time.unscaledTime < _nextGroundLook || hero == null ||
            SceneUtil.GetCurrentSceneName() != _downScene) return;

        _nextGroundLook = Time.unscaledTime + GroundLookSeconds;
        // Not for ground that moves, and not at once for ground that is only switched off: the Fourth Chorus breaks
        // platforms that are back within seconds
        if (!LastingGround.IsGone(_lyingFloor)) {
            _floorGoneSince = null;
            return;
        }

        _floorGoneSince ??= Time.unscaledTime;
        if (!LastingGround.IsRemoved(_lyingFloor) && Time.unscaledTime - _floorGoneSince < ReformSeconds) return;

        _floorGoneSince = null;

        var from = _lyingSpot;
        _lyingSpot = SafeStandBelow(hero, from, GroundReach) ?? LyingSpot(hero);
        // With nowhere to go it stays, and is not asked again
        _lyingFloor = LastingGround.Floor(_lyingSpot, StandsWithin);
        hero.transform.position = _lyingSpot;
        TestEventLog.Log(
            "downed_moved", ("scene", _downScene), ("fromX", from.x), ("fromY", from.y), ("x", _lyingSpot.x),
            ("y", _lyingSpot.y)
        );
    }

    /// <summary>Where to lie: here if this is safe ground, else where the hero last stood, else beside a living one.</summary>
    private Vector3 LyingSpot(HeroController hero) {
        var at = hero.transform.position;
        if (hero.cState.onGround && !hero.cState.swimming && IsSafeStand(hero, at)) return at;
        if (AtExit(hero, at) && SafeStandBelow(hero, at, StandsWithin) is { } inside) return inside;

        if (OwnSafeSpot(hero) is { } own && Vector2.Distance(own, at) < SafeSpotReach) return own;

        return BesideTheLiving() ?? OwnSafeSpot(hero) ?? RespawnSpot(hero) ?? at;
    }

    /// <summary>The place where the hero lies, unless it is no safe place to get up at.</summary>
    private (Vector3 At, string From) StandingSpot(HeroController hero) {
        var at = hero.transform.position;
        var there = BesideTheLiving();
        // A fight that went on far from here (a climb): up where those who finished it are. Not to who waits at a door
        if (there is { } far && !_livingAway && Vector2.Distance(far, at) > SafeSpotReach) return (far, "living");

        if (SafeStandBelow(hero, at, StandsWithin) is { } here) return (here, "here");
        if (there is { } living) return (living, "living");
        if (OwnSafeSpot(hero) is { } own) return (own, "own");

        return RespawnSpot(hero) is { } respawn ? (respawn, "respawn") : (at, "none");
    }

    /// <summary>
    /// Just up with 1 health, a hazard would be a real death after all. It is the game's way back from a hazard then,
    /// without the hit.
    /// </summary>
    private bool SparesRisen(HeroController hero, GameObject? go, int amount, HazardType hazard) {
        var playerData = PlayerData.instance;
        if (Time.time >= _risenUntil || amount <= 0 || !IsHazard(hazard) || DieFromHazardMethod == null ||
            playerData == null || playerData.health + playerData.healthBlue > LastHealth ||
            SceneUtil.GetCurrentSceneName() != _risenScene) return false;

        // Under way already. Quicksand hits all the same, and would take the last health on the way back
        if (hero.cState.hazardDeath) return true;
        if (!hero.CanTakeDamageIgnoreInvul()) return false;

        TestEventLog.Log(
            "rise_hazard_spared", ("scene", _risenScene), ("source", go == null ? "" : go.name),
            ("hazard", hazard.ToString())
        );
        hero.StartCoroutine(
            (IEnumerator) DieFromHazardMethod.Invoke(
                hero,
                [
                    hazard == HazardType.RESPAWN_PIT ? HazardType.PIT : hazard,
                    go == null ? 0f : go.transform.rotation.z
                ]
            )
        );
        return true;
    }

    /// <summary>
    /// Some hazards do not ask <see cref="HeroController.TakeDamage(GameObject, CollisionSide, int, HazardType,
    /// DamagePropertyFlags, bool)"/>: a strong current (Blueblood's sea), frost, salt, chomping and what a tag on the
    /// hero deals. They play as ever, the current also takes her back as ever, but just up they take nothing.
    /// </summary>
    private void OnSpecialDamage(
        Action<HeroController, int, bool, string, bool, bool, bool, HeroController.DeathTypes> orig,
        HeroController self, int amount, bool playEffects, string damageEvent, bool canDie,
        bool allowFracturedMaskBreak, bool justTakeHealth, HeroController.DeathTypes deathType
    ) {
        if (amount > 0 && (IsHuntSafe || Time.time < _unhurtUntil)) return;

        var playerData = PlayerData.instance;
        if (Time.time < _risenUntil && amount > 0 && playerData != null &&
            playerData.health + playerData.healthBlue <= Mathf.Max(LastHealth, amount) &&
            SceneUtil.GetCurrentSceneName() == _risenScene) {
            TestEventLog.Log(
                "rise_hazard_spared", ("scene", _risenScene), ("source", "special"), ("hazard", damageEvent),
                ("death", deathType.ToString())
            );
            amount = 0;
            canDie = false;
            // A full salt meter asks again every frame: it has to fill anew
            if (deathType == HeroController.DeathTypes.Salt) SaltAmountField?.SetValue(self, 0f);
        }

        orig(self, amount, playEffects, damageEvent, canDie, allowFracturedMaskBreak, justTakeHealth, deathType);
    }
}
