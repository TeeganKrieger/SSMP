using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// This component manages the Z-position of an entity.
internal class ZPositionComponent : EntityComponent {
    /// <summary>
    /// The last value of the Z position.
    /// </summary>
    private float _lastZ;

    /// <summary>
    /// The Z position sampled in the previous update, used to detect that a Z change has settled.
    /// </summary>
    private float _lastSample;

    /// <summary>
    /// Unscaled time since the Z position last changed between two updates.
    /// </summary>
    private float _stableTime;

    /// <summary>
    /// Unscaled time since the last Z position was sent.
    /// </summary>
    private float _timeSinceSend;

    /// <summary>
    /// Minimum Z change that is sent while the Z position is still moving (for example a tween).
    /// </summary>
    private const float MovingEpsilon = 0.02f;

    /// <summary>
    /// Z change that is sent immediately (an instant jump, such as background to foreground).
    /// </summary>
    private const float JumpThreshold = 0.25f;

    /// <summary>
    /// Seconds Z has to stay unchanged before a remaining (small) difference is sent.
    /// </summary>
    private const float SettleDelay = 0.1f;

    /// <summary>
    /// Minimum seconds between two sends while the Z position is moving.
    /// </summary>
    private const float SendInterval = 0.1f;

    public ZPositionComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject
    ) : base(netClient, entityId, gameObject) {
        _lastZ = _lastSample = gameObject.Host != null ? gameObject.Host.transform.position.z : 0f;
    }

    /// <summary>
    /// Callback for checking the Z-position each update.
    /// </summary>
    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled) {
            return;
        }

        if (GameObject.Host == null) {
            return;
        }

        var z = GameObject.Host.transform.position.z;
        var dt = Time.unscaledDeltaTime;

        _timeSinceSend += dt;
        if (z.Equals(_lastSample)) {
            _stableTime += dt;
        } else {
            _stableTime = 0f;
            _lastSample = z;
        }

        if (z.Equals(_lastZ)) {
            return;
        }

        // Only send on change, and throttle tweens: big jumps go out immediately, small moves are rate limited and
        // the final value is always sent once Z stopped changing
        var diff = System.Math.Abs(z - _lastZ);
        if (diff >= JumpThreshold ||
            _stableTime >= SettleDelay ||
            diff >= MovingEpsilon && _timeSinceSend >= SendInterval) {
            _timeSinceSend = 0f;
            SendIfChanged(EntityComponentType.ZPosition, z, ref _lastZ);
        }
    }

    /// <inheritdoc />
    protected override void InitializeHost() {
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        if (!IsControlled) {
            return;
        }

        var newZ = data.Packet.ReadFloat();

        SetZ(GameObject.Host);
        SetZ(GameObject.Client);

        return;

        void SetZ(GameObject gameObject) {
            if (gameObject == null) {
                return;
            }
            var position = gameObject.transform.position;
            gameObject.transform.position = new Vector3(
                position.x,
                position.y,
                newZ
            );
        }
    }

    /// <inheritdoc />
    public override void Destroy() {
    }
}
