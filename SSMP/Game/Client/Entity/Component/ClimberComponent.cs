// Part of SSMP. Modified from the original by Extremelyd1 and contributors on their entity-sync branch,
// which this fork includes; not edited further in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-08-01: InitializeHost changed from public to protected override

using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// This component manages the climber behaviour of the entity.
internal class ClimberComponent : EntityComponent {
    /// <summary>
    /// The <see cref="Climber"/> unity component of the entity.
    /// </summary>
    private readonly Climber _climber;

    public ClimberComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        Climber climber
    ) : base(netClient, entityId, gameObject) {
        _climber = climber;
        _climber.enabled = false;
    }

    /// <inheritdoc />
    protected override void InitializeHost() {
        if (_climber != null) {
            _climber.enabled = true;
        }
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
    }

    /// <inheritdoc />
    public override void Destroy() {
    }
}
