// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Reflection;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// Carries the component fields that FSM actions set, usually once in a setup state: special death, death reset, damage
/// override, drops, recoil, corpse and nail bounce switches, and the bounds it is held in. The hidden original of a client never ran those states, so
/// a new scene host would keep the values of the scene file (Savage Beastfly: a special death that its init state
/// switches off, so that nothing ever killed it; Rock Roller: bounds that only its way out of the wall switches on, so
/// that it slid off its ledge).
/// <remarks>
/// Not here: invincibility, damage to the hero, collider, layer and HP have components of their own, and FSM variables
/// (stun settings) travel with the FSM snapshot.
/// </remarks>
internal class SetupFieldsComponent : EntityComponent {
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static FieldInfo? Of<T>(string name) => typeof(T).GetField(name, Flags);

    private static readonly FieldInfo?[] HealthBools = [
        Of<HealthManager>("hasSpecialDeath"), Of<HealthManager>("deathReset"), Of<HealthManager>("damageOverride"),
        Of<HealthManager>("preventInvincibleEffect")
    ];

    private static readonly FieldInfo?[] HealthInts = [
        Of<HealthManager>("smallGeoDrops"), Of<HealthManager>("mediumGeoDrops"), Of<HealthManager>("largeGeoDrops"),
        Of<HealthManager>("largeSmoothGeoDrops"), Of<HealthManager>("shellShardDrops")
    ];

    private static readonly FieldInfo? EffectOriginField = Of<HealthManager>("effectOrigin");

    private static readonly FieldInfo?[] RecoilBools = [
        Of<Recoil>("FreezeInPlace"), Of<Recoil>("IsUpBlocked"), Of<Recoil>("IsDownBlocked"),
        Of<Recoil>("IsLeftBlocked"), Of<Recoil>("IsRightBlocked")
    ];

    private static readonly FieldInfo? RecoilSpeedField = Of<Recoil>("recoilSpeedBase");
    private static readonly FieldInfo? NoCorpseField = Of<EnemyDeathEffects>("doNotSpawnCorpse");
    private static readonly FieldInfo? NonBouncerField = Of<NonBouncer>("active");

    /// <summary>The fields of one object, as sent.</summary>
    private record struct Values(
        ushort Bits, int Small, int Medium, int Large, int Smooth, int Shards, float RecoilSpeed, Vector3 EffectOrigin,
        Vector4 Limits
    );

    /// <summary>The last values sent (scene host), null before the first.</summary>
    private Values? _sent;

    /// <summary>The last values of the scene host (scene client), put on the original again at a takeover.</summary>
    private Values? _received;

    /// <summary>Whether the received values are put on the original once more after it was switched on.</summary>
    private bool _applyAgain;

    private float _nextCheck;

    public SetupFieldsComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject
    ) : base(netClient, entityId, gameObject) {
    }

    /// <inheritdoc />
    protected override void InitializeHost() {
        _sent = null;
        _applyAgain = _received.HasValue;
        if (_received is { } values) {
            Apply(GameObject.Host, values);
            TestEventLog.Log(
                "setup_fields_taken_over",
                ("ssmpId", EntityId), ("object", GameObject.Host != null ? GameObject.Host.name : null),
                ("values", Describe(values))
            );
        }
    }

    /// <summary>
    /// Switch off the special death that the previous scene host's state left on, also in the values that are put on
    /// the original once more after the takeover.
    /// </summary>
    /// <returns>Whether it was on.</returns>
    public bool EndSpecialDeath() {
        if (_received is { } values) {
            _received = values with { Bits = (ushort) (values.Bits & ~1) };
        }

        var health = GameObject.Host != null ? GameObject.Host.GetComponent<HealthManager>() : null;
        if (health == null || !health.hasSpecialDeath) return false;

        health.hasSpecialDeath = false;
        return true;
    }

    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled || GameObject.Host == null || !GameObject.Host.activeInHierarchy ||
            Time.unscaledTime < _nextCheck) {
            return;
        }

        _nextCheck = Time.unscaledTime + 0.1f;

        // Again, in case starting the original's components and FSMs put their own values there
        if (_applyAgain) {
            _applyAgain = false;
            Apply(GameObject.Host, _received!.Value);
        }

        var values = Read(GameObject.Host);
        if (values == _sent) {
            return;
        }

        _sent = values;

        var data = new EntityNetworkData { Type = EntityComponentType.SetupFields };
        data.Packet.Write(values.Bits);
        data.Packet.Write((ushort) Mathf.Clamp(values.Small, 0, ushort.MaxValue));
        data.Packet.Write((ushort) Mathf.Clamp(values.Medium, 0, ushort.MaxValue));
        data.Packet.Write((ushort) Mathf.Clamp(values.Large, 0, ushort.MaxValue));
        data.Packet.Write((ushort) Mathf.Clamp(values.Smooth, 0, ushort.MaxValue));
        data.Packet.Write((ushort) Mathf.Clamp(values.Shards, 0, ushort.MaxValue));
        data.Packet.Write(values.RecoilSpeed);
        data.Packet.Write(values.EffectOrigin.x);
        data.Packet.Write(values.EffectOrigin.y);
        data.Packet.Write(values.EffectOrigin.z);
        data.Packet.Write(values.Limits.x);
        data.Packet.Write(values.Limits.y);
        data.Packet.Write(values.Limits.z);
        data.Packet.Write(values.Limits.w);
        SendData(data);

        TestEventLog.Log(
            "setup_fields_sent",
            ("ssmpId", EntityId), ("object", GameObject.Host.name), ("values", Describe(values))
        );
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        var packet = data.Packet;
        var values = new Values(
            packet.ReadUShort(), packet.ReadUShort(), packet.ReadUShort(), packet.ReadUShort(), packet.ReadUShort(),
            packet.ReadUShort(), packet.ReadFloat(),
            new Vector3(packet.ReadFloat(), packet.ReadFloat(), packet.ReadFloat()),
            new Vector4(packet.ReadFloat(), packet.ReadFloat(), packet.ReadFloat(), packet.ReadFloat())
        );
        if (!IsControlled) {
            return;
        }

        _received = values;

        // The original: it is inactive now and takes over with these when this player becomes scene host
        Apply(GameObject.Host, values);
        // The copy only moves and is hit like the scene host's. Its drops (cleared for arena waves, ArenaDrops) and its
        // own death path (special death, death reset, damage override, corpse) stay as they are
        ApplyMovement(GameObject.Client, values);

        TestEventLog.Log(
            "setup_fields_applied",
            ("ssmpId", EntityId), ("object", GameObject.Client != null ? GameObject.Client.name : null),
            ("values", Describe(values))
        );
    }

    private static string Describe(Values v) =>
        $"specialDeath={(v.Bits & 1) != 0} deathReset={(v.Bits & 2) != 0} bits={v.Bits} " +
        $"drops={v.Small},{v.Medium},{v.Large},{v.Smooth},{v.Shards} recoilSpeed={v.RecoilSpeed} " +
        $"limitX={(v.Bits & (1 << 11)) != 0} limitY={(v.Bits & (1 << 12)) != 0} limits={v.Limits}";

    // Bits: 0-3 health manager, 4-8 recoil, 9 no corpse, 10 nail bounce switch, 11-12 bounds in x and y
    private static Values Read(GameObject gameObject) {
        var health = gameObject.GetComponent<HealthManager>();
        var recoil = gameObject.GetComponent<Recoil>();
        var effects = gameObject.GetComponent<EnemyDeathEffects>();
        var bouncer = gameObject.GetComponent<NonBouncer>();
        var limits = gameObject.GetComponent<ConstrainPosition>();

        var bits = 0;
        void Bit(int index, object? target, FieldInfo? field) {
            if (target as UnityEngine.Object != null && field?.GetValue(target) is true) {
                bits |= 1 << index;
            }
        }

        for (var i = 0; i < HealthBools.Length; i++) {
            Bit(i, health, HealthBools[i]);
        }

        for (var i = 0; i < RecoilBools.Length; i++) {
            Bit(4 + i, recoil, RecoilBools[i]);
        }

        Bit(9, effects, NoCorpseField);
        Bit(10, bouncer, NonBouncerField);
        if (limits != null) {
            if (limits.constrainX) bits |= 1 << 11;
            if (limits.constrainY) bits |= 1 << 12;
        }

        int Int(int index) => health != null && HealthInts[index]?.GetValue(health) is int value ? value : 0;

        return new Values(
            (ushort) bits, Int(0), Int(1), Int(2), Int(3), Int(4),
            recoil != null && RecoilSpeedField?.GetValue(recoil) is float speed ? speed : 0f,
            health != null && EffectOriginField?.GetValue(health) is Vector3 origin ? origin : Vector3.zero,
            limits != null ? new Vector4(limits.xMin, limits.xMax, limits.yMin, limits.yMax) : Vector4.zero
        );
    }

    private static void Apply(GameObject? gameObject, Values values) {
        if (gameObject == null) {
            return;
        }

        ApplyMovement(gameObject, values);

        var health = gameObject.GetComponent<HealthManager>();
        var effects = gameObject.GetComponent<EnemyDeathEffects>();

        for (var i = 0; i < HealthBools.Length; i++) {
            Set(health, HealthBools[i], (values.Bits & (1 << i)) != 0);
        }

        Set(effects, NoCorpseField, (values.Bits & (1 << 9)) != 0);

        int[] ints = [values.Small, values.Medium, values.Large, values.Smooth, values.Shards];
        for (var i = 0; i < HealthInts.Length; i++) {
            Set(health, HealthInts[i], ints[i]);
        }

        // Only the original: the copy replays the calls that switch its bounds
        var limits = gameObject.GetComponent<ConstrainPosition>();
        if (limits != null) {
            limits.constrainX = (values.Bits & (1 << 11)) != 0;
            limits.constrainY = (values.Bits & (1 << 12)) != 0;
            limits.xMin = values.Limits.x;
            limits.xMax = values.Limits.y;
            limits.yMin = values.Limits.z;
            limits.yMax = values.Limits.w;
        }
    }

    private static void Set(UnityEngine.Object? target, FieldInfo? field, object value) {
        if (target != null) {
            field?.SetValue(target, value);
        }
    }

    /// <summary>Recoil, nail bounce and effect origin: safe on the copy as well as on the original.</summary>
    private static void ApplyMovement(GameObject? gameObject, Values values) {
        if (gameObject == null) {
            return;
        }

        var recoil = gameObject.GetComponent<Recoil>();
        for (var i = 0; i < RecoilBools.Length; i++) {
            Set(recoil, RecoilBools[i], (values.Bits & (1 << (4 + i))) != 0);
        }

        Set(recoil, RecoilSpeedField, values.RecoilSpeed);
        Set(gameObject.GetComponent<NonBouncer>(), NonBouncerField, (values.Bits & (1 << 10)) != 0);
        Set(gameObject.GetComponent<HealthManager>(), EffectOriginField, values.EffectOrigin);
    }

    /// <inheritdoc />
    public override void Destroy() {
    }
}
