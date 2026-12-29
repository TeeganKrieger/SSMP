// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-29: A takeover also switches off loose parts that the FSMs switch, whatever they hold at that moment
// 2026-12-29: What was put away with a side comes back with it, unless the FSMs switch it themselves
// 2026-12-29: Only parts that were on when the room was loaded are brought back

using System.Collections.Generic;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using TeamCherry.NestedFadeGroup;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// Keeps the current value of everything the FSMs of an entity switched (active state of children and scene objects,
/// renderers, colliders). The replayed FSM actions only reach the players that are in the scene at that moment, so a
/// player who enters a running fight got none of them (Moss Mother showed her cocoon and the cocoon mound again). The
/// scene host records the switched targets and sends the whole record when a value changes; the server keeps the last
/// one for later entrants, like all other component data.
internal class SwitchStateComponent : EntityComponent {
    /// <summary>
    /// What an action switches on its target.
    /// </summary>
    private enum Kind : byte {
        Active,
        Renderer,
        Collider,

        /// <summary>A looping sound that plays. An intro starts the loops of a fight (the fire of Father of the Flame).</summary>
        Loop,

        /// <summary>Whether a sound source is on at all.</summary>
        Sound,

        /// <summary>Whether a fade group shows at all (the perch lights of Crawfather's jurors).</summary>
        Alpha,

        /// <summary>A looping particle system that emits (the petals that follow Lost Lace).</summary>
        Particles
    }

    /// <summary>
    /// A switched target: its path, relative to the entity or from the scene root, and what is switched.
    /// </summary>
    private readonly record struct Key(bool Outside, string Path, Kind Kind);

    /// <summary>
    /// Seconds between checks of the switched targets for changed values.
    /// </summary>
    private const float SampleInterval = 0.25f;

    private const float DelayedSampleMargin = 0.02f;

    /// <summary>
    /// Most room objects and children made later per entity, so an FSM that switches ever new objects (spawned effects)
    /// cannot grow the record. The entity's own children do not count against it: a boss that switches a large room
    /// object with all below it (Widow's bells) must not lose its own attack warnings.
    /// </summary>
    private const int MaxTargets = 64;

    /// <summary>Most targets per entity in all.</summary>
    private const int MaxAllTargets = 200;

    /// <summary>Whether it was logged that the record is full.</summary>
    private bool _fullLogged;

    /// <summary>The children that were made for the copy, each only once.</summary>
    private readonly HashSet<string> _made = [];

    /// <summary>When a delayed activation is due, to be sent without waiting for the next sample.</summary>
    private float _delayedSample = float.MaxValue;

    /// <summary>
    /// The paths of the children of the host object as they were at the start: FSMs may unparent them later.
    /// </summary>
    private readonly Dictionary<Transform, string> _childPaths = new();

    /// <summary>
    /// Scene host: the switched objects.
    /// </summary>
    private readonly Dictionary<Key, GameObject> _targets = new();

    /// <summary>
    /// The last sent (scene host) or applied (client) values.
    /// </summary>
    private readonly Dictionary<Key, bool> _values = new();

    /// <summary>
    /// Boss only: which room objects were active (themselves) when the room was loaded.
    /// </summary>
    private readonly Dictionary<GameObject, bool> _loadedActive = new();

    /// <summary>
    /// Scene host: room objects that were switched along with their parent and are still as the room was loaded. A
    /// player who enters has them like that anyway, so they join the record only once they differ.
    /// </summary>
    private readonly Dictionary<Key, GameObject> _unchanged = new();

    /// <summary>
    /// Scene host: the FSMs that switched something, and the state each was last seen in.
    /// </summary>
    private readonly Dictionary<HutongGames.PlayMaker.Fsm, string> _switchingIn = new();

    private readonly List<HutongGames.PlayMaker.Fsm> _switching = [];

    /// <summary>
    /// The children of the host object and of the client copy as they were at the start, by their path. FSMs take some
    /// off later (Last Judge's flames and swing attack), which the path alone no longer finds.
    /// </summary>
    private readonly Dictionary<string, GameObject> _hostParts = new();

    private readonly Dictionary<string, GameObject> _clientParts;

    /// <summary>
    /// The loose parts switched off with an object that was put away, which no switch brings back (particles that are
    /// only told to emit). They are switched on again when their object is used again.
    /// </summary>
    private readonly HashSet<GameObject> _putAway = [];

    private bool _dirty;
    private float _nextSample;
    private readonly bool _isBoss;
    private bool _deathNoted;

    public SwitchStateComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        bool isBoss,
        Dictionary<string, GameObject> clientParts
    ) : base(netClient, entityId, gameObject) {
        _isBoss = isBoss;
        _clientParts = clientParts;
        var root = gameObject.Host.transform;
        foreach (var child in root.GetComponentsInChildren<Transform>(true)) {
            if (child != root) {
                _childPaths[child] = child.parent == root
                    ? Segment(child)
                    : _childPaths[child.parent] + "\n" + Segment(child);
                _hostParts[_childPaths[child]] = child.gameObject;
            }
        }

        // Before the fight and before any record is applied here. Bosses only: it walks the whole room
        if (!isBoss) return;

        foreach (var sceneRoot in gameObject.Host.scene.GetRootGameObjects()) {
            foreach (var transform in sceneRoot.GetComponentsInChildren<Transform>(true)) {
                _loadedActive[transform.gameObject] = transform.gameObject.activeSelf;
            }
        }
    }

    /// <summary>
    /// The objects below the given root by their path, to be taken before anything is taken off it.
    /// </summary>
    public static Dictionary<string, GameObject> PartsOf(Transform root) {
        var parts = new Dictionary<string, GameObject>();
        foreach (var child in root.GetComponentsInChildren<Transform>(true)) {
            if (child != root) parts[ChildPath(child, root)] = child.gameObject;
        }

        return parts;
    }

    /// <summary>
    /// This player takes over as scene host: what the copy had taken off itself stays in the room when the copy is put
    /// away, and nothing would end it (Last Judge's flame wheel stayed for good, and hurt). Switch off what shows or
    /// hurts, unless the original works with it.
    /// </summary>
    public void SwitchOffLooseCopyParts(IEnumerable<PlayMakerFSM> hostFsms) {
        var held = new HashSet<GameObject>();
        foreach (var fsm in hostFsms) {
            foreach (var variable in fsm.FsmVariables.GameObjectVariables) {
                if (variable.Value != null) held.Add(variable.Value);
            }
        }

        SwitchOffLoose(_clientParts, GameObject.Client, held, "copy");
    }

    private void SwitchOffLoose(
        Dictionary<string, GameObject> parts, GameObject? root, HashSet<GameObject>? held, string side
    ) {
        if (!_isBoss || root == null) return;

        var switched = new HashSet<GameObject>();
        foreach (var key in _values.Keys) {
            if (key is { Outside: false, Kind: Kind.Active } && parts.TryGetValue(key.Path, out var known)) {
                switched.Add(known);
            }
        }

        foreach (var part in parts.Values) {
            if (part == null || !part.activeSelf || part.transform.IsChildOf(root.transform) ||
                held?.Contains(part) == true || EntityRegistry.TryGetEntry(part, out _) ||
                // What the FSMs switch is switched on again when it is next used. A wheel can show with its hit box
                // off at that moment
                !switched.Contains(part) && part.GetComponentInChildren<DamageHero>() == null &&
                part.GetComponentInChildren<ParticleSystem>() == null) {
                continue;
            }

            part.SetActive(false);
            // Only what was on when the room was loaded: a hit box of a swing that is put away mid-swing stays off
            // until the swing turns it on again
            if (!switched.Contains(part) && (!_loadedActive.TryGetValue(part, out var loaded) || loaded)) {
                _putAway.Add(part);
            }
            TestEventLog.Log(
                "entity_loose_part_switched_off", ("ssmpId", EntityId), ("part", part.name), ("side", side)
            );
        }
    }

    /// <summary>
    /// Switch on again what was put away with one side's object, now that it is used again.
    /// </summary>
    private void BringBack(Dictionary<string, GameObject> parts, string side) {
        if (_putAway.Count == 0) return;

        foreach (var part in parts.Values) {
            if (part == null || !_putAway.Remove(part)) continue;

            part.SetActive(true);
            TestEventLog.Log(
                "entity_loose_part_brought_back", ("ssmpId", EntityId), ("part", part.name), ("side", side)
            );
        }
    }

    /// <summary>
    /// Whether the given action switches something that this component records.
    /// </summary>
    public static bool IsSwitchAction(FsmStateAction action) =>
        action is ActivateGameObject or ActivateGameObjectDelay or HutongGames.PlayMaker.Actions.ActivateAllChildren
            or ActivateAllChildrenV2 or SetMeshRenderer or SetSpriteRenderer or SetMeshRendererChildren
            or SetCollider or SetCircleCollider or SetPolygonCollider or SetColliderV2 or ActivateBoxCollider2D
            or SetAllPolygonColliders or SetVisibility or SetMeshRendererEveryFrame
            or AudioPlaySimple or AudioPlaySimpleV2 or SetAudioSource or FadeNestedFadeGroup
            or PlayParticleEmitter or PlayParticleEmitterInState or PlayParticleEmitterInStateV2
            or StopParticleEmitter;

    /// <summary>
    /// Scene host: record the targets of an action that was just entered.
    /// </summary>
    public void Note(FsmStateAction action) {
        if (IsControlled || action.Fsm == null) {
            return;
        }

        if (!_switchingIn.ContainsKey(action.Fsm)) _switching.Add(action.Fsm);
        _switchingIn[action.Fsm] = action.Fsm.ActiveStateName;

        switch (action) {
            case ActivateGameObject activate:
                var target = action.Fsm.GetOwnerDefaultTarget(activate.gameObject);
                Track(target, Kind.Active);
                if (activate.recursive.Value) {
                    TrackDescendants(target, Kind.Active);
                }

                break;
            case ActivateGameObjectDelay delayed:
                Track(action.Fsm.GetOwnerDefaultTarget(delayed.gameObject), Kind.Active);
                // The other players see the flash or attack this much later otherwise
                _delayedSample = Mathf.Min(_delayedSample, Time.unscaledTime + delayed.delay.Value + DelayedSampleMargin);
                break;
            case HutongGames.PlayMaker.Actions.ActivateAllChildren all:
                TrackDescendants(all.gameObject.Value, Kind.Active);
                break;
            case ActivateAllChildrenV2 allV2:
                TrackDescendants(allV2.gameObject.Value, Kind.Active);
                break;
            case SetMeshRenderer mesh:
                Track(action.Fsm.GetOwnerDefaultTarget(mesh.gameObject), Kind.Renderer);
                break;
            case SetSpriteRenderer sprite:
                Track(action.Fsm.GetOwnerDefaultTarget(sprite.gameObject), Kind.Renderer);
                break;
            case SetMeshRendererChildren meshes:
                TrackDescendants(action.Fsm.GetOwnerDefaultTarget(meshes.gameObject), Kind.Renderer);
                break;
            case SetCollider collider:
                Track(action.Fsm.GetOwnerDefaultTarget(collider.gameObject), Kind.Collider);
                break;
            case SetCircleCollider circle:
                Track(action.Fsm.GetOwnerDefaultTarget(circle.gameObject), Kind.Collider);
                break;
            case SetPolygonCollider polygon:
                Track(action.Fsm.GetOwnerDefaultTarget(polygon.gameObject), Kind.Collider);
                break;
            // These also write on every frame or when their state is left: the samples see that
            case SetColliderV2 colliderV2:
                Track(action.Fsm.GetOwnerDefaultTarget(colliderV2.Target), Kind.Collider);
                break;
            case ActivateBoxCollider2D box:
                Track(action.Fsm.GetOwnerDefaultTarget(box.gameObject), Kind.Collider);
                break;
            case SetAllPolygonColliders polygons:
                Track(action.Fsm.GetOwnerDefaultTarget(polygons.gameObject), Kind.Collider);
                break;
            case SetVisibility visibility:
                Track(action.Fsm.GetOwnerDefaultTarget(visibility.gameObject), Kind.Renderer);
                break;
            case SetMeshRendererEveryFrame everyFrame:
                Track(action.Fsm.GetOwnerDefaultTarget(everyFrame.gameObject), Kind.Renderer);
                break;
            case AudioPlaySimple { oneShotClip: not { Value: not null } } play:
                TrackLoop(action.Fsm.GetOwnerDefaultTarget(play.gameObject));
                break;
            case AudioPlaySimpleV2 { oneShotClip: not { Value: not null } } playV2:
                TrackLoop(action.Fsm.GetOwnerDefaultTarget(playV2.gameObject));
                break;
            // A loop that plays as soon as its source is on (the wings of the Moss Mother)
            case SetAudioSource audio:
                Track(action.Fsm.GetOwnerDefaultTarget(audio.gameObject), Kind.Sound);
                break;
            case FadeNestedFadeGroup fade:
                var faded = action.Fsm.GetOwnerDefaultTarget(fade.Target);
                if (faded != null && faded.GetComponent<NestedFadeGroupBase>() != null) Track(faded, Kind.Alpha);
                break;
            case PlayParticleEmitter emitter:
                TrackParticles(action.Fsm.GetOwnerDefaultTarget(emitter.gameObject));
                break;
            case PlayParticleEmitterInState inState:
                TrackParticles(action.Fsm.GetOwnerDefaultTarget(inState.gameObject));
                break;
            case PlayParticleEmitterInStateV2 inStateV2:
                TrackParticles(action.Fsm.GetOwnerDefaultTarget(inStateV2.gameObject));
                break;
            case StopParticleEmitter stopped:
                TrackParticles(action.Fsm.GetOwnerDefaultTarget(stopped.gameObject));
                break;
        }
    }

    private void TrackLoop(GameObject? target) {
        if (target != null && target.TryGetComponent<AudioSource>(out var source) && source.loop) {
            Track(target, Kind.Loop);
        }
    }

    /// <summary>Only loops: a burst is over before anyone could enter.</summary>
    private void TrackParticles(GameObject? target) {
        if (target != null && target.TryGetComponent<ParticleSystem>(out var particles) && particles.main.loop) {
            Track(target, Kind.Particles);
        }
    }

    private void TrackDescendants(GameObject? parent, Kind kind) {
        if (parent == null) {
            return;
        }

        foreach (var child in parent.GetComponentsInChildren<Transform>(true)) {
            if (child != parent.transform) {
                Track(child.gameObject, kind, true);
            }
        }
    }

    /// <param name="target">The switched object.</param>
    /// <param name="kind">What is switched on it.</param>
    /// <param name="withParent">Whether it was switched as one of all below another object.</param>
    private void Track(GameObject? target, Kind kind, bool withParent = false) {
        var host = GameObject.Host;
        // Its own sound source is the one thing of the entity object that has no other sync: the empty path
        if (target != null && target == host && kind == Kind.Sound) {
            _nextSample = 0f;
            _targets[new Key(false, "", kind)] = target;
            return;
        }

        // The entity object itself has its own sync (active state, mesh renderer, collider), so do other entities.
        // Never the hero, and nothing outside the scene of the entity (camera, managers)
        if (target == null || host == null || target == host || target.scene != host.scene ||
            target.GetComponentInParent<HeroController>(true) != null || EntityRegistry.TryGetEntry(target, out _)) {
            return;
        }

        // A child made after the start (the Cogwork Dancers' blade sphere) belongs to the entity as well: as a room
        // object it would be looked up below the original on the other screens, which is switched off
        var key = _childPaths.TryGetValue(target.transform, out var path)
            ? new Key(false, path, kind)
            : target.transform.IsChildOf(host.transform)
                ? new Key(false, ChildPath(target.transform, host.transform), kind)
                : new Key(true, ScenePath(target.transform), kind);
        // Sample on the next update, after the action has run
        _nextSample = 0f;

        // A large object switched with all below it (Widow's bells) would fill the record with parts that never change
        if (withParent && kind == Kind.Active && key.Outside && !_targets.ContainsKey(key) &&
            _loadedActive.ContainsKey(target)) {
            _unchanged[key] = target;
            return;
        }

        _unchanged.Remove(key);
        Add(key, target);
    }

    /// <summary>Put a target in the record, if there is room for it.</summary>
    private void Add(Key key, GameObject target) {
        if (!_targets.ContainsKey(key) && IsFull(target.transform)) {
            if (!_fullLogged) {
                _fullLogged = true;
                TestEventLog.Log(
                    "entity_switch_state_full",
                    ("ssmpId", EntityId), ("object", GameObject.Host != null ? GameObject.Host.name : null),
                    ("dropped", key.Path.Replace('\n', '/'))
                );
            }

            return;
        }

        _targets[key] = target;
    }

    /// <summary>Move the objects that no longer are as the room was loaded into the record.</summary>
    private void AddChanged() {
        List<Key>? changed = null;
        foreach (var (key, target) in _unchanged) {
            if (Read(target, key.Kind) != _loadedActive[target]) (changed ??= []).Add(key);
        }

        if (changed == null) return;

        foreach (var key in changed) {
            var target = _unchanged[key];
            _unchanged.Remove(key);
            // Destroyed by the game: no object to watch from here on
            if (target != null) Add(key, target);
        }
    }

    /// <summary>Whether the record has no room for a new target.</summary>
    private bool IsFull(Transform target) {
        if (_childPaths.ContainsKey(target)) {
            return _targets.Count >= MaxAllTargets;
        }

        var others = 0;
        foreach (var (key, known) in _targets) {
            if (key.Outside || known == null || !_childPaths.ContainsKey(known.transform)) others++;
        }

        return others >= MaxTargets || _targets.Count >= MaxAllTargets;
    }

    /// <summary>
    /// Scene host, the boss is dead: what it switched in the room belonged to the fight (its gates). Those switches
    /// leave the record, or a later entrant would be locked in or out by them; what the death itself switches from
    /// here on is recorded again.
    /// </summary>
    public void OnBossDeath() {
        if (!_isBoss || _deathNoted || IsControlled) {
            return;
        }

        _deathNoted = true;
        // All of these are room objects
        _unchanged.Clear();
        var removed = new List<Key>();
        foreach (var key in _values.Keys) {
            if (key.Outside) removed.Add(key);
        }

        foreach (var key in removed) {
            _values.Remove(key);
        }

        var targets = new List<Key>();
        foreach (var key in _targets.Keys) {
            if (key.Outside) targets.Add(key);
        }

        foreach (var key in targets) {
            _targets.Remove(key);
        }

        if (removed.Count == 0) return;

        Send();
        TestEventLog.Log("entity_switch_state_dropped", ("ssmpId", EntityId), ("targets", removed.Count));
    }

    /// <inheritdoc />
    public override void OnUpdate() {
        if (_isBoss && !_deathNoted && !IsControlled && GameObject.Host != null &&
            GameObject.Host.TryGetComponent<HealthManager>(out var health) && health.isDead) {
            OnBossDeath();
        }

        // What a state switches back when it is left is told at once, in the same update as the entity's own collider:
        // the rosary pilgrim's charge hit box was otherwise still on when its body was back, and clinked on the floor
        if (!IsControlled && StateLeft()) _nextSample = 0f;

        if (IsControlled || _targets.Count + _unchanged.Count == 0 || Time.unscaledTime < Mathf.Min(_nextSample, _delayedSample)) {
            return;
        }

        // Objects that are torn down with the scene are no state to report
        if (SSMP.Game.Client.Teleport.TeleportRecovery.IsTransitionState()) {
            return;
        }

        _nextSample = Time.unscaledTime + SampleInterval;
        if (Time.unscaledTime >= _delayedSample) _delayedSample = float.MaxValue;

        AddChanged();

        // No sound plays while the game is paused, which ends none of them
        var paused = AudioListener.pause || Time.timeScale <= 0f;
        foreach (var (key, target) in _targets) {
            if (paused && key.Kind == Kind.Loop) {
                continue;
            }

            var value = Read(target, key.Kind);
            if (!_values.TryGetValue(key, out var last) || last != value) {
                _values[key] = value;
                _dirty = true;
            }
        }

        if (!_dirty) {
            return;
        }

        _dirty = false;
        Send();
    }

    /// <summary>Whether an FSM that switched something has changed its state since the last update.</summary>
    private bool StateLeft() {
        var left = false;
        foreach (var fsm in _switching) {
            var state = fsm.ActiveStateName;
            if (state == _switchingIn[fsm]) continue;

            _switchingIn[fsm] = state;
            left = true;
        }

        return left;
    }

    private void Send() {
        var data = new EntityNetworkData {
            Type = EntityComponentType.SwitchState
        };
        data.Packet.Write((byte) _values.Count);
        foreach (var (key, value) in _values) {
            data.Packet.Write(key.Outside);
            data.Packet.Write((byte) key.Kind);
            data.Packet.Write(key.Path);
            data.Packet.Write(value);
        }

        SendData(data);
        TestEventLog.Log(
            "entity_switch_state_sent",
            ("ssmpId", EntityId), ("object", GameObject.Host != null ? GameObject.Host.name : null),
            ("targets", Describe(_values))
        );
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        // The scene host is the source of these values
        if (!IsControlled) {
            return;
        }

        var count = data.Packet.ReadByte();
        var changed = new Dictionary<Key, bool>();
        var missing = new List<string>();
        var received = new HashSet<Key>();
        for (var i = 0; i < count; i++) {
            var outside = data.Packet.ReadBool();
            var kind = (Kind) data.Packet.ReadByte();
            var key = new Key(outside, data.Packet.ReadString(), kind);
            var value = data.Packet.ReadBool();
            received.Add(key);

            // Only what the scene host changed, so the record does not override this client again on every send
            if (_values.TryGetValue(key, out var last) && last == value) {
                continue;
            }

            _values[key] = value;

            var target = Resolve(key, GameObject.Client);
            if (target == null) target = FindLoose(key);
            if (target == null && value && key.Path.Length > 0) target = MakeChild(key);
            if (target == null) {
                missing.Add(key.Path.Replace('\n', '/'));
            } else if (kind is Kind.Alpha or Kind.Particles && !alreadyInSceneUpdate) {
                // A player who is here gets the fade or the particles themselves replayed, this would cut in
            } else if (Write(target, key.Kind, value)) {
                changed[key] = value;
            }
        }

        // The record is complete: what it no longer has must not come back at a takeover
        var gone = new List<Key>();
        foreach (var key in _values.Keys) {
            if (!received.Contains(key)) gone.Add(key);
        }

        foreach (var key in gone) {
            _values.Remove(key);
        }

        if (changed.Count > 0 || missing.Count > 0) {
            TestEventLog.Log(
                "entity_switch_state_applied",
                ("ssmpId", EntityId), ("object", GameObject.Client != null ? GameObject.Client.name : null),
                ("onEntry", alreadyInSceneUpdate), ("changed", Describe(changed)), ("missing", missing)
            );
        }
    }

    /// <summary>
    /// This player was the scene host and is a client now: the client copy gets what was switched meanwhile.
    /// </summary>
    public void ApplyToClientCopy() {
        // Before the record, which has the last word
        BringBack(_clientParts, "copy");
        foreach (var (key, value) in _values) {
            var target = Resolve(key, GameObject.Client);
            if (target != null) {
                Write(target, key.Kind, value);
            }
        }

        _targets.Clear();
        _unchanged.Clear();
        _dirty = false;
        // The original is put away now: its loose parts would stay as they are on this screen only
        SwitchOffLoose(_hostParts, GameObject.Host, null, "original");
    }

    /// <summary>
    /// Taking over as scene host: the original object never got the replayed switches (they went to the client copy),
    /// and the record has to continue with the same targets.
    /// </summary>
    protected override void InitializeHost() {
        BringBack(_hostParts, "original");
        var applied = new Dictionary<Key, bool>();
        foreach (var (key, value) in _values) {
            var target = Resolve(key, GameObject.Host);
            if (target == null) {
                continue;
            }

            _targets[key] = target;
            // A part that is off the original already is not switched by the record: the next sample tells the others
            // what it really is, instead of a value of the previous host staying for good
            if (!key.Outside && GameObject.Host != null && !target.transform.IsChildOf(GameObject.Host.transform)) {
                continue;
            }

            if (Write(target, key.Kind, value)) {
                applied[key] = value;
            }
        }

        if (_targets.Count == 0) {
            return;
        }

        _dirty = true;
        _nextSample = 0f;
        TestEventLog.Log(
            "entity_switch_state_taken_over",
            ("ssmpId", EntityId), ("object", GameObject.Host != null ? GameObject.Host.name : null),
            ("targets", _targets.Count), ("changed", Describe(applied))
        );
    }

    /// <inheritdoc />
    public override void Destroy() {
    }

    private static bool Read(GameObject target, Kind kind) {
        // A target destroyed by the game is as good as switched off
        if (target == null) {
            return false;
        }

        if (kind == Kind.Active) {
            return target.activeSelf;
        }

        if (kind == Kind.Renderer) {
            return target.TryGetComponent<Renderer>(out var renderer) && renderer.enabled;
        }

        if (kind == Kind.Loop) {
            return target.TryGetComponent<AudioSource>(out var source) && source.isPlaying;
        }

        if (kind == Kind.Sound) {
            return target.TryGetComponent<AudioSource>(out var sound) && sound.enabled;
        }

        if (kind == Kind.Alpha) {
            return target.TryGetComponent<NestedFadeGroupBase>(out var group) && group.AlphaSelf > 0.01f;
        }

        if (kind == Kind.Particles) {
            return target.TryGetComponent<ParticleSystem>(out var particles) && particles.isEmitting;
        }

        return target.TryGetComponent<Collider2D>(out var collider) && collider.enabled;
    }

    /// <returns>Whether the value of the target had to be changed.</returns>
    private static bool Write(GameObject target, Kind kind, bool value) {
        if (Read(target, kind) == value) {
            return false;
        }

        if (kind == Kind.Active) {
            target.SetActive(value);
        } else if (kind == Kind.Renderer) {
            if (!target.TryGetComponent<Renderer>(out var renderer)) {
                return false;
            }

            renderer.enabled = value;
        } else if (kind == Kind.Alpha) {
            if (!target.TryGetComponent<NestedFadeGroupBase>(out var group)) {
                return false;
            }

            group.AlphaSelf = value ? 1f : 0f;
        } else if (kind == Kind.Loop) {
            if (!target.TryGetComponent<AudioSource>(out var source)) {
                return false;
            }

            if (value) {
                source.Play();
            } else {
                source.Stop();
            }
        } else if (kind == Kind.Sound) {
            if (!target.TryGetComponent<AudioSource>(out var sound)) {
                return false;
            }

            sound.enabled = value;
        } else if (kind == Kind.Particles) {
            if (!target.TryGetComponent<ParticleSystem>(out var particles)) {
                return false;
            }

            if (value) {
                particles.Play(false);
            } else {
                particles.Stop(false);
            }
        } else {
            if (!target.TryGetComponent<Collider2D>(out var collider)) {
                return false;
            }

            collider.enabled = value;
        }

        return true;
    }

    /// <summary>
    /// Name of the object plus its index among the siblings with that name.
    /// </summary>
    private static string Segment(Transform transform) {
        var index = 0;
        var parent = transform.parent;
        if (parent != null) {
            for (var i = 0; i < parent.childCount; i++) {
                var sibling = parent.GetChild(i);
                if (sibling == transform) {
                    break;
                }

                if (sibling.name == transform.name) {
                    index++;
                }
            }
        }

        return transform.name + "\t" + index;
    }

    /// <summary>The path of a child below the given root, as in <see cref="_childPaths"/>.</summary>
    private static string ChildPath(Transform child, Transform root) {
        var path = Segment(child);
        for (var parent = child.parent; parent != root; parent = parent.parent) {
            path = Segment(parent) + "\n" + path;
        }

        return path;
    }

    private static string ScenePath(Transform transform) {
        var path = Segment(transform);
        for (var parent = transform.parent; parent != null; parent = parent.parent) {
            path = Segment(parent) + "\n" + path;
        }

        return path;
    }

    /// <summary>
    /// The object of the key, for a child of the entity below the given object (host object or client copy).
    /// </summary>
    private GameObject? Resolve(Key key, GameObject? entityObject) {
        if (entityObject == null) {
            return null;
        }

        if (!key.Outside && key.Path.Length == 0) {
            return entityObject;
        }

        // The object itself, wherever it is by now
        if (!key.Outside) {
            var parts = entityObject == GameObject.Host ? _hostParts : _clientParts;
            if (parts.TryGetValue(key.Path, out var part) && part != null) return part;
        }

        var segments = key.Path.Split('\n');
        Transform? current = null;
        var start = 0;
        if (key.Outside) {
            var name = segments[0].Split('\t')[0];
            // The room of the original: the copy is made in the active scene, the original can live in an additive one
            // (boss scenes). Root objects have no index
            var scene = GameObject.Host != null ? GameObject.Host.scene : entityObject.scene;
            foreach (var root in scene.GetRootGameObjects()) {
                if (root.name == name) {
                    current = root.transform;
                    break;
                }
            }

            start = 1;
        } else {
            current = entityObject.transform;
        }

        for (var i = start; i < segments.Length && current != null; i++) {
            var parts = segments[i].Split('\t');
            var index = int.Parse(parts[1]);
            Transform? found = null;
            for (var j = 0; j < current.childCount; j++) {
                var child = current.GetChild(j);
                if (child.name == parts[0] && index-- == 0) {
                    found = child;
                    break;
                }
            }

            current = found;
        }

        return current == null ? null : current.gameObject;
    }

    /// <summary>
    /// A child that the copy's FSM has taken off the copy (Last Judge's chain and censer) and still holds: it is
    /// switched where it stands.
    /// </summary>
    private GameObject? FindLoose(Key key) {
        var copy = GameObject.Client;
        if (copy == null || key.Outside || key.Path.Contains("\n")) {
            return null;
        }

        var name = key.Path.Split('\t')[0];
        foreach (var fsm in copy.GetComponents<PlayMakerFSM>()) {
            foreach (var variable in fsm.FsmVariables.GameObjectVariables) {
                var held = variable.Value;
                if (held != null && held.transform.parent == null && held.scene.IsValid() && held.name == name) {
                    return held;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Make a child of the copy that the scene host switches on and that the copy lacks, with the action of the copy's
    /// own FSM that makes it: a player who came after that state never saw it run (Cogwork Dancers' blade sphere).
    /// </summary>
    private GameObject? MakeChild(Key key) {
        var copy = GameObject.Client;
        if (copy == null || key.Outside || key.Kind != Kind.Active || key.Path.Contains("\n")) {
            return null;
        }

        var name = key.Path.Split('\t')[0];
        foreach (var fsm in copy.GetComponents<PlayMakerFSM>()) {
            foreach (var state in fsm.FsmStates) {
                foreach (var action in state.Actions) {
                    if (action is not CreateObject create || create.storeObject is not { IsNone: false } ||
                        create.gameObject?.Value is not { } prefab || prefab.name + "(Clone)" != name) {
                        continue;
                    }

                    if (!_made.Add(key.Path)) return null;

                    var child = Object.Instantiate(prefab, copy.transform.position, Quaternion.identity);
                    child.SetActive(false);
                    child.transform.SetParent(copy.transform, true);
                    create.storeObject.Value = child;
                    TestEventLog.Log("entity_child_made", ("ssmpId", EntityId), ("object", copy.name), ("child", name));

                    return Resolve(key, copy);
                }
            }
        }

        return null;
    }

    private static string Describe(Dictionary<Key, bool> values) {
        var parts = new List<string>();
        foreach (var (key, value) in values) {
            var path = key.Path.Replace("\t0", "").Replace('\t', '#').Replace('\n', '/');
            parts.Add($"{path}:{key.Kind}={(value ? 1 : 0)}");
        }

        return string.Join(", ", parts);
    }
}
