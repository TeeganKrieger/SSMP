// Part of SSMP. Modified from the original by Extremelyd1 and contributors on their entity-sync branch,
// which this fork includes; not edited further in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-08-01: update run by the entity update loop; missing object guarded when applying rotation

using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// This component manages the rotation of the entity.
internal class RotationComponent : EntityComponent {
    /// <summary>
    /// The last rotation of the entity.
    /// </summary>
    private Vector3 _lastRotation;

    public RotationComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject
    ) : base(netClient, entityId, gameObject) {
    }

    /// <summary>
    /// Callback method to check for rotation updates.
    /// </summary>
    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled) {
            return;
        }

        if (GameObject.Host == null) {
            return;
        }

        var transform = GameObject.Host.transform;

        var newRotation = transform.rotation.eulerAngles;
        if (newRotation != _lastRotation) {
            _lastRotation = newRotation;

            var data = new EntityNetworkData {
                Type = EntityComponentType.Rotation
            };
            data.Packet.Write(newRotation.z);

            SendData(data);
        }
    }

    /// <inheritdoc />
    protected override void InitializeHost() {
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        var rotation = data.Packet.ReadFloat();

        SetRotation(GameObject.Host);
        SetRotation(GameObject.Client);
        
        void SetRotation(GameObject obj) {
            if (obj == null) {
                return;
            }
            var transform = obj.transform;
            var eulerAngles = transform.eulerAngles;
            transform.eulerAngles = new Vector3(
                eulerAngles.x,
                eulerAngles.y,
                rotation
            );
        }
    }

    /// <inheritdoc />
    public override void Destroy() {
    }
}
