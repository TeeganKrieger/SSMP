// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The hovering flames ('Wisp Fireball') of Father of the Flame and the Farmer Wisps are synced entities without
/// health: the scene host's FSM leads them. That FSM does not run on the copies, so a player's own hits on a copy and
/// the copy damaging them go to the scene host. There the flame also follows and attacks the nearest player: the game
/// gives it no target of its own, and the enemy targeting only knows enemies with health.
/// </summary>
internal class WispSync {
    public const string PulseType = "wisp";

    private const string ControlFsm = "Control";
    private const string EffectsFsm = "Hit Effects";
    private const float PendingSeconds = 0.5f;
    private const float TargetSeconds = 0.25f;

    /// <summary>Another player takes a flame over once they are this much nearer (distance squared).</summary>
    private const float SwitchFactor = 0.5f;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly EntityManager _entityManager;
    private readonly Action<string> _send;

    private readonly Dictionary<Entity.Entity, Flame> _flames = new();

    /// <summary>Hits of other players that wait until the flame is in a state that takes them.</summary>
    private readonly List<(ushort Id, string Kind, float Until)> _hits = [];

    private bool _wasSceneClient;

    public WispSync(EntityManager entityManager, Action<string> send) {
        _entityManager = entityManager;
        _send = send;
    }

    public void Clear() {
        foreach (var flame in _flames.Values) flame.Restore();
        _flames.Clear();
        _hits.Clear();
        _wasSceneClient = false;
    }

    /// <summary>"wisp|heavy|id", "wisp|light|id" or "wisp|hero|id" of another player.</summary>
    public void OnPulse(string[] parts) {
        if (!_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost || parts.Length < 3) return;

        _hits.Add((ushort.Parse(parts[2], Invariant), parts[1], Time.unscaledTime + PendingSeconds));
    }

    public void Update() {
        if (!_entityManager.IsSceneRoleDetermined) {
            _wasSceneClient = false;
            return;
        }

        var host = _entityManager.IsSceneHost;
        var tookOver = host && _wasSceneClient;
        _wasSceneClient = !host;

        foreach (var entity in _entityManager.ActiveEntities) {
            if (entity.Type != EntityType.WispFireball) continue;

            if (!_flames.TryGetValue(entity, out var flame)) _flames[entity] = flame = new Flame();

            var own = host ? entity.Object.Host : entity.Object.Client;
            if (own == null) continue;

            if (tookOver && !own.activeSelf) {
                ReturnToPool(entity.Id, own);
                continue;
            }

            if (!host) WireCopy(entity.Id, own);
            if (!own.activeInHierarchy) continue;

            LogAttack(entity.Id, own, flame, host);
            if (host) UpdateTarget(entity.Id, own, flame);
        }

        if (host) ApplyHits();
    }

    /// <summary>
    /// The flames that had gone out when this player took over would never be used again. Their FSMs were left not to
    /// restart, which a flame from the pool needs to fly again.
    /// </summary>
    private static void ReturnToPool(ushort id, GameObject flame) {
        foreach (var fsm in flame.GetComponents<PlayMakerFSM>()) fsm.Fsm.RestartOnEnable = true;
        ObjectPool.Recycle(flame);
        TestEventLog.Log("wisp_returned_to_pool", ("ssmpId", id));
    }

    /// <summary>For the harness: the same attack has to start and end at the same moment in every game.</summary>
    private static void LogAttack(ushort id, GameObject own, Flame flame, bool host) {
        var animator = flame.Animator != null ? flame.Animator : flame.Animator = own.GetComponent<tk2dSpriteAnimator>();
        var clip = animator == null ? null : animator.CurrentClip?.name;
        if (clip == flame.Clip) return;

        flame.Clip = clip;
        if (clip is not ("Fire" or "Impact")) return;

        var position = own.transform.position;
        TestEventLog.Log(
            "wisp_attack", ("ssmpId", id), ("clip", clip), ("x", System.Math.Round(position.x, 2)),
            ("y", System.Math.Round(position.y, 2)), ("sceneHost", host)
        );
    }

    /// <summary>The copy takes this player's hits, and tells when it damaged them.</summary>
    private void WireCopy(ushort id, GameObject copy) {
        if (copy.GetComponent<WispCopyHit>() != null) return;

        var hit = copy.AddComponent<WispCopyHit>();
        // The game's own rules for what counts: those of the flame's FSM
        hit.Rules = copy.GetComponents<PlayMakerFSM>()
                        .Where(f => f.FsmName == ControlFsm)
                        .SelectMany(f => f.FsmStates)
                        .SelectMany(s => s.Actions)
                        .OfType<ReceivedDamage>()
                        .FirstOrDefault();
        hit.OnOwnHit = heavy => Send(heavy ? "heavy" : "light", id);

        foreach (var damageHero in copy.GetComponentsInChildren<DamageHero>(true)) {
            damageHero.HeroDamaged += () => Send("hero", id);
        }
    }

    private void Send(string kind, ushort id) {
        if (_entityManager.IsSceneHost) return;

        _send($"{PulseType}|{kind}|{id.ToString(Invariant)}");
        TestEventLog.Log("wisp_hit_sent", ("ssmpId", id), ("kind", kind));
    }

    private void ApplyHits() {
        for (var i = _hits.Count - 1; i >= 0; i--) {
            var (id, kind, until) = _hits[i];
            var eventName = kind switch { "heavy" => "DAMAGE", "hero" => "HERO DAMAGED", _ => "DAMAGED" };
            var fsmName = kind == "light" ? EffectsFsm : ControlFsm;

            var flame = _entityManager.ActiveEntities.FirstOrDefault(
                e => e.Id == id && e.Type == EntityType.WispFireball
            )?.Object.Host;
            var fsm = flame == null || !flame.activeInHierarchy
                ? null
                : flame.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == fsmName);

            var taken = fsm != null &&
                        fsm.Fsm.ActiveState?.Transitions.Any(t => t.EventName == eventName) == true;
            if (!taken && fsm != null && Time.unscaledTime < until) continue;

            _hits.RemoveAt(i);
            if (taken) fsm!.SendEvent(eventName);
            TestEventLog.Log("wisp_hit_applied", ("ssmpId", id), ("kind", kind), ("taken", taken));
        }
    }

    private static void UpdateTarget(ushort id, GameObject own, Flame flame) {
        if (Time.unscaledTime < flame.NextTarget) return;

        flame.NextTarget = Time.unscaledTime + TargetSeconds;

        // Not in the middle of an attack
        var control = own.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == ControlFsm);
        if (control == null || control.ActiveStateName is "Fire Antic" or "Fire Start" or "Fire") return;

        var current = flame.Target.Value;
        if (current != null && (!current.activeInHierarchy || PlayerTargetRegistry.IsPlayerDead(current))) {
            current = null;
        }

        var position = (Vector2) own.transform.position;
        var nearest = current;
        var nearestDistance = current == null
            ? float.PositiveInfinity
            : ((Vector2) current.transform.position - position).sqrMagnitude * SwitchFactor;
        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player == null || !player.activeInHierarchy || PlayerTargetRegistry.IsPlayerDead(player)) continue;

            var distance = ((Vector2) player.transform.position - position).sqrMagnitude;
            if (distance >= nearestDistance) continue;

            nearestDistance = distance;
            nearest = player;
        }

        if (nearest == null) return;

        if (nearest != flame.Target.Value) {
            flame.Target.Value = nearest;
            TestEventLog.Log(
                "wisp_target", ("ssmpId", id),
                ("remote", PlayerTargetRegistry.TryGetRemotePlayerInfo(nearest, out _, out _))
            );
        }

        flame.Aim(own);
    }

    /// <summary>What is kept per flame.</summary>
    private class Flame {
        public readonly FsmGameObject Target = new();
        public float NextTarget;
        public tk2dSpriteAnimator? Animator;
        public string? Clip;

        private readonly List<(FsmStateAction Action, System.Reflection.FieldInfo Field, object Original)> _aimed = [];
        private bool _isAimed;

        /// <summary>
        /// Puts the own target in place of the 'Hero' of every action. That variable is shared by all FSMs of the game,
        /// so it cannot be set for one flame.
        /// </summary>
        public void Aim(GameObject own) {
            if (_isAimed) return;

            _isAimed = true;
            foreach (var fsm in own.GetComponents<PlayMakerFSM>()) {
                foreach (var action in fsm.FsmStates.SelectMany(s => s.Actions)) {
                    foreach (var field in action.GetType().GetFields()) {
                        if (field.GetValue(action) is not FsmGameObject { Name: "Hero" } original) continue;

                        _aimed.Add((action, field, original));
                        field.SetValue(action, Target);
                    }
                }
            }
        }

        /// <summary>A pooled flame is used again, maybe without this.</summary>
        public void Restore() {
            foreach (var (action, field, original) in _aimed) field.SetValue(action, original);
            _aimed.Clear();
            _isAimed = false;
        }
    }
}

/// <summary>Takes the hits of this player on the copy of a flame.</summary>
internal class WispCopyHit : MonoBehaviour, IHitResponder {
    public ReceivedDamage? Rules;

    /// <summary>Called with whether it was a hit that puts the flame out.</summary>
    public Action<bool>? OnOwnHit;

    private float _next;

    public IHitResponder.HitResponse Hit(HitInstance damageInstance) {
        if (Rules == null || !Rules.CanRespondToHit(damageInstance)) return IHitResponder.Response.None;

        if (Time.unscaledTime >= _next) {
            _next = Time.unscaledTime + 0.1f;
            // The FSM sends its event only for these, a needle strike only shows
            OnOwnHit?.Invoke(damageInstance.AttackType is AttackTypes.Heavy or AttackTypes.Spell);
        }

        return IHitResponder.Response.GenericHit;
    }
}
