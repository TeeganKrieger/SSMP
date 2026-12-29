// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01 to 2026-12-04: Restored hooks, added component updates, quiet-frame skip, takeover fix, smoothing
// 2026-12-19 to 2026-12-24: Host takeover and demotion keep state, FSMs, body, animation, talks and arenas
// 2026-12-19 to 2026-12-24: Keep client copies passive, kinematic, out of the save and mirrored onto originals
// 2026-12-20 to 2026-12-24: Sync child animators, stable clip IDs, depth, colliders, sounds and more components
// 2026-12-20 to 2026-12-24: Limit and order action sends, rehook reloaded FSMs, fill empty object references
// 2026-12-20 to 2026-12-23: Handle special and boss deaths; removed Godhome and Hollow Knight corpse handling
// 2026-12-22 to 2026-12-24: Special cases for Widow, Garmond, Shakra, Blueblood, the whale and hunt targets
// 2026-12-27: No second run of a start that parks an enemy far away; a takeover switches body and renderer on again
// 2026-12-27: A child of a contact trigger is off as the room has it, not on as while the trigger wakes
// 2026-12-29: A demoted copy takes hit, collider and layer state; loose attack parts are found and switched off
// 2026-12-29: A change of the scene host keeps the colours of the sprites
// 2026-12-29: A hidden arena enemy waits for the fight again after the registration
// 2026-12-29: Late entrants get reassigned script variables and sprite colours with the room state

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Collection;
using SSMP.Fsm;
using SSMP.Game.Client.Entity.Action;
using SSMP.Game.Client.Entity.Component;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Math_Vector2 = SSMP.Math.Vector2;

//using Logger = SSMP.Logging.Logger;

// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
#pragma warning disable CS8604 // Possible null reference argument.
#pragma warning disable CS8602 // Dereference of a possibly null reference.
#pragma warning disable CS0618 // Type or member is obsolete
#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
#pragma warning disable CS0414 // Field is assigned but its value is never used

namespace SSMP.Game.Client.Entity;

/// <summary>
/// A networked entity that is either sending behaviour updates to the server or is entirely controlled by
/// updates from the server.
/// </summary>
internal class Entity {
    /// <summary>
    /// The net client for networking.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// MonoMod hook for tk2dSpriteAnimator.Play.
    /// </summary>
    private Hook? _spriteAnimatorPlayHook;

    /// <summary>
    /// MonoMod hook for ObjectPool.Recycle.
    /// </summary>
    private Hook? _objectPoolRecycleHook;

    /// <summary>
    /// MonoMod hook for ActivateGameObject.OnEnter.
    /// </summary>
    private Hook? _activateGameObjectHook;

    /// <summary>
    /// Whether the entity has a parent entity.
    /// </summary>
    private readonly bool _hasParent;

    /// <summary>
    /// The ID of the entity.
    /// </summary>
    public ushort Id { get; }

    /// <summary>
    /// The type of the entity.
    /// </summary>
    public EntityType Type { get; }

    /// <summary>
    /// Host-client pair for the game objects.
    /// </summary>
    public HostClientPair<GameObject> Object { get; }

    /// <summary>
    /// Gets the list of PlayMaker FSMs on the host game object.
    /// </summary>
    public List<PlayMakerFSM> HostFsms => _fsms.Host;

    /// <summary>
    /// The state of the object's first FSM: here if this game runs it, else as the scene host last said. Null without
    /// an FSM.
    /// </summary>
    public string? StateOfFirstFsm(bool isSceneHost) {
        if (Object.Host == null || Object.Host.GetComponent<PlayMakerFSM>() is not { } fsm) return null;
        if (isSceneHost) return fsm.ActiveStateName;

        var index = _fsms.Host.IndexOf(fsm);
        var said = index >= 0 && index < _fsmSnapshots.Count ? _fsmSnapshots[index].CurrentState : null;
        return string.IsNullOrEmpty(said) ? fsm.Fsm.StartState : said;
    }

    /// <summary>
    /// Gets the list of PlayMaker FSMs on the client game object.
    /// </summary>
    public List<PlayMakerFSM> ClientFsms => _fsms.Client;

    /// <summary>
    /// Host-client pair for the sprite animators.
    /// </summary>
    private HostClientPair<tk2dSpriteAnimator> _animator = new();

    /// <summary>
    /// Bi-directional lookup for animation clip names to IDs.
    /// </summary>
    private BiLookup<string, byte> _animationClipNameIds = new();

    /// <summary>
    /// Whether the host has an animator whose clip library was not assigned yet when the entity was created, so
    /// the animator sync is set up later (see <see cref="TryInitializeAnimator"/>).
    /// </summary>
    private bool _animatorPending;

    /// <summary>
    /// Number of times the pending animator setup was attempted.
    /// </summary>
    private int _animatorInitAttempts;

    /// <summary>
    /// Time of the next attempt to set up a pending animator.
    /// </summary>
    private float _nextAnimatorInitTime;

    /// <summary>
    /// The last clip of the host animator that was sent (or deliberately matched) to the other players. Used to
    /// detect clip changes that did not go through the hooked play method, and the initial clip.
    /// </summary>
    private tk2dSpriteAnimationClip? _lastSentClip;

    /// <summary>
    /// Host-client pair for the lists of FSMs on the entity.
    /// </summary>
    private readonly HostClientPair<List<PlayMakerFSM>> _fsms;

    /// <summary>The parts the original leaves behind in the room when it starts.</summary>
    private readonly DetachedParts _detachedParts;

    /// <summary>
    /// Dictionary mapping data types to entity components.
    /// </summary>
    private readonly Dictionary<EntityComponentType, EntityComponent> _components;

    /// <summary>
    /// Unique list of components that require periodic update calls on the host.
    /// </summary>
    private readonly List<EntityComponent> _updatableComponents;

    /// <summary>When the next wake-up of the original on a client may be logged.</summary>
    private float _nextWokenLog;

    /// <summary>
    /// Dictionary mapping FSM actions to their entity action data instances.
    /// </summary>
    private readonly Dictionary<FsmStateAction, HookedEntityAction> _hookedActions;

    /// <summary>
    /// Set of FSM action types that have been hooked to prevent duplicate hooks.
    /// </summary>
    private readonly HashSet<Type> _hookedTypes;

    /// <summary>
    /// The host FSM actions that switch objects, renderers or colliders, and their hooked types.
    /// </summary>
    private readonly HashSet<FsmStateAction> _switchActions;
    private readonly HashSet<FsmStateAction> _variableActions = [];

    /// <summary>The first action of each FSM when it was hooked, and whether it was ready then.</summary>
    private readonly Dictionary<PlayMakerFSM, (FsmStateAction? Action, bool Ready)> _hookedWith = [];
    private readonly HashSet<Type> _hookedVariableTypes = [];
    private SceneVariableComponent? _variables;

    private readonly HashSet<Type> _hookedSwitchTypes;

    /// <summary>
    /// Record of what those actions switched, or null without such actions.
    /// </summary>
    private SwitchStateComponent? _switches;

    /// <summary>The children of the client copy as it was made, see <see cref="SwitchStateComponent.PartsOf"/>.</summary>
    private readonly Dictionary<string, GameObject> _clientParts;

    /// <summary>Bosses only: their sound sources.</summary>
    private AudioComponent? _audio;

    /// <summary>
    /// Whether the unity game object for the host entity was originally active.
    /// </summary>
    private bool _originalIsActive;

    /// <summary>
    /// Whether the entity is controlled, i.e. in control by updates from the server.
    /// </summary>
    private bool _isControlled;

    /// <summary>
    /// Whether the scene host is determined, or alternatively whether the entity has been determined to be a host or client entity.
    /// </summary>
    private bool _isSceneHostDetermined;

    /// <summary>
    /// The last position of the entity.
    /// </summary>
    private Vector3 _lastPosition;

    /// <summary>
    /// Seconds after the last position change before the position is sent once more, so it lands in a later packet
    /// than the last move. Slightly longer than one send interval.
    /// </summary>
    private const float StopPositionDelay = 0.02f;

    /// <summary>
    /// The unscaled time at which the position of the entity last changed.
    /// </summary>
    private float _lastPositionChangeTime;

    /// <summary>
    /// Whether the position was sent once more after the entity stopped moving.
    /// </summary>
    private bool _stopPositionSent = true;

    /// <summary>Test events for turns that went out together with an action.</summary>
    private static readonly RateLimitedEventLog TurnSentLog = new("entity_turn_sent_with_action", 2);

    /// <summary>
    /// The last scale of the entity.
    /// </summary>
    private Vector3 _lastScale;

    /// <summary>
    /// Whether the game object for the entity was last active.
    /// </summary>
    private bool _lastIsActive;

    /// <summary>
    /// Whether to allow the client entity to animate itself.
    /// </summary>
    private bool _allowClientAnimation;

    /// <summary>
    /// List of snapshots for each FSM of a host entity that contain latest values for state and FSM variables.
    /// Used to check whether state/variables change and to update the server accordingly.
    /// </summary>
    private readonly List<FsmSnapshot> _fsmSnapshots;

    /// <summary>
    /// Interpolation component on the client object that smooths received position updates.
    /// </summary>
    private readonly PredictiveInterpolation _interpolation;

    /// <summary>
    /// Diagnostics: logs when the client copy stays away from the last position the scene host sent.
    /// </summary>
    private readonly ClientPositionWatch _positionWatch;

    /// <summary>
    /// The rigidbody of the client copy, which must stay kinematic while the scene host moves the entity.
    /// </summary>
    private Rigidbody2D? _clientBody;

    /// <summary>
    /// Whether it was logged that the client body had become dynamic.
    /// </summary>
    private bool _clientBodyLogged;

    public Entity(
        NetClient netClient,
        ushort id,
        EntityType type,
        GameObject hostObject,
        GameObject clientObject = null,
        params EntityComponentType[] types
    ) {
        _netClient = netClient;
        Id = id;

        Type = type;

        _isControlled = true;

        if (clientObject == null) {
            Object = new HostClientPair<GameObject> {
                Host = hostObject,
                Client = UnityEngine.Object.Instantiate(
                    hostObject,
                    hostObject.transform.position,
                    hostObject.transform.rotation
                )
            };

            DestroyManagedChildren(Object.Client);

            _hasParent = false;
        } else {
            Object = new HostClientPair<GameObject> {
                Host = hostObject,
                Client = clientObject
            };

            _hasParent = true;
        }

        // While they are all below it: some leave it later (the finger blades of Grand Mother Silk)
        Room.RoomLooks.NoteEntityParts(Object.Host);
        Room.RoomLooks.NoteEntityParts(Object.Client);

        // The original keeps what the save knows about this entity; the copy would add entries of its own
        foreach (var item in Object.Client.GetComponentsInChildren<PersistentBoolItem>(true)) {
            BoolDontSaveField?.SetValue(item, true);
        }

        foreach (var item in Object.Client.GetComponentsInChildren<PersistentIntItem>(true)) {
            IntDontSaveField?.SetValue(item, true);
        }

        Object.Client.transform.localScale = _lastScale = _hasParent
            ? Object.Host.transform.localScale
            : Object.Host.transform.lossyScale;

        // Store whether the host object was active and set it not active until we know if we are scene host
        // A contact trigger has its children on for a frame while it wakes (the gate spikes of Sister Splinter)
        var roomActive = Room.ContactChildren.OwnActive(Object.Host);
        _originalIsActive = roomActive ?? Object.Host.activeSelf;

        _lastIsActive = roomActive != false && (_hasParent ? Object.Host.activeSelf : Object.Host.activeInHierarchy);

        // Add a position interpolation component to the enemy so we can smooth out position updates
        if (!_hasParent) {
            EntityInitializer.SetOriginalParent(Object.Client, Object.Host.transform.parent);
        }

        _interpolation = Object.Client.AddComponent<PredictiveInterpolation>();
        _positionWatch = new ClientPositionWatch(id, type.ToString(), Object.Client, _interpolation);

        // Register an update event to send position updates and check for certain value changes
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;

        TryInitializeAnimator();

        // Always disallow the client object from being recycled, because it will simply be destroyed
        _objectPoolRecycleHook = new Hook(
            typeof(ObjectPool).GetMethod(
                nameof(ObjectPool.Recycle),
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static,
                null,
                [typeof(GameObject)],
                null
            ),
            ObjectPoolOnRecycleGameObject
        );

        // Register a hook for the ActivateGameObject action to update the active state of the host game object
        // before scene host is determined
        _activateGameObjectHook = new Hook(
            typeof(ActivateGameObject).GetMethod(
                nameof(ActivateGameObject.OnEnter),
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            ),
            OnDoActivateGameObject
        );

        _fsms = new HostClientPair<List<PlayMakerFSM>> {
            Host = Object.Host.GetComponents<PlayMakerFSM>().ToList(),
            Client = Object.Client.GetComponents<PlayMakerFSM>().ToList()
        };

        _hookedActions = new Dictionary<FsmStateAction, HookedEntityAction>();
        _hookedTypes = [];
        _switchActions = [];
        _hookedSwitchTypes = [];
        _fsmSnapshots = [];
        foreach (var fsm in _fsms.Host) {
            ProcessHostFsm(fsm);
        }

        // While the original still stands where the room put it
        _detachedParts = new DetachedParts(Id, Object.Host, _fsms.Host);

        // Remove all components that (re-)activate FSMs
        _localFsm = EntityRegistry.IsLocalFsm(type);
        if (!_localFsm && !_hasParent && Object.Host.transform.parent != null) {
            _clientLimits = Object.Client.GetComponent<ConstrainPosition>();
        }

        if (_localFsm) {
            BossDeathTracker.AddExempt(Object.Client.transform);
        }
        if (!_localFsm) {
            RemoveCopyGates();
            foreach (var fsmActivator in Object.Client.GetComponents<FSMActivator>()) {
                fsmActivator.StopAllCoroutines();
                UnityEngine.Object.Destroy(fsmActivator);
            }
        }

        // Before the client FSMs are initialised: they unparent children, and the two lists have to stay in step
        var clientDamageHeroes = Object.Client.GetComponentsInChildren<DamageHero>(true);

        // Also before they are initialised, for the switched children
        _clientParts = SwitchStateComponent.PartsOf(Object.Client.transform);

        foreach (var fsm in _fsms.Client) {
            ProcessClientFsm(fsm);
        }

        _components = new Dictionary<EntityComponentType, EntityComponent>();
        HandleComponents(types, clientDamageHeroes);

        HandleEnemyDeathEffects();

        _updatableComponents = new List<EntityComponent>();
        foreach (var component in _components.Values) {
            if (component != null &&
                component is not HealthManagerComponent &&
                !_updatableComponents.Contains(component)) {
                _updatableComponents.Add(component);
            }
        }

        Object.Host.SetActive(false);
        Object.Client.SetActive(false);

        // // Debug code that logs each action's OnEnter method call
        // foreach (var fsm in _fsms.Host) {
        //     foreach (var state in fsm.FsmStates) {
        //         foreach (var action in state.Actions) {
        //             FsmActionHooks.RegisterFsmStateActionType(action.GetType(), stateAction => {
        //                 if (stateAction != action) {
        //                     return;
        //                 }
        //
        //                 Logger.Debug($"Entity ({Id}, {Type}) has host FSM enter action: {state.Name}, {action.GetType()}, {state.Actions.ToList().IndexOf(action)}");
        //             });
        //         }
        //     }
        // }
    }

    /// <summary>
    /// Removes the gates with which the enemy switches itself off from the copy (the Flintbeetle of Bone_07 only with
    /// its quest). Whether the copy is there is the scene host's to say; asked again by the copy, the answer of this
    /// player's own save hid it. A gate that also switches objects outside of the enemy stays.
    /// </summary>
    private void RemoveCopyGates() {
        foreach (var gate in Object.Client.GetComponents<TestGameObjectActivator>()) {
            var activates = ActivatorTargetField?.GetValue(gate) as GameObject;
            var deactivates = ActivatorOffTargetField?.GetValue(gate) as GameObject;
            var self = Object.Client.transform;
            if (activates != self.gameObject && deactivates != self.gameObject) continue;
            if (activates != null && !activates.transform.IsChildOf(self)) continue;
            if (deactivates != null && !deactivates.transform.IsChildOf(self)) continue;

            // Destroying waits for the end of the frame, and until then it must not start
            gate.enabled = false;
            UnityEngine.Object.Destroy(gate);
            TestEventLog.Log("entity_copy_gate_removed", ("ssmpId", Id), ("object", Object.Host.name));
        }
    }

    private static readonly FieldInfo? ActivatorTargetField = typeof(TestGameObjectActivator).GetField(
        "activateGameObject", BindingFlags.Instance | BindingFlags.NonPublic
    );

    private static readonly FieldInfo? ActivatorOffTargetField = typeof(TestGameObjectActivator).GetField(
        "deactivateGameObject", BindingFlags.Instance | BindingFlags.NonPublic
    );

    /// <summary>
    /// Destroy the children of the given game object that are registered entities in the system themselves.
    /// Recursively go through the non-registered children as well.
    /// </summary>
    /// <param name="root">The root game object to start searching for children.</param>
    private void DestroyManagedChildren(GameObject root) {
        foreach (var child in root.GetChildren()) {
            // Corpses are never entities, but the registry matches by name part: "Corpse Tar Slug Expl(Clone)" would be
            // taken for a "Tar Slug" and the copy could not leave its corpse
            if (EntityManager.IsCorpseObject(child)) {
                continue;
            }

            if (EntityRegistry.TryGetEntry(child, out _ /*var entry*/)) {
                UnityEngine.Object.Destroy(child);
            } else {
                DestroyManagedChildren(child);
            }
        }
    }

    /// <summary>
    /// Limits in local space are meant in the parent of the original, which the client copy does not have: they would
    /// push it to a wrong place every frame. The scene host's positions are within the limits already.
    /// </summary>
    private void KeepClientUnconstrained() {
        if (_clientLimits == null || !_clientLimits.enabled || !_clientLimits.localSpace) return;

        _clientLimits.enabled = false;
        TestEventLog.Log(
            "entity_client_limits_off", ("ssmpId", Id), ("type", Type.ToString()), ("object", Object.Client.name)
        );
    }

    /// <summary>
    /// Keeps the body of the client copy kinematic, see <see cref="EntityInitializer.KeepClientRigidbodyKinematic"/>.
    /// </summary>
    private void KeepClientBodyKinematic() {
        if (_clientBody == null || !EntityInitializer.KeepClientRigidbodyKinematic(_clientBody)) {
            return;
        }

        if (!_clientBodyLogged) {
            _clientBodyLogged = true;
            TestEventLog.Log(
                "entity_client_body_kinematic",
                ("ssmpId", Id), ("type", Type.ToString()), ("object", Object.Client.name),
                ("gravityScale", _clientBody.gravityScale)
            );
        }
    }

    /// <summary>
    /// Disables the FSMs of the client object again if the game enabled them: the client object only shows the synced
    /// state of the scene host, so its FSMs must not run.
    /// </summary>
    private void DisableClientFsms() {
        if (_localFsm) {
            return;
        }

        var clientFsms = _fsms.Client;
        for (var i = 0; i < clientFsms.Count; i++) {
            var fsm = clientFsms[i];
            // Never touch the FSMs of the host object (they run the real enemy, including its death sequence)
            if (fsm != null && fsm.enabled && fsm.gameObject != Object.Host && !_fsms.Host.Contains(fsm) &&
                !KeepsOwnFsm(fsm)) {
                fsm.enabled = false;
                _clientFsmReenabled++;
                if (_clientFsmReenabled == 1) {
                    Logger.Info($"Client FSM '{fsm.FsmName}' of entity ({Id}, {Type}) was enabled by the game, disabled");
                }
            }
        }
    }

    /// <summary>
    /// Number of times a client FSM had to be disabled again, for logging only the first time.
    /// </summary>
    private int _clientFsmReenabled;

    /// <summary>
    /// Whether the client copy keeps its own FSMs enabled and only mirrors the activation of the host object
    /// (<see cref="EntityRegistryEntry.LocalFsm"/>): NPCs that every player has to be able to talk to.
    /// </summary>
    private bool _localFsm;

    private float _nextRestLog;

    /// <summary>
    /// A replayed action can give the copy a speed (a dash), while the one that ends it is not sent for enemies. As
    /// soon as the scene host's enemy stands still, nothing writes the position of the copy and it would fly on.
    /// </summary>
    private void StopRestingBody() {
        if (_localFsm || LeftToPlayer || _clientBody == null || !_interpolation.IsAtRest) {
            return;
        }

        var velocity = _clientBody.linearVelocity;
        if (velocity == Vector2.zero) {
            return;
        }

        _clientBody.linearVelocity = Vector2.zero;
        if (velocity.sqrMagnitude < 1f || Time.unscaledTime < _nextRestLog) {
            return;
        }

        _nextRestLog = Time.unscaledTime + 1f;
        TestEventLog.Log(
            "entity_copy_stopped", ("ssmpId", Id), ("object", Object.Client.name), ("speed", velocity.magnitude)
        );
    }

    /// <summary>
    /// The body of a beaten boss that every player talks to on their own: the scene host's copy moves and goes away
    /// with the talk of the scene host, this one stays for the talk of this player.
    /// </summary>
    public bool LeftToPlayer { get; set; }

    /// <summary>
    /// The local player plays this enemy's ending with the own original: the scene host's updates and a takeover leave
    /// it alone.
    /// </summary>
    private bool _playsLocally;

    public void PlayLocally() {
        _playsLocally = true;
        LeftToPlayer = true;
        if (_animator.Host != null) _animator.Host.playAutomatically = false;
        if (Object.Client == null) return;

        // The ending is laid out around the boss, so the original stands where the copy was seen
        if (!_hasParent) {
            DetachFromInactiveParent();
            Object.Host!.transform.position = Object.Client.transform.position;
        }

        Object.Client.SetActive(false);
    }

    private static readonly FieldInfo? BoolDontSaveField = typeof(PersistentItem<bool>).GetField(
        "dontSave", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );

    private static readonly FieldInfo? BoolLoadHandlersField = typeof(PersistentItem<bool>).GetField(
        "OnSetSaveState", BindingFlags.Instance | BindingFlags.NonPublic
    );

    /// <summary>
    /// The enemy lives in the shared world, but this player's own save may note it dead (watched die before, or not
    /// rested since). The original loads that note when it is first switched on, which on a takeover is now: it would
    /// vanish mid-fight, count as beaten and open the doors.
    /// </summary>
    private void ForgetOwnDeath() {
        var host = Object.Host.GetComponent<HealthManager>();
        var copy = Object.Client.GetComponent<HealthManager>();
        if (host == null || copy == null || copy.isDead || copy.hp <= 0 && !copy.hasSpecialDeath) return;

        var noted = host.isDead;
        host.isDead = false;

        var item = Object.Host.GetComponent<PersistentBoolItem>();
        if (item != null && !item.HasLoadedValue &&
            SceneData.instance.PersistentBools.TryGetValue(
                item.ItemData.SceneName, item.ItemData.ID, out var saved
            ) && saved.Value) {
            // Subscribed first: the game's own subscription must not come after the handlers are taken away
            host.OnAwake();
            BoolLoadHandlersField?.SetValue(item, null);
            noted = true;
        }

        if (noted) {
            TestEventLog.Log("own_death_note_ignored", ("ssmpId", Id), ("object", Object.Host.name));
        }
    }

    private static readonly FieldInfo? IntDontSaveField = typeof(PersistentItem<int>).GetField(
        "dontSave", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );

    /// <summary>
    /// The position limits of the client copy of an entity whose original has a parent, or null.
    /// </summary>
    private ConstrainPosition? _clientLimits;

    /// <summary>
    /// Hook the supported actions of an FSM of the host object.
    /// </summary>
    private void HookHostActions(PlayMakerFSM fsm) {
        var first = FirstAction(fsm);
        _hookedWith[fsm] = (first, first?.Fsm != null);

        // An FSM that every player runs for their own copy is not replayed from the scene host
        var states = KeepsOwnFsm(fsm) ? [] : fsm.FsmStates;
        for (var i = 0; i < states.Length; i++) {
            var state = states[i];
            //var stateName = state.Name;

            for (var j = 0; j < state.Actions.Length; j++) {
                var action = state.Actions[j];
                if (!action.Enabled) {
                    continue;
                }

                // Not only with its FSM set: the components are made from these sets right after, and an FSM that
                // was not ready yet would leave the enemy without them for good. Note checks the FSM itself
                if (SwitchStateComponent.IsSwitchAction(action)) {
                    _switchActions.Add(action);
                    if (_hookedSwitchTypes.Add(action.GetType())) {
                        FsmActionHooks.RegisterFsmStateActionType(action.GetType(), OnSwitchActionEntered);
                    }
                }

                if (BossRegistry.IsBoss(Type) && SceneVariableComponent.IsVariableAction(action)) {
                    _variableActions.Add(action);
                    if (_hookedVariableTypes.Add(action.GetType())) {
                        FsmActionHooks.RegisterFsmStateActionType(action.GetType(), OnVariableActionEntered);
                    }
                }

                if (!EntityFsmActions.SupportedActionTypes.Contains(action.GetType())) {
                    continue;
                }

                if (action.Fsm == null) {
                    continue;
                }

                _hookedActions[action] = new HookedEntityAction {
                    Action = action,
                    FsmIndex = _fsms.Host.IndexOf(fsm),
                    StateIndex = i,
                    ActionIndex = j
                };

                if (EntityFsmActions.IsTimedSpawnAction(action)) {
                    // Repeating spawners are synced per tick (they have nothing to send on enter)
                    EntityFsmActions.RegisterTickCallback(action, OnActionEntered);
                } else if (_hookedTypes.Add(action.GetType())) {
                    FsmActionHooks.RegisterFsmStateActionType(action.GetType(), OnActionEntered);
                }
            }
        }
    }

    /// <summary>
    /// The game can load the actions of an FSM anew after they were hooked (suspected for an enemy that is switched
    /// off when the room loads): the same states, new action objects, which the lookups by object do not know. Or the
    /// actions were not ready yet, so none was hooked. Checked by one action per FSM, so that it costs nothing: an
    /// action that is not found is usually one that is left out on purpose.
    /// </summary>
    private void RehookReloadedFsms() {
        for (var i = 0; i < _fsms.Host.Count; i++) {
            var fsm = _fsms.Host[i];
            if (fsm == null || !_hookedWith.TryGetValue(fsm, out var before)) {
                continue;
            }

            var first = FirstAction(fsm);
            if (first == null || (ReferenceEquals(first, before.Action) && (before.Ready || first.Fsm == null))) {
                continue;
            }

            HookHostActions(fsm);
            TestEventLog.Log(
                "entity_fsm_rehooked", ("ssmpId", Id), ("object", Object.Host.name), ("fsm", fsm.FsmName),
                ("state", fsm.ActiveStateName), ("reason", ReferenceEquals(first, before.Action) ? "not_ready" : "reloaded")
            );
        }
    }

    private static FsmStateAction? FirstAction(PlayMakerFSM fsm) {
        foreach (var state in fsm.FsmStates) {
            if (state.Actions.Length > 0) return state.Actions[0];
        }

        return null;
    }

    /// <summary>
    /// The FSM of an action that was not found may have been loaded anew since the last frame.
    /// </summary>
    private void RehookReloadedFsm(FsmStateAction self) {
        if (self.Fsm == null || Object.Host == null || self.Fsm.GameObject != Object.Host) {
            return;
        }

        RehookReloadedFsms();
    }

    /// <summary>
    /// Processes the given FSM for the host entity by hooking supported FSM actions.
    /// </summary>
    /// <param name="fsm">The Playmaker FSM to process.</param>
    private void ProcessHostFsm(PlayMakerFSM fsm) {

        EntityInitializer.CheckPreProcessFsm(fsm);

        HookHostActions(fsm);

        var snapshot = new FsmSnapshot {
            CurrentState = fsm.ActiveStateName,
            Floats = fsm.FsmVariables.FloatVariables.Select(f => f.Value).ToArray(),
            Ints = fsm.FsmVariables.IntVariables.Select(i => i.Value).ToArray(),
            Bools = fsm.FsmVariables.BoolVariables.Select(b => b.Value).ToArray(),
            Strings = fsm.FsmVariables.StringVariables.Select(s => s.Value).ToArray(),
            Vector2s = fsm.FsmVariables.Vector2Variables.Select(v => v.Value).ToArray(),
            Vector3s = fsm.FsmVariables.Vector3Variables.Select(v => v.Value).ToArray()
        };

        _fsmSnapshots.Add(snapshot);
    }

    /// <summary>
    /// The FSMs of a synced enemy that keep running on every player's copy. Shakra of the duel is talked to by each
    /// player (see <see cref="Room.ShakraDuelSync"/>). The whale's helper holds the splash at the surface above it,
    /// which would otherwise dive with the body.
    /// </summary>
    internal bool KeepsOwnFsm(PlayMakerFSM fsm) => Type switch {
        EntityType.MapperSparNPC => fsm.FsmName == "Dialogue",
        EntityType.BlueWhale => fsm.FsmName == "Effects Follow",
        _ => false
    };

    /// <summary>
    /// Processes the given FSM for the client entity by disabling it.
    /// </summary>
    /// <param name="fsm">The Playmaker FSM to process.</param>
    private void ProcessClientFsm(PlayMakerFSM fsm) {
        EntityInitializer.InitializeFsm(fsm);

        // Local FSM entities (NPCs) keep running their own FSMs on every client: the player talks to the copy
        if (_localFsm || KeepsOwnFsm(fsm)) {
            return;
        }

        // Crawlers (Mossgrub, ...) are removed from the client copy, but disabling a StartCrawler FSM stops it, and the
        // vanilla stop path calls Crawler.EndAmbientIdle, which starts the crawl coroutine on a Crawler whose Awake
        // never ran (inactive copy: no animator) and throws a NullReferenceException. Stop the crawlers first and
        // tolerate whatever the stop path still throws, the FSM is disabled either way.
        foreach (var crawler in fsm.GetComponents<Crawler>()) {
            if (crawler != null) {
                crawler.enabled = false;
            }
        }

        try {
            fsm.enabled = false;
        } catch (Exception e) {
            Logger.Debug($"Exception while disabling client FSM '{fsm.FsmName}' of {fsm.name}: {e.GetType().Name}");
        }
    }

    /// <summary>
    /// Check the host and client objects for components that are supported for networking.
    /// </summary>
    private void HandleComponents(EntityComponentType[] types, DamageHero[] clientDamageHeroes) {
        //var addedComponentsString = $"Adding components to entity ({Object.Host.name}, {Id}):";

        var hostHealthManager = Object.Host.GetComponent<HealthManager>();
        var clientHealthManager = Object.Client.GetComponent<HealthManager>();
        if (hostHealthManager != null && clientHealthManager != null) {
            var healthManager = new HostClientPair<HealthManager> {
                Host = hostHealthManager,
                Client = clientHealthManager
            };

            var hmComponent = new HealthManagerComponent(
                _netClient,
                Id,
                Object,
                healthManager,
                BossRegistry.IsBoss(Type)
            );
            _components[EntityComponentType.Death] = hmComponent;
            _components[EntityComponentType.Health] = hmComponent;
            _components[EntityComponentType.Invincibility] = hmComponent;
            _components[EntityComponentType.Hit] = hmComponent;

            Arena.ArenaDrops.MatchCopy(hostHealthManager, clientHealthManager, Id);

            // Check if the object from the health manager is in any of the colosseum trial scenes and remove the
            // geo drops from them if so
            var goScene = hostHealthManager.gameObject.scene.name;
            if (goScene is "Room_Colosseum_Bronze" or "Room_Colosseum_Silver" or "Room_Colosseum_Gold") {
                clientHealthManager.SetGeoSmall(0);
                clientHealthManager.SetGeoMedium(0);
                clientHealthManager.SetGeoLarge(0);
            }

            //addedComponentsString += " Death Health Invincibility";
        }

        var climber = Object.Client.GetComponent<Climber>();
        if (climber != null) {
            _components[EntityComponentType.Climber] = new ClimberComponent(
                _netClient,
                Id,
                Object,
                climber
            );
            _components[EntityComponentType.Rotation] = new RotationComponent(
                _netClient,
                Id,
                Object
            );

            //addedComponentsString += " Climber Rotation";
        }

        var hostColliders = Object.Host.GetComponents<Collider2D>();
        var clientColliders = Object.Client.GetComponents<Collider2D>();
        if (hostColliders.Length > 0 && clientColliders.Length > 0) {

            var colliders = new HostClientPair<Collider2D[]> {
                Host = hostColliders,
                Client = clientColliders
            };

            _components[EntityComponentType.Collider] = new ColliderComponent(
                _netClient,
                Id,
                Object,
                colliders
            );

            //addedComponentsString += " Collider";
        }

        var hostDamageHeroes = Object.Host.GetComponentsInChildren<DamageHero>(true);
        if (hostDamageHeroes.Length > 0 && clientDamageHeroes.Length > 0) {

            _components[EntityComponentType.DamageHero] = new DamageHeroComponent(
                _netClient,
                Id,
                Object,
                hostDamageHeroes,
                clientDamageHeroes
            );

            //addedComponentsString += " DamageHero";
        }

        var hostMeshRenderer = Object.Host.GetComponent<MeshRenderer>();
        var clientMeshRenderer = Object.Client.GetComponent<MeshRenderer>();
        if (hostMeshRenderer != null && clientMeshRenderer != null) {

            var meshRenderer = new HostClientPair<MeshRenderer> {
                Host = hostMeshRenderer,
                Client = clientMeshRenderer
            };

            _components[EntityComponentType.MeshRenderer] = new MeshRendererComponent(
                _netClient,
                Id,
                Object,
                meshRenderer
            );

            //addedComponentsString += " MeshRenderer";
        }

        EntityInitializer.RemoveClientTypes(Object.Client, Type);
        _clientBody = Object.Client.GetComponent<Rigidbody2D>();
        _components[EntityComponentType.Layer] = new LayerComponent(_netClient, Id, Object);

        if (!_localFsm && (Object.Host.GetComponent<HealthManager>() != null ||
                           Object.Host.GetComponent<Recoil>() != null)) {
            _components[EntityComponentType.SetupFields] = new SetupFieldsComponent(_netClient, Id, Object);
        }

        if (!_localFsm && _switchActions.Count > 0) {
            _components[EntityComponentType.SwitchState] = _switches = new SwitchStateComponent(
                _netClient, Id, Object, BossRegistry.IsBoss(Type), _clientParts);
        }

        if (!_localFsm && ScriptStateComponent.IsNeeded(_fsms.Host, Object.Host)) {
            _components[EntityComponentType.ScriptState] = new ScriptStateComponent(
                _netClient, Id, Object, _fsms.Host, _fsms.Client, _clientParts);
        }

        // Bosses and NPC-like enemies with a talk before their fight. Entities that run their own scripts need none
        var promptFsms = _fsms.Host.Where(f => !KeepsOwnFsm(f)).ToList();
        if (!_localFsm && promptFsms.Any(InteractableComponent.Switches)) {
            _components[EntityComponentType.Interactable] =
                new InteractableComponent(_netClient, Id, Object, promptFsms);
        }

        // Where a stand-in already drives the sounds of the copy (walkers, crawlers), it stays the only one
        if (!_localFsm && Object.Client.GetComponent<ClientEnemySounds>() == null) {
            // Of an ordinary enemy only its loops: they start by themselves or before the others came, so no replayed
            // action gives them to the copy
            var isBoss = BossRegistry.IsBoss(Type);
            if (isBoss
                    ? Object.Host.GetComponentInChildren<AudioSource>(true) != null
                    : AudioComponent.HasLoop(Object.Host)) {
                _components[EntityComponentType.Audio] = _audio = new AudioComponent(_netClient, Id, Object, !isBoss);
            }
        }

        if (!_localFsm) {
            _components[EntityComponentType.ReactionSound] = new ReactionSoundComponent(_netClient, Id, Object);
        }

        if (!_localFsm && DazeComponent.TryCreate(_netClient, Id, Object) is { } daze) {
            _components[EntityComponentType.Daze] = daze;
        }

        if (!_localFsm && Object.Host.TryGetComponent<BlackThreadState>(out var hostThread) &&
            Object.Client.TryGetComponent<BlackThreadState>(out var clientThread)) {
            _components[EntityComponentType.BlackThread] = new BlackThreadComponent(
                _netClient, Id, Object, hostThread, clientThread
            );
        }

        if (!_localFsm && _variableActions.Count > 0) {
            _components[EntityComponentType.SceneVariables] = _variables = new SceneVariableComponent(_netClient, Id, Object);
        }

        if (!_localFsm && Object.Host.TryGetComponent<Rigidbody2D>(out var hostBody)) {
            _components[EntityComponentType.Body] = new BodyComponent(_netClient, Id, Object, hostBody);
        }

        // Instantiate all types defined in the entity registry, which are passed to the constructor
        foreach (var type in types) {
            var component = ComponentFactory.InstantiateByType(type, _netClient, Id, Object);
            if (component != null) {
                _components[type] = component;
            }
        }

        // Z is not part of the position updates, but several enemies change it at runtime (for example moving from
        // the background to the foreground), so sync it for every entity. It is only sent when it changes.
        if (!_components.ContainsKey(EntityComponentType.ZPosition)) {
            _components[EntityComponentType.ZPosition] = new ZPositionComponent(_netClient, Id, Object);
        }
    }

    /// <summary>
    /// Handle specifics for a set of enemies that rely on EnemyDeathEffects for additional enemies.
    /// </summary>
    private void HandleEnemyDeathEffects() {
        // Hollow Knight specific death effects. Commented out since Silksong has different entities.
        /*
        string corpseName;
        switch (Type) {
            case EntityType.Ooma:
                corpseName = "Corpse Jellyfish(Clone)";
                break;
            case EntityType.Flukemon:
                corpseName = "Corpse Flukeman(Clone)";
                break;
            case EntityType.HuskHornhead:
                corpseName = "Zombie Spider 2(Clone)";
                break;
            case EntityType.WanderingHusk:
                corpseName = "Zombie Spider 1(Clone)";
                break;
            case EntityType.DungDefender:
                corpseName = "Corpse Dung Defender(Clone)";
                break;
            case EntityType.BrokenVessel:
                corpseName = "Corpse Infected Knight(Clone)";
                break;
            case EntityType.LostKin:
                corpseName = "Corpse Infected Knight Dream(Clone)";
                break;
            default:
                return;
        }

        Logger.Debug($"Entity ({Id}, {Type}) has corpse that is also enemy, deleting death effects and corpse from client entity");

        var enemyDeathEffects = Object.Client.GetComponent<EnemyDeathEffects>();
        if (enemyDeathEffects == null) {
            Logger.Debug("  EnemyDeathEffects is null, cannot remove");
        }
        UnityEngine.Object.Destroy(enemyDeathEffects);

        var corpse = Object.Client.FindGameObjectInChildren(corpseName);
        if (corpse != null) {
            Logger.Debug($"  Destroying corpse of client object: {corpse.name}");
            UnityEngine.Object.Destroy(corpse);
        } else {
            Logger.Debug("  Could not find corpse of client object");
        }
        */
    }

    /// <summary>
    /// How often one action is sent in one frame. FSMs that look for a free place try up to a hundred in a frame.
    /// </summary>
    private const int MaxSendsPerFrame = 20;

    /// <summary>
    /// The same for actions of which only the last one counts, because it overwrites the ones before.
    /// </summary>
    private const int MaxOverwritingSendsPerFrame = 2;

    private static bool IsOverwriting(FsmStateAction action) =>
        action switch {
            // Only of itself: a loop can also place one object after the other
            SetPosition { gameObject.OwnerOption: OwnerDefaultOption.UseOwner } => true,
            RandomFloat => true,
            _ => false
        };

    /// <summary>Unscaled time from which an action over the limit is logged again.</summary>
    private float _nextLimitLog;

    /// <summary>
    /// The frame in which each action was last entered, and how often in it.
    /// </summary>
    private readonly Dictionary<FsmStateAction, (int Frame, int Count)> _sends = new();

    /// <summary>
    /// Actions over the limit in this frame: only what they did last is sent, once the frame is over.
    /// </summary>
    private readonly HashSet<FsmStateAction> _overLimit = [];

    /// <summary>
    /// Whether the action was entered too often in this frame to be sent now.
    /// </summary>
    private bool IsOverLimit(FsmStateAction action) {
        var frame = Time.frameCount;
        var count = _sends.TryGetValue(action, out var last) && last.Frame == frame ? last.Count + 1 : 1;
        _sends[action] = (frame, count);
        if (count <= (IsOverwriting(action) ? MaxOverwritingSendsPerFrame : MaxSendsPerFrame)) {
            return false;
        }

        _overLimit.Add(action);
        if (count > MaxSendsPerFrame && Time.unscaledTime >= _nextLimitLog) {
            _nextLimitLog = Time.unscaledTime + 5f;
            TestEventLog.Log(
                "entity_action_over_limit", ("ssmpId", Id), ("object", Object.Host != null ? Object.Host.name : null),
                ("state", action.State?.Name), ("action", action.GetType().Name)
            );
        }

        return true;
    }

    /// <summary>
    /// Sends the last of the actions that were entered too often.
    /// </summary>
    private void SendOverLimit() {
        if (_overLimit.Count == 0) {
            return;
        }

        foreach (var action in _overLimit) {
            if (!_isControlled && _hookedActions.TryGetValue(action, out var hooked)) {
                SendActionData(action, hooked);
            }
        }

        _overLimit.Clear();
    }

    /// <summary>
    /// Callback method for entering a hooked FSM action.
    /// </summary>
    /// <param name="self">The FSM action instance that was entered.</param>
    private void OnActionEntered(FsmStateAction self) {
        if (_isControlled) {
            return;
        }

        if (!_hookedActions.TryGetValue(self, out var hookedEntityAction)) {
            RehookReloadedFsm(self);
            if (!_hookedActions.TryGetValue(self, out hookedEntityAction)) {
                return;
            }
        }

        if (IsOverLimit(self)) {
            return;
        }

        SendActionData(self, hookedEntityAction);
    }

    /// <summary>
    /// Sends the given hooked FSM action to the other players as a replay.
    /// </summary>
    /// <param name="self">The hooked FSM action.</param>
    /// <param name="hookedEntityAction">The hooked action with the FSM, state and action indices.</param>
    private void SendActionData(FsmStateAction self, HookedEntityAction hookedEntityAction) {
        var networkData = new EntityNetworkData {
            Type = EntityComponentType.Fsm
        };

        if (_fsms.Host.Count > 1) {
            networkData.Packet.Write((byte) hookedEntityAction.FsmIndex);
        }

        networkData.Packet.Write((byte) hookedEntityAction.StateIndex);
        networkData.Packet.Write((byte) hookedEntityAction.ActionIndex);

        // Only if the GetNetworkDataFromAction method returns true do we add the entity data
        // for sending
        if (!EntityFsmActions.GetNetworkDataFromAction(networkData, self)) {
            return;
        }

        // An enemy that turns or jumps in the same state as it starts its effects (FlipScale, then Activate) must
        // have done so on the other screen first, or the effects show on its wrong side. The scale of this frame is
        // otherwise only seen at the next update, often a packet later
        if (Object.Host != null && !_playsLocally) {
            var turned = (_hasParent ? Object.Host.transform.localScale : Object.Host.transform.lossyScale).x *
                _lastScale.x < 0f;
            SendTransformChanges();
            if (turned) TurnSentLog.Log(("ssmpId", Id), ("object", Object.Host.name), ("action", self.GetType().Name));
            SendSwitchedOnFirst(self);
        }

        _netClient.UpdateManager.AddEntityData(Id, networkData);
        EffectReplay.LogSent(self, Id);
    }

    /// <summary>
    /// An object from the pool starts the effects of its first state while it is being switched on (Last Judge's charge
    /// bombs and stomp waves). The switch is otherwise only sent at the next update, often a packet later, and the other
    /// players' copy is then still off when the effect arrives, which starts nothing.
    /// </summary>
    private void SendSwitchedOnFirst(FsmStateAction self) {
        if (_lastIsActive || !(_hasParent ? Object.Host.activeSelf : Object.Host.activeInHierarchy)) {
            return;
        }

        _lastIsActive = true;
        _netClient.UpdateManager.UpdateEntityIsActive(Id, true);
        TestEventLog.Log(
            "entity_active_sent_first", ("ssmpId", Id), ("object", Object.Host.name),
            ("state", self.State?.Name), ("action", self.GetType().Name)
        );
    }

    /// <summary>
    /// Callback method for entering an FSM action that switches objects, renderers or colliders on or off.
    /// </summary>
    /// <param name="self">The FSM action instance that was entered.</param>
    private void OnSwitchActionEntered(FsmStateAction self) {
        if (_isControlled) {
            return;
        }

        if (!_switchActions.Contains(self)) {
            RehookReloadedFsm(self);
        }

        if (_switchActions.Contains(self)) {
            _switches?.Note(self);
        }
    }

    /// <summary>
    /// Callback method for entering an FSM action that sets a variable of another FSM.
    /// </summary>
    /// <param name="self">The FSM action instance that was entered.</param>
    private void OnVariableActionEntered(FsmStateAction self) {
        if (_isControlled) {
            return;
        }

        if (!_variableActions.Contains(self)) {
            RehookReloadedFsm(self);
        }

        if (_variableActions.Contains(self)) {
            _variables?.Note(self);
        }
    }

    /// <summary>
    /// Scene client: the switched off original takes the place and facing of the copy. Room objects read it
    /// (spotlights, hair, death sequences, followers) and would see it stand where it started. Nothing is re-pointed,
    /// so what the room sends to the original or switches on it still goes there, and it stays off. A takeover writes
    /// the same values (<see cref="MakeHost"/>).
    /// </summary>
    private void MirrorCopyOnOriginal() {
        if (Object.Host == null || Object.Client == null) {
            return;
        }

        var copy = Object.Client.transform;
        var original = Object.Host.transform;

        // An NPC of its own on a boss (Bay Defeat NPC): nothing is sent for it. Its original lies where the boss does
        if (_localFsm && !_hasParent) {
            if (copy.position != original.position) copy.position = original.position;
            return;
        }

        var position = _hasParent ? copy.localPosition : copy.position;
        var current = _hasParent ? original.localPosition : original.position;
        var scale = copy.localScale;
        if (!_hasParent && original.parent != null) {
            // The copy is at the scene root, so its scale is the whole one. From the parent's scale and not from the
            // original's own, which could never leave zero again
            var parent = original.parent.lossyScale;
            scale = new Vector3(
                parent.x == 0f ? original.localScale.x : scale.x / parent.x,
                parent.y == 0f ? original.localScale.y : scale.y / parent.y,
                parent.z == 0f ? original.localScale.z : scale.z / parent.z
            );
        }

        if (current != position) {
            if (!_originalFollowLogged && Vector2.Distance(current, position) > 1f) {
                _originalFollowLogged = true;
                TestEventLog.Log("entity_original_follows_copy", ("ssmpId", Id), ("object", Object.Host.name));
            }

            if (_hasParent) {
                original.localPosition = position;
            } else {
                original.position = position;
            }
        }

        if (original.localScale != scale) {
            original.localScale = scale;
        }
    }

    /// <summary>Whether the original following its copy was logged, so it is logged once.</summary>
    private bool _originalFollowLogged;

    /// <summary>
    /// Sends the position and scale of the host object if they changed since the last time.
    /// </summary>
    [SuppressMessage("ReSharper", "CompareOfFloatsByEqualityOperator")]
    private void SendTransformChanges() {
        var transform = Object.Host.transform;

        // Unity already tracks transform mutations; avoid re-reading and comparing position/scale on quiet frames.
        if (transform.hasChanged) {
            var newPosition = _hasParent ? transform.localPosition : transform.position;
            if (newPosition != _lastPosition) {
                _lastPosition = newPosition;
                _lastPositionChangeTime = Time.unscaledTime;
                _stopPositionSent = false;

                _netClient.UpdateManager.UpdateEntityPosition(
                    Id,
                    new Math_Vector2(newPosition.x, newPosition.y)
                );
            }

            const float epsilon = 0.0001f;

            var newScale = _hasParent ? transform.localScale : transform.lossyScale;
            if (newScale != _lastScale) {
                var scaleData = new EntityUpdate.ScaleData {
                    origin = true
                };

                // The scale flag format cannot express z without x and y, so send all axes whenever z changed
                var zChanged = newScale.z != _lastScale.z;

                if (zChanged || newScale.x != _lastScale.x) {
                    scaleData.x = true;
                    scaleData.xScale = newScale.x;

                    if (System.Math.Abs(newScale.x - _lastScale.x * -1) < epsilon) {
                        scaleData.xFlipped = true;
                    }
                }

                if (zChanged || newScale.y != _lastScale.y) {
                    scaleData.y = true;
                    scaleData.yScale = newScale.y;

                    if (System.Math.Abs(newScale.y - _lastScale.y * -1) < epsilon) {
                        scaleData.yFlipped = true;
                    }
                }

                if (zChanged) {
                    scaleData.z = true;
                    scaleData.zScale = newScale.z;

                    if (System.Math.Abs(newScale.z - _lastScale.z * -1) < epsilon) {
                        scaleData.zFlipped = true;
                    }
                }

                _netClient.UpdateManager.UpdateEntityScale(Id, scaleData);

                _lastScale = newScale;
            }

            transform.hasChanged = false;
        }
    }

    /// <summary>
    /// Callback method for handling updates.
    /// </summary>
    [SuppressMessage("ReSharper", "CompareOfFloatsByEqualityOperator")]
    private void OnUpdate() {
        if (Object.Host == null) {
            // A boss that its death destroyed
            if (!_isControlled && !IsLeavingScene()) _switches?.OnBossDeath();

            // While this player leaves the scene, scene teardown destroys the objects: that is no state to report
            if (_lastIsActive && !IsLeavingScene()) {
                // If the host object was active, but now it null (or destroyed in Unity), we can send
                // to the server that the entity can be regarded as inactive

                _lastIsActive = false;

                _netClient.UpdateManager.UpdateEntityIsActive(
                    Id,
                    false
                );
            }

            return;
        }

        SendOverLimit();
        RehookReloadedFsms();

        // Its original is on and its copy off, by intent
        if (_playsLocally) return;

        var hostObjectActive = Object.Host.activeSelf;

        if (_animatorPending && Time.unscaledTime >= _nextAnimatorInitTime) {
            _nextAnimatorInitTime = Time.unscaledTime + 1f;
            if (++_animatorInitAttempts > 30) {
                _animatorPending = false;
            } else {
                TryInitializeAnimator();
            }
        }

        if (_isControlled) {
            if (hostObjectActive) {
                if (!_isSceneHostDetermined) {
                    _originalIsActive = Room.ContactChildren.OwnActive(Object.Host) ?? true;
                } else if (Time.unscaledTime >= _nextWokenLog) {
                    _nextWokenLog = Time.unscaledTime + 5f;
                    TestEventLog.Log(
                        "entity_original_woken", ("ssmpId", Id), ("object", Object.Host.name),
                        ("clip", _animator.Client?.CurrentClip?.name)
                    );
                }

                Object.Host.SetActive(false);
            }

            // Some enemies re-enable their own FSMs (a script or FSM action sets enabled) and the client copy would
            // then simulate the enemy a second time, next to the synced state from the scene host
            DisableClientFsms();
            KeepClientBodyKinematic();
            KeepClientUnconstrained();

            // Unscaled, because snapshot arrival times are unscaled
            if (_interpolation != null) {
                PredictiveInterpolation.AdaptToRTT(_netClient.UpdateManager.AverageRtt);
                _interpolation.ManualUpdate(Time.unscaledDeltaTime);
                StopRestingBody();
            }

            _positionWatch.Tick();
            _audio?.ClientTick();
            if (BossRegistry.IsBoss(Type)) (_goodSpot ??= new BossGoodSpot(Object.Host)).Observe(Object.Client);

            if (_isSceneHostDetermined) MirrorCopyOnOriginal();

            return;
        }

        foreach (var entityComponent in _updatableComponents) {
            entityComponent.OnUpdate();
        }

        _promotedWatch?.Tick();
        _fallGuard?.Tick();

        SyncAnimatorClip();

        SendTransformChanges();

        // Send the unchanged position once more after the entity stopped moving, so other clients see it stopped and
        // stop predicting its movement right away
        if (!_stopPositionSent && Time.unscaledTime - _lastPositionChangeTime >= StopPositionDelay) {
            _stopPositionSent = true;

            _netClient.UpdateManager.UpdateEntityPosition(
                Id,
                new Math_Vector2(_lastPosition.x, _lastPosition.y)
            );
        }

        var newActive = _hasParent ? Object.Host.activeSelf : Object.Host.activeInHierarchy;

        // While this player leaves the scene (transition started, objects get deactivated by the game or the unload)
        // the active state is no real entity state. Reporting it would hand the next scene host a deactivated boss.
        if (newActive != _lastIsActive && !(!newActive && IsLeavingScene())) {
            _lastIsActive = newActive;

            _netClient.UpdateManager.UpdateEntityIsActive(
                Id,
                newActive
            );
        }

        // Sync Host FSM states and variables.
        // To avoid garbage collection pressure, we first check for changes using simple, direct loops
        // (avoiding generic methods with delegates/closures) and only retrieve/populate EntityHostFsmData from the pool if a change is detected.
        for (byte fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];
            var snapshot = _fsmSnapshots[fsmIndex];

            var lastStateName = snapshot.CurrentState;
            var hasStateChange = fsm.ActiveStateName != lastStateName;

            var hasFloatsChange = false;
            for (byte i = 0; i < fsm.FsmVariables.FloatVariables.Length; i++) {
                if (fsm.FsmVariables.FloatVariables[i].Value != snapshot.Floats[i]) {
                    hasFloatsChange = true;
                    break;
                }
            }

            var hasIntsChange = false;
            for (byte i = 0; i < fsm.FsmVariables.IntVariables.Length; i++) {
                if (fsm.FsmVariables.IntVariables[i].Value != snapshot.Ints[i]) {
                    hasIntsChange = true;
                    break;
                }
            }

            var hasBoolsChange = false;
            for (byte i = 0; i < fsm.FsmVariables.BoolVariables.Length; i++) {
                if (fsm.FsmVariables.BoolVariables[i].Value != snapshot.Bools[i]) {
                    hasBoolsChange = true;
                    break;
                }
            }

            var hasStringsChange = false;
            for (byte i = 0; i < fsm.FsmVariables.StringVariables.Length; i++) {
                if (snapshot.Strings[i] != null && fsm.FsmVariables.StringVariables[i].Value != snapshot.Strings[i]) {
                    hasStringsChange = true;
                    break;
                }
            }

            var hasVector2SChange = false;
            for (byte i = 0; i < fsm.FsmVariables.Vector2Variables.Length; i++) {
                if (fsm.FsmVariables.Vector2Variables[i].Value != snapshot.Vector2s[i]) {
                    hasVector2SChange = true;
                    break;
                }
            }

            var hasVector3SChange = false;
            for (byte i = 0; i < fsm.FsmVariables.Vector3Variables.Length; i++) {
                if (fsm.FsmVariables.Vector3Variables[i].Value != snapshot.Vector3s[i]) {
                    hasVector3SChange = true;
                    break;
                }
            }

            // The timers of the many flames would be sent every frame: with a change of state is enough for them
            if (Type == EntityType.WispFireball) hasFloatsChange &= hasStateChange;

            if (hasStateChange || hasFloatsChange || hasIntsChange || hasBoolsChange || hasStringsChange ||
                hasVector2SChange || hasVector3SChange) {
                var data = ObjectPool<EntityHostFsmData>.Get();

                if (hasStateChange) {
                    snapshot.CurrentState = fsm.ActiveStateName;
                    data.Types.Add(EntityHostFsmData.Type.State);
                    data.CurrentState = (byte) Array.IndexOf(fsm.FsmStates, fsm.Fsm.ActiveState);
                }

                if (hasFloatsChange) {
                    data.Types.Add(EntityHostFsmData.Type.Floats);
                    for (byte i = 0; i < fsm.FsmVariables.FloatVariables.Length; i++) {
                        var val = fsm.FsmVariables.FloatVariables[i].Value;
                        if (val != snapshot.Floats[i]) {
                            snapshot.Floats[i] = val;
                            data.Floats[i] = val;
                        }
                    }
                }

                if (hasIntsChange) {
                    data.Types.Add(EntityHostFsmData.Type.Ints);
                    for (byte i = 0; i < fsm.FsmVariables.IntVariables.Length; i++) {
                        var val = fsm.FsmVariables.IntVariables[i].Value;
                        if (val != snapshot.Ints[i]) {
                            snapshot.Ints[i] = val;
                            data.Ints[i] = val;
                        }
                    }
                }

                if (hasBoolsChange) {
                    data.Types.Add(EntityHostFsmData.Type.Bools);
                    for (byte i = 0; i < fsm.FsmVariables.BoolVariables.Length; i++) {
                        var val = fsm.FsmVariables.BoolVariables[i].Value;
                        if (val != snapshot.Bools[i]) {
                            snapshot.Bools[i] = val;
                            data.Bools[i] = val;
                        }
                    }
                }

                if (hasStringsChange) {
                    data.Types.Add(EntityHostFsmData.Type.Strings);
                    for (byte i = 0; i < fsm.FsmVariables.StringVariables.Length; i++) {
                        var val = fsm.FsmVariables.StringVariables[i].Value;
                        if (snapshot.Strings[i] != null && val != snapshot.Strings[i]) {
                            snapshot.Strings[i] = val;
                            data.Strings[i] = val;
                        }
                    }
                }

                if (hasVector2SChange) {
                    data.Types.Add(EntityHostFsmData.Type.Vector2s);
                    for (byte i = 0; i < fsm.FsmVariables.Vector2Variables.Length; i++) {
                        var val = fsm.FsmVariables.Vector2Variables[i].Value;
                        if (val != snapshot.Vector2s[i]) {
                            snapshot.Vector2s[i] = val;
                            data.Vec2s[i] = (Math_Vector2) val;
                        }
                    }
                }

                if (hasVector3SChange) {
                    data.Types.Add(EntityHostFsmData.Type.Vector3s);
                    for (byte i = 0; i < fsm.FsmVariables.Vector3Variables.Length; i++) {
                        var val = fsm.FsmVariables.Vector3Variables[i].Value;
                        if (val != snapshot.Vector3s[i]) {
                            snapshot.Vector3s[i] = val;
                            data.Vec3s[i] = (SSMP.Math.Vector3) val;
                        }
                    }
                }

                _netClient.UpdateManager.AddEntityHostFsmData(Id, fsmIndex, data);
                ObjectPool<EntityHostFsmData>.Return(data);
            }
        }
    }

    /// <summary>
    /// Finds the sprite animator that drives the entity: the one on the object itself, or (many enemies keep their
    /// sprite on a child object) one in its children. Children often also hold effect animators (emerge, spit,
    /// hit effects) that are inactive and never show the entity's own animation, so the first animator on a
    /// child that is active is preferred over inactive ones. The host and client copy have the same hierarchy, so
    /// the index of the animator in the hierarchy identifies the matching animator on the other copy.
    /// </summary>
    /// <param name="gameObject">The entity object.</param>
    /// <param name="index">The index in the hierarchy of the animator to use, or -1 to pick one.</param>
    /// <returns>The animator, or null if there is none.</returns>
    private static tk2dSpriteAnimator? FindAnimator(GameObject gameObject, ref int index) {
        if (gameObject == null) {
            return null;
        }

        var animators = gameObject.GetComponentsInChildren<tk2dSpriteAnimator>(true);
        if (animators.Length == 0) {
            return null;
        }

        if (index >= 0) {
            return index < animators.Length ? animators[index] : null;
        }

        for (var i = 0; i < animators.Length; i++) {
            // The animator on the root itself (always first) or on a child that is active on its own
            if (animators[i].gameObject == gameObject || animators[i].gameObject.activeSelf) {
                index = i;
                return animators[i];
            }
        }

        index = 0;
        return animators[0];
    }

    /// <summary>
    /// Finds the sprite animators of the host and client object and sets up the clip name lookup and the play hook.
    /// An animator whose library is not assigned yet is retried later from the update loop.
    /// </summary>
    private void TryInitializeAnimator() {
        var index = -1;
        var host = FindAnimator(Object.Host, ref index);
        if (host == null) {
            _animatorPending = false;
            return;
        }

        if (host.Library == null) {
            // Some entities assign their library when they start, which can be after the entity was registered
            _animatorPending = true;
            return;
        }

        _animatorPending = false;

        var client = FindAnimator(Object.Client, ref index);
        _animator = new HostClientPair<tk2dSpriteAnimator> {
            Host = host,
            Client = client!
        };

        _animationClipNameIds = new BiLookup<string, byte>();

        // The IDs must mean the same clip on every machine, so they follow the sorted names and not the order in this
        // machine's library, which some enemies pick at random (FlockFlyer)
        var names = new SortedSet<string>(StringComparer.Ordinal);
        AddClipNames(names, host.Library);
        AddFlockAppearances(names);

        var clipIndex = 0;
        foreach (var name in names) {
            _animationClipNameIds.Add(name, (byte) clipIndex++);

            if (clipIndex > byte.MaxValue) {
                break;
            }
        }

        _spriteAnimatorPlayHook = new Hook(
            typeof(tk2dSpriteAnimator).GetMethod(
                nameof(tk2dSpriteAnimator.Play),
                [typeof(tk2dSpriteAnimationClip), typeof(float), typeof(float)]
            ),
            OnAnimationPlayed
        );
    }

    private static void AddClipNames(SortedSet<string> names, tk2dSpriteAnimation library) {
        foreach (var clip in library.clips) {
            if (!string.IsNullOrEmpty(clip.name)) {
                names.Add(clip.name);
            }
        }
    }

    /// <summary>
    /// A FlockFlyer (Brushflit) picks one of several libraries at random in Awake, on each machine and again on the
    /// client copy, so the clip names of all of them are needed. Whether it is there at all is the scene host's choice:
    /// the copy must not switch itself off at random when it is enabled.
    /// </summary>
    /// <param name="names">The clip names to add to.</param>
    private void AddFlockAppearances(SortedSet<string> names) {
        if (Object.Host.GetComponent<FlockFlyer>() == null) {
            return;
        }

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var appearances = typeof(FlockFlyer).GetField("appearances", flags)?.GetValue(
            Object.Host.GetComponent<FlockFlyer>()
        ) as Array;
        var libraries = 0;
        foreach (var entry in appearances ?? Array.Empty<object>()) {
            var appearance = entry?.GetType().GetField("Appearance", flags)?.GetValue(entry);
            var library = appearance?.GetType().GetField("AnimLib", flags)?.GetValue(appearance);
            if (library is tk2dSpriteAnimation animation && animation != null) {
                AddClipNames(names, animation);
                libraries++;
            }
        }

        var copy = Object.Client != null ? Object.Client.GetComponent<FlockFlyer>() : null;
        if (copy != null) {
            typeof(FlockFlyer).GetField("activeProbability", flags)?.SetValue(copy, 1f);
        }

        TestEventLog.Log(
            "entity_flock_clips",
            ("object", Object.Host.name), ("ssmpId", Id), ("libraries", libraries), ("clips", names.Count)
        );
    }

    /// <summary>
    /// Sends the current clip of the host animator when it differs from the last one that was sent. The play hook
    /// covers clip changes made through the animator's play method, but not the clip the animator already had when
    /// the entity became active, nor changes made while the entity was controlled by another player.
    /// </summary>
    private void SyncAnimatorClip() {
        var animator = _animator.Host;
        if (animator == null) {
            return;
        }

        var clip = animator.CurrentClip;
        if (clip == null || ReferenceEquals(clip, _lastSentClip)) {
            return;
        }

        _lastSentClip = clip;

        if (!_animationClipNameIds.TryGetValue(clip.name, out var animationId)) {
            return;
        }

        _netClient.UpdateManager.UpdateEntityAnimation(Id, animationId, (byte) clip.wrapMode);
    }

    /// <summary>
    /// Callback method for when the sprite animator plays an animation.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The sprite animator instance.</param>
    /// <param name="clip">The animation clip that was played.</param>
    /// <param name="clipStartTime">The start time of the animation clip.</param>
    /// <param name="overrideFps">The FPS override for the clip.</param>
    private void OnAnimationPlayed(
        Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float, float> orig,
        tk2dSpriteAnimator self,
        tk2dSpriteAnimationClip clip,
        float clipStartTime,
        float overrideFps
    ) {
        if (self == _animator.Client) {
            if (_allowClientAnimation) {
                orig(self, clip, clipStartTime, overrideFps);

                _allowClientAnimation = false;
            }

            return;
        }

        orig(self, clip, clipStartTime, overrideFps);

        if (self != _animator.Host) {
            return;
        }

        if (_isControlled) {
            return;
        }

        _lastSentClip = clip;

        if (!_animationClipNameIds.TryGetValue(clip.name, out var animationId)) {
            return;
        }

        _netClient.UpdateManager.UpdateEntityAnimation(
            Id,
            animationId,
            (byte) clip.wrapMode
        );
    }

    /// <summary>
    /// Callback method for when a game object is recycled. Used to prevent client objects from being recycled, which
    /// shouldn't happen because they are instantiated manually instead of from a pool.
    /// </summary>
    private void ObjectPoolOnRecycleGameObject(Action<GameObject> orig, GameObject obj) {
        if (obj == Object.Client) {
            return;
        }

        orig(obj);
    }

    /// <summary>
    /// Callback method for when the 'active' of the host game object is changed. Used to update whether the host
    /// game object should return to what active state after the scene host is determined.
    /// </summary>
    private void OnDoActivateGameObject(
        Action<ActivateGameObject> orig,
        ActivateGameObject self
    ) {
        // If the game object in the action is not our host game object, we skip it
        if (self.Fsm.GetOwnerDefaultTarget(self.gameObject) != Object.Host || Object.Host == null) {
            orig(self);
            return;
        }

        // If the host client is determined already we skip (although this hook should have been deregistered
        if (_isSceneHostDetermined) {
            orig(self);
            return;
        }

        // Update the original active value to whatever this action will set
        // Also, we do not let this action execute any further since we do not want it to modify our host object
        // before the scene host is determined
        _originalIsActive = self.activate.Value;

        // Without this the state never gets to its FINISHED transition
        if (!self.everyFrame) {
            self.Finish();
        }
    }

    /// <summary>
    /// Initializes the entity when the client user is the scene host.
    /// </summary>
    public void InitializeHost(uint sceneHostEpoch = 0) {
        var host = Object.Host;
        if (host == null) {
            Logger.Warn($"Host object of entity ({Id}, {Type}) was destroyed before the scene host was initialized");
        } else {
            ActivateObject(host, _originalIsActive);
            WaitForBattleAgain();

            // Also update the last active variable to account for this potential change
            // Otherwise we might trigger the update sending of activity twice
            _lastIsActive = _hasParent ? host.activeSelf : host.activeInHierarchy;
        }

        _netClient.UpdateManager.UpdateEntityIsActive(Id, _lastIsActive);

        _isControlled = false;
        _isSceneHostDetermined = true;

        foreach (var component in _components.Values) {
            component.IsControlled = false;
            component.InitializeHost(sceneHostEpoch);
        }

        // Deregister the hook for updating the active value of the host object
        _activateGameObjectHook?.Dispose();
        _activateGameObjectHook = null;
    }

    /// <summary>
    /// Switching the original off for the registration stops its FSMs, and switching it on starts them over. The
    /// "Attack" FSM of an arena pilgrim goes to "Battle Wait" only the first time (it clears its "Battler" variable),
    /// so it then walked around unseen with a body that nothing stops, attacked from there and flew out of the room.
    /// The arena waited for it until the gauntlet's safety net killed it. A new scene host resumes "Battle Wait"
    /// without the actions that hide it and hold its body, so the state is entered again there.
    /// </summary>
    private void WaitForBattleAgain() {
        var host = Object.Host;
        if (host.GetComponentInParent<BattleWave>(true) == null) return;
        if (host.GetComponent<MeshRenderer>() is not { enabled: false }) return;

        foreach (var fsm in _fsms.Host) {
            if (fsm.GetStateOrNull("Battle Wait") == null) continue;
            var startedOver = fsm.ActiveStateName == "Idle" &&
                              fsm.FsmVariables.FindFsmBool("Battler") is { Value: false };
            if (!startedOver && fsm.ActiveStateName != "Battle Wait") continue;

            fsm.SetState("Battle Wait");
            TestEventLog.Log("entity_battle_wait_restored", ("ssmpId", Id), ("object", host.name));
        }
    }

    /// <summary>
    /// Initializes the entity when the client user is a scene client. Only sets a variable to indicate the scene
    /// host has been determined.
    /// </summary>
    public void InitializeClient(uint sceneHostEpoch = 0) {
        // Demoted while staying in the scene: hand the simulation over to the client object
        if (_isSceneHostDetermined && !_isControlled) {
            Logger.Info($"Making entity ({Id}, {Type}) a client entity after demotion");
            MakeClient();
        }

        _isSceneHostDetermined = true;

        // Deregister the hook for updating the active value of the host object
        _activateGameObjectHook?.Dispose();
        _activateGameObjectHook = null;

        foreach (var component in _components.Values) {
            component.InitializeClient(sceneHostEpoch);
        }
    }

    /// <summary>Puts the variables of the previous scene host on an FSM of the host object.</summary>
    private void RestoreSnapshotVariables(int fsmIndex) {
        var fsm = _fsms.Host[fsmIndex];
        var snapshot = _fsmSnapshots[fsmIndex];
        FillHostObjectVariables(fsmIndex);

        for (var i = 0; i < snapshot.Floats.Length; i++) {
            fsm.FsmVariables.FloatVariables[i].Value = snapshot.Floats[i];
        }

        for (var i = 0; i < snapshot.Ints.Length; i++) {
            fsm.FsmVariables.IntVariables[i].Value = snapshot.Ints[i];
        }

        for (var i = 0; i < snapshot.Bools.Length; i++) {
            fsm.FsmVariables.BoolVariables[i].Value = snapshot.Bools[i];
        }

        for (var i = 0; i < snapshot.Strings.Length; i++) {
            fsm.FsmVariables.StringVariables[i].Value = snapshot.Strings[i];
        }

        for (var i = 0; i < snapshot.Vector2s.Length; i++) {
            fsm.FsmVariables.Vector2Variables[i].Value = snapshot.Vector2s[i];
        }

        for (var i = 0; i < snapshot.Vector3s.Length; i++) {
            fsm.FsmVariables.Vector3Variables[i].Value = snapshot.Vector3s[i];
        }
    }

    /// <summary>Resumes an FSM of the host object in the state of the previous scene host.</summary>
    private void ResumeSnapshotState(int fsmIndex, bool isBoss) {
        var fsm = _fsms.Host[fsmIndex];
        var snapshot = _fsmSnapshots[fsmIndex];

        // Before setting the state, we replace the actions of the to-be state to only include the ones that
        // should be executed again (including actions with "everyFrame" on true or that continuously check
        // collisions for example).
        if (string.IsNullOrEmpty(snapshot.CurrentState)) {
            //.Debug("Not setting FSM state, because current state is empty");
            return;
        }

        var state = fsm.GetStateOrNull(snapshot.CurrentState);
        if (state == null) {
            return;
        }

        var oldActions = state.Actions;
        // Bodies of bosses keep what the previous host's state entry set up (gravity, kinematic): the original
        // never ran that entry, so run the one-shot physics setup actions of the state again as well
        var newActions = oldActions.Where(a =>
            ActionRegistry.IsActionContinuous(a) || ActionRegistry.IsActionTransferSafeSetup(a) ||
            (isBoss && PhysicsSetupActionTypes.Contains(a.GetType().Name))
        ).ToArray();

        // Replace the actions, set the state and reset the actions again
        state.Actions = newActions;
        try {
            fsm.SetState(snapshot.CurrentState);
        } catch (Exception e) {
            // One action must not stop the takeover: the entity would stay without a scene host
            Logger.Warn($"Could not resume '{snapshot.CurrentState}' of entity ({Id}, {Type}): {e}");
            TestEventLog.Log(
                "promoted_fsm_resume_failed",
                ("ssmpId", Id), ("type", Type.ToString()), ("state", snapshot.CurrentState),
                ("error", e.GetType().Name)
            );
            SkipFailedActions(fsm);
        } finally {
            state.Actions = oldActions;
        }

        // Enabling the host object would otherwise reset the FSM to its start state (OnEnable with
        // RestartOnEnable) and re-enter the state with all actions (PlayMakerFSM.Start when not Started),
        // replaying boss intros mid-fight
        fsm.Fsm.RestartOnEnable = false;
        fsm.Fsm.Started = true;
    }

    /// <summary>
    /// An original that was never awake here (its room part was off when it was loaded) has its FSMs made anew from
    /// their templates as it is switched on, without the variables and the state just restored: Garmond would sit out
    /// his duel in "Dormant". Those are restored once more.
    /// </summary>
    private void RestoreReloadedFsms((HutongGames.PlayMaker.Fsm Fsm, FsmStateAction? First)[] before, bool isBoss) {
        var reloaded = Enumerable.Range(0, _fsms.Host.Count)
                                 .Where(i => !ReferenceEquals(_fsms.Host[i].Fsm, before[i].Fsm) ||
                                             !ReferenceEquals(FirstAction(_fsms.Host[i]), before[i].First))
                                 .ToArray();
        if (reloaded.Length == 0) return;

        var bodyState = new BodyStateGuard(Object.Host, Object.Client);
        foreach (var fsmIndex in reloaded) {
            EntityInitializer.InitializeFsm(_fsms.Host[fsmIndex]);
            RestoreSnapshotVariables(fsmIndex);
        }

        bodyState.Restore(Id);
        RehookReloadedFsms();

        var folder = EntityInitializer.GetOriginalParent(Object.Client);
        foreach (var fsmIndex in reloaded) {
            if (folder != null) {
                Room.LeftChildren.TakeOver(_fsms.Host[fsmIndex], folder, _fsmSnapshots[fsmIndex].CurrentState);
            }

            ResumeSnapshotState(fsmIndex, isBoss);
        }

        TestEventLog.Log(
            "promoted_fsm_reloaded", ("ssmpId", Id), ("object", Object.Host.name),
            ("states", string.Join(",", reloaded.Select(i =>
                $"{_fsms.Host[i].FsmName}:{_fsmSnapshots[i].CurrentState}>{_fsms.Host[i].ActiveStateName}"
            )))
        );
    }

    /// <summary>Garmond's way back from a duel to where he is talked to, from its first state on.</summary>
    private static readonly string[] WalkBackStates = ["Citadel Unalart Idle", "Cit WalkTo", "Cit NPC"];

    /// <summary>
    /// A new scene host's Garmond does not know where to walk back to: the first state of the way looks that up, and
    /// the states after it run only in part when resumed. He went after the hero instead, or kept the speed of the
    /// walk past its end, and fell off the walkway where nobody could ask him again. The way is gone once more, whole.
    /// </summary>
    private void RestartWalkBack() {
        if (Type != EntityType.GarmondAndZaza || !Object.Host.activeInHierarchy) return;

        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];
            var state = _fsmSnapshots[fsmIndex].CurrentState;
            if (fsm.FsmName != "Control" || !WalkBackStates.Contains(state)) continue;

            // The room part that the start of the way is looked up in
            var room = fsm.FsmVariables.FindFsmGameObject("Parent");
            var parent = Object.Host.transform.parent;
            if (room != null && room.Value == null && parent != null) room.Value = parent.gameObject;

            fsm.SetState(WalkBackStates[0]);
            TestEventLog.Log("promoted_walk_back_restarted", ("ssmpId", Id), ("from", state));
        }
    }

    /// <summary>
    /// Makes the entity a host entity if the client user became the scene host.
    /// </summary>
    public void MakeHost(uint sceneHostEpoch) {
        // The ending goes on as it runs: resuming the previous host's state would start it over or hide the original
        if (_playsLocally) return;

        LeftToPlayer = false;

        // Replayed shakes, rumble and particles belong to the previous host's FSM
        EffectReplay.StopAll("became_host");

        // If the client object is null, we don't have to care about doing anything for the host object anymore
        if (Object.Client == null) {
            if (Object.Host != null) {
                Object.Host.SetActive(false);
            }

            _isControlled = false;

            foreach (var component in _components.Values) {
                component.IsControlled = false;
                component.InitializeHost(sceneHostEpoch);
            }

            return;
        }

        // Widow after the last bind: the previous scene host left for the memory, nothing of her is left to show
        if (Reward.BindSequence.IsOver(Object.Host, _fsmSnapshots.Select(s => s.CurrentState))) {
            Object.Client.SetActive(false);
            Object.Host!.SetActive(false);
            _isControlled = false;
            _lastIsActive = false;
            _netClient.UpdateManager.UpdateEntityIsActive(Id, false);
            foreach (var component in _components.Values) {
                component.IsControlled = false;
                component.InitializeHost(sceneHostEpoch);
            }

            TestEventLog.Log("bind_boss_put_away", ("ssmpId", Id));
            return;
        }

        // The client object lives at the scene root, but the host object can be inside a container (e.g. "Pilgrims/
        // Pilgrim Folder") that is inactive on this client, because the game logic that activates it only ran on the
        // previous scene host. Enabling the host object would then leave it inactive in the hierarchy, so neither
        // object would be visible or simulated. Move the host object out of the inactive container instead.
        var clientActive = Object.Client.activeSelf;
        var restoredActive = false;
        if (!clientActive && _clientDeactivatedAt >= 0f && BossRegistry.IsBoss(Type) &&
            Time.unscaledTime - _clientDeactivatedAt <= HostLeaveDeactivationWindow) {
            // The previous host deactivated this boss right before it left (its scene teardown deactivates objects).
            // A boss that is still alive was fighting, so it keeps fighting on this host. A dead boss stays inactive.
            // The death of a boss may so far only be applied to the client copy, so check both objects.
            var hostHealth = Object.Host.GetComponent<HealthManager>();
            var clientHealth = Object.Client.GetComponent<HealthManager>();
            if (hostHealth != null && !hostHealth.isDead && hostHealth.hp > 0 &&
                (clientHealth == null || (!clientHealth.isDead && clientHealth.hp > 0))) {
                clientActive = true;
                restoredActive = true;
            }
        }

        if (!_hasParent && clientActive) {
            DetachFromInactiveParent();
        }

        if (_hasParent) {

            Object.Host.transform.localPosition = _lastPosition = Object.Client.transform.localPosition;
            Object.Host.transform.localScale = _lastScale = Object.Client.transform.localScale;
        } else {

            // World positions, as the updates of this entity are: the parent may also be scaled or rotated
            Object.Host.transform.position = _lastPosition = Object.Client.transform.position;

            // Since the scale of the client object is the entire scale we have and the host object scale can be in a
            // hierarchy, we need to calculate what the new local scale of the host will be to match the client scale
            var clientScale = Object.Client.transform.localScale;
            var hostLocalScale = Object.Host.transform.localScale;
            var hostLossyScale = Object.Host.transform.lossyScale;

            var newScaleX = hostLocalScale.x == 0 || hostLossyScale.x == 0
                ? 0f
                : clientScale.x / (hostLossyScale.x / hostLocalScale.x);
            var newScaleY = hostLocalScale.y == 0 || hostLossyScale.y == 0
                ? 0f
                : clientScale.y / (hostLossyScale.y / hostLocalScale.y);
            var newScaleZ = hostLocalScale.z == 0 || hostLossyScale.z == 0
                ? 0f
                : clientScale.z / (hostLossyScale.z / hostLocalScale.z);

            Object.Host.transform.localScale = _lastScale = new Vector3(newScaleX, newScaleY, newScaleZ);
        }

        // Make sure that the sprite animator doesn't play the default clip after enabling the object
        if (_animator.Host != null) {
            _animator.Host.playAutomatically = false;
        }

        // Looks at the original as it is before the previous host's body state goes on it
        var capture = CaptureRewind.For(Id, Object.Host, _fsms.Host);

        // The initialisation below runs "Dormant" and the like, which would hide or move a boss that is fighting
        var bodyState = new BodyStateGuard(Object.Host, Object.Client);

        //.Debug("  Restoring FSM variables from snapshots");

        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];

            // Force initialize the host FSM, since it might have been disabled before initializing
            EntityInitializer.InitializeFsm(fsm);

            RestoreSnapshotVariables(fsmIndex);
        }

        bodyState.Restore(Id);
        _detachedParts.Restore();
        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count && fsmIndex < _fsms.Client.Count; fsmIndex++) {
            CarryReassignedObjects(_fsms.Client[fsmIndex], _fsms.Host[fsmIndex]);
        }

        // Before any state is resumed: its actions may already use the folder of the original
        if (EntityInitializer.GetOriginalParent(Object.Client) is { } folder) {
            for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
                Room.LeftChildren.TakeOver(_fsms.Host[fsmIndex], folder, _fsmSnapshots[fsmIndex].CurrentState);
            }
        }

        var isBoss = BossRegistry.IsBoss(Type);
        // For every enemy: one that rolls or walks turns at what these report, and would roll on over the edge
        RepairCollisionHandleFlags();

        var restartOnEnable = _fsms.Host.Select(fsm => fsm.Fsm.RestartOnEnable).ToArray();
        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            ResumeSnapshotState(fsmIndex, isBoss);
        }

        // We need to set the isKinematic property of rigid bodies to ensure physics work again after enabling
        // the host object. In Hornet 1 this is necessary because another state sets this property normally in the
        // fight. See the "Wake" or "Refight Ready" state of the "Control" FSM on Hornet 1.
        // For the Mantis Lord and City Elevator entity, this should never be disabled, since they are always kinematic.
        var rigidBody = Object.Host.GetComponent<Rigidbody2D>();
        if (rigidBody != null) {
            rigidBody.isKinematic = false;
        }

        _isControlled = false;

        foreach (var component in _components.Values) {
            component.IsControlled = false;
        }

        if (_animator.Client != null) {
            var currentClip = _animator.Client.CurrentClip;
            if (currentClip != null) {
                var clientAnimation = currentClip.name;
                var wrapMode = currentClip.wrapMode;

                if (!ContinueAnimation(_animator.Client, _animator.Host, currentClip)) {
                    LateUpdateAnimation(_animator.Host, clientAnimation, wrapMode);
                }

                ReplayMissedMarker(_animator.Host);
            }
        }

        Object.Client.SetActive(false);
        if (isBoss && clientActive) {
            KeepAliveBossActive();
        }

        var loaded = _fsms.Host.Select(fsm => (fsm.Fsm, FirstAction(fsm))).ToArray();
        if (clientActive) ForgetOwnDeath();
        ActivateObject(Object.Host, clientActive);
        RestoreReloadedFsms(loaded, isBoss);
        // The original never got the colours that were replayed on the copy
        CarryTints(Object.Client, Object.Host);
        WaitForBattleAgain();

        // shortcut: FSMs still inactive here keep RestartOnEnable off, so a later re-enable by the game won't reset
        // them; restore it on their enable if an enemy ever relies on that reset
        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];
            if (fsm.gameObject.activeInHierarchy) {
                fsm.Fsm.RestartOnEnable = restartOnEnable[fsmIndex];
            }
        }

        ResumeWalking();
        RestartWalkBack();
        if (Type == EntityType.GarmondAndZaza) GamePatcher.HoldSparRange();

        _lastIsActive = _hasParent ? Object.Host.activeSelf : Object.Host.activeInHierarchy;

        // Report the resulting state, so the server and the other players match what this new scene host simulates
        _netClient.UpdateManager.UpdateEntityIsActive(Id, _lastIsActive);

        // Bosses and the enemies of an arena must not be lost to a fall that the takeover caused
        // Also strong enemies outside the boss list (Rock Roller): their fall would be saved as their defeat
        _fallGuard = BossRegistry.IsBoss(Type) || Object.Host.GetComponentInParent<BattleWave>(true) != null ||
                     Type == EntityType.Flintbeetle ||
                     Object.Host.GetComponent<HealthManager>() is { hp: >= 100 }
            ? new FallGuard(Id, Object.Host)
            : null;

        foreach (var component in _components.Values) {
            component.InitializeHost(sceneHostEpoch);

            if (component is HealthManagerComponent healthComponent) {
                healthComponent.TookOverAsHost = true;
                healthComponent.FallGuard = _fallGuard;
            }
        }

        // After the components: what the original works with is in its variables now
        _switches?.SwitchOffLooseCopyParts(_fsms.Host);

        SwitchOffFinishedTalker();
        _endedTalk = null;
        if (BossRegistry.IsBoss(Type)) EndBrokenTalk();
        ApplyStateBody(BossRegistry.IsBoss(Type));
        if (BossRegistry.IsBoss(Type)) {
            var derived = StateBodySetup.Apply(Object.Host, _fsms.Host);
            if (derived.Count > 0) {
                TestEventLog.Log(
                    "promoted_body_derived",
                    ("ssmpId", Id), ("object", Object.Host.name), ("changed", string.Join(",", derived))
                );
            }
        }

        capture?.Apply(
            _components.TryGetValue(EntityComponentType.Health, out var health)
                ? (health as HealthManagerComponent)?.HpBeforeRaise
                : null,
            _components.TryGetValue(EntityComponentType.SetupFields, out var setupFields)
                ? setupFields as SetupFieldsComponent
                : null
        );

        if (BossRegistry.IsBoss(Type)) {
            LogPromotedBossState(clientActive, restoredActive);
            _promotedWatch = new PromotedBossWatch(
                Id, Object.Host, _fsms.Host, _goodSpot ?? new BossGoodSpot(Object.Host),
                !BossRegistry.FightsBeyondGates(Type)
            );
            if (_endedTalk is { } talk) _promotedWatch.OnTalkEnded(talk.Fsm, talk.State);
            _promotedWatch.ResumeAtPromotion();
        }
    }

    /// <summary>
    /// The NPC of the talk before a fight is switched on with the rest of what the previous scene host had on, and as the
    /// original never had that talk it would start over in the middle of the fight: it makes the boss roar over its
    /// attack (Captain Blueblood's slash then waited for good for the end of a looping roar).
    /// </summary>
    private void SwitchOffFinishedTalker() {
        var npc = BossDeath.IntroTalkSync.FinishedTalker?.Invoke(Object.Host);
        if (npc == null || !npc.activeSelf) return;

        npc.SetActive(false);
        TestEventLog.Log(
            "promoted_talker_off", ("ssmpId", Id), ("object", Object.Host.name), ("npc", npc.name)
        );
    }

    /// <summary>The talk that the takeover ended, for the watch of the promoted boss.</summary>
    private (PlayMakerFSM Fsm, string State)? _endedTalk;

    /// <summary>The previous scene host left during a talk of the boss: go on as the game does after it.</summary>
    private void EndBrokenTalk() {
        if (!Object.Host.activeInHierarchy) return;

        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];
            var from = _fsmSnapshots[fsmIndex].CurrentState;
            if (fsm.ActiveStateName != from || BrokenTalk.StateAfter(fsm, from) is not { } to) continue;

            fsm.SetState(to);
            _endedTalk = (fsm, to);
            TestEventLog.Log(
                "promoted_talk_ended", ("ssmpId", Id), ("object", Object.Host.name), ("from", from), ("to", to)
            );
        }
    }

    /// <summary>
    /// The body as the resumed states have it. A state sets speed, gravity or kinematic once as it begins, which a
    /// resumed state does not do again, and the body state handed over by the previous scene host can be older than its
    /// FSM state: it stops sending as it leaves. So the one-time actions of the resumed states are run again, whether
    /// they move the body (Nyleth's 'Leap', which would wait for ever to arrive) or stop it (her 'Land', in which she
    /// flew out of the room with the speed of the leap). Called after the components have put the body state on the
    /// original, which would overwrite this.
    /// </summary>
    private void ApplyStateBody(bool isBoss) {
        if (!Object.Host.activeInHierarchy) return;

        var body = Object.Host.GetComponent<Rigidbody2D>();
        var handedOver = body != null ? body.linearVelocity : Vector2.zero;
        var speedSet = false;
        var mayMove = false;
        var endsByItself = false;
        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count; fsmIndex++) {
            var fsm = _fsms.Host[fsmIndex];
            var state = fsm.Fsm.ActiveState;
            if (state == null || state.Name != _fsmSnapshots[fsmIndex].CurrentState) continue;

            var set = new List<string>();
            foreach (var action in state.Actions) {
                if (!action.Enabled) continue;

                var name = action.GetType().Name;
                mayMove |= MovementActionParts.Any(name.Contains);
                endsByItself |= name.StartsWith("Wait") || name.Contains("AnimationEvents") ||
                                name.EndsWith("WithEvents");

                var velocity = VelocitySetupActionTypes.Contains(name);
                // A state that made its enemy visible or solid: the handed-over body may be from before it, and an
                // enemy of a wave that cannot be seen or hit holds the doors for good
                var switchesOn = action is SetCollider { active.Value: true } or SetMeshRenderer { active.Value: true };
                if (!velocity && !switchesOn && !PhysicsSetupActionTypes.Contains(name) ||
                    ActionRegistry.IsActionContinuous(action) ||
                    action.GetType().GetField("gameObject")?.GetValue(action) is not FsmOwnerDefault target ||
                    fsm.Fsm.GetOwnerDefaultTarget(target) != Object.Host) {
                    continue;
                }

                try {
                    action.OnEnter();
                    set.Add(name);
                    speedSet |= velocity;
                } catch (Exception e) {
                    Logger.Warn($"Could not set up the body of '{state.Name}' of ({Id}, {Type}) again: {e.Message}");
                }
            }

            if (set.Count > 0) {
                // Under gravity the handed-over speed is where the jump has got to: with the first speed again it would
                // jump a second time in the air. Only a stop is taken from the state then, for each direction
                if (body != null && body.gravityScale != 0f) {
                    var speed = body.linearVelocity;
                    if (speed.x != 0f && handedOver.x != 0f) speed.x = handedOver.x;
                    if (speed.y != 0f && handedOver.y != 0f) speed.y = handedOver.y;
                    body.linearVelocity = speed;
                }

                TestEventLog.Log(
                    "promoted_movement_resumed",
                    ("ssmpId", Id), ("object", Object.Host.name), ("state", state.Name),
                    ("actions", string.Join(",", set)),
                    ("speed", body != null ? body.linearVelocity.ToString() : null)
                );
            }
        }

        // A state that sets no speed, has nothing that moves or measures and ends on a timer or an animation cannot
        // be waiting for the speed it was handed. A boss without gravity would fly on with it for as long
        if (!isBoss || speedSet || mayMove || !endsByItself ||
            body == null || body.gravityScale != 0f ||
            body.bodyType == RigidbodyType2D.Static || body.linearVelocity == Vector2.zero) {
            return;
        }

        TestEventLog.Log(
            "promoted_speed_stopped",
            ("ssmpId", Id), ("object", Object.Host.name), ("speed", body.linearVelocity.ToString())
        );
        body.linearVelocity = Vector2.zero;
    }

    /// <summary>Actions that give a body its speed once.</summary>
    private static readonly HashSet<string> VelocitySetupActionTypes = [
        "SetVelocity2d", "SetVelocityByScale", "SetVelocityAsAngle"
    ];

    /// <summary>Action types (by name part) of a state that moves the body or waits for it to get somewhere.</summary>
    private static readonly string[] MovementActionParts = [
        "Velocity", "Accelerate", "Decelerate", "Chase", "Check", "Compare", "Test", "Distance", "Tween", "Translate",
        "MoveTowards", "MoveBy", "AnimatePosition", "AnimateX", "AnimateY", "AnimateRigidBody", "FlyTo", "RayCast",
        "Jitter", "Idle", "Buzz", "Walk"
    ];

    /// <summary>
    /// Walkers walk and turn in a coroutine, which has no "every frame" and starts only on an active object, so it was
    /// not resumed with the state. The body kept its speed and the enemy walked off its ledge.
    /// </summary>
    private void ResumeWalking() {
        foreach (var fsm in _fsms.Host) {
            if (fsm == null || !fsm.isActiveAndEnabled) continue;

            var state = fsm.GetStateOrNull(fsm.ActiveStateName);
            foreach (var walk in state?.Actions.OfType<WalkLeftRight>() ?? []) {
                if (!walk.Enabled) continue;

                try {
                    // On in the direction it had, without the random turn at the start
                    var keep = walk.keepDirection.Value;
                    walk.keepDirection.Value = true;
                    walk.startLeft.Value = false;
                    walk.startRight.Value = false;
                    walk.Active = true;
                    walk.Finished = false;
                    walk.Init(state);
                    walk.OnEnter();
                    walk.keepDirection.Value = keep;
                    TestEventLog.Log(
                        "promoted_walk_resumed", ("ssmpId", Id), ("object", Object.Host.name),
                        ("state", fsm.ActiveStateName), ("x", Object.Host.transform.position.x),
                        ("scaleX", Object.Host.transform.localScale.x)
                    );
                } catch (Exception e) {
                    Logger.Warn($"Could not resume the walk of entity ({Id}, {Type}): {e}");
                }
            }
        }
    }

    /// <summary>
    /// One-shot FSM actions that only set up the physics of the body (not gameplay), run again for the state of a
    /// promoted boss, because the promoted original never ran the entry of that state.
    /// </summary>
    private static readonly HashSet<string> PhysicsSetupActionTypes = [
        "SetGravity2dScale", "SetGravity2dScaleV2", "SetIsKinematic2d"
    ];

    /// <summary>
    /// Sets the PlayMaker physics event flags that the collision checks of the FSMs ask for in their
    /// <c>OnPreprocess</c>, in case they were not set on the promoted original (it was never simulated before).
    /// </summary>
    private void RepairCollisionHandleFlags() {
        foreach (var fsm in _fsms.Host) {
            if (fsm == null) {
                continue;
            }

            try {
                foreach (var state in fsm.FsmStates) {
                    foreach (var action in state.Actions) {
                        var name = action.GetType().Name;
                        if (name.StartsWith("CheckCollisionSide") || name.StartsWith("Trigger2dEvent") ||
                            name.StartsWith("Collision2dEvent")) {
                            action.OnPreprocess();
                        }
                    }
                }
            } catch (Exception e) {
                Logger.Warn($"Could not repair collision flags of FSM '{fsm.FsmName}' of entity ({Id}, {Type}): {e.Message}");
            }
        }
    }

    /// <summary>
    /// A boss that is still alive and was fighting must stay active on its new scene host. Its
    /// <see cref="DeactivateIfPlayerdataTrue"/> components deactivate it when this player's own save says the boss was
    /// defeated before (evaluated whenever they are enabled), which would end the fight silently for everybody.
    /// Disabling them keeps the boss active; they are not needed any more, the fight is already on.
    /// </summary>
    private void KeepAliveBossActive() {
        var health = Object.Host.GetComponent<HealthManager>();
        if (health == null || health.isDead || health.hp <= 0) {
            return;
        }

        foreach (var deactivator in Object.Host.GetComponentsInChildren<DeactivateIfPlayerdataTrue>(true)) {
            if (deactivator == null || !deactivator.enabled) {
                continue;
            }

            // Only the ones that would hide the boss itself: others hide parts of it (e.g. an item already taken)
            var target = deactivator.objectToDeactivate != null
                ? deactivator.objectToDeactivate
                : deactivator.gameObject;
            if (!Object.Host.transform.IsChildOf(target.transform)) {
                continue;
            }

            var flagValue = false;
            try {
                flagValue = !string.IsNullOrEmpty(deactivator.boolName) &&
                            PlayerData.instance.GetBool(deactivator.boolName);
            } catch (Exception) {
                // Reported as false below
            }

            deactivator.enabled = false;
            TestEventLog.Log(
                "promoted_boss_deactivator_disabled",
                ("ssmpId", Id), ("type", Type.ToString()), ("object", Object.Host.name),
                ("boolName", deactivator.boolName), ("flagValue", flagValue),
                ("deactivatorObject", deactivator.gameObject.name)
            );
        }
    }

    /// <summary>
    /// Test event <c>promoted_boss_state</c>: the active state a boss gets when it takes over as scene host, and why
    /// (client object state, how long ago the previous host deactivated it, parent chain when it stays inactive).
    /// </summary>
    private void LogPromotedBossState(bool clientActive, bool restoredActive) {
        var host = Object.Host;
        string? inactiveParent = null;
        for (var t = host.transform.parent; t != null; t = t.parent) {
            if (!t.gameObject.activeSelf) {
                inactiveParent = t.name;
                break;
            }
        }

        var health = host.GetComponent<HealthManager>();
        TestEventLog.Log(
            "promoted_boss_state",
            ("ssmpId", Id), ("type", Type.ToString()), ("object", host.name),
            ("clientActiveUsed", clientActive), ("restoredFromLeaveDeactivation", restoredActive),
            ("deactivatedAgo", _clientDeactivatedAt >= 0f ? System.Math.Round(Time.unscaledTime - _clientDeactivatedAt, 2) : null),
            ("hostActiveSelf", host.activeSelf), ("hostActiveInHierarchy", host.activeInHierarchy),
            ("inactiveParent", inactiveParent), ("hasParent", _hasParent),
            ("hp", health != null ? health.hp : null), ("isDead", health != null ? health.isDead : null),
            ("fsmStates", string.Join(",", _fsms.Host.Select(f => f != null ? f.FsmName + ":" + f.ActiveStateName : "null")))
        );

        // A boss the previous host did not show either is just dormant (e.g. before its fight), not a fault
        if (clientActive && !host.activeInHierarchy && !(health != null && (health.isDead || health.hp <= 0))) {
            TestEventLog.Log(
                "promoted_boss_inactive",
                ("ssmpId", Id), ("type", Type.ToString()), ("object", host.name), ("inactiveParent", inactiveParent)
            );
        }
    }

    /// <summary>
    /// Watches (and carefully recovers) the FSMs of a boss that took over as scene host, or null when it did not.
    /// </summary>
    private PromotedBossWatch? _promotedWatch;

    /// <summary>Gathered while another player simulates this boss.</summary>
    private BossGoodSpot? _goodSpot;

    /// <summary>
    /// Keeps a boss or arena enemy that took over as scene host from dying by a fall out of the room, or null.
    /// </summary>
    private FallGuard? _fallGuard;

    /// <summary>
    /// If the host object is inside an inactive parent hierarchy, move it to the scene root (keeping its world
    /// transform), so that activating it actually makes it active in the hierarchy.
    /// </summary>
    private void DetachFromInactiveParent() {
        var parent = Object.Host.transform.parent;
        if (parent == null || parent.gameObject.activeInHierarchy) {
            return;
        }

        // Battle scenes count the enemies of a wave by the children of the wave object, so moving an enemy out of
        // its wave would end the wave early. Activate the inactive parents instead. The same goes for the Skull Tyrant
        // boulders: their parent is an entity itself (inactive until it is made host too) that picks the boulder to drop
        // from its children.
        if (Type == EntityType.SkullTyrantBoulder || parent.GetComponentInParent<BattleWave>(true) != null) {
            Logger.Info(
                $"Host object of entity ({Id}, {Type}) has to stay in its inactive parent '{parent.name}', activating " +
                "its parents to take over as scene host"
            );

            for (var current = parent; current != null; current = current.parent) {
                if (!current.gameObject.activeSelf) {
                    current.gameObject.SetActive(true);
                }
            }

            return;
        }

        Logger.Info(
            $"Host object of entity ({Id}, {Type}) is inside inactive parent '{parent.name}', moving it to the " +
            "scene root to take over as scene host"
        );
        Object.Host.transform.SetParent(null, true);
    }

    /// <summary>
    /// Makes a host-controlled entity a client entity again when this client is demoted while staying in the scene:
    /// the client object takes over the host object's transform, animation and active state, and the host object is
    /// disabled and controlled by updates from the new scene host.
    /// </summary>
    private void MakeClient() {
        if (Object.Host == null || Object.Client == null) {
            _isControlled = true;
            return;
        }

        var hostActive = _hasParent ? Object.Host.activeSelf : Object.Host.activeInHierarchy;

        if (_hasParent) {
            Object.Client.transform.localPosition = Object.Host.transform.localPosition;
            Object.Client.transform.localScale = Object.Host.transform.localScale;
        } else {
            Object.Client.transform.position = Object.Host.transform.position;
            Object.Client.transform.localScale = Object.Host.transform.lossyScale;
        }

        if (_animator.Host != null && _animator.Client != null) {
            var currentClip = _animator.Host.CurrentClip;
            if (currentClip != null) {
                if (!ContinueAnimation(_animator.Host, _animator.Client, currentClip)) {
                    LateUpdateAnimation(_animator.Client, currentClip.name, currentClip.wrapMode);
                }
            }
        }

        CarryTints(Object.Host, Object.Client);

        _isControlled = true;
        foreach (var component in _components.Values) {
            component.IsControlled = true;
        }

        if (Object.Host != null) {
            Object.Host.SetActive(false);
        }

        _switches?.ApplyToClientCopy();
        for (var fsmIndex = 0; fsmIndex < _fsms.Host.Count && fsmIndex < _fsms.Client.Count; fsmIndex++) {
            CarryReassignedObjects(_fsms.Host[fsmIndex], _fsms.Client[fsmIndex]);
        }

        // What only updates of the scene host set on a copy is as old as when this player was last a client: a boss
        // could not be hit by who had been its scene host and was downed
        foreach (var component in _components.Values) {
            switch (component) {
                case HealthManagerComponent health:
                    health.ApplyToClientCopy();
                    break;
                case ColliderComponent collider:
                    collider.ApplyToClientCopy();
                    break;
                case LayerComponent layer:
                    layer.ApplyToClientCopy();
                    break;
            }
        }

        ActivateObject(Object.Client, hostActive);
        _audio?.ApplyToClientCopy();
    }

    /// <summary>
    /// Give the sprites of the object that takes over the colours of the one that was shown until now: an enemy that
    /// waits dark in the background and turns white as it comes (crows) was white on one of the two only.
    /// </summary>
    private void CarryTints(GameObject from, GameObject to) {
        var changed = 0;
        foreach (var sprite in from.GetComponentsInChildren<tk2dBaseSprite>(true)) {
            var path = "";
            for (var t = sprite.transform; t != null && t != from.transform; t = t.parent) {
                path = path.Length == 0 ? t.name : t.name + "/" + path;
            }

            var other = path.Length == 0 ? to.transform : to.transform.Find(path);
            var target = other == null ? null : other.GetComponent<tk2dBaseSprite>();
            if (target == null || target.color == sprite.color) continue;

            target.color = sprite.color;
            changed++;
        }

        if (changed > 0) {
            TestEventLog.Log("entity_tint_carried", ("ssmpId", Id), ("object", to.name), ("sprites", changed));
        }
    }

    /// <summary>
    /// Get an object describing the active state of the host and client object for structured logging.
    /// </summary>
    /// <returns>An anonymous object with the ID, type and active states.</returns>
    public object ToLogObject() {
        return new {
            id = Id,
            type = Type.ToString(),
            activeHost = Object.Host != null && Object.Host.activeInHierarchy,
            activeClient = Object.Client != null && Object.Client.activeInHierarchy
        };
    }

    /// <summary>
    /// The whale's head is drawn together with its body by a sorting group, which its copy is not part of. The head lies
    /// behind the depth of the group, so the body would cover the copy.
    /// </summary>
    private float InFrontOfBody(float depth) {
        if (Type != EntityType.BlueWhale) return depth;

        var body = Object.Host!.transform.parent;
        return body == null || body.GetComponent<UnityEngine.Rendering.SortingGroup>() == null
            ? depth
            : System.Math.Min(depth, body.position.z - 0.01f);
    }

    /// <summary>The local depth of the client object, as the scene host last sent it.</summary>
    private float ClientDepth() {
        var original = Object.Host!.transform;
        if (!_components.TryGetValue(EntityComponentType.ZPosition, out var component) ||
            component is not ZPositionComponent { Received: { } depth }) {
            return _hasParent ? original.localPosition.z : original.position.z;
        }

        var client = Object.Client!.transform;
        var position = client.position;
        return client.parent == null
            ? InFrontOfBody(depth)
            : client.parent.InverseTransformPoint(new Vector3(position.x, position.y, depth)).z;
    }

    /// <summary>
    /// Updates the position of the client entity.
    /// </summary>
    /// <param name="position">The new position.</param>
    public void UpdatePosition(Math_Vector2 position) {
        if (_localFsm || LeftToPlayer) {
            return;
        }

        if (Object.Client == null || Object.Host == null) {
            //.Warn($"Cannot update position for entity ({Id}, {Type}), client or host object is null");
            return;
        }

        var unityPos = new Vector3(
            position.X,
            position.Y,
            ClientDepth()
        );

        if (_interpolation == null) {
            return;
        }

        _positionWatch.NoteReceived(unityPos);
        _interpolation.SetNewPosition(unityPos);
    }

    /// <summary>
    /// Updates the scale of the client entity.
    /// </summary>
    /// <param name="scale">The new scale data.</param>
    public void UpdateScale(EntityUpdate.ScaleData scale) {
        if (_localFsm || LeftToPlayer || Object.Client == null) {
            return;
        }

        var transform = Object.Client.transform;
        var localScale = transform.localScale;

        if (scale.x) {
            if (scale.xFlipped) {
                var currentScaleX = localScale.x;

                if (currentScaleX > 0 != scale.xPos) {
                    currentScaleX *= -1;

                    localScale.x = currentScaleX;
                }
            } else {
                localScale.x = scale.xScale;
            }
        }

        if (scale.y) {
            if (scale.yFlipped) {
                var currentScaleY = localScale.y;

                if (currentScaleY > 0 != scale.yPos) {
                    currentScaleY *= -1;

                    localScale.y = currentScaleY;
                }
            } else {
                localScale.y = scale.yScale;
            }
        }

        if (scale.z) {
            if (scale.zFlipped) {
                var currentScaleZ = localScale.z;

                if (currentScaleZ > 0 != scale.zPos) {
                    currentScaleZ *= -1;

                    localScale.z = currentScaleZ;
                }
            } else {
                localScale.z = scale.zScale;
            }
        }

        transform.localScale = localScale;
    }

    /// <summary>
    /// Updates the animation of the client entity.
    /// </summary>
    /// <param name="animationId">The ID of the animation.</param>
    /// <param name="wrapMode">The wrap mode of the animation clip.</param>
    /// <param name="alreadyInSceneUpdate">Whether this update is when entering a new scene.</param>
    public void UpdateAnimation(
        byte animationId,
        tk2dSpriteAnimationClip.WrapMode wrapMode,
        bool alreadyInSceneUpdate
    ) {
        if (_localFsm || LeftToPlayer || _animator.Client == null) {
            return;
        }

        if (!_animationClipNameIds.TryGetValue(animationId, out var clipName)) {
            return;
        }

        // All paths lead to calling the Play method of the sprite animator that is hooked, so we allow the call
        // through the hook
        _allowClientAnimation = true;

        if (alreadyInSceneUpdate) {
            // Since this is an animation update from an entity that was already present in a scene,
            // we need to determine where to start playing this specific animation
            LateUpdateAnimation(_animator.Client, clipName, wrapMode);
        }

        // Otherwise, default to just playing the clip
        _animator.Client.Play(clipName);
    }

    /// <summary>
    /// Update the animation for the given animator with the given clip name and wrap mode. This assumes that we need
    /// to replicate animation behaviour for a late update.
    /// </summary>
    /// <param name="animator">The sprite animator to update.</param>
    /// <param name="clipName">The name of the animation clip.</param>
    /// <param name="wrapMode">The wrap mode for the animation.</param>
    private void LateUpdateAnimation(
        tk2dSpriteAnimator animator,
        string? clipName,
        tk2dSpriteAnimationClip.WrapMode wrapMode
    ) {
        if (wrapMode == tk2dSpriteAnimationClip.WrapMode.Loop) {
            animator.Play(clipName);
            return;
        }

        var clip = animator.GetClipByName(clipName);
        if (clip == null) {
            // The copy of a random-look enemy can have a library without this clip
            return;
        }

        switch (wrapMode) {
            case tk2dSpriteAnimationClip.WrapMode.LoopSection:
                // The clip loops in a specific section in the frames, so we start playing
                // it from the start of that section
                animator.PlayFromFrame(clipName, clip.loopStart);
                return;
            case tk2dSpriteAnimationClip.WrapMode.Once or tk2dSpriteAnimationClip.WrapMode.Single: {
                // Since the clip was played once, it stops on the last frame,
                // so we emulate that by only "playing" the last frame of the clip
                var clipLength = clip.frames.Length;
                animator.PlayFromFrame(clipName, clipLength - 1);

                break;
            }
        }
    }

    /// <summary>
    /// A change of the scene host in the middle of a clip: the other copy goes on where this one is. Its FSM waits for
    /// the end of the clip or for a marker in it, which would never come if the clip was put to its last frame.
    /// </summary>
    /// <returns>Whether the clip was still running and goes on.</returns>
    private static bool ContinueAnimation(
        tk2dSpriteAnimator from, tk2dSpriteAnimator? to, tk2dSpriteAnimationClip clip
    ) {
        if (to == null || !from.Playing || clip.wrapMode is not
                (tk2dSpriteAnimationClip.WrapMode.Once or tk2dSpriteAnimationClip.WrapMode.LoopSection)) {
            return false;
        }

        var target = to.GetClipByName(clip.name);
        var frame = from.CurrentFrame;
        if (target == null || frame < 0 || frame >= target.frames.Length) {
            return false;
        }

        to.PlayFromFrame(target, frame);
        to.ClipFps = from.ClipFps;
        return true;
    }

    /// <summary>
    /// The copy plays on while the scene host changes and can get past the marker that the resumed state waits for, or
    /// to the end of the clip. Put on at or after it, the marker never comes and the state never ends: an enemy would
    /// stay half appeared, without a collider. The clip goes back to just before what is waited for.
    /// </summary>
    private void ReplayMissedMarker(tk2dSpriteAnimator? animator) {
        var clip = animator == null ? null : animator.CurrentClip;
        if (clip == null || clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.Once) return;

        int from;
        if (animator!.AnimationEventTriggered != null &&
            Array.FindLastIndex(clip.frames, frame => frame.triggerEvent) is var marker and >= 0) {
            // A marker that is still to come needs nothing
            if (animator.Playing && animator.CurrentFrame < marker) return;

            from = marker - 1;
        } else if (animator.AnimationCompleted != null && !animator.Playing) {
            from = clip.frames.Length - 2;
        } else {
            return;
        }

        animator.PlayFromFrame(clip, System.Math.Max(from, 0));
        TestEventLog.Log(
            "promoted_marker_replayed", ("ssmpId", Id), ("object", Object.Host.name), ("clip", clip.name),
            ("frame", System.Math.Max(from, 0))
        );
    }

    /// <summary>
    /// Set the active state of an entity object. When activating, the behaviours in its hierarchy are enabled only
    /// after the object is active: some enemies detach child objects (patrol points, home positions, alert ranges)
    /// with <c>SetParent</c> in <c>OnEnable</c> or in an FSM start state, which Unity refuses ("Cannot set the parent
    /// of the GameObject ... while activating or deactivating the parent") inside the <c>SetActive</c> call, leaving
    /// the child attached. Enabling a behaviour on an active object runs its <c>OnEnable</c> outside of that call.
    /// </summary>
    /// <param name="gameObject">The object.</param>
    /// <param name="active">The new active state.</param>
    internal static void ActivateObject(GameObject gameObject, bool active) {
        // Unity null check: the object may have been destroyed by the game (scene cleanup, Destroy in an FSM)
        if (gameObject == null) {
            Logger.Warn($"ActivateObject({active}) called on a destroyed or null game object, ignoring");
            return;
        }

        if (!active || gameObject.activeSelf) {
            gameObject.SetActive(active);
            return;
        }

        // Disabling behaviours of an inactive object does not call OnDisable
        var behaviours = gameObject.GetComponentsInChildren<Behaviour>(true);
        var disabled = new List<Behaviour>(behaviours.Length);
        foreach (var behaviour in behaviours) {
            if (behaviour != null && behaviour.enabled && behaviour.gameObject.activeSelf) {
                behaviour.enabled = false;
                disabled.Add(behaviour);
            }
        }

        try {
            gameObject.SetActive(true);
        } finally {
            foreach (var behaviour in disabled) {
                if (behaviour != null) {
                    behaviour.enabled = true;
                }
            }
        }
    }

    /// <summary>
    /// Updates whether the game object for the client entity is active.
    /// </summary>
    /// <param name="active">The new value for active.</param>
    public void UpdateIsActive(bool active) {
        if (_playsLocally) return;

        // A local FSM copy is only activated by the host: the copy deactivates itself when the player is done
        // (the host talking to the NPC must not end the conversation of a client)
        if ((_localFsm || LeftToPlayer) && !active) {
            return;
        }

        if (Object.Client != null) {
            var wasActive = Object.Client.activeSelf;
            if (!active && wasActive) {
                _clientDeactivatedAt = Time.unscaledTime;
            } else if (active) {
                _clientDeactivatedAt = -1f;
            }

            if (wasActive != active && BossRegistry.IsBoss(Type)) {
                TestEventLog.Log(
                    "boss_active_update",
                    ("ssmpId", Id), ("type", Type.ToString()), ("active", active),
                    ("scene", Object.Client.scene.name)
                );
            }

            ActivateObject(Object.Client, active);
        }
    }

    /// <summary>Unscaled time the client object was last deactivated by the scene host, -1 when it is not.</summary>
    private float _clientDeactivatedAt = -1f;

    /// <summary>Seconds before a takeover in which a boss deactivation counts as caused by the host leaving.</summary>
    private const float HostLeaveDeactivationWindow = 3f;

    /// <summary>
    /// Whether the local player is leaving the scene (transition started or running), so object states are no longer
    /// meaningful.
    /// </summary>
    private static bool IsLeavingScene() {
        try {
            return SSMP.Game.Client.Teleport.TeleportRecovery.IsTransitionState();
        } catch (Exception) {
            return false;
        }
    }

    /// <summary>
    /// Updates generic data for the client entity.
    /// </summary>
    /// <param name="entityNetworkData">A list of data to update the client entity with.</param>
    /// <param name="alreadyInSceneUpdate">Whether this data is from an already in scene update.</param>
    public void UpdateData(List<EntityNetworkData> entityNetworkData, bool alreadyInSceneUpdate) {
        if (LeftToPlayer) {
            return;
        }

        foreach (var data in entityNetworkData) {
            if (data.Type == EntityComponentType.Fsm) {
                PlayMakerFSM fsm;

                if (_fsms.Client == null) {
                    continue;
                }

                if (_fsms.Client.Count > 1) {
                    // Do a check on the length of the data
                    if (data.Packet.Length < 3) {
                        continue;
                    }

                    var fsmIndex = data.Packet.ReadByte();
                    if (fsmIndex >= _fsms.Client.Count) {
                        continue;
                    }

                    fsm = _fsms.Client[fsmIndex];
                } else {
                    // Do a check on the length of the data
                    if (data.Packet.Length < 2) {
                        continue;
                    }

                    if (_fsms.Client.Count == 0) {
                        continue;
                    }

                    fsm = _fsms.Client[0];
                }

                if (fsm == null || fsm.FsmStates == null) {
                    continue;
                }

                var stateIndex = data.Packet.ReadByte();
                var actionIndex = data.Packet.ReadByte();

                if (stateIndex >= fsm.FsmStates.Length) {
                    continue;
                }

                var state = fsm.FsmStates[stateIndex];
                if (state?.Actions == null || actionIndex >= state.Actions.Length) {
                    continue;
                }

                var action = state.Actions[actionIndex];

                FillClientObjectVariables(fsm);
                var wasOff = IsOriginalOff();
                EntityFsmActions.ApplyNetworkDataFromAction(data, action);
                SwitchOffWokenOriginal(wasOff, $"{state.Name}/{action.GetType().Name}");

                continue;
            }

            if (_components.TryGetValue(data.Type, out var component)) {
                // The variables that are set from it may still be empty on the copy
                if (data.Type == EntityComponentType.ScriptState && _fsms.Client != null) {
                    foreach (var fsm in _fsms.Client) FillClientObjectVariables(fsm);
                }

                var wasOff = IsOriginalOff();
                component.Update(data, alreadyInSceneUpdate);
                SwitchOffWokenOriginal(wasOff, data.Type.ToString());
            }
        }
    }

    /// <summary>Whether this is a client entity whose original is switched off, as it should be.</summary>
    private bool IsOriginalOff() => !_playsLocally && _isControlled && Object.Host != null && !Object.Host.activeSelf;

    /// <summary>
    /// An update of the scene host must not switch the original on. Switch it off right away, before it is drawn, and
    /// name what did it.
    /// </summary>
    private void SwitchOffWokenOriginal(bool wasOff, string source) {
        if (!wasOff || Object.Host == null || !Object.Host.activeSelf) {
            return;
        }

        TestEventLog.Log(
            "entity_original_woken", ("ssmpId", Id), ("object", Object.Host.name), ("source", source)
        );
        Object.Host.SetActive(false);
    }

    /// <summary>
    /// Give the object variables of a client FSM that are empty the value of the original's FSM. The copy never ran the
    /// states that set them (First Sinner: 'Boss Scene', 'Pin Projectiles', 'Blasts'), so replays that send events to
    /// them or move them had no target.
    /// </summary>
    private void FillClientObjectVariables(PlayMakerFSM clientFsm) {
        var index = _fsms.Client.IndexOf(clientFsm);
        if (_localFsm || index < 0 || index >= _fsms.Host.Count) {
            return;
        }

        FillObjectVariables(_fsms.Host[index], clientFsm, Object.Host, Object.Client);
    }

    /// <summary>
    /// The other way around when this player takes over: the original never ran the states that set them, and an action
    /// that runs on in the resumed state with an empty target throws (WingedPilgrim 'ChaseObjectSpread').
    /// </summary>
    private void FillHostObjectVariables(int fsmIndex) {
        var fsm = _fsms.Host[fsmIndex];
        if (fsmIndex < _fsms.Client.Count) {
            FillObjectVariables(_fsms.Client[fsmIndex], fsm, Object.Client, Object.Host);
            AdoptMadeChildren(_fsms.Client[fsmIndex], fsm);
        }

        FillStartLookups(fsm);

        var hero = HeroController.instance;
        if (hero == null) {
            return;
        }

        foreach (var state in fsm.FsmStates) {
            foreach (var action in state.Actions) {
                if (action is GetHero getHero && getHero.storeResult.Value == null) {
                    getHero.storeResult.Value = hero.gameObject;
                } else if (action is CreateEmptyObject { storeObject: { IsNone: false, Value: null } } empty) {
                    // A helper object made once at the start (Karmelita's aim point)
                    empty.storeObject.Value = new GameObject(empty.storeObject.Name);
                } else {
                    FillEmptyChaseTarget(action, hero.gameObject);
                }
            }
        }
    }

    /// <summary>
    /// Find again what the first states of an FSM look up around its own object. Neither the original nor the copy ran
    /// them here, and no snapshot carries object references: the head of the Fourth Chorus had no "Golem" to tell that
    /// it was dead, so the golem fought on without it.
    /// </summary>
    private void FillStartLookups(PlayMakerFSM fsm) {
        var visited = new HashSet<FsmState>();
        var state = fsm.GetStateOrNull(fsm.Fsm.StartState);
        while (state != null && visited.Add(state)) {
            // In the order of the game: one lookup may start from the result of the one before (parent of the waist)
            foreach (var action in state.Actions) {
                if (action.Enabled) FillLookup(fsm, action);
            }

            state = state.Transitions.FirstOrDefault(t => t.EventName == "FINISHED")?.ToFsmState;
        }
    }

    /// <summary>
    /// Do the lookup of one action if it is one, and its result variable is empty.
    /// </summary>
    private void FillLookup(PlayMakerFSM fsm, FsmStateAction action) {
        var type = action.GetType();
        var resultField = type.Name switch {
            "GetOwner" => "storeGameObject",
            "GetParent" or "GetGrandParent" or "GetGrandparent" or "FindChild" or "GetChild" => "storeResult",
            _ => null
        };
        if (resultField == null ||
            type.GetField(resultField)?.GetValue(action) is not FsmGameObject { IsNone: false } result ||
            result.Value != null) {
            return;
        }

        var source = type.GetField("gameObject")?.GetValue(action) is FsmOwnerDefault owner
            ? fsm.Fsm.GetOwnerDefaultTarget(owner)
            : fsm.gameObject;
        if (source == null) return;

        var childName = (type.GetField("childName")?.GetValue(action) as FsmString)?.Value;
        var parent = source.transform.parent;
        Transform? found = type.Name switch {
            "GetOwner" => fsm.transform,
            "GetParent" => parent,
            "GetGrandParent" or "GetGrandparent" => parent != null ? parent.parent : null,
            "FindChild" when !string.IsNullOrEmpty(childName) => source.transform.Find(childName),
            "GetChild" when !string.IsNullOrEmpty(childName) => source.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(child => child != source.transform && child.name == childName),
            _ => null
        };
        if (found == null) return;

        result.Value = found.gameObject;
        TestEventLog.Log(
            "entity_variable_filled",
            ("ssmpId", Id), ("object", fsm.gameObject.name), ("fsm", fsm.FsmName),
            ("variable", result.Name), ("value", found.name)
        );
    }

    /// <summary>
    /// A child that the copy's FSM made and the original lacks: the original never ran the state that makes it, or ran
    /// it while being switched on, which Unity does not let it attach (Cogwork Dancers' blade sphere). The original
    /// gets its own, or the loose one it made, so that the new scene host attacks with it and the others find it.
    /// </summary>
    private void AdoptMadeChildren(PlayMakerFSM? from, PlayMakerFSM to) {
        if (from == null || Object.Host == null || Object.Client == null) {
            return;
        }

        foreach (var variable in from.FsmVariables.GameObjectVariables) {
            var made = variable.Value;
            if (made == null || made.transform.parent != Object.Client.transform ||
                !made.name.EndsWith("(Clone)", StringComparison.Ordinal) || EntityRegistry.TryGetEntry(made, out _)) {
                continue;
            }

            var own = to.FsmVariables.FindFsmGameObject(variable.Name);
            if (own == null) {
                continue;
            }

            var current = own.Value;
            if (current != null) {
                // Only one that was left without a parent is moved, anything else is what the original works with
                if (current.transform.parent != null || current.name != made.name) continue;

                current.transform.SetParent(Object.Host.transform, true);
            } else {
                var existing = Object.Host.transform.Find(made.name);
                if (existing != null) {
                    current = existing.gameObject;
                } else {
                    current = UnityEngine.Object.Instantiate(made, Object.Host.transform);
                    current.name = made.name;
                }

                own.Value = current;
            }

            TestEventLog.Log(
                "entity_child_made", ("ssmpId", Id), ("object", Object.Host.name), ("child", current.name)
            );
        }
    }

    /// <summary>
    /// The movement actions read their target every physics frame and throw without one. A target that an earlier
    /// state found (and that never ran here) is this player, until the enemy finds another.
    /// </summary>
    private void FillEmptyChaseTarget(FsmStateAction action, GameObject hero) {
        var type = action.GetType();
        var name = type.Name;
        if (!name.StartsWith("Chase", StringComparison.Ordinal) &&
            !name.StartsWith("Distance", StringComparison.Ordinal) &&
            !name.StartsWith("Face", StringComparison.Ordinal)) {
            return;
        }

        foreach (var fieldName in ChaseTargetFields) {
            if (type.GetField(fieldName)?.GetValue(action) is not FsmGameObject { UseVariable: true, IsNone: false } variable ||
                variable.Value != null) {
                continue;
            }

            // A fixed place of the room is not a player
            if (variable.Name.Contains("Point") || variable.Name.Contains("Pos") || variable.Name.Contains("Home")) {
                continue;
            }

            variable.Value = hero;
            TestEventLog.Log(
                "promoted_target_filled",
                ("ssmpId", Id), ("action", name), ("variable", variable.Name)
            );
        }
    }

    private static readonly string[] ChaseTargetFields = ["target", "targetObject", "objectToChase", "objectB"];

    /// <summary>
    /// An action threw while a state was resumed: drop it, so it does not throw again every frame, and run the actions
    /// after it, which would otherwise never start.
    /// </summary>
    private void SkipFailedActions(PlayMakerFSM fsm) {
        var state = fsm.Fsm.ActiveState;
        if (state == null) {
            return;
        }

        for (var attempt = 0; attempt < state.Actions.Length; attempt++) {
            var active = state.ActiveActions;
            if (active.Count == 0) {
                return;
            }

            // An action is listed as active before it is entered, so the last one is the one that threw
            var failed = active[active.Count - 1];
            var index = Array.IndexOf(state.Actions, failed);
            active.RemoveAt(active.Count - 1);
            TestEventLog.Log(
                "promoted_action_skipped",
                ("ssmpId", Id), ("type", Type.ToString()), ("state", state.Name), ("action", failed.GetType().Name)
            );
            if (index < 0) {
                return;
            }

            try {
                state.ActivateActions(index + 1);
                return;
            } catch (Exception e) {
                Logger.Warn($"Another action of '{state.Name}' of entity ({Id}, {Type}) failed: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Object variables that the fight reassigned (Last Judge's "Swing Attack" is its flame from the second phase on)
    /// are reassigned on the other entity object as well, each to its own object. Without this the next scene host
    /// swung the plain censer again and nothing ended the flame.
    /// </summary>
    private void CarryReassignedObjects(PlayMakerFSM from, PlayMakerFSM to) {
        foreach (var state in to.FsmStates) {
            foreach (var action in state.Actions) {
                if (action is not SetGameObject { variable: { IsNone: false }, gameObject: { UseVariable: true, IsNone: false } } set) {
                    continue;
                }

                var name = set.variable.Name;
                var sourceName = set.gameObject.Name;
                var assigned = from.FsmVariables.FindFsmGameObject(name)?.Value;
                if (assigned == null || assigned != from.FsmVariables.FindFsmGameObject(sourceName)?.Value) continue;

                var variable = to.FsmVariables.FindFsmGameObject(name);
                var source = to.FsmVariables.FindFsmGameObject(sourceName)?.Value;
                if (variable == null || source == null || variable.Value == source) continue;

                variable.Value = source;
                TestEventLog.Log(
                    "entity_variable_reassigned", ("ssmpId", Id), ("object", to.gameObject.name), ("variable", name),
                    ("value", source.name)
                );
            }
        }
    }

    /// <summary>
    /// Copy object references into the empty variables of an FSM. An object of the room is the same object, one below
    /// the source entity is the other entity's own counterpart.
    /// </summary>
    private void FillObjectVariables(PlayMakerFSM? from, PlayMakerFSM? to, GameObject? fromRoot, GameObject? toRoot) {
        if (from == null || to == null || fromRoot == null || toRoot == null) {
            return;
        }

        var sources = from.FsmVariables.GameObjectVariables;
        foreach (var variable in to.FsmVariables.GameObjectVariables) {
            if (variable.Value != null) {
                continue;
            }

            GameObject? source = null;
            foreach (var candidate in sources) {
                if (candidate.Name == variable.Name) {
                    source = candidate.Value;
                    break;
                }
            }

            if (source == null) {
                continue;
            }

            var value = Counterpart(source, fromRoot.transform, toRoot.transform);
            if (value == null) {
                continue;
            }

            variable.Value = value;
            TestEventLog.Log(
                "entity_variable_filled",
                ("ssmpId", Id), ("object", toRoot.name), ("fsm", to.FsmName),
                ("variable", variable.Name), ("value", value.name)
            );
        }
    }

    /// <summary>
    /// The object that stands for the given one on the other entity object: itself if it is not part of this one, else
    /// the child at the same place, or null if the other one does not have it.
    /// </summary>
    private static GameObject? Counterpart(GameObject source, Transform fromRoot, Transform toRoot) {
        if (!source.transform.IsChildOf(fromRoot)) {
            return source;
        }

        // Names with their index among equally named siblings, from the object up to the root
        var path = new Stack<(string Name, int Index)>();
        for (var current = source.transform; current != fromRoot; current = current.parent) {
            var index = 0;
            for (var i = 0; i < current.GetSiblingIndex(); i++) {
                if (current.parent.GetChild(i).name == current.name) {
                    index++;
                }
            }

            path.Push((current.name, index));
        }

        var found = toRoot;
        while (path.Count > 0) {
            var (name, index) = path.Pop();
            Transform? next = null;
            for (var i = 0; i < found.childCount; i++) {
                var child = found.GetChild(i);
                if (child.name == name && index-- == 0) {
                    next = child;
                    break;
                }
            }

            if (next == null) {
                return null;
            }

            found = next;
        }

        return found.gameObject;
    }

    /// <summary>
    /// Update the FSMs of the host entity to prepare for host transfer or disconnects.
    /// </summary>
    /// <param name="hostFsmData">Dictionary mapping FSM index to data.</param>
    public void UpdateHostFsmData(Dictionary<byte, EntityHostFsmData> hostFsmData) {
        if (_localFsm) {
            return;
        }

        foreach (var (fsmIndex, data) in hostFsmData) {
            if (_fsms.Host.Count <= fsmIndex) {
                continue;
            }

            if (_fsms.Client == null || _fsms.Client.Count <= fsmIndex || _fsms.Client[fsmIndex] == null) {
                continue;
            }

            var hostFsm = _fsms.Host[fsmIndex];
            // Removed with its object, for example a part of a boss that is gone here already
            if (hostFsm == null) {
                continue;
            }

            var snapshot = _fsmSnapshots[fsmIndex];

            if (data.Types.Contains(EntityHostFsmData.Type.State)) {
                var states = hostFsm.FsmStates;
                if (data.CurrentState < states.Length) {
                    var stateName = states[data.CurrentState].Name;

                    snapshot.CurrentState = stateName;

                    // Also propagate this state change to the EntityFsmActions class with the client FSM for the
                    // same index
                    EntityFsmActions.RegisterStateChange(_fsms.Client[fsmIndex].Fsm, stateName);
                }
            }

            var clientFsm = _fsms.Client[fsmIndex];

            if (data.Types.Contains(EntityHostFsmData.Type.Floats)) {
                foreach (var (index, val) in data.Floats) {
                    if (index < hostFsm.FsmVariables.FloatVariables.Length) {
                        hostFsm.FsmVariables.FloatVariables[index].Value = val;
                        snapshot.Floats[index] = val;
                    }

                    if (index < clientFsm.FsmVariables.FloatVariables.Length) {
                        clientFsm.FsmVariables.FloatVariables[index].Value = val;
                    }
                }
            }

            if (data.Types.Contains(EntityHostFsmData.Type.Ints)) {
                foreach (var (index, val) in data.Ints) {
                    if (index < hostFsm.FsmVariables.IntVariables.Length) {
                        hostFsm.FsmVariables.IntVariables[index].Value = val;
                        snapshot.Ints[index] = val;
                    }

                    if (index < clientFsm.FsmVariables.IntVariables.Length) {
                        clientFsm.FsmVariables.IntVariables[index].Value = val;
                    }
                }
            }

            if (data.Types.Contains(EntityHostFsmData.Type.Bools)) {
                foreach (var (index, val) in data.Bools) {
                    if (index < hostFsm.FsmVariables.BoolVariables.Length) {
                        hostFsm.FsmVariables.BoolVariables[index].Value = val;
                        snapshot.Bools[index] = val;
                    }

                    if (index < clientFsm.FsmVariables.BoolVariables.Length) {
                        clientFsm.FsmVariables.BoolVariables[index].Value = val;
                    }
                }
            }

            if (data.Types.Contains(EntityHostFsmData.Type.Strings)) {
                foreach (var (index, val) in data.Strings) {
                    if (index < hostFsm.FsmVariables.StringVariables.Length) {
                        hostFsm.FsmVariables.StringVariables[index].Value = val;
                        snapshot.Strings[index] = val;
                    }

                    if (index < clientFsm.FsmVariables.StringVariables.Length) {
                        clientFsm.FsmVariables.StringVariables[index].Value = val;
                    }
                }
            }

            if (data.Types.Contains(EntityHostFsmData.Type.Vector2s)) {
                foreach (var (index, val) in data.Vec2s) {
                    if (index < hostFsm.FsmVariables.Vector2Variables.Length) {
                        hostFsm.FsmVariables.Vector2Variables[index].Value = (Vector2) val;
                        snapshot.Vector2s[index] = (Vector2) val;
                    }

                    if (index < clientFsm.FsmVariables.Vector2Variables.Length) {
                        clientFsm.FsmVariables.Vector2Variables[index].Value = (Vector2) val;
                    }
                }
            }

            if (data.Types.Contains(EntityHostFsmData.Type.Vector3s)) {
                foreach (var (index, val) in data.Vec3s) {
                    if (index < hostFsm.FsmVariables.Vector3Variables.Length) {
                        hostFsm.FsmVariables.Vector3Variables[index].Value = (Vector3) val;
                        snapshot.Vector3s[index] = (Vector3) val;
                    }

                    if (index < clientFsm.FsmVariables.Vector3Variables.Length) {
                        clientFsm.FsmVariables.Vector3Variables[index].Value = (Vector3) val;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Destroys the entity.
    /// </summary>
    public void Destroy() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;

        _spriteAnimatorPlayHook?.Dispose();
        _spriteAnimatorPlayHook = null;

        _objectPoolRecycleHook?.Dispose();
        _objectPoolRecycleHook = null;

        EffectReplay.StopFor(Object.Client, "entity_destroyed");

        foreach (var component in _components.Values.Distinct()) {
            component.Destroy();
        }

        GamePatcher.OnEntityDestroyed(Object.Host);
        GamePatcher.OnEntityDestroyed(Object.Client);
    }

    /// <summary>
    /// Get the list of client FSMs.
    /// </summary>
    /// <returns>A list containing the client FSM instances.</returns>
    public List<PlayMakerFSM> GetClientFsms() {
        return _fsms.Client;
    }
}
