// Part of SSMP. First written by contributors of the original project on its entity-sync branch,
// modified in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-12-20: An enemy pinned by the last hit keeps its target when another player is in range
// 2026-12-22: Range and sight checks of room objects, NPCs, traps and wall lanterns see players again
// 2026-12-22: Range checks test collider shape and also work before an enemy has a target
// 2026-12-22 to 2026-12-23: Fixed when Shakra's and Garmond's duels end with several players
// 2026-12-25: Duel losers and players outside a running arena are ignored by detection
// 2026-12-25: Manhunt: hunters in fights, boss rooms and enemy targeting; who counts for health scaling
// 2026-12-29: A downed or dead player is not picked as the target of an enemy

using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Contains multiplayer-aware player detection patches for enemy AI and PlayMaker actions.
/// </summary>
internal partial class GamePatcher {
    /// <summary>
    /// AlertRange line-of-sight mode value that uses the alert range object's own transform as the sight origin.
    /// </summary>
    private const int AlertRangeLineOfSightSelf = 1;

    /// <summary>
    /// AlertRange line-of-sight mode value that uses the alert range object's parent or initial parent as the sight origin.
    /// </summary>
    private const int AlertRangeLineOfSightParent = 2;

    /// <summary>
    /// Unity layer mask used for terrain obstruction checks during enemy line-of-sight tests.
    /// </summary>
    private const int TerrainLayerMask = 256;

    /// <summary>
    /// Reflected private field storing the AlertRange line-of-sight mode.
    /// </summary>
    private static readonly FieldInfo? AlertRangeLineOfSightField =
        typeof(AlertRange).GetField("lineOfSight", InstanceNonPublicFlags);

    /// <summary>
    /// Reflected private field storing the original parent transform used by AlertRange line-of-sight checks.
    /// </summary>
    private static readonly FieldInfo? AlertRangeInitialParentField =
        typeof(AlertRange).GetField("initialParent", InstanceNonPublicFlags);

    /// <summary>
    /// Reflected private field storing the alert ranges tracked by a LineOfSightDetector.
    /// </summary>
    private static readonly FieldInfo? LineOfSightDetectorAlertRangesField =
        typeof(LineOfSightDetector).GetField("alertRanges", InstanceNonPublicFlags);

    /// <summary>
    /// Reflected private field storing whether a LineOfSightDetector can currently see the hero.
    /// </summary>
    private static readonly FieldInfo? LineOfSightDetectorCanSeeHeroField =
        typeof(LineOfSightDetector).GetField("canSeeHero", InstanceNonPublicFlags);

    /// <summary>
    /// Hook for overriding the PlayMaker GetHero action with the enemy-approved multiplayer target.
    /// </summary>
    private Hook? _getHeroOnEnterHook;

    /// <summary>
    /// Hook for replacing AlertRange hero checks with multiplayer-aware approved-target checks.
    /// </summary>
    private Hook? _alertRangeIsHeroInRangeHook;

    /// <summary>
    /// Hook for replacing LineOfSightDetector visibility updates with approved-target visibility checks.
    /// </summary>
    private Hook? _lineOfSightDetectorUpdateHook;

    /// <summary>
    /// Alert range name fragments that identify ranges which may validate an existing approved target,
    /// but must not acquire or switch to a new target.
    /// </summary>
    private static readonly string[] NonAcquiringAlertRangeNameParts = [
        "Chomp",
        "Unalert",
        "Hit"
    ];

    /// <summary>
    /// Cache mapping AlertRange instances to their non-acquiring status to avoid native string name allocations.
    /// </summary>
    private static readonly ConditionalWeakTable<AlertRange, BoxedBool> NonAcquiringAlertRanges = [];

    /// <summary>
    /// Cache mapping AlertRange instances to their CachedCollider to avoid frame-by-frame GetComponent allocations.
    /// Uses ConditionalWeakTable to prevent memory leaks from keeping alive AlertRange instances that should be GC'ed.
    /// </summary>
    private static readonly ConditionalWeakTable<AlertRange, CachedCollider> AlertColliderCache = [];

    /// <summary>
    /// Cache mapping player GameObjects to their CachedPlayerInfo to avoid frame-by-frame native calls.
    /// Uses ConditionalWeakTable to prevent memory leaks from keeping alive player GameObjects.
    /// </summary>
    private static readonly ConditionalWeakTable<GameObject, CachedPlayerInfo> PlayerInfoCache = [];

    /// <summary>
    /// Registers detection-specific hooks.
    /// </summary>
    private void RegisterDetectionHooks() {
        _getHeroOnEnterHook = new Hook(
            typeof(GetHero).GetMethod("OnEnter", InstancePublicFlags),
            OnGetHeroOnEnter
        );

        _alertRangeIsHeroInRangeHook = new Hook(
            typeof(AlertRange).GetMethod("IsHeroInRange", InstancePublicFlags | InstanceNonPublicFlags)!,
            OnAlertRangeIsHeroInRange
        );

        _lineOfSightDetectorUpdateHook = new Hook(
            typeof(LineOfSightDetector).GetMethod("Update", InstancePublicFlags | InstanceNonPublicFlags)!,
            OnLineOfSightDetectorUpdate
        );
    }

    /// <summary>
    /// Disposes detection-specific hooks.
    /// </summary>
    private void DisposeDetectionHooks() {
        _getHeroOnEnterHook?.Dispose();
        _getHeroOnEnterHook = null;

        _alertRangeIsHeroInRangeHook?.Dispose();
        _alertRangeIsHeroInRangeHook = null;

        _lineOfSightDetectorUpdateHook?.Dispose();
        _lineOfSightDetectorUpdateHook = null;
    }

    /// <summary>
    /// Overrides the PlayMaker <see cref="GetHero"/> action to resolve the enemy-approved tracked player when possible.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The action instance being executed.</param>
    private static void OnGetHeroOnEnter(Action<GetHero> orig, GetHero self) {
        if (self.storeResult == null) {
            orig(self);
            return;
        }

        var requester = self.Fsm?.GameObject;
        if (requester != null && requester.GetComponentInParent<HealthManager>() != null) {
            var approvedTarget = GetApprovedEnemyTarget(requester);
            if (approvedTarget == null) {
                orig(self);
                return;
            }

            self.storeResult.Value = approvedTarget;
            self.Finish();
            return;
        }

        orig(self);
    }

    /// <summary>
    /// Replaces the hero-only alert-range check with tracked-player evaluation scoped to this alert range.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The alert range being queried.</param>
    /// <returns>True when the relevant tracked player is inside this alert range and visible; otherwise false.</returns>
    private static bool OnAlertRangeIsHeroInRange(Func<AlertRange, bool> orig, AlertRange self) {
        if (IsDuelExit(self)) return AreAllPlayersInside(self);
        // Garmond gives up her spar when the player is gone: one who is far back must not end it for the fighters
        var hero = HeroController.instance;
        var localSitsOut = hero != null && (PlayerTargetRegistry.SitsOut(hero.gameObject) ||
                                             Arena.HuntFights.Unaimed(self.gameObject, hero.gameObject));
        if (IsSparRange(self)) {
            if (!localSitsOut && orig(self) || IsLivingPlayerInside(self)) return true;

            return IsSparRangeHeld() && !IsAskedInCircles();
        }

        // The native flag knows only the hero of this game, who has lost: an enemy's range holds who still fights
        if (localSitsOut && self.GetComponentInParent<HealthManager>(true) != null) {
            var fighting = GetNearestPlayerInsideAlertRange(self);
            return fighting != null && HasLineOfSightToAlertRangeTarget(self, fighting);
        }

        var owner = GetEnemyTargetOwner(self.gameObject);
        if (owner == null) {
            // A detached/stale AlertRange can survive after its enemy hierarchy is rebuilt. Resolve
            // the tracked player's actual overlap directly; the native hero flag may belong to a
            // different scene instance or may not be updated for this detached range.
            var detachedRangeTarget = GetNearestPlayerInsideAlertRange(self);
            if (detachedRangeTarget != null && HasLineOfSightToAlertRangeTarget(self, detachedRangeTarget)) {
                return true;
            }

            return orig(self);
        }

        // Ranges of the room (boss scenes, NPCs, traps) belong to no enemy: nobody is ever approved as their target.
        // An entity is run by the scene host for everyone, everything else runs in each game for its own player
        if (self.GetComponentInParent<HealthManager>(true) == null) {
            if (orig(self) || IsValidTargetForAlertRange(self, GetApprovedEnemyTarget(owner))) return true;
            if (!self.isActiveAndEnabled || !IsEntityOwner(owner) && !IsEntitySpawner(self)) return false;

            var nearest = GetNearestPlayerInsideAlertRange(self);
            return nearest != null && HasLineOfSightToAlertRangeTarget(self, nearest);
        }

        var approvedTarget = GetApprovedEnemyTarget(owner, false);

        if (!CanAcquireMultiplayerTarget(self)) {
            // Before the enemy has a target it is whoever is there, as in the game (an enemy whose only range is a
            // "Chomp" or "Hit" one never attacked)
            return IsValidTargetForAlertRange(
                self,
                approvedTarget != null || !self.isActiveAndEnabled ? approvedTarget : GetNearestPlayerInsideAlertRange(self)
            );
        }

        var candidateTarget = GetNearestPlayerInsideAlertRange(self);
        var approvedTargetIsValid = IsValidTargetForAlertRange(self, approvedTarget);
        if (candidateTarget != null &&
            HasLineOfSightToAlertRangeTarget(self, candidateTarget) &&
            (approvedTarget == null || (!approvedTargetIsValid && !IsPinnedByLastHit(owner, approvedTarget)) ||
             ShouldSwitchApprovedTarget(owner, approvedTarget, candidateTarget))) {
            ApproveEnemyTarget(owner, candidateTarget);
            return true;
        }

        return approvedTargetIsValid;
    }

    /// <summary>
    /// Shakra gives up her duel when the player has been in this range at the door for three seconds. One player who
    /// comes in or waits there must not end it for the one who fights her.
    /// </summary>
    private static bool IsDuelExit(AlertRange range) {
        if (!DuelExits.TryGetValue(range, out var known)) {
            known = new BoxedBool {
                Value = range.name == "Unalert Range" && range.gameObject.scene.name.StartsWith(
                    "Greymoor_08", StringComparison.Ordinal
                )
            };
            DuelExits.Add(range, known);
        }

        return known.Value;
    }

    private static readonly ConditionalWeakTable<AlertRange, BoxedBool> DuelExits = new();

    /// <summary>How long a living player in the room has to come into the range after a fighter is gone.</summary>
    private const float SparGraceSeconds = 10f;

    private static float _sparHeldUntil;

    /// <summary>
    /// A fighter of the duel is gone, or this game has just taken it over: the duel does not end for an empty range
    /// right away while somebody who lives is in the room. One who is in the range is in the fight as always.
    /// </summary>
    internal static void HoldSparRange() => _sparHeldUntil = Time.unscaledTime + SparGraceSeconds;

    private static bool IsSparRangeHeld() => Time.unscaledTime < _sparHeldUntil &&
                                             PlayerTargetRegistry.GetTrackedPlayers().Any(
                                                 p => p != null && !PlayerTargetRegistry.IsPlayerDead(p)
                                             );

    private static int _heldFrame;
    private static int _heldAsks;

    /// <summary>
    /// Garmond's chase turns where the floor ends and asks this range on every turn. With nobody in it and the player
    /// out of her reach, the hold kept her turning within one frame until the game switched her script off.
    /// </summary>
    private static bool IsAskedInCircles() {
        if (_heldFrame != Time.frameCount) {
            _heldFrame = Time.frameCount;
            _heldAsks = 0;
        }

        if (++_heldAsks <= 8) return false;

        SSMP.Util.TestEventLog.Log("duel_range_hold_dropped", ("asks", _heldAsks));
        return true;
    }

    private static bool IsSparRange(AlertRange range) =>
        range.name == "Spar Unalert Range" &&
        range.gameObject.scene.name.StartsWith("Library_09", StringComparison.Ordinal);

    /// <summary>
    /// Whether any player who lives is in the range. Not only the nearest: that may be the one who just lost, who
    /// lies where they fell, and the fighter behind them would not count.
    /// </summary>
    internal static bool IsLivingPlayerInside(AlertRange range) {
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player != null && IsPlayerInsideAlertRange(range, player) &&
                !PlayerTargetRegistry.IsPlayerDead(player)) {
                return true;
            }
        }

        return false;
    }

    private static bool AreAllPlayersInside(AlertRange range) {
        var any = false;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player == null || !player.activeInHierarchy) continue;
            // Who sits out a lost duel only watches: they must not hold up the end for who walks out of it
            if (PlayerTargetRegistry.SittingOut?.Invoke(player) == true) continue;
            if (!IsPlayerInsideAlertRange(range, player)) return false;

            any = true;
        }

        return any;
    }

    /// <summary>
    /// Whether the owner of a range is in the entity registry. Kept per object: room ranges are asked every frame.
    /// </summary>
    private static bool IsEntityOwner(GameObject owner) {
        if (!EntityOwners.TryGetValue(owner, out var known)) {
            known = new BoxedBool { Value = EntityRegistry.TryGetEntry(owner, out _) };
            EntityOwners.Add(owner, known);
        }

        return known.Value;
    }

    private static readonly ConditionalWeakTable<GameObject, BoxedBool> EntityOwners = new();

    /// <summary>
    /// Whether the range belongs to a room object that is no entity but makes some: the wall lanterns with the hovering
    /// flames. Only those of the scene host exist, so his lantern has to see everybody.
    /// </summary>
    private static bool IsEntitySpawner(AlertRange range) {
        if (!EntitySpawners.TryGetValue(range, out var known)) {
            known = new BoxedBool();
            for (var t = range.transform; t != null && !known.Value; t = t.parent) {
                known.Value = t.name.StartsWith("Wisp Flame Lantern", StringComparison.Ordinal);
            }

            EntitySpawners.Add(range, known);
        }

        return known.Value;
    }

    private static readonly ConditionalWeakTable<AlertRange, BoxedBool> EntitySpawners = new();

    /// <summary>
    /// Determines whether a previously approved target is still valid for a specific alert range.
    /// </summary>
    /// <param name="alertRange">The alert range to validate against.</param>
    /// <param name="target">The approved target to validate.</param>
    /// <returns>
    /// <see langword="true"/> when the target is inside the alert range and visible; otherwise
    /// <see langword="false"/>.
    /// </returns>
    private static bool IsValidTargetForAlertRange(AlertRange alertRange, GameObject? target) {
        return target != null &&
               IsPlayerInsideAlertRange(alertRange, target) &&
               HasLineOfSightToAlertRangeTarget(alertRange, target);
    }

    /// <summary>
    /// Recomputes line-of-sight against the enemy-approved tracked player instead of the local hero singleton.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The detector being updated.</param>
    private static void OnLineOfSightDetectorUpdate(Action<LineOfSightDetector> orig, LineOfSightDetector self) {
        // Not part of an enemy: no target is ever approved, the game's own check is right (its ranges are ours)
        if (self.GetComponentInParent<HealthManager>(true) == null) {
            orig(self);
            return;
        }

        var target = GetNearestVisiblePlayer(self);
        var canSeeHero = false;

        if (target != null) {
            var origin = (Vector2) self.transform.position;
            var targetPosition = (Vector2) GetTargetAimPosition(target);
            var direction = targetPosition - origin;

            canSeeHero = direction.sqrMagnitude > 0f &&
                         !Helper.Raycast2D(origin, direction.normalized, direction.magnitude, TerrainLayerMask);

            Debug.DrawLine(origin, targetPosition, canSeeHero ? Color.green : Color.yellow);
        }

        LineOfSightDetectorCanSeeHeroField?.SetValue(self, canSeeHero);
    }

    /// <summary>
    /// Resolves the transform used as the line-of-sight origin for an alert range.
    /// </summary>
    /// <param name="alertRange">The alert range to inspect.</param>
    /// <returns>The transform to use for line-of-sight checks, or null if none applies.</returns>
    private static Transform? GetAlertRangeLineOfSightOrigin(AlertRange alertRange) {
        var lineOfSight = (int?) AlertRangeLineOfSightField?.GetValue(alertRange) ?? 0;
        return lineOfSight switch {
            AlertRangeLineOfSightSelf => alertRange.transform,
            AlertRangeLineOfSightParent => alertRange.transform.parent
                ? alertRange.transform.parent
                : AlertRangeInitialParentField?.GetValue(alertRange) as Transform,
            _ => null
        };
    }

    /// <summary>
    /// Finds or acquires the visible tracked player for a line-of-sight detector.
    /// </summary>
    /// <param name="detector">The detector requesting a target.</param>
    /// <returns>The approved or newly acquired target if visible; otherwise null.</returns>
    private static GameObject? GetNearestVisiblePlayer(LineOfSightDetector detector) {
        var approvedTarget = GetApprovedEnemyTarget(detector.gameObject, false);

        if (LineOfSightDetectorAlertRangesField?.GetValue(detector) is not AlertRange[] alertRanges ||
            alertRanges.Length == 0) {
            // Without ranges the game looks for the player at any distance
            return approvedTarget != null ? approvedTarget : GetNearestTrackedPlayer(detector.gameObject);
        }

        var owner = GetEnemyTargetOwner(detector.gameObject);
        if (approvedTarget == null) {
            GameObject? candidateTarget = null;
            var candidateDistance = float.PositiveInfinity;

            foreach (var alertRange in alertRanges) {
                if (alertRange == null || !CanAcquireMultiplayerTarget(alertRange)) {
                    continue;
                }

                var target = GetNearestPlayerInsideAlertRange(alertRange);
                if (target == null || !HasLineOfSightToAlertRangeTarget(alertRange, target)) {
                    continue;
                }

                var distance = ((Vector2) detector.transform.position - (Vector2) target.transform.position)
                    .sqrMagnitude;
                if (distance >= candidateDistance) {
                    continue;
                }

                candidateDistance = distance;
                candidateTarget = target;
            }

            if (candidateTarget != null && owner != null) {
                ApproveEnemyTarget(owner, candidateTarget);
            }

            return candidateTarget;
        }

        foreach (var alertRange in alertRanges) {
            if (alertRange == null) {
                continue;
            }

            if (IsValidTargetForAlertRange(alertRange, approvedTarget)) {
                return approvedTarget;
            }
        }

        if (owner != null) {
            EnemyApprovedTargets.Remove(owner.GetInstanceID());
        }

        return null;
    }

    /// <summary>
    /// Finds the nearest tracked player at any distance.
    /// </summary>
    private static GameObject? GetNearestTrackedPlayer(GameObject enemy) {
        var position = (Vector2) enemy.transform.position;
        GameObject? nearest = null;
        var nearestDistance = float.PositiveInfinity;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player == null || !player.activeInHierarchy || PlayerTargetRegistry.IsPlayerDead(player) ||
                Arena.ArenaSync.ShutsOut(enemy, player)) continue;

            var distance = (position - (Vector2) player.transform.position).sqrMagnitude;
            if (distance >= nearestDistance) continue;

            nearestDistance = distance;
            nearest = player;
        }

        return nearest;
    }

    /// <summary>
    /// Finds the nearest tracked player that is physically inside the supplied alert range.
    /// </summary>
    /// <param name="alertRange">The alert range to test.</param>
    /// <returns>The nearest valid player inside the alert range, or <see langword="null"/>.</returns>
    private static GameObject? GetNearestPlayerInsideAlertRange(AlertRange alertRange) {
        GameObject? bestPlayer = null;
        var bestDistance = float.PositiveInfinity;

        var players = PlayerTargetRegistry.GetTrackedPlayers();
        foreach (var player in players) {
            if (player == null || PlayerTargetRegistry.IsPlayerDead(player) ||
                Arena.ArenaSync.ShutsOut(alertRange.gameObject, player)) {
                continue;
            }

            if (!IsPlayerInsideAlertRange(alertRange, player)) {
                continue;
            }

            var distance = ((Vector2) alertRange.transform.position - (Vector2) player.transform.position).sqrMagnitude;
            if (distance >= bestDistance) {
                continue;
            }

            bestDistance = distance;
            bestPlayer = player;
        }

        return bestPlayer;
    }


    /// <summary>
    /// Determines whether a tracked player should be considered inside the supplied alert range.
    /// </summary>
    /// <param name="alertRange">The alert range to test against.</param>
    /// <param name="player">The tracked player object to test.</param>
    /// <returns>
    /// <see langword="true"/> when the player is already tracked by the vanilla alert range or one of its colliders
    /// overlaps the alert range collider; otherwise <see langword="false"/>.
    /// </returns>
    private static bool IsPlayerInsideAlertRange(AlertRange alertRange, GameObject player) {
        if (player == null || !player.activeInHierarchy) {
            return false;
        }

        if (alertRange.InsideGameObjects.Contains(player)) {
            return true;
        }

        if (!AlertColliderCache.TryGetValue(alertRange, out var cached)) {
            cached = new CachedCollider { Collider = alertRange.GetComponent<Collider2D>() };
            AlertColliderCache.Add(alertRange, cached);
        }

        var alertCollider = cached.Collider;
        if (alertCollider == null || !alertCollider.enabled) {
            return false;
        }

        var currentFrame = Time.frameCount;

        // Cache alert collider bounds per frame
        if (cached.FrameCount != currentFrame) {
            cached.FrameCount = currentFrame;
            cached.Bounds = alertCollider.bounds;
        }

        var alertBounds = cached.Bounds;

        // Retrieve or create cached player info
        if (!PlayerInfoCache.TryGetValue(player, out var playerInfo)) {
            playerInfo = new CachedPlayerInfo();
            PlayerInfoCache.Add(player, playerInfo);
        }

        // Cache player bounds and position per frame
        if (playerInfo.FrameCount != currentFrame) {
            playerInfo.FrameCount = currentFrame;
            playerInfo.Position = player.transform.position;

            var colliders = PlayerTargetRegistry.GetPlayerColliders(player);
            if (playerInfo.ColliderBounds.Length != colliders.Length) {
                playerInfo.ColliderBounds = new Bounds[colliders.Length];
            }

            for (int i = 0; i < colliders.Length; i++) {
                var col = colliders[i];
                if (col != null && col.enabled) {
                    playerInfo.ColliderBounds[i] = col.bounds;
                } else {
                    playerInfo.ColliderBounds[i] = default;
                }
            }
        }

        // Check collider intersections using cached bounds in 2D
        var playerColliders = PlayerTargetRegistry.GetPlayerColliders(player);
        for (var i = 0; i < playerInfo.ColliderBounds.Length; i++) {
            var playerBounds = playerInfo.ColliderBounds[i];
            if (playerBounds.extents is { x: 0f, y: 0f }) {
                continue;
            }

            // 2D box intersection check (ignores Z)
            if (alertBounds.min.x <= playerBounds.max.x && alertBounds.max.x >= playerBounds.min.x &&
                alertBounds.min.y <= playerBounds.max.y && alertBounds.max.y >= playerBounds.min.y) {
                // The bounds are the shape only for a box; a round or polygon range reached far past its edge
                if (alertCollider is BoxCollider2D ||
                    i < playerColliders.Length && playerColliders[i] != null &&
                    alertCollider.Distance(playerColliders[i]).isOverlapped) {
                    return true;
                }
            }
        }

        // Fallback check (only if player position is inside the alert bounds in 2D)
        var playerPos = playerInfo.Position;
        if (playerPos.x >= alertBounds.min.x && playerPos.x <= alertBounds.max.x &&
            playerPos.y >= alertBounds.min.y && playerPos.y <= alertBounds.max.y) {
            return alertCollider.OverlapPoint(playerPos);
        }

        return false;
    }

    /// <summary>
    /// Gets the best available target position for sight checks.
    /// </summary>
    /// <param name="target">The target object to inspect.</param>
    /// <returns>The center of the target collider when available; otherwise the target transform position.</returns>
    private static Vector3 GetTargetAimPosition(GameObject target) {
        var collider = target.GetComponentInChildren<Collider2D>();
        return collider != null ? collider.bounds.center : target.transform.position;
    }

    /// <summary>
    /// Determines whether an alert range is allowed to acquire and approve a new multiplayer target.
    /// </summary>
    /// <param name="alertRange">The alert range to inspect.</param>
    /// <returns>
    /// <see langword="true"/> when the range belongs to an enemy detection setup and may acquire a target;
    /// otherwise <see langword="false"/>.
    /// </returns>
    private static bool CanAcquireMultiplayerTarget(AlertRange alertRange) {
        if (alertRange == null || !alertRange.isActiveAndEnabled) {
            return false;
        }

        if (alertRange.GetComponentInParent<HealthManager>() == null) {
            return false;
        }

        if (NonAcquiringAlertRanges.TryGetValue(alertRange, out var boxed)) {
            return !boxed.Value;
        }

        var owner = GetEnemyTargetOwner(alertRange.gameObject);
        EntityRegistryEntry? entry = null;
        if (owner != null) {
            EntityRegistry.TryGetEntry(owner, out entry);
        }

        var isNonAcquiring = false;
        if (entry is { NonAcquiringRanges: not null }) {
            foreach (var blockedNamePart in entry.NonAcquiringRanges) {
                if (alertRange.name.Contains(blockedNamePart, StringComparison.OrdinalIgnoreCase)) {
                    isNonAcquiring = true;
                    break;
                }
            }
        } else {
            isNonAcquiring = IsNonAcquiringAlertRangeName(alertRange.name);
        }

        NonAcquiringAlertRanges.Add(alertRange, new BoxedBool { Value = isNonAcquiring });

        return !isNonAcquiring;
    }

    /// <summary>
    /// Determines whether an alert range name belongs to a range that should only validate an existing target,
    /// not acquire a new one.
    /// </summary>
    /// <param name="rangeName">The alert range object name.</param>
    /// <returns>
    /// <see langword="true"/> when the range should not acquire a new multiplayer target; otherwise
    /// <see langword="false"/>.
    /// </returns>
    private static bool IsNonAcquiringAlertRangeName(string rangeName) {
        foreach (var blockedNamePart in NonAcquiringAlertRangeNameParts) {
            if (rangeName.Contains(blockedNamePart, StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether the alert range has line of sight to a target when line-of-sight checks are enabled.
    /// </summary>
    /// <param name="alertRange">The alert range performing the check.</param>
    /// <param name="target">The target to check visibility against.</param>
    /// <returns>
    /// <see langword="true"/> when line of sight is not required or the target is visible; otherwise
    /// <see langword="false"/>.
    /// </returns>
    private static bool HasLineOfSightToAlertRangeTarget(AlertRange alertRange, GameObject target) {
        if (!alertRange.ChecksLineOfSight) {
            return true;
        }

        var origin = GetAlertRangeLineOfSightOrigin(alertRange);
        if (origin == null) {
            return false;
        }

        var targetPosition = GetTargetAimPosition(target);
        return !Helper.LineCast2DHit(origin.position, targetPosition, TerrainLayerMask, out _);
    }
}

/// <summary>
/// A wrapper class for boolean values to allow storing them in a ConditionalWeakTable.
/// </summary>
internal class BoxedBool {
    /// <summary>
    /// The wrapped boolean value.
    /// </summary>
    public bool Value;
}

/// <summary>
/// A wrapper class for Collider2D references to allow caching them in a ConditionalWeakTable.
/// </summary>
internal class CachedCollider {
    /// <summary>
    /// The cached Collider2D reference, which may be null if none is attached.
    /// </summary>
    public Collider2D? Collider;

    /// <summary>
    /// The frame number when the bounds were last updated.
    /// </summary>
    public int FrameCount = -1;

    /// <summary>
    /// The cached bounds of the collider.
    /// </summary>
    public Bounds Bounds;
}

/// <summary>
/// A cache container for player bounds and position to avoid native property access calls within a frame.
/// </summary>
internal class CachedPlayerInfo {
    /// <summary>
    /// The frame number when the player info was last cached.
    /// </summary>
    public int FrameCount = -1;

    /// <summary>
    /// The cached bounds of the player's colliders.
    /// </summary>
    public Bounds[] ColliderBounds = [];

    /// <summary>
    /// The cached transform position of the player.
    /// </summary>
    public Vector3 Position;
}
