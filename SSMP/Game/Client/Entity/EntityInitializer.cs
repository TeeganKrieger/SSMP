// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01: Client copies keep rigidbodies as kinematic instead of destroying them; corpses are excluded
// 2026-08-01: Removed components are searched in children and disabled first; Crawler is removed too
// 2026-12-20: A removed Crawler is unsubscribed from damage events so hits no longer throw
// 2026-12-21: Original body types are restored and copies kept kinematic; removed movers keep their sounds
// 2026-12-21: A second init pass fills empty object references; the original's parent is remembered
// 2026-12-22: Placeholder objects are followed to the real boss scene
// 2026-12-23: Added a check for whether a state name is an init state
// 2026-12-27: A pickup that an enemy carries keeps its own physics on a client, each player's is their own

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity.Action;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Class that manages initializing client-side entities to ensure they have correct references within FSM actions
/// to game objects (such as child objects).
/// </summary>
internal static class EntityInitializer {
    /// <summary>
    /// Array of state names that indicates that it is a initializing state.
    /// </summary>
    private static readonly string[] InitStateNames = [
        "init",
        "initiate",
        "initialise",
        "initialize",
        "dormant",
        "pause",
        "init pause",
        "deparents",
        "opened" // For battle gates
    ];

    /// <summary>Whether a state of this name is run by <see cref="InitializeFsm"/>.</summary>
    public static bool IsInitState(string stateName) => Array.IndexOf(InitStateNames, stateName.ToLower()) != -1;

    /// <summary>
    /// Array of types that should be removed from client-side enemies so it doesn't interfere with remote behaviour.
    /// </summary>
    private static readonly Type[] ToRemoveTypes = [
        typeof(Walker),
        typeof(BigCentipede),
        typeof(Crawler)
    ];

    /// <summary>
    /// Array of types of actions that should be skipped during initialization. 
    /// </summary>
    private static readonly Type[] ToSkipTypes = [
        typeof(Tk2dPlayAnimation),
        typeof(HutongGames.PlayMaker.Actions.ActivateAllChildren),
        typeof(SetCollider) // TODO: test whether this has effects on other entities during host transfer (this was
        // added for battle gates)
    ];

    /// <summary>
    /// The variable that an action of the second initialisation pass would set, or null for any other action.
    /// </summary>
    private static FsmGameObject? ReferenceResult(FsmStateAction action) => action switch {
        GetParent getParent => getParent.storeResult,
        GetChild getChild => getChild.storeResult,
        FindChild findChild => findChild.storeResult,
        FindNamedChild findNamed => findNamed.storeResult,
        _ => null
    };

    /// <summary>
    /// The parent of the original of each client copy that was made as a root object.
    /// </summary>
    private static readonly ConditionalWeakTable<GameObject, GameObject> OriginalParents = new();

    /// <summary>
    /// Remember where the original of a client copy sits in the room, because the copy itself has no parent.
    /// </summary>
    public static void SetOriginalParent(GameObject clientObject, Transform originalParent) {
        if (originalParent != null) {
            OriginalParents.Remove(clientObject);
            OriginalParents.Add(clientObject, originalParent.gameObject);
        }
    }

    /// <summary>
    /// The parent of the original, if the given object is a client copy without one.
    /// </summary>
    public static GameObject? GetOriginalParent(GameObject clientObject) =>
        OriginalParents.TryGetValue(clientObject, out var parent) && parent != null ? parent : null;

    /// <summary>
    /// Whether the second pass of the initialisation runs, which may look outside the client copy.
    /// </summary>
    public static bool FillingReferences { get; private set; }

    /// <summary>
    /// Initialize the FSM of a client entity by finding initialize states and executing the actions in those states.
    /// </summary>
    /// <param name="fsm">The FSM to initialize.</param>
    public static void InitializeFsm(PlayMakerFSM fsm) {
        // Create a list of states to initialize later
        var statesToInit = new List<FsmState>();
        // Keep track of the indices where the individual initialization states begin in our final list
        var indices = new int[InitStateNames.Length];

        CheckPreProcessFsm(fsm);

        // Go over each state in the FSM
        foreach (var state in fsm.FsmStates) {
            var stateName = state.Name.ToLower();
            var index = Array.IndexOf(InitStateNames, stateName);
            // Check if it is a "init" state
            if (index == -1) {
                continue;
            }

            // Then insert it at the correct index according to our tracked indices
            statesToInit.Insert(indices[index], state);
            // Increase all indices that come after, since we inserted something before
            for (var i = index; i < indices.Length; i++) {
                indices[i]++;
            }
        }

        // Now we can loop over the states in the same order as our "InitStateNames" array
        foreach (var state in statesToInit) {
            Logger.Debug($"Found initialization state: {state.Name}, executing actions");

            // Go over each action and try to execute it by applying empty data to it
            foreach (var action in state.Actions) {
                if (!action.Enabled) {
                    continue;
                }

                if (ToSkipTypes.Contains(action.GetType())) {
                    continue;
                }

                if (!EntityFsmActions.SupportedActionTypes.Contains(action.GetType())) {
                    continue;
                }

                if (action.Fsm == null) {
                    Logger.Error($"FSM in action for state '{state.Name}', action '{action.GetType()}' is null");
                    continue;
                }

                Logger.Debug($"  Executing action {action.GetType()} for initialization");

                EntityFsmActions.ApplyNetworkDataFromAction(null, action);
            }
        }

        // Only now the references into the room (the boss scene next to the original: its pins, blasts, gates). The
        // pass above runs without them, so initialising a copy switches nothing there, but later replays find them
        FillingReferences = true;
        foreach (var state in statesToInit) {
            foreach (var action in state.Actions) {
                if (action.Enabled && action is GetGuidReferenceHolderGameObject holder) {
                    FollowPlaceholder(holder);
                    continue;
                }

                // Never over a reference from the first pass: the child may have been unparented since
                if (action.Enabled && action.Fsm != null && ReferenceResult(action) is { Value: null }) {
                    // Failures are swallowed inside, the flag is always reset
                    EntityFsmActions.ApplyNetworkDataFromAction(null, action);
                }
            }
        }

        FillingReferences = false;
    }

    /// <summary>
    /// A boss that is loaded as an extra scene stands under a placeholder that only points to the real 'Boss Scene' in
    /// the room. Without following it, the copy looks for its floors under the placeholder and tells that one that the
    /// battle is over (Fourth Chorus: the camera stayed locked).
    /// </summary>
    public static void FollowPlaceholder(GetGuidReferenceHolderGameObject action) {
        var owner = action.Fsm.GameObject.name;
        try {
            var placeholder = action.Fsm.GetOwnerDefaultTarget(action.Target);
            var holder = placeholder == null ? null : placeholder.GetComponent<GuidReferenceHolder>();
            if (holder == null) return;

            // If it is not there yet, the variable stays empty and is filled from the original later
            var target = holder.ReferencedGameObject;
            action.StoreGameObject.Value = target;
            TestEventLog.Log(
                "placeholder_followed",
                ("object", owner), ("placeholder", placeholder!.name),
                ("target", target == null ? null : target.name)
            );
        } catch (Exception e) {
            Logger.Warn($"Could not follow the placeholder of '{owner}': {e.Message}");
        }
    }

    /// <summary>
    /// Remove all types that should be removed from a client-side entity object.
    /// </summary>
    /// <param name="gameObject">The game object on which to remove the types.</param>
    /// <param name="entityType">The registered entity type.</param>
    public static void RemoveClientTypes(GameObject gameObject, EntityType entityType) {
        // Keep Rigidbody2D components alive. Native death and corpse components cache their bodies during Awake;
        // destroying one here leaves callbacks such as ActiveCorpse.Update and SetParticleScale.OnUpdate with a
        // Unity-null reference. Remote controller bodies are still made kinematic so they cannot simulate locally.
        if (entityType != EntityType.GrassBall) {
            foreach (var rigidbody in gameObject.GetComponentsInChildren<Rigidbody2D>(true)) {
                if (rigidbody != null) {
                    ConfigureClientRigidbody(rigidbody);
                }
            }
        }

        foreach (var type in ToRemoveTypes) {
            foreach (var component in gameObject.GetComponentsInChildren(type, true)) {
                if (component == null) {
                    continue;
                }

                if (component is Behaviour behaviour) {
                    behaviour.enabled = false;
                }

                Component.ClientEnemySounds.Attach(component);

                // Crawler.Awake (ambient idle enemies such as Mossgrub) subscribes EndAmbientIdle to the TookDamage event
                // of the HealthManager. The destroyed Crawler stays subscribed, so every hit on the client copy threw an
                // ArgumentNullException out of HealthManager.Hit (StartCoroutine on the destroyed component).
                if (component is Crawler crawler) {
                    foreach (var healthManager in crawler.GetComponents<HealthManager>()) {
                        healthManager.TookDamage -= crawler.EndAmbientIdle;
                    }
                }

                UnityEngine.Object.Destroy(component);
            }
        }
    }

    /// <summary>
    /// Makes one client-side rigidbody non-authoritative unless it is owned by corpse logic.
    /// </summary>
    /// <param name="rigidbody">The client rigidbody to configure.</param>
    internal static void ConfigureClientRigidbody(Rigidbody2D rigidbody) {
        if (IsCorpseRigidbody(rigidbody)) {
            return;
        }

        if (IsCarriedPickup(rigidbody)) {
            TestEventLog.Log("client_pickup_physics_kept", ("object", rigidbody.name));
            return;
        }

        if (!OriginalBodyTypes.TryGetValue(rigidbody, out _)) {
            OriginalBodyTypes.Add(rigidbody, new StrongBox<RigidbodyType2D>(rigidbody.bodyType));
        }

        rigidbody.bodyType = RigidbodyType2D.Kinematic;
    }

    /// <summary>
    /// Something to collect that the enemy carries and lets fall (the Mossberry of the berry carriers). Its place is
    /// not sent, and every player picks up their own: kinematic, it flew off with its throw and never came down.
    /// </summary>
    private static bool IsCarriedPickup(Rigidbody2D rigidbody) =>
        rigidbody.GetComponent<CollectableItemPickup>() != null ||
        rigidbody.GetComponent<FlingSelf>() != null &&
        rigidbody.GetComponents<PlayMakerFSM>().Any(f => f.FsmStates.Any(s => s.Name == "Collect"));

    /// <summary>
    /// Makes a client body kinematic again that something made dynamic (a replayed FSM action, a script of the enemy).
    /// The host's position is only sent while it changes, so a dynamic copy falls to the floor during every air attack
    /// that hovers (Lost Lace 'Tendril A Whip').
    /// </summary>
    /// <returns>Whether the body had to be changed.</returns>
    internal static bool KeepClientRigidbodyKinematic(Rigidbody2D rigidbody) {
        if (rigidbody.bodyType != RigidbodyType2D.Dynamic || !OriginalBodyTypes.TryGetValue(rigidbody, out _)) {
            return false;
        }

        rigidbody.bodyType = RigidbodyType2D.Kinematic;
        rigidbody.linearVelocity = Vector2.zero;
        rigidbody.angularVelocity = 0f;
        return true;
    }

    /// <summary>
    /// The body types that <see cref="ConfigureClientRigidbody"/> replaced.
    /// </summary>
    private static readonly ConditionalWeakTable<Rigidbody2D, StrongBox<RigidbodyType2D>> OriginalBodyTypes = new();

    /// <summary>
    /// Gives a rigidbody back the body type it had before <see cref="ConfigureClientRigidbody"/>. A body that was never
    /// changed keeps its type: corpses of many small and flying enemies are not dynamic and stay where the enemy died.
    /// Making those dynamic lets them fall through the floor.
    /// </summary>
    /// <param name="rigidbody">The client rigidbody to restore.</param>
    internal static void RestoreClientRigidbody(Rigidbody2D rigidbody) {
        if (OriginalBodyTypes.TryGetValue(rigidbody, out var original)) {
            rigidbody.bodyType = original.Value;
        }
    }

    /// <summary>
    /// Checks whether a rigidbody belongs to a corpse hierarchy whose native lifecycle requires the original body.
    /// </summary>
    /// <param name="rigidbody">The rigidbody to classify.</param>
    /// <returns>Whether the rigidbody is owned by corpse logic.</returns>
    private static bool IsCorpseRigidbody(Rigidbody2D rigidbody) {
        if (rigidbody.GetComponent<Corpse>() != null ||
            rigidbody.GetComponent<CorpseItems>() != null ||
            rigidbody.GetComponentInParent<Corpse>() != null ||
            rigidbody.GetComponentInParent<CorpseItems>() != null) {
            return true;
        }

        // ActiveCorpse caches GetComponent<Rigidbody2D>() on the same object.
        return rigidbody.GetComponent<ActiveCorpse>() != null;
    }

    /// <summary>
    /// Check whether the given FSM needs to be pre-processed by doing a loop over all states and actions to see if
    /// any references to the FSM are missing, which causes issues if we want to hook or initialize the FSM.
    /// </summary>
    /// <param name="fsm">The PlayMaker FSM to check and potentially pre-process.</param>
    public static void CheckPreProcessFsm(PlayMakerFSM fsm) {
        foreach (var state in fsm.FsmStates) {
            if (state.Fsm == null) {
                Logger.Debug($"Reference to FSM in state '{state.Name}' was null, pre-processing FSM...");
                fsm.Preprocess();
                break;
            }

            var wasPreProcessed = false;
            foreach (var action in state.Actions) {
                if (action.Fsm == null) {
                    Logger.Debug(
                        $"Reference to FSM in action '{action.GetType()}' in state '{state.Name}' was null, pre-processing FSM..."
                    );
                    fsm.Preprocess();
                    wasPreProcessed = true;
                    break;
                }
            }

            if (wasPreProcessed) {
                break;
            }
        }
    }
}
