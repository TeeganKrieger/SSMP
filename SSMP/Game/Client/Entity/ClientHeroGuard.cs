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
/// <list type="bullet">
/// <item>Replayed actions whose target resolves to the local hero (hide/show, renderers, position, animation,
/// control events etc.) are skipped, because they describe what the host did to ITS hero.</item>
/// <item>When a replayed action activates a hero "puppet" (a dummy Hornet used by boss-bind and other cutscenes),
/// the remote avatar of the player that stands at the puppet is hidden for the duration of the puppet,
/// so the host is not shown twice.</item>
/// </list>
/// </summary>
internal static class ClientHeroGuard {
    /// <summary>
    /// Action type name prefixes that only read or store references and never modify their target.
    /// </summary>
    private static readonly string[] ReadOnlyPrefixes = ["Get", "Find", "Select", "Random", "Check", "Compare", "SetGameObject"];

    /// <summary>
    /// Maximum distance between the puppet and a remote player for that player to be hidden.
    /// </summary>
    private const float HideRadius = 10f;

    /// <summary>
    /// Maximum time in seconds a remote avatar stays hidden.
    /// </summary>
    private const float MaxHideTime = 90f;

    /// <summary>
    /// Cached target fields of action types.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> TargetFields = new();

    /// <summary>
    /// Active puppet hides.
    /// </summary>
    private static readonly List<PuppetHide> ActiveHides = [];

    private class PuppetHide {
        public GameObject Puppet = null!;
        public readonly List<Renderer> Renderers = [];
        public GameObject Avatar = null!;
        public float Start;
    }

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
                if (ft == typeof(FsmOwnerDefault) || ft == typeof(FsmEventTarget) ||
                    (ft == typeof(FsmGameObject) &&
                     !field.Name.StartsWith("store", StringComparison.OrdinalIgnoreCase))) {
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
    /// Called after an action was applied on a client entity copy. Detects hero puppets being activated.
    /// </summary>
    public static void OnActionApplied(FsmStateAction action) {
        if (action is not ActivateGameObject activate || !activate.activate.Value || action.Fsm == null) {
            return;
        }

        var target = action.Fsm.GetOwnerDefaultTarget(activate.gameObject);
        if (target == null || !target.activeInHierarchy || !IsHeroPuppet(target)) {
            return;
        }

        foreach (var existing in ActiveHides) {
            if (existing.Puppet == target) {
                return;
            }
        }

        var position = target.transform.position;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers().ToArray()) {
            if (player == null || IsLocalHero(player) || !player.activeInHierarchy) {
                continue;
            }

            if (Vector2.Distance(player.transform.position, position) > HideRadius) {
                continue;
            }

            var hide = new PuppetHide { Puppet = target, Avatar = player, Start = Time.unscaledTime };
            foreach (var renderer in player.GetComponentsInChildren<Renderer>()) {
                if (renderer.enabled) {
                    renderer.enabled = false;
                    hide.Renderers.Add(renderer);
                }
            }

            ActiveHides.Add(hide);
            Logger.Debug($"Hiding remote avatar '{player.name}' while hero puppet '{target.name}' is active");
            TestEventLog.Log(
                "hero_puppet_avatar_hidden",
                ("puppet", target.name),
                ("avatar", player.name),
                ("renderers", hide.Renderers.Count)
            );
        }

        if (ActiveHides.Count > 0) {
            MonoBehaviourUtil.Instance.OnUpdateEvent -= RestoreCheck;
            MonoBehaviourUtil.Instance.OnUpdateEvent += RestoreCheck;
        }
    }

    /// <summary>
    /// Whether the object is a dummy copy of the hero: not the hero or a remote player, but animated with the
    /// hero's animation library or named like Hornet.
    /// </summary>
    private static bool IsHeroPuppet(GameObject obj) {
        if (HeroController.instance == null || IsLocalHero(obj) ||
            PlayerTargetRegistry.GetTrackedPlayerRoot(obj) != null) {
            return false;
        }

        var heroAnimator = HeroController.instance.GetComponent<tk2dSpriteAnimator>();
        var animator = obj.GetComponentInChildren<tk2dSpriteAnimator>(true);
        if (heroAnimator != null && animator != null && animator.Library != null &&
            animator.Library == heroAnimator.Library) {
            return true;
        }

        return obj.name.StartsWith("Hornet", StringComparison.OrdinalIgnoreCase) && animator != null;
    }

    private static void RestoreCheck() {
        for (var i = ActiveHides.Count - 1; i >= 0; i--) {
            var hide = ActiveHides[i];
            var done = hide.Puppet == null || !hide.Puppet.activeInHierarchy ||
                       Time.unscaledTime - hide.Start > MaxHideTime;
            if (!done) {
                continue;
            }

            foreach (var renderer in hide.Renderers) {
                if (renderer != null) {
                    renderer.enabled = true;
                }
            }

            ActiveHides.RemoveAt(i);
            TestEventLog.Log("hero_puppet_avatar_restored", ("avatar", hide.Avatar == null ? null : hide.Avatar.name));
        }

        if (ActiveHides.Count == 0) {
            MonoBehaviourUtil.Instance.OnUpdateEvent -= RestoreCheck;
        }
    }
}
