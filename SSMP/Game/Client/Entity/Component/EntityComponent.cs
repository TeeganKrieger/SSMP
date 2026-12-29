// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01 to 2026-09-17: Components get scene host epochs and update polling; removed SpawnJar, FlipPlatform
// 2026-11-19: Added shared send-if-changed helpers for bool and float values
// 2026-12-21: Added component types for health, layer, switch state, body and scene variables
// 2026-12-22: Added component types for silk blades, root body and black thread
// 2026-12-23: Added setup field, hit, audio, interactable and daze types
// 2026-12-23: Each component data type is classed as state, difference or event for late or resent data
// 2026-12-24: Added the reaction sound component type
// 2026-12-29: Added the script state component type

using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <summary>
/// Class for a generalizable part of an entity that requires networking for a specific feature.
/// </summary>
internal abstract class EntityComponent {
    /// <summary>
    /// The net client for networking.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The ID of the entity.
    /// </summary>
    private readonly ushort _entityId;

    /// <summary>
    /// The ID of the entity.
    /// </summary>
    protected ushort EntityId => _entityId;

    /// <summary>
    /// Host-client pair of the game objects of the entity.
    /// </summary>
    protected readonly HostClientPair<GameObject> GameObject;

    /// <summary>
    /// Whether the entity is controlled.
    /// </summary>
    public bool IsControlled { get; set; }

    protected EntityComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject
    ) {
        _netClient = netClient;
        _entityId = entityId;

        GameObject = gameObject;

        IsControlled = true;
    }

    /// <summary>
    /// Send the given <see cref="EntityNetworkData"/>.
    /// </summary>
    /// <param name="data">The data to send.</param>
    protected void SendData(EntityNetworkData data) {
        _netClient.UpdateManager.AddEntityData(_entityId, data);
    }

    /// <summary>
    /// Sends the given bool as component data if it differs from the last sent value, and stores it.
    /// </summary>
    /// <param name="type">The component type of the data.</param>
    /// <param name="value">The current value.</param>
    /// <param name="last">The last sent value, updated if changed.</param>
    protected void SendIfChanged(EntityComponentType type, bool value, ref bool last) {
        if (value == last) {
            return;
        }

        last = value;

        var data = new EntityNetworkData {
            Type = type
        };
        data.Packet.Write(value);

        SendData(data);
    }

    /// <summary>
    /// Sends the given float as component data if it differs from the last sent value, and stores it.
    /// </summary>
    /// <param name="type">The component type of the data.</param>
    /// <param name="value">The current value.</param>
    /// <param name="last">The last sent value, updated if changed.</param>
    protected void SendIfChanged(EntityComponentType type, float value, ref float last) {
        if (last.Equals(value)) {
            return;
        }

        last = value;

        var data = new EntityNetworkData {
            Type = type
        };
        data.Packet.Write(value);

        SendData(data);
    }

    /// <summary>
    /// Initializes the entity component when the client user is the scene host.
    /// </summary>
    protected virtual void InitializeHost() {
    }

    /// <summary>
    /// Initializes the entity component when the client user is the scene host with an epoch.
    /// </summary>
    public virtual void InitializeHost(uint sceneHostEpoch) {
        InitializeHost();
    }

    /// <summary>
    /// Initializes the entity component when the client user is a scene client.
    /// </summary>
    private static void InitializeClient() {
    }

    /// <summary>
    /// Initializes the entity component when the client user is a scene client with an epoch.
    /// </summary>
    public virtual void InitializeClient(uint sceneHostEpoch) {
        InitializeClient();
    }

    /// <summary>
    /// Performs periodic update polling for host components.
    /// </summary>
    public virtual void OnUpdate() {
    }

    /// <summary>
    /// Update the entity component with the given data.
    /// </summary>
    /// <param name="data">The data to update with.</param>
    /// <param name="alreadyInSceneUpdate">Whether this data is from an already in scene packet.</param>
    public abstract void Update(EntityNetworkData data, bool alreadyInSceneUpdate);

    /// <summary>
    /// Destroy the entity component.
    /// </summary>
    public abstract void Destroy();
}

/// <summary>
/// Enum for data types.
/// </summary>
[JsonConverter(typeof(StringEnumConverter))]
internal enum EntityComponentType : ushort {
    Fsm = 0,
    Death,
    Invincibility,
    Rotation,
    Collider,
    DamageHero,
    MeshRenderer,
    Velocity,
    GravityScale,
    ZPosition,
    Climber,
    EnemySpawner,
    ChildrenActivation,
    SpriteRenderer,
    ChallengePrompt,
    Music,
    DreamPlatform,
    HazardRespawn,
    Health,
    Layer,
    SwitchState,
    Body,
    SceneVariables,
    SilkBlades,
    RootBody,
    BlackThread,
    SetupFields,
    Hit,
    Audio,
    Interactable,
    Daze,
    ReactionSound,
    ScriptState
}

/// <summary>What the data of a component means when it arrives again or out of order (see ReceiveOrder).</summary>
internal enum ComponentDataKind {
    /// <summary>The whole state of the component: only the newest counts.</summary>
    State,

    /// <summary>A change to the last value: all are needed.</summary>
    Difference,

    /// <summary>Something that happened: all are needed, in order.</summary>
    Event
}

internal static class ComponentDataKinds {
    // A new component type has to be given a kind here, or the build fails (CS8509 is an error in SSMP.csproj)
#pragma warning disable CS8524 // values without a name
    public static ComponentDataKind Of(EntityComponentType type) =>
        (int) type >= EnumCache<EntityComponentType>.Count ? ComponentDataKind.Event : type switch {
            EntityComponentType.Invincibility or EntityComponentType.Rotation or EntityComponentType.Collider or
                EntityComponentType.DamageHero or EntityComponentType.MeshRenderer or EntityComponentType.Velocity or
                EntityComponentType.GravityScale or EntityComponentType.ZPosition or
                EntityComponentType.ChildrenActivation or EntityComponentType.SpriteRenderer or
                EntityComponentType.Music or EntityComponentType.DreamPlatform or
                EntityComponentType.HazardRespawn or EntityComponentType.Layer or EntityComponentType.SwitchState or
                EntityComponentType.Body or EntityComponentType.SceneVariables or EntityComponentType.SilkBlades or
                EntityComponentType.RootBody or EntityComponentType.BlackThread or
                EntityComponentType.SetupFields or EntityComponentType.Audio or
                EntityComponentType.Interactable or EntityComponentType.Daze or
                EntityComponentType.ScriptState => ComponentDataKind.State,
            EntityComponentType.Health => ComponentDataKind.Difference,
            // Climber sends nothing
            EntityComponentType.Fsm or EntityComponentType.Death or EntityComponentType.Climber or
                EntityComponentType.EnemySpawner or EntityComponentType.ChallengePrompt or
                EntityComponentType.Hit or EntityComponentType.ReactionSound => ComponentDataKind.Event
        };
#pragma warning restore CS8524
}
