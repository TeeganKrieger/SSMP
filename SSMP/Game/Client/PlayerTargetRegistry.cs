// Part of SSMP. First written by contributors of the original project on its entity-sync branch,
// modified in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-12-20: Remote players are tracked with ID, name and recent deaths, for aggro targeting
// 2026-12-24: A downed player who gets up is no longer treated as dead
// 2026-12-25: Players sitting out a lost duel count as dead for targeting
// 2026-12-25: a character dead in a Steel Soul run is no target of enemies
// 2026-12-27: A registered remote player can be renamed
// 2026-12-26: The remote players of the scene can be listed

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Tracks remote player objects that can be targeted by host-side enemy FSMs.
/// </summary>
internal static class PlayerTargetRegistry {
    private static readonly HashSet<GameObject> RemotePlayerObjects = [];
    private static readonly List<GameObject> TrackedPlayersCache = [];

    /// <summary>
    /// Cached collider arrays per remote player root GameObject to avoid dynamic allocations.
    /// </summary>
    private static readonly Dictionary<GameObject, Collider2D[]> PlayerCollidersCache = new();

    /// <summary>
    /// Registers a spawned remote player root object for targeting.
    /// </summary>
    /// <param name="playerObject">The remote player root object.</param>
    /// <param name="playerId">The ID of the remote player, or <see cref="ushort.MaxValue"/> if unknown.</param>
    /// <param name="username">The name of the remote player.</param>
    public static void RegisterRemotePlayer(
        GameObject playerObject,
        ushort playerId = ushort.MaxValue,
        string username = ""
    ) {
        RemotePlayerObjects.Add(playerObject);
        RemotePlayerInfo[playerObject] = (playerId, username);
        if (playerId != ushort.MaxValue) {
            RemotePlayerById[playerId] = playerObject;
            RemotePlayerDeathTimes.Remove(playerId);
        }

        PlayerCollidersCache[playerObject] = playerObject.GetComponentsInChildren<Collider2D>(true);
    }

    /// <summary>A remote player has a new name.</summary>
    public static void RenameRemotePlayer(ushort playerId, string username) {
        if (RemotePlayerById.TryGetValue(playerId, out var playerObject)) {
            RemotePlayerInfo[playerObject] = (playerId, username);
        }
    }

    /// <summary>
    /// Removes a remote player root object from targeting.
    /// </summary>
    /// <param name="playerObject">The remote player root object to remove.</param>
    public static void UnregisterRemotePlayer(GameObject? playerObject) {
        if (playerObject == null) {
            return;
        }

        RemotePlayerObjects.Remove(playerObject);
        PlayerCollidersCache.Remove(playerObject);
        if (RemotePlayerInfo.Remove(playerObject, out var info) &&
            RemotePlayerById.TryGetValue(info.Id, out var byId) && byId == playerObject) {
            RemotePlayerById.Remove(info.Id);
        }
    }

    /// <summary>
    /// Clears all tracked remote players.
    /// </summary>
    public static void ClearRemotePlayers() {
        RemotePlayerObjects.Clear();
        PlayerCollidersCache.Clear();
        RemotePlayerInfo.Clear();
        RemotePlayerById.Clear();
        RemotePlayerDeathTimes.Clear();
    }

    /// <summary>
    /// ID and name per registered remote player root object.
    /// </summary>
    private static readonly Dictionary<GameObject, (ushort Id, string Name)> RemotePlayerInfo = new();

    /// <summary>
    /// Registered remote player root object per player ID.
    /// </summary>
    private static readonly Dictionary<ushort, GameObject> RemotePlayerById = new();

    /// <summary>
    /// Unscaled time at which a remote player was last reported dead, per player ID.
    /// </summary>
    private static readonly Dictionary<ushort, float> RemotePlayerDeathTimes = new();

    /// <summary>
    /// How long a remote player is considered dead (and thus not targeted by aggro logic) after a death report.
    /// </summary>
    private const float RemoteDeathIgnoreSeconds = 5f;

    /// <summary>The root objects of the remote players in the local scene.</summary>
    public static IEnumerable<GameObject> RemotePlayers => RemotePlayerById.Values;

    /// <summary>
    /// Gets the registered root object of a remote player in the local scene.
    /// </summary>
    /// <param name="playerId">The ID of the remote player.</param>
    /// <returns>The root object, or null if the player is not registered (not in the local scene).</returns>
    public static GameObject? GetRemotePlayerObject(ushort playerId) {
        return RemotePlayerById.TryGetValue(playerId, out var obj) && obj != null ? obj : null;
    }

    /// <summary>
    /// Tries to get the ID and name of a remote player root object.
    /// </summary>
    public static bool TryGetRemotePlayerInfo(GameObject? playerObject, out ushort id, out string name) {
        if (playerObject != null && RemotePlayerInfo.TryGetValue(playerObject, out var info)) {
            id = info.Id;
            name = info.Name;
            return true;
        }

        id = ushort.MaxValue;
        name = "";
        return false;
    }

    /// <summary>
    /// Records that a remote player died, so that aggro logic stops preferring that player for a short time.
    /// </summary>
    public static void MarkRemotePlayerDead(ushort playerId) {
        RemotePlayerDeathTimes[playerId] = Time.unscaledTime;
    }

    /// <summary>A downed player got up.</summary>
    public static void ClearRemotePlayerDead(ushort playerId) {
        RemotePlayerDeathTimes.Remove(playerId);
    }

    /// <summary>Who sits out a duel they have lost (<c>DuelLossSync</c>): no target, like the dead.</summary>
    public static Func<GameObject, bool>? SittingOut;

    /// <summary>Whether anybody sits out, to spare the frames in which nobody does.</summary>
    public static Func<bool>? AnySittingOut;

    /// <summary>Whether this player sits out a lost duel.</summary>
    public static bool SitsOut(GameObject player) => AnySittingOut?.Invoke() == true && SittingOut?.Invoke(player) == true;

    /// <summary>Whether a remote player's character is dead in a Steel Soul run, for targets and health scaling.</summary>
    public static Func<ushort, bool>? DeadForGood;

    /// <summary>
    /// Whether the given tracked player root is known to be dead (local hero state or a recent remote death report).
    /// </summary>
    public static bool IsPlayerDead(GameObject player) {
        if (SittingOut?.Invoke(player) == true) return true;

        var hero = HeroController.instance;
        if (hero != null && hero.gameObject == player) {
            return hero.cState != null && hero.cState.dead;
        }

        return TryGetRemotePlayerInfo(player, out var id, out _) &&
               (DeadForGood?.Invoke(id) == true ||
                RemotePlayerDeathTimes.TryGetValue(id, out var time) &&
                Time.unscaledTime - time < RemoteDeathIgnoreSeconds);
    }

    /// <summary>
    /// Gets cached colliders for the player GameObject to avoid dynamic GetComponentsInChildren allocations.
    /// </summary>
    public static Collider2D[] GetPlayerColliders(GameObject player) {
        if (PlayerCollidersCache.TryGetValue(player, out var colliders)) {
            return colliders;
        }

        // Fallback (e.g. local player or un-cached remote player)
        colliders = player.GetComponentsInChildren<Collider2D>(true);
        PlayerCollidersCache[player] = colliders;
        return colliders;
    }


    /// <summary>
    /// Walks up the transform hierarchy to find the tracked player root object.
    /// </summary>
    /// <param name="gameObject">The object to inspect.</param>
    /// <returns>The tracked player root if found; otherwise null.</returns>
    public static GameObject? GetTrackedPlayerRoot(GameObject? gameObject) {
        var heroObject = HeroController.instance == null ? null : HeroController.instance.gameObject;

        while (gameObject != null) {
            if (gameObject == heroObject || RemotePlayerObjects.Contains(gameObject)) {
                return gameObject;
            }

            var parent = gameObject.transform.parent;
            gameObject = parent == null ? null : parent.gameObject;
        }

        return null;
    }

    /// <summary>
    /// Gets the nearest tracked player to the given requester object.
    /// </summary>
    /// <param name="requester">The object requesting a target.</param>
    /// <returns>The nearest tracked player if one exists; otherwise null.</returns>
    public static GameObject? GetNearestPlayer(GameObject? requester) {
        var requesterPosition = requester == null
            ? Vector3.zero
            : requester.transform.position;

        return GetNearestPlayer(requesterPosition);
    }

    /// <summary>
    /// Gets the nearest tracked player to the given world position.
    /// </summary>
    /// <param name="requesterPosition">The position to measure from.</param>
    /// <returns>The nearest tracked player if one exists; otherwise null.</returns>
    private static GameObject? GetNearestPlayer(Vector3 requesterPosition) {
        return GetNearestPlayer(requesterPosition, GetTrackedPlayers());
    }

    /// <summary>
    /// Gets the nearest tracked player from a set of candidate objects.
    /// </summary>
    /// <param name="requesterPosition">The position to measure from.</param>
    /// <param name="candidates">The candidate objects to evaluate.</param>
    /// <returns>The nearest tracked player if one exists; otherwise null.</returns>
    private static GameObject? GetNearestPlayer(Vector3 requesterPosition, List<GameObject> candidates) {
        GameObject? nearestPlayer = null;
        var nearestDistanceSqr = float.MaxValue;

        foreach (var playerObject in candidates) {
            if (playerObject == null || !playerObject.activeInHierarchy) {
                continue;
            }

            var distanceSqr = (playerObject.transform.position - requesterPosition).sqrMagnitude;
            if (distanceSqr < nearestDistanceSqr) {
                nearestPlayer = playerObject;
                nearestDistanceSqr = distanceSqr;
            }
        }

        return nearestPlayer;
    }

    /// <summary>
    /// Gets a list of all currently tracked active player root objects.
    /// </summary>
    /// <returns>A pre-allocated list containing the local hero root and active registered remote player roots.</returns>
    public static List<GameObject> GetTrackedPlayers() {
        TrackedPlayersCache.Clear();
        if (HeroController.instance != null) {
            TrackedPlayersCache.Add(HeroController.instance.gameObject);
        }

        foreach (var playerObject in RemotePlayerObjects) {
            if (playerObject != null && playerObject.activeInHierarchy) {
                TrackedPlayersCache.Add(playerObject);
            }
        }

        return TrackedPlayersCache;
    }

    /// <summary>
    /// Determines whether the supplied object represents a vanilla hero, local player, remote tracked player,
    /// or another player-like target that should be eligible for retargeting.
    /// </summary>
    public static bool IsHeroLikeObject(GameObject? obj) {
        if (obj == null) {
            return false;
        }

        return obj.name == "Hero_Hornet(Clone)" ||
               obj.name == "Hero_Hornet" ||
               obj.name == "Player Prefab" ||
               obj.CompareTag("Player") ||
               obj.GetComponent<HeroController>() != null ||
               GetTrackedPlayerRoot(obj) != null;
    }
}
