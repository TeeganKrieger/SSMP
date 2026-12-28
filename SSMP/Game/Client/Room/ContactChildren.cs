// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Triggers that switch their children on when the hero passes them, e.g. the gate spikes of Sister Splinter. The
/// children are entities, so only what the scene host's trigger switches on is seen.
/// </summary>
internal static class ContactChildren {
    private const string GateSpike = "Splinter Queen Gate Spike";

    /// <summary>
    /// A trigger may switch all children on while it wakes and off again a frame later. Whether this child of one that
    /// was not passed yet is on as the room has it, or null to take it as it stands.
    /// </summary>
    public static bool? OwnActive(GameObject child) {
        var parent = child.transform.parent;
        var trigger = parent ? parent.GetComponent<ActivateChildrenOnContact>() : null;
        if (!trigger || RoomLiveState.Get(trigger!, "activated") is true) return null;

        if (RoomLiveState.Get(trigger!, "children") is Dictionary<Transform, bool> children &&
            children.TryGetValue(child.transform, out var active)) return active;

        // Found on when the entity is set up, though off in the room's data: these only ever come up by contact
        return child.name.StartsWith(GateSpike, StringComparison.Ordinal) ? false : null;
    }

    /// <summary>
    /// Scene host: another player passed the trigger. Its parent may be off here, as one of two approaches is on by
    /// the side a player came from.
    /// </summary>
    public static string Play(ActivateChildrenOnContact? trigger) {
        var hero = HeroController.instance;
        var body = hero ? hero.GetComponent<Collider2D>() : null;
        if (!trigger || !body || RoomLiveState.Get(trigger!, "activated") is true) return "not_needed";

        var own = trigger!.gameObject;
        if (!own.activeInHierarchy) {
            var parent = own.transform.parent;
            // Not one that is off itself (e.g. by the save), nor below something that was taken out after the fight
            if (!own.activeSelf || !parent || parent.gameObject.activeSelf || !parent.parent ||
                !parent.parent.gameObject.activeInHierarchy) return "not_needed";

            parent.gameObject.SetActive(true);
            if (!own.activeInHierarchy) return "not_needed";
        }

        typeof(ActivateChildrenOnContact)
            .GetMethod("OnTriggerEnter2D", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.Invoke(trigger, [body]);
        return "played";
    }
}
