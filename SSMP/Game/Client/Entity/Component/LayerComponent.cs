// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// This component manages the layer of the entity object. The FSM of an enemy changes it (Skull Tyrant waits in the roof
/// on "Ignore Raycast" and fights on "Enemies"), and the FSMs only run on the scene host. A client that became scene host
/// kept the boss on the layer of its scene file, where it does not collide with the floor and never lands.
internal class LayerComponent : EntityComponent {
    /// <summary>
    /// The layer that was sent last, or -1 before the first: the initial layer is sent as well, because the FSM of the
    /// scene host may have changed it before this component existed.
    /// </summary>
    private int _lastLayer = -1;

    public LayerComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject
    ) : base(netClient, entityId, gameObject) {
    }

    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled || GameObject.Host == null) {
            return;
        }

        var layer = GameObject.Host.layer;
        if (layer == _lastLayer) {
            return;
        }

        _lastLayer = layer;

        var data = new EntityNetworkData {
            Type = EntityComponentType.Layer
        };
        data.Packet.Write((byte) layer);

        SendData(data);
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        var layer = data.Packet.ReadByte();
        if (!IsControlled || layer > 31) {
            return;
        }

        // The original as well: it is inactive now and takes over with this layer when this player becomes scene host
        if (GameObject.Host != null) {
            GameObject.Host.layer = layer;
        }

        if (GameObject.Client != null) {
            GameObject.Client.layer = layer;
        }
    }

    /// <inheritdoc />
    protected override void InitializeHost() {
        _lastLayer = -1;
    }

    /// <summary>
    /// This player was the scene host and is a client now: the copy gets the layer of the original.
    /// </summary>
    public void ApplyToClientCopy() {
        if (GameObject.Host == null || GameObject.Client == null || GameObject.Client.layer == GameObject.Host.layer) {
            return;
        }

        TestEventLog.Log(
            "entity_copy_state_taken", ("ssmpId", EntityId), ("what", "layer"),
            ("was", GameObject.Client.layer), ("now", GameObject.Host.layer)
        );
        GameObject.Client.layer = GameObject.Host.layer;
    }

    /// <inheritdoc />
    public override void Destroy() {
    }
}
