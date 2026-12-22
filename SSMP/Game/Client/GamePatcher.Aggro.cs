using System;
using System.Collections.Generic;
using SSMP.Game.Client.Entity;
using SSMP.Game.Settings;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Contains the multiplayer aggro model of enemies and bosses: the last player that hit an enemy and the periodic
/// re-evaluation of the approved target according to <see cref="AggroMode"/>. Only the scene host runs this logic,
/// because the host runs the AI of the enemies.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// The distance (world units) beyond which a player is never considered a valid target for enemies without
    /// alert ranges (such as most bosses) or as the last attacker.
    /// </summary>
    private const float AggroMaxDistance = 80f;

    /// <summary>
    /// A candidate must be closer than this fraction of the squared distance to the current target (in addition to
    /// <see cref="TargetSwitchDistanceBias"/>) before the target switches. Hysteresis against jitter.
    /// </summary>
    private const float AggroSwitchSquaredDistanceFactor = 0.7f;

    /// <summary>
    /// How long the alert ranges of an enemy are cached, in seconds.
    /// </summary>
    private const float AlertRangeCacheSeconds = 2f;

    /// <summary>
    /// Reason strings of the <c>enemy_target_changed</c> test event.
    /// </summary>
    private const string AggroReasonClosest = "closest", AggroReasonLastHit = "lastHit", AggroReasonAcquire = "acquire";

    /// <summary>
    /// The last player that hit an enemy and when, per enemy owner instance ID.
    /// </summary>
    private static readonly Dictionary<int, (GameObject Player, float Time)> EnemyLastHits = new();

    /// <summary>
    /// Cached acquiring alert ranges per enemy owner instance ID.
    /// </summary>
    private static readonly Dictionary<int, (AlertRange[] Ranges, float Time)> EnemyAlertRanges = new();

    /// <summary>
    /// Rate limited test event for target changes of enemies.
    /// </summary>
    private static readonly RateLimitedEventLog TargetChangedLog = new("enemy_target_changed", 20);

    private static ServerSettings? _aggroServerSettings;
    private static Func<string?>? _aggroLocalUsername;

    /// <summary>
    /// Provides the server settings and the local username to the aggro logic.
    /// </summary>
    public static void ConfigureAggro(ServerSettings serverSettings, Func<string?> localUsername) {
        _aggroServerSettings = serverSettings;
        _aggroLocalUsername = localUsername;
    }

    /// <summary>
    /// Gets the configured aggro mode. Invalid values fall back to <see cref="AggroMode.Hybrid"/>.
    /// </summary>
    private static AggroMode GetAggroMode() {
        if (_aggroServerSettings == null) {
            return AggroMode.Vanilla;
        }

        var mode = (AggroMode) _aggroServerSettings.EnemyAggroMode;
        return Enum.IsDefined(typeof(AggroMode), mode) ? mode : AggroMode.Hybrid;
    }

    private static bool IsAggroSceneHost() => _entityManagerInstance is { IsSceneHost: true };

    /// <summary>
    /// Raised when the local hero hits an enemy, on the scene host and on its clients.
    /// </summary>
    public static event Action<HealthManager>? LocalEnemyHit;

    /// <summary>
    /// Records that the local hero hit an enemy. Called from the <c>HealthManager.TakeDamage</c> IL hook.
    /// Hits of remote players arrive through <see cref="NoteRemoteEnemyHit"/> instead.
    /// </summary>
    public static void NoteLocalEnemyHit(HealthManager healthManager, HitInstance hitInstance) {
        if (healthManager != null && LocalEnemyHit != null && IsLocalHitSource(hitInstance)) {
            LocalEnemyHit(healthManager);
        }

        if (healthManager == null || !IsAggroSceneHost() || GetAggroMode() == AggroMode.Vanilla) {
            return;
        }

        var hero = HeroController.instance;
        if (hero == null || !IsLocalHitSource(hitInstance)) {
            return;
        }

        RecordEnemyHit(healthManager.gameObject, hero.gameObject);
    }

    /// <summary>
    /// Records that a remote player hit an enemy of this (scene host) client, using the sender ID of the health
    /// update the server relayed.
    /// </summary>
    /// <param name="hostObject">The host object of the entity.</param>
    /// <param name="senderId">The ID of the player that sent the health update.</param>
    public static void NoteRemoteEnemyHit(GameObject? hostObject, ushort senderId) {
        if (hostObject == null || !IsAggroSceneHost() || GetAggroMode() == AggroMode.Vanilla) {
            return;
        }

        var player = PlayerTargetRegistry.GetRemotePlayerObject(senderId);
        if (player != null) {
            RecordEnemyHit(hostObject, player);
        }
    }

    private static void RecordEnemyHit(GameObject enemyObject, GameObject player) {
        var owner = GetEnemyTargetOwner(enemyObject);
        if (owner != null) {
            EnemyLastHits[owner.GetInstanceID()] = (player, Time.unscaledTime);
        }
    }

    /// <summary>
    /// Gets the last attacker of an enemy if it is still relevant for the current mode (inside the Hybrid time
    /// window, or any time in LastAttacker mode) and still a valid target.
    /// </summary>
    private static bool TryGetValidLastAttacker(GameObject owner, AggroMode mode, out GameObject player) {
        player = null!;
        if (mode is not (AggroMode.Hybrid or AggroMode.LastAttacker) ||
            !EnemyLastHits.TryGetValue(owner.GetInstanceID(), out var record)) {
            return false;
        }

        if (mode == AggroMode.Hybrid && Time.unscaledTime - record.Time > GetAggroLastHitSeconds()) {
            return false;
        }

        if (!IsEligibleAggroPlayer(owner, record.Player)) {
            return false;
        }

        player = record.Player;
        return true;
    }

    private static float GetAggroLastHitSeconds() =>
        _aggroServerSettings?.AggroLastHitSeconds ?? 4;

    /// <summary>
    /// Whether the player exists in the scene, is active, alive and not absurdly far from the enemy.
    /// </summary>
    private static bool IsEligibleAggroPlayer(GameObject owner, GameObject? player) {
        if (player == null || !player.activeInHierarchy || PlayerTargetRegistry.IsPlayerDead(player)) {
            return false;
        }

        return ((Vector2) player.transform.position - (Vector2) owner.transform.position).sqrMagnitude <=
               AggroMaxDistance * AggroMaxDistance;
    }

    /// <summary>
    /// Whether the enemy currently targets its last attacker and that target must not be replaced by the
    /// acquisition hooks.
    /// </summary>
    private static bool IsPinnedByLastHit(GameObject owner, GameObject? approvedTarget) {
        var mode = GetAggroMode();
        return approvedTarget != null && IsAggroSceneHost() &&
               TryGetValidLastAttacker(owner, mode, out var lastAttacker) && lastAttacker == approvedTarget;
    }

    /// <summary>
    /// Gets the acquiring alert ranges of an enemy (cached).
    /// </summary>
    private static AlertRange[] GetAcquiringAlertRanges(GameObject owner) {
        var id = owner.GetInstanceID();
        if (EnemyAlertRanges.TryGetValue(id, out var cached) && Time.unscaledTime - cached.Time < AlertRangeCacheSeconds) {
            return cached.Ranges;
        }

        var all = owner.GetComponentsInChildren<AlertRange>(true);
        var list = new List<AlertRange>(all.Length);
        foreach (var range in all) {
            if (range != null && CanAcquireMultiplayerTarget(range)) {
                list.Add(range);
            }
        }

        var ranges = list.ToArray();
        EnemyAlertRanges[id] = (ranges, Time.unscaledTime);
        return ranges;
    }

    /// <summary>
    /// Whether a player is a valid closest-target candidate: alive, and inside (with line of sight) one of the
    /// acquiring alert ranges, or close enough for enemies without alert ranges.
    /// </summary>
    private static bool IsClosestCandidate(GameObject owner, GameObject player, AlertRange[] ranges) {
        if (!IsEligibleAggroPlayer(owner, player)) {
            return false;
        }

        if (ranges.Length == 0) {
            return true;
        }

        foreach (var range in ranges) {
            if (range != null && IsPlayerInsideAlertRange(range, player) &&
                HasLineOfSightToAlertRangeTarget(range, player)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Periodically re-evaluates the approved target of every enemy of the scene host according to the aggro mode.
    /// </summary>
    private static void RefreshEnemyAggroTargets() {
        var mode = GetAggroMode();
        if (mode == AggroMode.Vanilla || !IsAggroSceneHost()) {
            return;
        }

        var players = PlayerTargetRegistry.GetTrackedPlayers();
        if (players.Count == 0) {
            return;
        }

        foreach (var entity in _entityManagerInstance!.ActiveEntities) {
            var host = entity?.Object.Host;
            if (host == null || !host.activeInHierarchy) {
                continue;
            }

            var owner = GetEnemyTargetOwner(host);
            if (owner == null) {
                continue;
            }

            var healthManager = owner.GetComponent<HealthManager>();
            if (healthManager == null || healthManager.isDead) {
                continue;
            }

            RefreshEnemyAggroTarget(owner, mode, players);
        }
    }

    private static void RefreshEnemyAggroTarget(GameObject owner, AggroMode mode, List<GameObject> players) {
        EnemyApprovedTargets.TryGetValue(owner.GetInstanceID(), out var current);
        if (current != null && (!current.activeInHierarchy || PlayerTargetRegistry.IsPlayerDead(current))) {
            current = null;
        }

        GameObject? desired = null;
        var reason = AggroReasonClosest;

        if (TryGetValidLastAttacker(owner, mode, out var lastAttacker)) {
            desired = lastAttacker;
            reason = AggroReasonLastHit;
        } else {
            var ranges = GetAcquiringAlertRanges(owner);
            var ownerPosition = (Vector2) owner.transform.position;

            GameObject? nearest = null;
            var nearestDistance = float.PositiveInfinity;
            foreach (var player in players) {
                if (!IsClosestCandidate(owner, player, ranges)) {
                    continue;
                }

                var distance = ((Vector2) player.transform.position - ownerPosition).sqrMagnitude;
                if (distance < nearestDistance) {
                    nearestDistance = distance;
                    nearest = player;
                }
            }

            if (nearest != null && nearest != current) {
                if (current == null) {
                    // Enemies with alert ranges acquire through their ranges; only enemies without
                    // (such as most bosses) are given a target here.
                    if (ranges.Length == 0) {
                        desired = nearest;
                        reason = AggroReasonAcquire;
                    }
                } else if (!IsClosestCandidate(owner, current, ranges)) {
                    desired = nearest;
                } else {
                    var currentDistance = ((Vector2) current.transform.position - ownerPosition).sqrMagnitude;
                    if (nearestDistance + TargetSwitchDistanceBias < currentDistance &&
                        nearestDistance < currentDistance * AggroSwitchSquaredDistanceFactor) {
                        desired = nearest;
                    }
                }
            }
        }

        if (desired != null && desired != current) {
            SetApprovedEnemyTarget(owner, desired, reason);
        }
    }

    /// <summary>
    /// Stores the approved target of an enemy and logs <c>enemy_target_changed</c> when it changed.
    /// </summary>
    private static void SetApprovedEnemyTarget(GameObject owner, GameObject target, string? reason) {
        EnemyApprovedTargets.TryGetValue(owner.GetInstanceID(), out var previous);
        EnemyApprovedTargets[owner.GetInstanceID()] = target;

        if (previous == target) {
            return;
        }

        reason ??= previous == null ? AggroReasonAcquire : AggroReasonClosest;
        LogEnemyTargetChanged(owner, previous, target, reason);
    }

    private static void LogEnemyTargetChanged(GameObject owner, GameObject? previous, GameObject target, string reason) {
        int? ssmpId = null;
        if (_entityManagerInstance != null) {
            foreach (var entity in _entityManagerInstance.ActiveEntities) {
                var host = entity?.Object.Host;
                if (host != null && (host == owner || owner.transform.IsChildOf(host.transform) ||
                                     host.transform.IsChildOf(owner.transform))) {
                    ssmpId = entity!.Id;
                    break;
                }
            }
        }

        var position = (Vector2) owner.transform.position;
        TargetChangedLog.Log(
            ("object", owner.name),
            ("ssmpId", ssmpId),
            ("newTargetPlayer", GetAggroPlayerName(target)),
            ("newTargetId", GetAggroPlayerId(target)),
            ("previousTargetPlayer", previous != null ? GetAggroPlayerName(previous) : null),
            ("reason", reason),
            ("mode", GetAggroMode().ToString()),
            ("distance", System.Math.Round(((Vector2) target.transform.position - position).magnitude, 1))
        );
    }

    private static string GetAggroPlayerName(GameObject player) {
        return PlayerTargetRegistry.TryGetRemotePlayerInfo(player, out _, out var name)
            ? name
            : _aggroLocalUsername?.Invoke() ?? "local";
    }

    /// <summary>
    /// The player ID of a target, or -1 for the local player.
    /// </summary>
    private static int GetAggroPlayerId(GameObject player) {
        return PlayerTargetRegistry.TryGetRemotePlayerInfo(player, out var id, out _) ? id : -1;
    }
}
