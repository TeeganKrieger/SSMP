// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01: Added lists of transfer-safe setup actions and of actions that take an enemy target
// 2026-12-21: Unlisted actions that run every frame continue after a host transfer, except delayed one-shots

using System.Collections.Generic;
using System.IO;
using System.Linq;
using HutongGames.PlayMaker;
using Newtonsoft.Json;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider
// adding the 'required' modifier or declaring as nullable.

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Static class that manages loading and storing of action data. Specifically, which actions execute every frame.
/// </summary>
internal static class ActionRegistry {
    /// <summary>
    /// The file path of the embedded resource file for the action registry.
    /// </summary>
    private const string ActionRegistryFilePath = "SSMP.Resource.action-registry.json";

    /// <summary>
    /// List of all entity registry entries that are loaded from the embedded file.
    /// </summary>
    private static List<ActionRegistryEntry> Entries { get; }

    /// <summary>
    /// Set of FSM action types that are safe to run as setup actions during host transfer.
    /// These actions rebuild cached targets or object references but do not cause gameplay side effects.
    /// </summary>
    private static readonly HashSet<string> TransferSafeSetupActionTypes;

    /// <summary>
    /// Set of FSM action types that consume an enemy target and should be forced to use the approved multiplayer target.
    /// </summary>
    public static readonly HashSet<string> TargetedFsmActionTypes;

    static ActionRegistry() {
        var loadedEntries = FileUtil.LoadObjectFromEmbeddedJson<List<ActionRegistryEntry>>(ActionRegistryFilePath);

        Entries = loadedEntries ?? throw new InvalidDataException("Could not deserialize entries from embedded JSON");

        TransferSafeSetupActionTypes = new HashSet<string>(
            Entries.Where(entry => entry.TransferSafeSetup).Select(entry => entry.Type)
        );

        TargetedFsmActionTypes = new HashSet<string>(
            Entries.Where(entry => entry.TargetedFsm).Select(entry => entry.Type)
        );
    }

    /// <summary>
    /// The names that the game's actions use for their "every frame" or "repeat" field.
    /// </summary>
    private static readonly string[] EveryFrameFields = [
        "everyFrame", "EveryFrame", "everyframe", "everyFixedUpdate", "EveryFixedUpdate", "checkEveryFrame",
        "repeatInterval", "RepeatInterval"
    ];

    /// <summary>
    /// The methods through which an action does work after it was entered.
    /// </summary>
    private static readonly string[] UpdateMethods = ["OnUpdate", "OnFixedUpdate", "OnLateUpdate"];

    /// <summary>
    /// Actions that override an update method only to do something once after a delay (or nothing at all), and whose
    /// second run would not be harmless: it spawns, destroys, gives, sends, shakes, toggles or takes over the hero.
    /// </summary>
    private static readonly HashSet<string> DelayedOneShotTypes = [
        "DestroyObject", "SpawnObjectFromGlobalPoolDelay", "SavedItemGetDelayed", "TakeSilkDelayed",
        "SendEventToRegisterDelay", "SendMessageDelay", "IntAddDelay", "FlipScaleDelay",
        "AudioPlayDelay", "AudioPlayerOneShot", "AudioPlayerOneShotSingle", "AudioPlayerOneShotSingleV2",
        "DoCameraShake", "DoCameraShakeV2", "DoCameraShakeV3", "DoCameraShakeV4", "CameraRumbleSequence",
        "PlayVibrationDelayed", "StartRoarEmitter", "StartRoarEmitterV2",
        "HeroRelinquishControlDynamic", "SetHeroCStateDelay", "SetHeroAffectedByGravity", "QueueJump",
        "UmbrellaMotionX", "UmbrellaMotionXV2", "LoadLevel", "LoadSceneAsynch", "UnloadSceneAsynch",
        "AllowSceneActivation", "SetTransitionBlocked"
    ];

    /// <summary>
    /// The "every frame" field per action type, or null if the type has none.
    /// </summary>
    private static readonly Dictionary<System.Type, System.Reflection.FieldInfo?> EveryFrameFieldCache = new();

    /// <summary>
    /// Whether the type does work in an update method, per action type.
    /// </summary>
    private static readonly Dictionary<System.Type, bool> UpdatesCache = new();

    /// <summary>
    /// Whether an action that is not listed keeps working after its entry. It says so itself with its "every frame"
    /// field; without such a field, overriding an update method is what makes it run on (e.g. DecelerateXY).
    /// </summary>
    private static bool RunsEveryFrame(FsmStateAction action) {
        var type = action.GetType();
        if (!EveryFrameFieldCache.TryGetValue(type, out var field)) {
            field = EveryFrameFields.Select(name => type.GetField(name)).FirstOrDefault(info => info != null);
            EveryFrameFieldCache[type] = field;
        }

        if (field != null) {
            return field.GetValue(action) switch {
                bool value => value,
                FsmBool value => value.Value,
                FsmInt value => value.Value > 0,
                int value => value > 0,
                _ => false
            };
        }

        if (!UpdatesCache.TryGetValue(type, out var updates)) {
            updates = !DelayedOneShotTypes.Contains(type.Name) && UpdateMethods.Any(name => {
                var method = type.GetMethod(
                    name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public,
                    null, System.Type.EmptyTypes, null
                );
                return method != null && method.DeclaringType != typeof(FsmStateAction);
            });
            UpdatesCache[type] = updates;
        }

        return updates;
    }

    /// <summary>
    /// Checks whether the given FSM action is an action that executes continuously. This is the case for actions
    /// that have the "everyFrame" field and the value for this field is true, that have no such field but do work in
    /// an update method, or in several other specific cases (such as actions related to collisions).
    /// </summary>
    /// <param name="action">The FSM action to check.</param>
    /// <returns>true if the action executes continuously; otherwise false.</returns>
    public static bool IsActionContinuous(FsmStateAction action) {
        var entry = Entries.FirstOrDefault(entry => entry.Type == action.GetType().Name);
        if (entry == null) {
            // Not listed: the action says itself whether it runs every frame. Leaving such an action out freezes the
            // state for good after a scene host transfer (Savage Beastfly could not be killed any more).
            return RunsEveryFrame(action);
        }

        if (entry.UpdateField == null) {
            return true;
        }

        var type = action.GetType();
        var fieldInfo = type.GetField(entry.UpdateField);
        if (fieldInfo == null) {
            Logger.Warn($"Could not find field on FSM state action class: {type}, {entry.UpdateField}");
            return false;
        }

        var value = fieldInfo.GetValue(action);
        if (value is bool boolValue) {
            return boolValue;
        }

        if (value is FsmInt fsmIntValue) {
            return fsmIntValue.Value > 0;
        }

        Logger.Warn($"Could not find type of the field on FSM state action class: {type}, {entry.UpdateField}");
        return false;
    }

    /// <summary>
    /// Checks whether the given FSM action is a transfer-safe setup action that should be executed
    /// during host transfer to rebuild cached targets or object references.
    /// </summary>
    public static bool IsActionTransferSafeSetup(FsmStateAction action) {
        return TransferSafeSetupActionTypes.Contains(action.GetType().Name);
    }
}

/// <summary>
/// Class representing a single entry in the action registry that contains the relevant data for an action.
/// </summary>
internal class ActionRegistryEntry {
    /// <summary>
    /// The type of the action.
    /// </summary>
    [JsonProperty("type")]
    public string Type { get; set; }

    /// <summary>
    /// The name of the field that controls whether the actions is checked every frame.
    /// </summary>
    [JsonProperty("update_field")]
    public string UpdateField { get; set; }

    /// <summary>
    /// Whether the action is a transfer-safe setup action.
    /// </summary>
    [JsonProperty("transfer_safe_setup")]
    public bool TransferSafeSetup { get; set; }

    /// <summary>
    /// Whether the action is a targeted FSM action.
    /// </summary>
    [JsonProperty("targeted_fsm")]
    public bool TargetedFsm { get; set; }
}
