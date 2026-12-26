// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Father of the Flame has no health: the fight is won by breaking his four lantern arms and then his core, which are
/// hit points in FSMs that count the hits of the one player they run for. The arms of the copy run on their own, and
/// the FSM of the core does not run on the copy at all. So every player's hits go to the scene host, and the arms of
/// the others follow his. A new scene host takes the arms over as the old one had them.
/// </summary>
internal class PyreSync {
    public const string PulseType = "pyre";

    private const string Scene = "Belltown_08";
    private const string ArmFsm = "wisp_brazier_arm";
    private const string BossName = "Wisp Pyre Effigy";
    private const float ResendSeconds = 1f;
    private const float ApplySeconds = 3f;

    /// <summary>An arm that has not been lit yet.</summary>
    private const int Unlit = -1;

    private static readonly string[] Arms = ["Brazier Arm BL", "Brazier Arm BR", "Brazier Arm TL", "Brazier Arm TR"];

    /// <summary>The hanging pods to bounce up to the arms on. They stand on their own in the room.</summary>
    private static readonly string[] Pods = [
        "Wisp Bounce Pod L", "Wisp Bounce Pod R", "Wisp Bounce Pod TL", "Wisp Bounce Pod TR"
    ];

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly EntityManager _entityManager;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    /// <summary>The HP of the own arms at the last look: what is missing since then was hit here.</summary>
    private readonly int[] _last = [Unlit, Unlit, Unlit, Unlit];

    /// <summary>The arms as the last scene host had them, or null.</summary>
    private int[]? _hostHp;
    private bool _hostExposed;

    /// <summary>Which pods the scene host still has, as 0 and 1, or empty.</summary>
    private string _hostPods = "";
    private readonly GameObject?[] _pods = new GameObject?[4];

    /// <summary>What the pods hang on, taken out of the switched off original of the boss, and where it belongs.</summary>
    private readonly Dictionary<GameObjectMatchActiveState, (Transform? Parent, GameObject? ReadStateFrom)> _anchors = new();
    private bool _anchorsFreed;

    /// <summary>Hits of other players that wait until the own part can take them. Arm -1 is the core.</summary>
    private readonly List<(int Arm, int Damage, float Until)> _hits = [];

    private Entity.Entity? _boss;
    private string _sent = "";
    private float _nextSend;
    private float _nextFind;

    public PyreSync(EntityManager entityManager, Func<bool> othersInScene, Action<string> send) {
        _entityManager = entityManager;
        _othersInScene = othersInScene;
        _send = send;
    }

    /// <summary>Whether the object is Father of the Flame or a part of him, the original or a copy.</summary>
    public static bool IsPart(Transform? transform) {
        for (; transform != null; transform = transform.parent) {
            if (transform.name.StartsWith(BossName, StringComparison.Ordinal)) return true;
        }

        return false;
    }

    public void Clear() {
        for (var i = 0; i < _last.Length; i++) _last[i] = Unlit;
        _hostHp = null;
        _hostExposed = false;
        _hostPods = "";
        Array.Clear(_pods, 0, _pods.Length);
        _anchors.Clear();
        _anchorsFreed = false;
        _hits.Clear();
        _boss = null;
        _sent = "";
        ArenaSync.SingleGateSide = null;
    }

    /// <summary>"pyre|arms|hp|hp|hp|hp|exposed|pods" of the scene host or "pyre|hit|arm|damage" of another player.</summary>
    public void OnPulse(string[] parts) {
        if (!_entityManager.IsSceneRoleDetermined) return;

        if (parts.Length >= 7 && parts[1] == "arms") {
            if (_entityManager.IsSceneHost) return;

            _hostHp = parts.Skip(2).Take(4).Select(p => int.Parse(p, Invariant)).ToArray();
            _hostExposed = parts[6] == "1";
            if (parts.Length >= 8) _hostPods = parts[7];
        } else if (parts.Length >= 4 && parts[1] == "hit" && _entityManager.IsSceneHost) {
            _hits.Add((
                int.Parse(parts[2], Invariant), int.Parse(parts[3], Invariant), Time.unscaledTime + ApplySeconds
            ));
        }
    }

    public void Update() {
        if (SceneUtil.GetCurrentSceneName() != Scene || !_entityManager.IsSceneRoleDetermined) return;

        if (_boss == null) {
            if (Time.unscaledTime < _nextFind) return;

            _nextFind = Time.unscaledTime + 0.5f;
            _boss = _entityManager.ActiveEntities.FirstOrDefault(e => e.Type == EntityType.FatherOfTheFlame);
            if (_boss == null) return;
        }

        var host = _entityManager.IsSceneHost;
        if (host) {
            ReturnAnchors();
        } else if (!_anchorsFreed && _boss.Object.Host is { activeInHierarchy: false }) {
            // Also before the fight, and before the copy comes on and switches the pods on
            _anchorsFreed = true;
            foreach (var pod in Pods) FreeAnchor(pod);
        }

        // Not only during the fight: the pods hang there before it
        if (!host) FollowPods();

        var own = host ? _boss.Object.Host : _boss.Object.Client;
        if (own == null) return;

        if (!own.activeInHierarchy) {
            if (host) SendState([Unlit, Unlit, Unlit, Unlit], false);
            return;
        }

        var arms = new PlayMakerFSM?[Arms.Length];
        for (var i = 0; i < Arms.Length; i++) {
            var arm = own.transform.Find(Arms[i]);
            arms[i] = arm == null ? null : Fsm(arm.gameObject, ArmFsm);
        }

        TellGateSide(arms);

        if (host) {
            UpdateHost(own, arms);
        } else {
            UpdateFollower(own, arms);
        }
    }

    /// <summary>The room has one door: the fight is where the arms are.</summary>
    private static void TellGateSide(PlayMakerFSM?[] arms) {
        var sum = Vector2.zero;
        var count = 0;
        foreach (var arm in arms) {
            if (arm == null) continue;

            sum += (Vector2) arm.transform.position;
            count++;
        }

        if (count > 0) ArenaSync.SingleGateSide = sum / count;
    }

    private void UpdateFollower(GameObject own, PlayMakerFSM?[] arms) {
        for (var i = 0; i < arms.Length; i++) {
            var arm = arms[i];
            if (arm == null) continue;

            var hp = Hp(arm);
            if (hp != Unlit && _last[i] != Unlit && hp < _last[i] && _othersInScene()) {
                var damage = _last[i] - hp;
                _send($"{PulseType}|hit|{i.ToString(Invariant)}|{damage.ToString(Invariant)}");
                TestEventLog.Log("pyre_hit_sent", ("arm", i), ("damage", damage), ("left", hp));
            }

            _last[i] = hp;
            if (_hostHp != null) Follow(i, arm, _hostHp[i]);
        }

        var core = own.GetComponent<PyreCoreHit>();
        if (core == null) {
            if (!_hostExposed) return;

            core = own.AddComponent<PyreCoreHit>();
            TestEventLog.Log("pyre_core_open");
        }

        core.OnCoreHit = _hostExposed ? SendCoreHit : null;
        // The FSM that switches the collider of the core does not run on the copy
        var collider = own.transform.Find("Collider");
        if (!_hostExposed || collider == null) return;

        collider.gameObject.SetActive(true);
        var circle = collider.GetComponent<Collider2D>();
        if (circle != null) circle.enabled = true;
    }

    private GameObject? Pod(int index) {
        if (_pods[index] != null) return _pods[index];

        // They can be switched off, which GameObject.Find does not see
        return _pods[index] = _boss!.Object.Host == null
            ? null
            : _boss.Object.Host.scene.GetRootGameObjects().FirstOrDefault(o => o.name == Pods[index]);
    }

    private void FollowPods() {
        if (_hostPods.Length != Pods.Length) return;

        for (var i = 0; i < Pods.Length; i++) {
            var pod = Pod(i);
            var active = _hostPods[i] == '1';
            if (pod == null || pod.activeSelf == active) continue;

            pod.SetActive(active);
            TestEventLog.Log("pyre_pod_followed", ("pod", Pods[i]), ("active", active));
        }
    }

    /// <summary>
    /// A pod hangs on a joint inside the boss. The original of the boss is off on a scene client and the joint with
    /// it, so the pod would fall to the floor.
    /// </summary>
    private void FreeAnchor(string pod) {
        var name = "Fixed Joint - " + pod;
        var copy = Anchor(_boss!.Object.Client, name);
        if (copy != null) {
            // Holds the pod nowhere, and would switch it off together with the copy
            copy.setStateOn = null;
            Object.Destroy(copy.gameObject);
        }

        var anchor = Anchor(_boss.Object.Host, name);
        if (anchor == null) return;

        _anchors[anchor] = (anchor.transform.parent, anchor.readStateFrom);
        // The arm it hangs on, which is off with the original: the joint would switch itself and the pod off again
        anchor.readStateFrom = null;
        anchor.transform.SetParent(null, true);
        anchor.gameObject.SetActive(true);
        TestEventLog.Log("pyre_pod_anchored", ("pod", pod));
    }

    private static GameObjectMatchActiveState? Anchor(GameObject? boss, string name) =>
        boss == null
            ? null
            : boss.GetComponentsInChildren<GameObjectMatchActiveState>(true).FirstOrDefault(m => m.name == name);

    /// <summary>For a new scene host the joints belong to the boss again: a pod goes with the arm it hangs on.</summary>
    private void ReturnAnchors() {
        if (_anchors.Count == 0 || _boss?.Object.Host is not { activeInHierarchy: true }) return;

        foreach (var (anchor, (parent, readStateFrom)) in _anchors) {
            if (anchor == null || parent == null) continue;

            anchor.transform.SetParent(parent, true);
            anchor.readStateFrom = readStateFrom;
        }

        _anchors.Clear();
        _anchorsFreed = false;
    }

    private void SendCoreHit(int damage) {
        _send($"{PulseType}|hit|-1|{damage.ToString(Invariant)}");
        TestEventLog.Log("pyre_hit_sent", ("arm", -1), ("damage", damage));
    }

    private void UpdateHost(GameObject own, PlayMakerFSM?[] arms) {
        var damageFsm = Fsm(own, "Take Damage");
        var summon = Fsm(own, "Summon Control");
        var exposed = summon != null && summon.FsmVariables.FindFsmBool("Core Exposed")?.Value == true;

        // Left by the scene host before: the own arms have not seen any of the fight
        if (_hostHp != null) {
            var done = true;
            for (var i = 0; i < arms.Length; i++) {
                if (arms[i] != null) done &= Follow(i, arms[i]!, _hostHp[i]);
            }

            if (_hostExposed && damageFsm != null && damageFsm.ActiveStateName == "Init") {
                damageFsm.SendEvent("CORE DAMAGE READY");
            }

            if (done) _hostHp = null;
        }

        for (var i = _hits.Count - 1; i >= 0; i--) {
            var (index, damage, until) = _hits[i];
            var target = index < 0 ? damageFsm : index < arms.Length ? arms[index] : null;
            var state = target == null ? "" : target.ActiveStateName;
            var taken = state == "Idle" || index >= 0 && state == "Recover";
            if (!taken && Time.unscaledTime < until) continue;

            _hits.RemoveAt(i);
            if (taken) Damage(target!, damage);
            TestEventLog.Log("pyre_hit_applied", ("arm", index), ("damage", damage), ("taken", taken));
        }

        SendState(arms.Select(a => a == null ? Unlit : Hp(a)).ToArray(), exposed);
    }

    private void SendState(int[] hps, bool exposed) {
        if (!_othersInScene()) return;

        var message = $"{PulseType}|arms|{string.Join("|", hps.Select(h => h.ToString(Invariant)))}|" +
                      (exposed ? "1" : "0") + "|" + string.Concat(
                          Enumerable.Range(0, Pods.Length).Select(i => Pod(i) is { activeSelf: false } ? "0" : "1")
                      );
        if (message == _sent && Time.unscaledTime < _nextSend) return;

        _sent = message;
        _nextSend = Time.unscaledTime + ResendSeconds;
        _send(message);
    }

    /// <summary>Brings an own arm to the HP of the scene host's. Returns true once it is there.</summary>
    private bool Follow(int index, PlayMakerFSM arm, int target) {
        if (target == Unlit) return true;

        var state = arm.ActiveStateName;
        if (state == "Dormant") {
            arm.SendEvent("BRAZIERS LIGHT");
            return false;
        }

        var hp = Hp(arm);
        if (hp != Unlit && hp <= target) return true;
        if (state != "Idle" && state != "Recover") return false;

        _last[index] = target;
        // As a hit of its own, so that it shows, shakes and breaks as it does at the scene host
        Damage(arm, hp - System.Math.Max(target, 0));
        // It can break from the number of its hits alone, which is no hit of this player
        _last[index] = Hp(arm);

        TestEventLog.Log("pyre_arm_followed", ("arm", index), ("hp", target), ("was", hp));
        return true;
    }

    private static void Damage(PlayMakerFSM fsm, int damage) {
        var dealt = fsm.FsmVariables.FindFsmInt("Damage Dealt");
        if (dealt != null) dealt.Value = damage;

        // Asked for the side of the hit: without anything there the core's FSM stays where it is
        var damager = fsm.FsmVariables.FindFsmGameObject("Damager");
        if (damager != null && HeroController.instance != null) damager.Value = HeroController.instance.gameObject;

        fsm.SendEvent("DAMAGED");
    }

    /// <summary>The HP of a lit arm, 0 for a broken one.</summary>
    private static int Hp(PlayMakerFSM arm) {
        var state = arm.ActiveStateName;
        if (state is "" or "Init" or "Check Side" or "Set L" or "Set R" or "Check U" or "Check D" or "Dormant" or
            "Light Up") return Unlit;
        if (state is "Break" or "Pop Core") return 0;

        return System.Math.Max(0, arm.FsmVariables.FindFsmInt("HP")?.Value ?? Unlit);
    }

    private static PlayMakerFSM? Fsm(GameObject gameObject, string name) =>
        gameObject.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == name);
}

/// <summary>Takes the hits on the core of the copy of Father of the Flame.</summary>
internal class PyreCoreHit : MonoBehaviour, IHitResponder {
    /// <summary>Where a hit goes, or null while the core is shut.</summary>
    public Action<int>? OnCoreHit;

    private float _next;

    public IHitResponder.HitResponse Hit(HitInstance damageInstance) {
        if (OnCoreHit == null || damageInstance.DamageDealt <= 0 || Time.unscaledTime < _next ||
            RemoteAttackComponent.IsRemoteAttack(damageInstance.Source) ||
            damageInstance.IsManualTrigger && !damageInstance.IsNailDamage) return IHitResponder.Response.None;

        _next = Time.unscaledTime + 0.1f;
        OnCoreHit(damageInstance.DamageDealt);
        return IHitResponder.Response.GenericHit;
    }
}
