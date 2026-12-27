// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-27: avatars are hidden by what their own game says (HeroHiddenSync), no more guessing here

using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Protects the local player on clients that replay host FSM actions on their entity copies.
/// Replayed actions whose target resolves to the local hero (hide/show, renderers, position, animation, control
/// events etc.) are skipped, because they describe what the host did to ITS hero. Which avatar is hidden meanwhile is
/// said by that player's own game, see <see cref="HeroHiddenSync"/>.
/// </summary>
internal static class ClientHeroGuard {
    /// <summary>
    /// Action type name prefixes that only read or store references and never modify their target.
    /// </summary>
    private static readonly string[] ReadOnlyPrefixes = ["Get", "Find", "Select", "Random", "Check", "Compare", "SetGameObject"];

    /// <summary>
    /// Names of FSM game object fields that are only a reference (spawn position, projectile target, ...) and
    /// are not modified by the action. Matched against <see cref="FsmOwnerDefault"/> fields.
    /// </summary>
    private static readonly string[] OwnerDefaultReferenceFields = ["spawnPoint"];

    /// <summary>
    /// Names of <see cref="FsmGameObject"/> fields that the action modifies. All other FsmGameObject fields
    /// (spawnPoint, target, audioPlayer, ...) are references, so an action that only uses the hero as such
    /// (a sound or effect spawned at the hero, a projectile fired at it) is still replayed.
    /// </summary>
    private static readonly string[] GameObjectTargetFields = ["gameObject", "parent", "setParent"];

    /// <summary>
    /// Cached target fields of action types.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> TargetFields = new();

    /// <summary>
    /// Whether the given object is the local hero or part of it.
    /// </summary>
    public static bool IsLocalHero(GameObject? obj) {
        if (obj == null || HeroController.instance == null) {
            return false;
        }

        var hero = HeroController.instance.gameObject;
        return obj == hero || obj.transform.IsChildOf(hero.transform);
    }

    /// <summary>
    /// Checks whether the given action would modify the local hero when applied.
    /// </summary>
    /// <param name="action">The action about to be applied on a client entity copy.</param>
    /// <returns>true if the action must be skipped.</returns>
    public static bool TargetsLocalHero(FsmStateAction action) {
        if (HeroController.instance == null || action.Fsm == null) {
            return false;
        }

        var type = action.GetType();
        var name = type.Name;
        foreach (var prefix in ReadOnlyPrefixes) {
            if (name.StartsWith(prefix, StringComparison.Ordinal)) {
                return false;
            }
        }

        if (!TargetFields.TryGetValue(type, out var fields)) {
            var list = new List<FieldInfo>();
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public)) {
                var ft = field.FieldType;
                if (ft == typeof(FsmEventTarget) ||
                    (ft == typeof(FsmOwnerDefault) && !HasName(OwnerDefaultReferenceFields, field.Name)) ||
                    (ft == typeof(FsmGameObject) && HasName(GameObjectTargetFields, field.Name))) {
                    list.Add(field);
                }
            }

            fields = list.ToArray();
            TargetFields[type] = fields;
        }

        foreach (var field in fields) {
            GameObject? target = null;
            switch (field.GetValue(action)) {
                case FsmOwnerDefault ownerDefault:
                    target = action.Fsm.GetOwnerDefaultTarget(ownerDefault);
                    break;
                case FsmGameObject fsmGameObject:
                    target = fsmGameObject.Value;
                    break;
                case FsmEventTarget eventTarget:
                    if (eventTarget.target is FsmEventTarget.EventTarget.GameObject
                        or FsmEventTarget.EventTarget.GameObjectFSM) {
                        target = action.Fsm.GetOwnerDefaultTarget(eventTarget.gameObject);
                    }

                    break;
            }

            if (IsLocalHero(target)) {
                var stateName = action.State?.Name;
                var entityName = action.Owner == null ? null : action.Owner.name;
                Logger.Debug($"Skipped hero-targeting action {name} in state {stateName} of '{entityName}'");
                TestEventLog.Log(
                    "client_hero_action_skipped",
                    ("action", name),
                    ("state", stateName),
                    ("entity", entityName),
                    ("field", field.Name)
                );

                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Called after an action was applied on a client entity copy: what it activates must not hurt this player.
    /// </summary>
    public static void OnActionApplied(FsmStateAction action) {
        if (action is not ActivateGameObject activate || !activate.activate.Value || action.Fsm == null) {
            return;
        }

        var target = action.Fsm.GetOwnerDefaultTarget(activate.gameObject);
        if (target != null) {
            ClientGrab.Defuse(target);
        }
    }

    /// <summary>
    /// Whether the (case-insensitive) name is in the given list.
    /// </summary>
    private static bool HasName(string[] names, string name) {
        foreach (var candidate in names) {
            if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
        }

        return false;
    }
}
