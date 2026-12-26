// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.Client.Reward;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Remembers on a scene client that a boss of the scene is dying (its death sequence runs on the scene host), so that
/// the prompts on the boss itself or its corpse (the bind prompt of Widow, ...) are not enabled on this client: the
/// scene host is the only one that may interact with the dying boss, everybody else sees it. What the room opens after
/// the fight (the way to the ending, the lift of the Cogwork Dancers) is for every player. See
/// docs/design/boss-rewards.md.
/// </summary>
internal static class BossDeathTracker {
    /// <summary>
    /// Seconds after the death during which its interactions are blocked.
    /// </summary>
    private const float BlockSeconds = 300f;

    /// <summary>
    /// The dying boss and its corpse.
    /// </summary>
    private static readonly System.Collections.Generic.List<Transform> Dying = [];

    private static float _until = -1f;
    private static string _scene = "";

    /// <summary>
    /// Note that a boss died or is dying in the current scene (called on scene clients only).
    /// </summary>
    public static void NoteDying(Transform boss) {
        Dying.RemoveAll(other => other == null);
        if (!Dying.Contains(boss)) Dying.Add(boss);
        _until = Time.unscaledTime + BlockSeconds;
        _scene = SceneManager.GetActiveScene().name;
    }

    /// <summary>
    /// Whether the given object is a boss that was noted as dying, or a part of it.
    /// </summary>
    public static bool IsDying(Object? obj) =>
        obj is GameObject go && go != null && Dying.Exists(boss => boss != null && go.transform.IsChildOf(boss));

    /// <summary>
    /// End the blocking: this player became scene host, so the corpse and its interactions are theirs now.
    /// </summary>
    public static void EndBlocking() => _until = -1f;

    private static readonly System.Collections.Generic.List<Transform> Exempt = [];

    /// <summary>
    /// Exempt the interactions below the given object from blocking: NPCs (local FSM entities) that every player
    /// talks to for a personal reward.
    /// </summary>
    public static void AddExempt(Transform root) => Exempt.Add(root);

    /// <summary>
    /// Whether an interactable must not be enabled on this client.
    /// </summary>
    public static bool IsBlocked(Transform interactable) {
        foreach (var root in Exempt) {
            if (root != null && interactable.IsChildOf(root)) {
                return false;
            }
        }

        // An item, on the body or put out by the room, is for each player to take
        var pickup = interactable.GetComponentInParent<CollectableItemPickup>(true);
        if (pickup != null && BossRewardTable.IsOwnPickup(pickup)) {
            return false;
        }

        if (Time.unscaledTime > _until || SceneManager.GetActiveScene().name != _scene ||
            !Dying.Exists(boss => boss != null && interactable.IsChildOf(boss))) {
            return false;
        }

        TestEventLog.Log("boss_interaction_blocked", ("object", interactable.name), ("scene", _scene));
        return true;
    }

    /// <summary>
    /// Forget the state (disconnect).
    /// </summary>
    public static void Reset() {
        _until = -1f;
        Exempt.Clear();
        Dying.Clear();
    }
}
