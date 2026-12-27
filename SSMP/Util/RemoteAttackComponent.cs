// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-27: Keeps a list of the active marked objects

using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Util;

/// <summary>
/// Marks the GameObject it is attached to as an attack of a remote player.
/// </summary>
internal class RemoteAttackComponent : MonoBehaviour {
    /// <summary>The marked objects that are active.</summary>
    public static readonly HashSet<RemoteAttackComponent> Live = [];

    private void OnEnable() => Live.Add(this);

    private void OnDisable() => Live.Remove(this);

    /// <summary>
    /// Whether the given GameObject is part of an attack of a remote player. Also checks the parents of the object,
    /// since attack objects spawn child objects that do their own collision handling.
    /// </summary>
    /// <param name="gameObject">The GameObject to check.</param>
    /// <returns>true if the GameObject or any of its parents is a remote attack; otherwise false.</returns>
    public static bool IsRemoteAttack(GameObject? gameObject) {
        return gameObject != null && gameObject.GetComponentInParent<RemoteAttackComponent>(true) != null;
    }
}
