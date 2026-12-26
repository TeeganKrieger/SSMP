// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// Keeps the physics state of the body as the scene host has it: body type, simulated, gravity scale, constraints,
/// velocity and whether the collider is a trigger (enabled has its own component). FSM states set these up on entry, and the original of a client never ran them: Gurr, off stage when the
/// scene host died, took over as a falling body and died below the room. Applied to the original when this player takes
/// over; sent on change and kept by the server for players who enter later.
internal class BodyComponent : EntityComponent {
    private readonly record struct State(
        RigidbodyType2D Type,
        bool Simulated,
        float Gravity,
        RigidbodyConstraints2D Constraints,
        bool Trigger,
        Vector2 Velocity
    );

    /// <summary>
    /// Least seconds between two sends for a changed velocity only, and the change that counts (units/s, squared).
    /// </summary>
    private const float VelocityInterval = 0.2f;

    private const float VelocityChange = 4f;

    private readonly Rigidbody2D _body;

    /// <summary>
    /// The collider on the entity object, or null.
    /// </summary>
    private readonly Collider2D? _collider;

    /// <summary>
    /// The last sent (scene host) or received (client) state.
    /// </summary>
    private State? _state;

    private float _sentAt;

    public BodyComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        Rigidbody2D body
    ) : base(netClient, entityId, gameObject) {
        _body = body;
        _collider = body.GetComponent<Collider2D>();
    }

    /// <inheritdoc />
    public override void OnUpdate() {
        // Bodies that are torn down or held while the scene changes are no state to report
        if (IsControlled || _body == null) {
            return;
        }

        var state = Read();
        var setupChanged = _state is not { } last || state with { Velocity = last.Velocity } != last;
        // While this player leaves, the boss still changes its states, and the next scene host needs the body of them.
        // Only an object that is torn down with the scene is not reported
        if (SSMP.Game.Client.Teleport.TeleportRecovery.IsTransitionState() &&
            (!setupChanged || !_body.gameObject.activeInHierarchy)) {
            return;
        }

        if (!setupChanged) {
            var previous = _state!.Value.Velocity;
            // A stop is sent at once: a host that leaves just after it must not have handed over the speed from before
            var stopped = state.Velocity == Vector2.zero && previous != Vector2.zero;
            if (!stopped && (Time.unscaledTime - _sentAt < VelocityInterval ||
                             (state.Velocity - previous).sqrMagnitude < VelocityChange)) {
                return;
            }
        }

        _state = state;
        _sentAt = Time.unscaledTime;

        var data = new EntityNetworkData {
            Type = EntityComponentType.Body
        };
        data.Packet.Write((byte) state.Type);
        data.Packet.Write(state.Simulated);
        data.Packet.Write(state.Gravity);
        data.Packet.Write((byte) state.Constraints);
        data.Packet.Write(state.Trigger);
        data.Packet.Write(state.Velocity.x);
        data.Packet.Write(state.Velocity.y);
        SendData(data);

        if (setupChanged) {
            TestEventLog.Log(
                "entity_body_state_sent",
                ("ssmpId", EntityId), ("object", _body.name), ("state", Describe(state))
            );
        }
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        // The scene host is the source of these values
        if (!IsControlled) {
            return;
        }

        _state = new State(
            (RigidbodyType2D) data.Packet.ReadByte(),
            data.Packet.ReadBool(),
            data.Packet.ReadFloat(),
            (RigidbodyConstraints2D) data.Packet.ReadByte(),
            data.Packet.ReadBool(),
            new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat())
        );
    }

    /// <summary>
    /// Taking over as scene host: give the original the body state of the previous scene host, after the FSM states and
    /// the activation have set up what they set up.
    /// </summary>
    protected override void InitializeHost() {
        if (_body == null || _state is not { } state) {
            return;
        }

        var before = Read();
        _body.bodyType = state.Type;
        _body.gravityScale = state.Gravity;
        _body.constraints = state.Constraints;
        _body.simulated = state.Simulated;
        if (_collider != null) {
            _collider.isTrigger = state.Trigger;
        }

        if (state.Type != RigidbodyType2D.Static) {
            _body.linearVelocity = state.Velocity;
        }

        TestEventLog.Log(
            "entity_body_state_restored",
            ("ssmpId", EntityId), ("object", _body.name), ("before", Describe(before)), ("after", Describe(state)),
            ("colliderEnabled", _collider != null ? _collider.enabled : null),
            ("position", _body.transform.position.ToString())
        );

        // Send this state again as the new source of it
        _state = null;
    }

    /// <inheritdoc />
    public override void Destroy() {
    }

    private State Read() => new(
        _body.bodyType, _body.simulated, _body.gravityScale, _body.constraints,
        _collider != null && _collider.isTrigger, _body.linearVelocity
    );

    private static string Describe(State state) => string.Format(
        System.Globalization.CultureInfo.InvariantCulture,
        "{0} sim={1} g={2} constraints={3} trigger={4} v={5:0.0},{6:0.0}",
        state.Type, state.Simulated ? 1 : 0, state.Gravity, state.Constraints, state.Trigger ? 1 : 0, state.Velocity.x,
        state.Velocity.y
    );
}
