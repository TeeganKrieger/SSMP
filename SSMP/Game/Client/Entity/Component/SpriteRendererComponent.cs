// Part of SSMP. Modified from the original by Extremelyd1 and contributors on their entity-sync branch,
// which this fork includes; not edited further in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-08-01: Updates come from the entity update loop instead of an own event subscription
// 2026-11-19: Use the shared change detection helper to send the enabled state

using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// This component manages the sprite renderer of the entity.
internal class SpriteRendererComponent : EntityComponent {
    /// <summary>
    /// The host-client pair of <see cref="SpriteRenderer"/> unity components of the entity.
    /// </summary>
    private readonly HostClientPair<SpriteRenderer> _spriteRenderer;

    /// <summary>
    /// The last value of 'enabled' for the sprite renderer.
    /// </summary>
    private bool _lastEnabled;

    public SpriteRendererComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        HostClientPair<SpriteRenderer> spriteRenderer
    ) : base(netClient, entityId, gameObject) {
        _spriteRenderer = spriteRenderer;
        _lastEnabled = spriteRenderer.Host.enabled;
    }

    /// <summary>
    /// Callback method to check for sprite renderer updates.
    /// </summary>
    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled) {
            return;
        }

        if (GameObject.Host == null) {
            return;
        }

        SendIfChanged(EntityComponentType.SpriteRenderer, _spriteRenderer.Host.enabled, ref _lastEnabled);
    }

    /// <inheritdoc />
    protected override void InitializeHost() {
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        var enabled = data.Packet.ReadBool();
        _spriteRenderer.Host.enabled = enabled;
        _spriteRenderer.Client.enabled = enabled;
    }

    /// <inheritdoc />
    public override void Destroy() {
    }
}
