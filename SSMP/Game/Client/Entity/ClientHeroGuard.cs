// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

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
/// <item>A replayed SetMeshRenderer that hides or shows the hero describes the HOST's hero, whose avatar is a
/// remote player object here. The nearest remote avatar is hidden/shown instead, so the host is not drawn
/// next to the boss animation that replaces its hero (e.g. a boss bind).</item>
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
    /// Maximum time in seconds a remote avatar stays hidden because the host's hero renderer was disabled. A boss
    /// bind waits for the player, so this is much longer than <see cref="MaxHideTime"/>.
    /// </summary>
    private const float MaxMirrorHideTime = 300f;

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
    /// Active puppet hides.
    /// </summary>
    private static readonly List<PuppetHide> ActiveHides = [];

    private class PuppetHide {
        /// <summary>The puppet that keeps the avatar hidden, or null for a hide mirroring a hero renderer.</summary>
        public GameObject? Puppet;
        /// <summary>The entity whose replayed SetMeshRenderer hid the avatar, if this is a mirrored hide.</summary>
        public GameObject? Source;
        /// <summary>Whether this hide mirrors a hero renderer toggle (as opposed to a puppet).</summary>
        public bool Mirror;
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

                if (action is SetMeshRenderer setMeshRenderer && field.Name == nameof(SetMeshRenderer.gameObject)) {
                    MirrorHeroRenderer(setMeshRenderer);
                }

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
        if (target != null) {
            ClientGrab.Defuse(target);
        }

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
            AddHide(hide);
            Logger.Debug($"Hiding remote avatar '{player.name}' while hero puppet '{target.name}' is active");
            TestEventLog.Log(
                "hero_puppet_avatar_hidden",
                ("puppet", target.name),
                ("avatar", player.name),
                ("renderers", hide.Renderers.Count)
            );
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

        // Effects that reuse the hero's animation library (e.g. 'Dash Effect') are not a hero body
        if (obj.name.Contains("Effect", StringComparison.OrdinalIgnoreCase)) {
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

    /// <summary>
    /// Mirrors a replayed hero renderer toggle onto the remote avatar of the host. The host's hero is hidden by
    /// the host's FSM (e.g. while a boss bind animation replaces it), but its avatar here is only driven by the
    /// network position and animation updates and would be drawn on top of that animation.
    /// </summary>
    private static void MirrorHeroRenderer(SetMeshRenderer action) {
        var source = action.Owner == null ? null : action.Owner.gameObject;
        if (source == null) {
            return;
        }

        if (!action.active.Value) {
            HideMirroredAvatar(source);
            return;
        }

        for (var i = ActiveHides.Count - 1; i >= 0; i--) {
            if (ActiveHides[i].Source == source) {
                EndHide(i, "hero_renderer_enabled");
            }
        }
    }

    /// <summary>
    /// Hides the remote avatar nearest to the given entity, which stands in for the hero of the scene host.
    /// </summary>
    private static void HideMirroredAvatar(GameObject source) {
        foreach (var existing in ActiveHides) {
            if (existing.Source == source) {
                return;
            }
        }

        GameObject? avatar = null;
        var nearest = float.MaxValue;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers().ToArray()) {
            if (player == null || IsLocalHero(player) || !player.activeInHierarchy) {
                continue;
            }

            var distance = Vector2.Distance(player.transform.position, source.transform.position);
            if (distance < nearest) {
                nearest = distance;
                avatar = player;
            }
        }

        if (avatar == null) {
            return;
        }

        var hide = new PuppetHide { Mirror = true, Source = source, Avatar = avatar, Start = Time.unscaledTime };
        AddHide(hide);
        Logger.Debug($"Hiding remote avatar '{avatar.name}' while the host hero of '{source.name}' is hidden");
        TestEventLog.Log(
            "hero_mirror_avatar_hidden",
            ("entity", source.name),
            ("avatar", avatar.name),
            ("renderers", hide.Renderers.Count)
        );
    }

    /// <summary>
    /// Disables the enabled renderers of the hide's avatar, remembers them and starts the restore check.
    /// </summary>
    private static void AddHide(PuppetHide hide) {
        foreach (var renderer in hide.Avatar.GetComponentsInChildren<Renderer>()) {
            if (renderer.enabled) {
                renderer.enabled = false;
                hide.Renderers.Add(renderer);
            }
        }

        ActiveHides.Add(hide);
        MonoBehaviourUtil.Instance.OnUpdateEvent -= RestoreCheck;
        MonoBehaviourUtil.Instance.OnUpdateEvent += RestoreCheck;
    }

    /// <summary>
    /// Ends the hide at the given index. The renderers are handed to another hide of the same avatar if there is
    /// one, otherwise they are enabled again.
    /// </summary>
    private static void EndHide(int index, string reason) {
        var hide = ActiveHides[index];
        ActiveHides.RemoveAt(index);

        PuppetHide? other = null;
        foreach (var candidate in ActiveHides) {
            if (candidate.Avatar == hide.Avatar) {
                other = candidate;
                break;
            }
        }

        if (other != null) {
            other.Renderers.AddRange(hide.Renderers);
        } else {
            foreach (var renderer in hide.Renderers) {
                if (renderer != null) {
                    renderer.enabled = true;
                }
            }
        }

        TestEventLog.Log(
            hide.Mirror ? "hero_mirror_avatar_restored" : "hero_puppet_avatar_restored",
            ("avatar", hide.Avatar == null ? null : hide.Avatar.name),
            ("reason", reason)
        );
    }

    /// <summary>
    /// Renderers that the avatar switched on after it was hidden (an effect of an animation of the hidden hero) would
    /// show a second Hornet next to the animation of the boss.
    /// </summary>
    private static void HideLateRenderers(PuppetHide hide) {
        foreach (var renderer in hide.Avatar.GetComponentsInChildren<Renderer>()) {
            if (!renderer.enabled) {
                continue;
            }

            renderer.enabled = false;
            if (!hide.Renderers.Contains(renderer)) {
                hide.Renderers.Add(renderer);
                TestEventLog.Log("hero_mirror_renderer_hidden", ("renderer", renderer.name));
            }
        }
    }

    private static void RestoreCheck() {
        for (var i = ActiveHides.Count - 1; i >= 0; i--) {
            var hide = ActiveHides[i];
            string? reason = null;
            if (hide.Avatar == null) {
                reason = "avatar_gone";
            } else if (!hide.Avatar.activeInHierarchy) {
                // The player left the scene. Avatars are pooled, so the renderers must not stay disabled for the next use
                reason = "avatar_inactive";
            } else if (hide.Mirror) {
                // The client copy is only deactivated (not destroyed) when this client takes over as scene host
                if (hide.Source == null || !hide.Source.activeInHierarchy) {
                    reason = "entity_gone";
                } else if (Time.unscaledTime - hide.Start > MaxMirrorHideTime &&
                           !BossDeathTracker.IsDying(hide.Source)) {
                    // A dying boss keeps its hide: the binder may wait as long as they like
                    reason = "timeout";
                } else {
                    HideLateRenderers(hide);
                }
            } else if (hide.Puppet == null || !hide.Puppet.activeInHierarchy) {
                reason = "puppet_inactive";
            } else if (Time.unscaledTime - hide.Start > MaxHideTime) {
                reason = "timeout";
            }

            if (reason != null) {
                EndHide(i, reason);
            }
        }

        if (ActiveHides.Count == 0) {
            MonoBehaviourUtil.Instance.OnUpdateEvent -= RestoreCheck;
        }
    }
}
