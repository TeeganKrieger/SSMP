// Part of SSMP. Modified from the original by Extremelyd1 and contributors on their entity-sync branch,
// which this fork includes; not edited further in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-08-01: Updated from the entity update loop and tolerates missing children
// 2026-11-19: Uses the shared send-on-change helper

using System.Collections.Generic;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider
// adding the 'required' modifier or declaring as nullable.

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// This component manages the activation of the children of an entity.
internal class ChildrenActivationComponent : EntityComponent {
    private readonly List<GameObject> _hostChildren;
    private readonly List<GameObject> _clientChildren;

    private bool _lastActive;

    public ChildrenActivationComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject
    ) : base(netClient, entityId, gameObject) {
        _hostChildren = gameObject.Host.GetChildren();
        if (_hostChildren.Count == 0) {
            return;
        }

        _lastActive = _hostChildren[0].activeSelf;

        _clientChildren = gameObject.Client.GetChildren();
    }

    /// <summary>
    /// Callback for checking the gravity scale each update.
    /// </summary>
    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled) {
            return;
        }

        if (GameObject.Host == null) {
            return;
        }

        SendIfChanged(EntityComponentType.ChildrenActivation, _hostChildren[0].activeSelf, ref _lastActive);
    }

    /// <inheritdoc />
    protected override void InitializeHost() {
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        if (!IsControlled) {
            return;
        }

        var newActive = data.Packet.ReadBool();

        foreach (var child in _hostChildren) {
            child?.SetActive(newActive);
        }

        foreach (var child in _clientChildren) {
            child?.SetActive(newActive);
        }
    }

    /// <inheritdoc />
    public override void Destroy() {
    }
}
