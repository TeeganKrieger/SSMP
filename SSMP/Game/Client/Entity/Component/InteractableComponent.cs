// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// Which talk prompts of an enemy its own scripts have switched off. A boss that can be talked to before its fight
/// switches the prompt off in states that a player's copy never runs, so "Speak" stayed over the fighting boss. The
/// scene host reports what is off; the others only ever switch off what it names, and on again only what they switched
/// off here. A prompt with a script of its own on it (a talk each game runs for its own player) is left alone.
internal class InteractableComponent : EntityComponent {
    /// <summary>Seconds between two looks at the prompts.</summary>
    private const float SampleInterval = 0.25f;

    /// <summary>The most prompts of one enemy that are named.</summary>
    private const int MaxPaths = 8;

    /// <summary>The scripts of the original that do not run on the copies.</summary>
    private readonly List<PlayMakerFSM> _fsms;

    /// <summary>The switching actions of those scripts, per loaded script: a template that reloads has new ones.</summary>
    private readonly Dictionary<HutongGames.PlayMaker.Fsm, List<FsmStateAction>> _actions = new();

    /// <summary>What is off by the scene host's word, relative to the enemy; empty is the enemy object itself.</summary>
    private List<string> _off = [];

    /// <summary>The prompts that this component switched off on this screen.</summary>
    private readonly HashSet<InteractableBase> _switched = [];

    private float _nextSample;

    public InteractableComponent(
        NetClient netClient, ushort entityId, HostClientPair<GameObject> gameObject, List<PlayMakerFSM> fsms
    ) : base(netClient, entityId, gameObject) {
        _fsms = fsms;
    }

    private static bool IsSwitch(FsmStateAction action) =>
        action is ActivateInteractible or ActivateInteractibleComponent;

    public static bool Switches(PlayMakerFSM fsm) => fsm.FsmStates.Any(s => s.Actions.Any(IsSwitch));

    public override void OnUpdate() {
        if (IsControlled || GameObject.Host == null || Time.unscaledTime < _nextSample) return;

        _nextSample = Time.unscaledTime + SampleInterval;

        var off = Sample(GameObject.Host);
        if (off.SequenceEqual(_off)) return;

        _off = off;
        var data = new EntityNetworkData { Type = EntityComponentType.Interactable };
        data.Packet.Write((byte) off.Count);
        foreach (var path in off) data.Packet.Write(path);

        SendData(data);
        TestEventLog.Log(
            "entity_prompts_sent", ("ssmpId", EntityId), ("object", GameObject.Host.name),
            ("off", string.Join(",", off))
        );
    }

    /// <summary>The prompts that the scripts switch and that are off now. None once the enemy is dead.</summary>
    private List<string> Sample(GameObject host) {
        var off = new SortedSet<string>(System.StringComparer.Ordinal);
        if (host.TryGetComponent<HealthManager>(out var health) && health.isDead) return [];

        foreach (var fsm in _fsms) {
            if (fsm == null) continue;

            if (!_actions.TryGetValue(fsm.Fsm, out var actions)) {
                _actions[fsm.Fsm] = actions = fsm.FsmStates.SelectMany(s => s.Actions).Where(IsSwitch).ToList();
            }

            foreach (var action in actions) {
                foreach (var prompt in Targets(fsm, action)) {
                    if (prompt == null || !prompt.IsDisabled || !prompt.transform.IsChildOf(host.transform) ||
                        HasOwnTalk(prompt)) continue;

                    off.Add(PathBelow(prompt.transform, host.transform));
                }
            }
        }

        return off.Take(MaxPaths).ToList();
    }

    private static IEnumerable<InteractableBase?> Targets(PlayMakerFSM fsm, FsmStateAction action) {
        if (action is ActivateInteractibleComponent component) {
            return [component.TargetObject?.Value as InteractableBase];
        }

        var activate = (ActivateInteractible) action;
        var target = activate.Target == null ? null : fsm.Fsm.GetOwnerDefaultTarget(activate.Target);
        if (target == null) return [];

        return activate.UseChildren is { Value: true }
            ? target.GetComponentsInChildren<InteractableBase>(true)
            : target.GetComponents<InteractableBase>();
    }

    /// <summary>
    /// Whether the talk of this prompt is run by a script that each game has for itself, which then also switches it.
    /// </summary>
    private bool HasOwnTalk(InteractableBase prompt) => prompt.GetComponents<PlayMakerFSM>().Any(fsm => {
        if (_fsms.Contains(fsm)) return false;

        EntityInitializer.CheckPreProcessFsm(fsm);
        return fsm.FsmStates.Any(s => s.Actions.Any(
            a => IsSwitch(a) || a.GetType().Name.StartsWith("RunDialogue", System.StringComparison.Ordinal)
        ));
    });

    private static string PathBelow(Transform child, Transform root) {
        var path = "";
        for (var part = child; part != root; part = part.parent) {
            path = path.Length == 0 ? part.name : part.name + "/" + path;
        }

        return path;
    }

    /// <summary>
    /// The new scene host's original never ran the states that switched the prompts off: what the scene host before
    /// reported is applied to it once, and its scripts go on from there.
    /// </summary>
    public override void InitializeHost(uint sceneHostEpoch) {
        if (GameObject.Host != null) Apply(GameObject.Host.transform, _off);
        // They are this object's now: its scripts switch them on again, not a later report
        _switched.Clear();
        _nextSample = Time.unscaledTime + SampleInterval;
    }

    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        var count = data.Packet.ReadByte();
        var off = new List<string>(count);
        for (var i = 0; i < count; i++) off.Add(data.Packet.ReadString());

        if (!IsControlled) return;

        _off = off;
        if (GameObject.Client == null) return;

        var changed = Apply(GameObject.Client.transform, off);
        if (changed > 0) {
            TestEventLog.Log(
                "entity_prompts_applied", ("ssmpId", EntityId), ("object", GameObject.Client.name),
                ("off", string.Join(",", off)), ("changed", changed)
            );
        }
    }

    /// <summary>Switch the named prompts off, and on again those switched off here that are not named anymore.</summary>
    private int Apply(Transform root, List<string> off) {
        var named = new HashSet<InteractableBase>();
        foreach (var path in off) {
            var found = path.Length == 0 ? root : root.Find(path);
            if (found == null) continue;

            foreach (var prompt in found.GetComponents<InteractableBase>()) named.Add(prompt);
        }

        var changed = 0;
        foreach (var prompt in named.Where(p => !p.IsDisabled)) {
            prompt.Deactivate(false);
            _switched.Add(prompt);
            changed++;
        }

        foreach (var prompt in _switched.Where(p => p == null || !named.Contains(p)).ToList()) {
            _switched.Remove(prompt);
            if (prompt == null) continue;

            prompt.Activate();
            changed++;
        }

        return changed;
    }

    public override void Destroy() {
        _switched.Clear();
    }
}
