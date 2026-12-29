// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01: update run by the entity update loop, missing objects and empty data guarded
// 2026-12-19: collider update logs lowered to debug level
// 2026-12-24: all colliders of the object are synced instead of one; limited send and apply logs
// 2026-12-29: colliders are copied to a demoted copy and sent again by a new scene host

using System.Linq;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// This component manages the <see cref="Collider2D"/> unity components of an entity. All of them: the game's
/// SetCollider switches every collider of the object.
internal class ColliderComponent : EntityComponent {
    /// <summary>
    /// Host-client pair for the colliders of the entity object, in the same order on both.
    /// </summary>
    private readonly HostClientPair<Collider2D[]> _colliders;

    /// <summary>
    /// Which colliders were last enabled, one bit each, or null before the first send.
    /// </summary>
    private int? _lastEnabled;

    private static readonly RateLimitedEventLog SentLog = new("entity_collider_sent", 5);
    private static readonly RateLimitedEventLog AppliedLog = new("entity_collider_applied", 5);

    public ColliderComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        HostClientPair<Collider2D[]> colliders
    ) : base(netClient, entityId, gameObject) {
        _colliders = colliders;
    }

    /// <summary>
    /// Callback for checking the colliders each update.
    /// </summary>
    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled) {
            return;
        }

        var colliders = _colliders.Host;
        // Destroyed with the object
        if (colliders.Any(collider => collider == null)) {
            return;
        }

        var count = Mathf.Min(colliders.Length, 32);
        var enabled = 0;
        for (var i = 0; i < count; i++) {
            if (colliders[i].enabled) enabled |= 1 << i;
        }

        if (_lastEnabled == enabled) {
            return;
        }

        _lastEnabled = enabled;

        var data = new EntityNetworkData {
            Type = EntityComponentType.Collider
        };
        data.Packet.Write((byte) count);
        for (var i = 0; i < count; i++) {
            data.Packet.Write((enabled & (1 << i)) != 0);
        }

        SendData(data);
        SentLog.Log(("ssmpId", EntityId), ("object", GameObject.Host?.name), ("enabled", enabled), ("count", count));
    }

    /// <inheritdoc />
    protected override void InitializeHost() {
        _lastEnabled = null;
    }

    /// <summary>
    /// This player was the scene host and is a client now: the copy gets the colliders of the original.
    /// </summary>
    public void ApplyToClientCopy() {
        for (var i = 0; i < _colliders.Host.Length && i < _colliders.Client.Length; i++) {
            var host = _colliders.Host[i];
            var client = _colliders.Client[i];
            if (host == null || client == null || client.enabled == host.enabled) continue;

            TestEventLog.Log(
                "entity_copy_state_taken", ("ssmpId", EntityId), ("what", "collider " + i),
                ("was", client.enabled), ("now", host.enabled)
            );
            client.enabled = host.enabled;
        }
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        if (!IsControlled) {
            return;
        }

        if (data.Packet.Length < 1) {
            Logger.Warn($"Received empty collider update for entity {EntityId}, ignoring");
            return;
        }

        var count = data.Packet.ReadByte();
        var mask = 0;
        for (var i = 0; i < count; i++) {
            var enabled = data.Packet.ReadBool();
            if (enabled) mask |= 1 << i;

            Set(_colliders.Host, i, enabled);
            Set(_colliders.Client, i, enabled);
        }

        AppliedLog.Log(("ssmpId", EntityId), ("object", GameObject.Client?.name), ("enabled", mask), ("count", count));
    }

    private static void Set(Collider2D[] colliders, int index, bool enabled) {
        if (index < colliders.Length && colliders[index] != null) {
            colliders[index].enabled = enabled;
        }
    }

    /// <inheritdoc />
    public override void Destroy() {
    }
}
