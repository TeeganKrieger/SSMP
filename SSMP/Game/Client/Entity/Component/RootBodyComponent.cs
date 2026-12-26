// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// For a boss whose entity object is only the head, while its FSM moves, turns and flips an object two levels up
/// (the Blueblood Whale's "Blue Whale Boss"). The rest of the body and its colliders hang below that object, so the
/// scene host sends where it is and the other players move their own.
internal class RootBodyComponent : EntityComponent {
    private const float SendInterval = 0.05f;

    /// <summary>A move further than this in one step is a teleport.</summary>
    private const float SnapDistance = 8f;

    private const float Epsilon = 0.005f;

    /// <summary>The scene's own object, on every machine: the copy of the head has no parent.</summary>
    private readonly Transform? _root;

    private Vector3 _from, _to, _sentPosition, _sentScale;
    private float _rotation, _sentRotation;
    private float _nextSend, _receivedAt;
    private bool _sent, _received;

    public RootBodyComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject
    ) : base(netClient, entityId, gameObject) {
        var parent = gameObject.Host.transform.parent;
        _root = parent != null ? parent.parent : null;
        if (_root == null) {
            Logger.Warn($"No root above '{gameObject.Host.name}', its body will not move for other players");
            return;
        }

        MonoBehaviourUtil.Instance.OnUpdateEvent += Drive;
        TestEventLog.Log("root_body_bound", ("ssmpId", entityId), ("root", _root.name));
    }

    public override void OnUpdate() {
        if (IsControlled || _root == null || Time.unscaledTime < _nextSend) return;

        var position = _root.position;
        var rotation = _root.eulerAngles.z;
        var scale = _root.localScale;
        if (_sent && (position - _sentPosition).sqrMagnitude < Epsilon * Epsilon &&
            Mathf.Abs(Mathf.DeltaAngle(rotation, _sentRotation)) < 0.1f && scale == _sentScale) {
            return;
        }

        _nextSend = Time.unscaledTime + SendInterval;
        _sent = true;
        _sentPosition = position;
        _sentRotation = rotation;
        _sentScale = scale;

        var data = new EntityNetworkData {
            Type = EntityComponentType.RootBody
        };
        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(rotation);
        data.Packet.Write(scale.x);
        data.Packet.Write(scale.y);
        SendData(data);
    }

    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        if (!IsControlled || _root == null) return;

        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), _root.position.z);
        _rotation = data.Packet.ReadFloat();
        _root.localScale = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), _root.localScale.z);

        var snap = !_received || alreadyInSceneUpdate || Vector2.Distance(_to, position) > SnapDistance;
        _from = snap ? position : _root.position;
        _to = position;
        _receivedAt = Time.unscaledTime;
        _received = true;
        Drive();
    }

    /// <summary>Scene client: move between the last two places that the scene host sent.</summary>
    private void Drive() {
        if (!IsControlled || !_received || _root == null) return;

        var step = Mathf.Clamp01((Time.unscaledTime - _receivedAt) / SendInterval);
        _root.position = Vector3.Lerp(_from, _to, step);
        _root.eulerAngles = new Vector3(0f, 0f, _rotation);
    }

    /// <inheritdoc />
    public override void Destroy() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= Drive;
    }
}
