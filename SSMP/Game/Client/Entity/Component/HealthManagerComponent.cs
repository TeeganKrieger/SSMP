// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01 to 2026-08-02: Restored death sync with a Die hook, added HP delta sync by host epoch and corpse sync
// 2026-12-19 to 2026-12-20: Fixed lost or repeated hits and special deaths, keep HP across takeover, sync revives
// 2026-12-20 to 2026-12-22: Boss corpses follow the host's, rebuild missing corpses, send corpses without a death
// 2026-12-21 to 2026-12-22: Own item pickups on boss bodies, mark the hidden original dead, heals capped to host
// 2026-12-23: Safety net forces or pushes boss deaths that never happen; forward hits that leave HP unchanged
// 2026-12-23: Corpse effects and body variant synced, no husk corpses, enemy damage cannot kill a copy, heal fix
// 2026-12-24: Endings that wait for the player are not forced at once; a late forced death keeps the win flags
// 2026-12-27: Another player's kill of the flea carrier is noted for the history
// 2026-12-29: Invincibility is copied to a demoted copy and sent again by a new scene host

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Reward;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

#pragma warning disable CS0414 // Field is assigned but its value is never used

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// This component manages the <see cref="HealthManager"/> component of the entity.
internal class HealthManagerComponent : EntityComponent {
    private const BindingFlags HookBindingFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private const float ControlledHealCorrectionDelaySeconds = 0.4f;

    /// <summary>
    /// Host-client pair of health manager components of the entity.
    /// </summary>
    private readonly HostClientPair<HealthManager> _healthManager;

    /// <summary>
    /// Host death effects used to capture the emitted corpse snapshot.
    /// </summary>
    private readonly EnemyDeathEffects? _hostDeathEffects;

    /// <summary>
    /// Client death effects used to enable local physics on emitted corpses.
    /// </summary>
    private readonly EnemyDeathEffects? _clientDeathEffects;

    /// <summary>
    /// The host corpse emitted by the current death call.
    /// </summary>
    private GameObject? _hostCorpse;

    /// <summary>
    /// The client corpse emitted by the current death call.
    /// </summary>
    private GameObject? _clientCorpse;

    /// <summary>
    /// The last corpse that the client death effects emitted, whatever emitted it (kept across death calls so a corpse
    /// that an earlier emission produced is reused instead of emitting a second one).
    /// </summary>
    private GameObject? _lastClientCorpse;

    /// <summary>
    /// Whether the client copy has exactly one tag damage taker that belongs to its own health manager.
    /// </summary>
    private bool _tagTakerFixed;

    private float _nextTagTakerCheck;

    /// <summary>
    /// Boolean indicating whether the health manager of the client entity is allowed to die.
    /// </summary>
    private bool _allowDeath;

    /// <summary>
    /// MonoMod hook for HealthManager.Die.
    /// </summary>
    private Hook? _healthManagerDieHook;

    /// <summary>
    /// The last value for the "invincible" variable of the health manager.
    /// </summary>
    private bool _lastInvincible;

    /// <summary>
    /// Whether the invincibility values were sent since this component exists.
    /// </summary>
    private bool _invincibilitySent;

    /// <summary>
    /// The nail immunity check of the client copy, for the few bosses that have one.
    /// </summary>
    private NailImmunityRange? _nailImmunity;
    private bool _nailImmunitySearched;

    /// <summary>
    /// The last synced HP value of the health manager.
    /// </summary>
    private int _lastHp;

    /// <summary>
    /// The HP before the last raise too large to be healing (a jailer that is made unkillable for its capture), or null.
    /// </summary>
    public int? HpBeforeRaise { get; private set; }

    /// <summary>
    /// How often Die was called on the host object, to detect entities that die repeatedly.
    /// </summary>
    private int _hostDieCount;

    /// <summary>
    /// Unscaled time of the last non-fatal (special death) Die call on the host object that reached the game.
    /// </summary>
    private float _lastNonFatalDieTime = float.NegativeInfinity;

    /// <summary>
    /// Whether a remote player's lethal hit left a special death host entity at or below zero HP without dying (its FSM
    /// ignored ZERO HP in its current state). The kill is retried from <see cref="OnUpdate"/> until it takes effect,
    /// because a remote kill has no further hits that would repeat it like in vanilla.
    /// </summary>
    private bool _remoteKillPending;

    private float _nextRemoteKillRetry;

    private const float RemoteKillRetryIntervalSeconds = 0.5f;

    /// <summary>
    /// Maximum number of remote kill retries. A special death entity is never marked dead by Die (its FSM runs the death
    /// itself), so the retries cannot wait for isDead alone: they stop after this many attempts (10 s), like a
    /// player who keeps hitting a dying boss for a while.
    /// </summary>
    private const int RemoteKillMaxRetries = 20;

    private int _remoteKillRetries;

    /// <summary>
    /// The FSMs of the host object that were in a state that reacts to <c>ZERO HP</c> when it was sent for the current
    /// remote kill. Once all of them have, the death sequence runs and must be left alone: sending the event again
    /// restarts the death state ("Death Hit -> Death Hit") instead of advancing it.
    /// </summary>
    private readonly HashSet<PlayMakerFSM> _remoteKillAccepted = [];

    /// <summary>
    /// Whether the <c>entity_die_deferred</c> test event was logged for this entity already.
    /// </summary>
    private bool _deferredDieLogged;

    /// <summary>
    /// Whether the entity is a boss (see <see cref="BossRegistry"/>); only bosses follow their death sequence.
    /// </summary>
    private readonly bool _isBoss;

    /// <summary>Death follow mode: the death ends the object as usual.</summary>
    private const byte FollowNone = 0;

    /// <summary>Death follow mode: the host emitted a corpse that stays and acts (bind/interaction), mirror it.</summary>
    private const byte FollowCorpse = 1;

    /// <summary>Death follow mode: the host object itself stays active after its death, keep the client copy.</summary>
    private const byte FollowObject = 2;

    /// <summary>Packet kinds at the start of a Death component payload.</summary>
    private const byte KindDeath = 0, KindRevive = 1, KindCorpseState = 2, KindCorpseEmit = 3;

    /// <summary>Seconds between corpse state packets and the longest time a corpse is followed.</summary>
    private const float CorpseStateInterval = 0.1f, CorpseFollowMaxSeconds = 300f;

    /// <summary>The host corpse that is mirrored to the clients (host side).</summary>
    private GameObject? _followHostCorpse;

    private float _followStart, _nextCorpseState;
    private string _lastCorpseSignature = "";
    private int _corpseStatesSent, _corpseStatesApplied;

    /// <summary>The client corpse that mirrors the host corpse (client side).</summary>
    private GameObject? _followClientCorpse;

    /// <summary>Whether the followed client corpse runs its own FSMs, see <see cref="CorpseFsmCheck"/>.</summary>
    private bool _followRunsItself;

    /// <summary>The effects of a followed corpse that does not run its own FSMs.</summary>
    private readonly CorpseEffectReplay _followEffects = new();

    /// <summary>Seconds the followed client corpse may stay in a state that the host's has left.</summary>
    private const float CorpseStuckSeconds = 3f;

    /// <summary>The states the host corpse was in, the last one is its current one.</summary>
    private readonly List<string> _hostCorpseStates = [];
    private string _clientCorpseState = "";
    private float _behindSince;

    /// <summary>When the client corpse goes, after the host's has gone; 0 while that is there.</summary>
    private float _followEndAt;

    /// <summary>The position the followed client corpse moves to (the last one the host sent), null before the first.</summary>
    private Vector3? _followTarget;

    /// <summary>The body types of the followed client corpse before it was frozen, to give them back on promotion.</summary>
    private readonly System.Collections.Generic.List<(Rigidbody2D Body, RigidbodyType2D Type)> _followBodies = [];

    /// <summary>The components that were disabled on the followed client corpse, to enable them on promotion.</summary>
    private readonly System.Collections.Generic.List<Behaviour> _followDisabled = [];
    private readonly System.Collections.Generic.List<HutongGames.PlayMaker.FsmStateAction> _followStripped = [];

    /// <summary>
    /// Whether a Death packet was sent for the host object and no revive was sent since. While set, the host object
    /// coming back alive (isDead false, hp above zero, object active) is a revive that the clients are told about.
    /// </summary>
    private bool _deathSent;

    /// <summary>
    /// Rate limited test event for host entities that came back alive after their death was synced.
    /// </summary>
    private static readonly RateLimitedEventLog RevivedLog = new("entity_revived", 20);

    /// <summary>
    /// Rate limited test event for revives applied to the client copy.
    /// </summary>
    private static readonly RateLimitedEventLog ReviveAppliedLog = new("entity_revive_applied", 20);

    /// <summary>
    /// Minimum time between two Die calls that reach the game while the entity is only hit by a special death
    /// (<c>ZERO HP</c> is sent to the FSM each time and would restart the death sequence).
    /// </summary>
    private const float NonFatalDieIntervalSeconds = 0.25f;

    /// <summary>
    /// Rate limited log for suppressed Die calls on client entities.
    /// </summary>
    private static readonly RateLimitedEventLog ClientDieLog = new("entity_client_die_suppressed", 2);

    /// <summary>
    /// Rate limited test event for a local HP change of the copy that is mirrored to the hidden original.
    /// </summary>
    private static readonly RateLimitedEventLog OriginalHpLog = new("entity_original_hp", 2);
    private static readonly RateLimitedEventLog RaisedHpLog = new("entity_hp_raised", 2);
    private static readonly RateLimitedEventLog RefusedKillLog = new("entity_kill_refused", 5);

    /// <summary>
    /// Rate limited test event for host Die calls that did not kill the entity (special death).
    /// </summary>
    private static readonly RateLimitedEventLog DeferredDieLog = new("entity_die_deferred", 20);

    /// <summary>
    /// Rate limited test event for health updates from other players that the scene host applied or dropped.
    /// </summary>
    private static readonly RateLimitedEventLog RemoteHealthLog = new("entity_health_remote", 20);

    /// <summary>
    /// The number of host deaths after which <c>entity_repeated_death</c> is logged (once).
    /// </summary>
    private const int RepeatedDeathThreshold = 10;

    /// <summary>
    /// The last value for the "invincibleFromDirection" variable of the health manager.
    /// </summary>
    private int _lastInvincibleFromDirection;

    /// <summary>
    /// The current scene host epoch from our perspective.
    /// </summary>
    private uint _currentHealthEpoch;

    /// <summary>
    /// The highest received scene host epoch.
    /// </summary>
    private uint _lastReceivedHealthEpoch;

    /// <summary>
    /// Whether a controlled client-side HP increase should be rolled back to the last authoritative value.
    /// </summary>
    private bool _hasPendingControlledHealCorrection;

    /// <summary>
    /// Unscaled time at which the next controlled heal correction should be applied.
    /// </summary>
    private float _pendingControlledHealCorrectionAt;

    public HealthManagerComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        HostClientPair<HealthManager> healthManager,
        bool isBoss = false
    ) : base(netClient, entityId, gameObject) {
        _healthManager = healthManager;
        _isBoss = isBoss;

        _hostDeathEffects = gameObject.Host.GetComponent<EnemyDeathEffects>();
        if (_hostDeathEffects != null) {
            _hostDeathEffects.CorpseEmitted += OnHostCorpseEmitted;
        }

        _clientDeathEffects = gameObject.Client.GetComponent<EnemyDeathEffects>();
        if (_clientDeathEffects != null) {
            _clientDeathEffects.CorpseEmitted += OnClientCorpseEmitted;
        }

        // An enemy with a special death (its FSM decides when and whether it dies) can leave a corpse without ever
        // being marked dead, so no Death packet carries the corpse to the clients: record what it has
        if (healthManager.Host != null && healthManager.Host.hasSpecialDeath) {
            TestEventLog.Log(
                "special_death_entity",
                ("object", gameObject.Host.name), ("ssmpId", entityId),
                ("hostDeathEffects", _hostDeathEffects != null), ("clientDeathEffects", _clientDeathEffects != null),
                ("hostFsms", string.Join(",", gameObject.Host.GetComponentsInChildren<PlayMakerFSM>(true).Select(f => f.FsmName)))
            );
        }

        if (_healthManager.Client != null) {
            _tagTakerFixed = EnemyDeathEffectsAccess.FixTagDamageTakers(gameObject.Client, _healthManager.Client);
        }

        _lastInvincible = healthManager.Host.IsInvincible;
        _lastHp = healthManager.Host.hp;
        _lastInvincibleFromDirection = healthManager.Host.InvincibleFromDirection;

        // Get the largest overload of Die from HealthManager, because that is the method that is getting called by
        // all other overloads regardless
        var dieMethod = typeof(HealthManager).GetMethod(
            nameof(HealthManager.Die),
            HookBindingFlags,
            Type.DefaultBinder,
            [
                typeof(float?), typeof(AttackTypes), typeof(NailElements), typeof(GameObject),
                typeof(bool), typeof(float), typeof(bool), typeof(bool)
            ],
            null
        );

        if (dieMethod == null) {
            throw new MissingMethodException(
                typeof(HealthManager).FullName,
                $"{nameof(HealthManager.Die)}(float?, {nameof(AttackTypes)}, bool)"
            );
        }

        _healthManagerDieHook = new Hook(dieMethod, HealthManagerOnDie);
        if (_healthManager.Client != null) {
            LocalHitForwarder.Register(_healthManager.Client, OnUnseenLocalHit);
        }
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
    }

    /// <summary>
    /// Captures the corpse emitted by the host death lifecycle.
    /// </summary>
    private void OnHostCorpseEmitted(GameObject corpse) {
        _hostCorpse = corpse;

        var host = _healthManager.Host;
        TestEventLog.Log(
            "host_corpse_emitted",
            ("object", host != null ? host.gameObject.name : null), ("ssmpId", EntityId),
            ("corpse", corpse != null ? corpse.name : null),
            ("insideDie", _inHostDie), ("isDead", host != null ? host.isDead : null),
            ("hp", host != null ? host.hp : null), ("hasSpecialDeath", host != null ? host.hasSpecialDeath : null),
            ("deathSent", _deathSent)
        );

        QueueStandaloneCorpse(corpse);
    }

    /// <summary>Seconds a corpse emitted without a death waits for a Death packet that would carry it.</summary>
    private const float StandaloneCorpseWindow = 0.35f;

    /// <summary>Seconds after a Death packet in which an emitted corpse belongs to that death.</summary>
    private const float DeathCorpseSuppressSeconds = 1f;

    private GameObject? _pendingCorpse;
    private float _pendingCorpseTime;
    private bool _pendingCorpseCaptured;
    private string _pendingCorpseVariant = "";
    private Vector2 _pendingCorpsePosition, _pendingCorpseVelocity;
    private float _pendingCorpseRotation;
    private bool _pendingCorpseFlipped;
    private float _lastDeathSentTime = -100f;
    private int _standaloneCorpsesSent;

    /// <summary>
    /// Host: a corpse that an FSM emits without the entity dying (Furm: the SimulateDeath action of its 'Die' state, the
    /// entity heals and comes back after 8 s) is never part of a Death packet. Remember it; it is sent on its own unless
    /// a Death packet comes first, which then carries the death and its corpse.
    /// </summary>
    private void QueueStandaloneCorpse(GameObject corpse) {
        // Bosses can emit their corpse long before their death is reported, which follows the corpse on its own way
        if (IsControlled || corpse == null || _isBoss) {
            return;
        }

        var now = Time.unscaledTime;
        if (_pendingCorpse != null) {
            // The pending one is sent now, it was a corpse of its own
            FlushPendingCorpse(force: true);
        }

        if (now - _lastDeathSentTime < DeathCorpseSuppressSeconds) {
            TestEventLog.Log(
                "standalone_corpse_suppressed",
                ("object", GameObject.Host != null ? GameObject.Host.name : null), ("ssmpId", EntityId),
                ("reason", "after_death_packet")
            );
            return;
        }

        _pendingCorpse = corpse;
        _pendingCorpseTime = now;
        _pendingCorpseCaptured = false;
        _pendingCorpseVariant = _hostDeathEffects?.CorpsePrefab != null ? _hostDeathEffects.CorpsePrefab.name : "";
    }

    /// <summary>
    /// Host, every frame: capture the pending corpse once it has its launch values, send it when the wait is over.
    /// </summary>
    private void FlushPendingCorpse(bool force = false) {
        var corpse = _pendingCorpse;
        if (corpse == null) {
            return;
        }

        var now = Time.unscaledTime;
        if (!_pendingCorpseCaptured && now > _pendingCorpseTime) {
            CapturePendingCorpse(corpse);
        }

        if (!force && now - _pendingCorpseTime < StandaloneCorpseWindow) {
            return;
        }

        _pendingCorpse = null;
        if (!_pendingCorpseCaptured) {
            CapturePendingCorpse(corpse);
        }

        if (!_pendingCorpseCaptured) {
            return;
        }

        var data = ObjectPool<EntityNetworkData>.Get();
        data.Type = EntityComponentType.Death;
        data.Packet.Write(KindCorpseEmit);
        data.Packet.Write(_pendingCorpseVariant);
        data.Packet.Write(_pendingCorpsePosition.x);
        data.Packet.Write(_pendingCorpsePosition.y);
        data.Packet.Write(_pendingCorpseRotation);
        data.Packet.Write(_pendingCorpseVelocity.x);
        data.Packet.Write(_pendingCorpseVelocity.y);
        data.Packet.Write(_pendingCorpseFlipped);
        SendData(data);
        _standaloneCorpsesSent++;

        TestEventLog.Log(
            "standalone_corpse_sent",
            ("object", GameObject.Host != null ? GameObject.Host.name : null), ("ssmpId", EntityId),
            ("variant", _pendingCorpseVariant), ("x", System.Math.Round(_pendingCorpsePosition.x, 2)),
            ("y", System.Math.Round(_pendingCorpsePosition.y, 2)), ("flipped", _pendingCorpseFlipped),
            ("count", _standaloneCorpsesSent)
        );
    }

    private void CapturePendingCorpse(GameObject corpse) {
        if (corpse == null || !corpse.activeInHierarchy) {
            return;
        }

        var position = corpse.transform.position;
        var body = corpse.GetComponent<Rigidbody2D>();
        _pendingCorpsePosition = new Vector2(position.x, position.y);
        _pendingCorpseRotation = corpse.transform.eulerAngles.z;
        _pendingCorpseVelocity = body != null ? body.linearVelocity : Vector2.zero;
        _pendingCorpseFlipped = corpse.transform.localScale.x < 0f;
        _pendingCorpseCaptured = true;
    }

    /// <summary>
    /// Client: emit the corpse of an emission on the scene host that was not a death. Only the corpse: the copy is not
    /// marked dead (the entity revives), no Die, no journal entry.
    /// </summary>
    private void ApplyStandaloneCorpse(EntityNetworkData data) {
        var variant = data.Packet.ReadString();
        var position = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var rotation = data.Packet.ReadFloat();
        var velocity = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var flipped = data.Packet.ReadBool();

        var effects = _clientDeathEffects;
        if (effects == null || GameObject.Client == null) {
            return;
        }

        var ready = EnemyDeathEffectsAccess.PrepareVariant(effects, GameObject.Host, variant);
        _clientCorpse = null;
        var corpse = ready ? EnemyDeathEffectsAccess.TryEmitCorpse(effects, null, AttackTypes.Generic) : null;
        corpse ??= _clientCorpse;
        if (corpse != null) {
            RestoreCorpsePhysics(corpse);
            ApplyCorpseSnapshot(corpse, position, rotation, velocity);
            var scale = corpse.transform.localScale;
            if ((scale.x < 0f) != flipped) {
                corpse.transform.localScale = new Vector3(-scale.x, scale.y, scale.z);
            }
        }

        TestEventLog.Log(
            "standalone_corpse_applied",
            ("object", GameObject.Client.name), ("ssmpId", EntityId), ("variant", variant),
            ("prefab", effects.CorpsePrefab != null ? effects.CorpsePrefab.name : null),
            ("corpse", corpse != null ? corpse.name : null), ("x", System.Math.Round(position.x, 2)),
            ("y", System.Math.Round(position.y, 2)), ("flipped", flipped),
            ("clientIsDead", _healthManager.Client != null ? _healthManager.Client.isDead : null)
        );

        _clientCorpse = null;
        _lastClientCorpse = null;
    }

    /// <summary>
    /// Whether the host <c>Die</c> hook is running (to tell a corpse emitted by the death from one emitted by an FSM).
    /// </summary>
    private bool _inHostDie;

    /// <summary>
    /// Enables local physics for a remote corpse and all of its body parts.
    /// </summary>
    private void OnClientCorpseEmitted(GameObject corpse) {
        if (corpse == null) {
            return;
        }

        _clientCorpse = corpse;
        _lastClientCorpse = corpse;
        RestoreCorpsePhysics(corpse);
    }

    /// <summary>
    /// Restores the own physics of a corpse and all of its body parts on the local client.
    /// </summary>
    /// <param name="corpse">The emitted corpse.</param>
    private static void RestoreCorpsePhysics(GameObject corpse) {
        if (corpse == null) {
            return;
        }

        foreach (var rigidbody in corpse.GetComponentsInChildren<Rigidbody2D>(true)) {
            if (rigidbody == null) {
                continue;
            }

            EntityInitializer.RestoreClientRigidbody(rigidbody);
        }
    }

    /// <summary>
    /// Applies the host corpse's initial transform and velocity to the local corpse.
    /// </summary>
    /// <param name="corpse">The local corpse receiving the snapshot.</param>
    /// <param name="position">The host corpse's world position.</param>
    /// <param name="rotation">The host corpse's world rotation around the z-axis.</param>
    /// <param name="velocity">The host corpse's initial linear velocity.</param>
    private static void ApplyCorpseSnapshot(
        GameObject corpse,
        Vector2 position,
        float rotation,
        Vector2 velocity
    ) {
        if (corpse == null) {
            return;
        }

        var transform = corpse.transform;
        transform.position = new Vector3(position.x, position.y, transform.position.z);
        transform.rotation = Quaternion.Euler(0f, 0f, rotation);

        var rigidbody = corpse.GetComponent<Rigidbody2D>();
        if (rigidbody == null) {
            return;
        }

        rigidbody.position = position;
        rigidbody.rotation = rotation;
        if (rigidbody.bodyType != RigidbodyType2D.Static) {
            rigidbody.linearVelocity = velocity;
        }
    }

    /// <summary>
    /// Callback method for when the health manager dies.
    /// </summary>
    private void HealthManagerOnDie(
        Action<HealthManager, float?, AttackTypes, NailElements, GameObject, bool, float, bool, bool> orig,
        HealthManager self,
        float? attackDirection,
        AttackTypes attackType,
        NailElements nailElements,
        GameObject gameObject,
        bool ignoreEvasion,
        float corpseFlingMultiplier,
        bool overrideSpecialDeath,
        bool disallowDropFlying
    ) {
        if (self != _healthManager.Host && self != _healthManager.Client) {
            InvokeOrig();
            return;
        }

        if (self == _healthManager.Client) {
            if (!_allowDeath) {
                // The game can call Die every frame on a client entity whose synced health is 0; rate limit the log
                ClientDieLog.Log(("object", self.gameObject.name), ("scene", self.gameObject.scene.name));
            } else {
                Logger.Debug("HealthManager Die was called on client entity, but it is allowed death");

                InvokeOrig();

                _allowDeath = false;
            }

            return;
        }

        // The game ignores Die on a dead entity; nothing to sync either
        if (self.isDead) {
            InvokeOrig();
            return;
        }

        // Never a kill: an enemy that fell out of the room after taking over
        if (FallGuard != null && FallGuard.BlockFallDeath(self)) {
            return;
        }

        // Special death enemies (hasSpecialDeath) do not die in Die: it sends "ZERO HP" to their FSM and returns, the
        // FSM later calls Die again with overrideSpecialDeath (InstaDeath action) which is the real death. Some
        // callers keep calling Die every frame while hp <= 0 (HealthManager.Update below y -400, repeated hits), and
        // every ZERO HP restarts the death sequence of the FSM, so those repeats are not forwarded.
        if (self.hasSpecialDeath && !overrideSpecialDeath) {
            var now = Time.unscaledTime;
            if (now - _lastNonFatalDieTime < NonFatalDieIntervalSeconds) {
                return;
            }

            _lastNonFatalDieTime = now;
        }

        Logger.Debug("HealthManager Die was called on host entity");

        // ZERO HP is about to be sent: remember that an FSM was there to take it (see CheckUnhandledDeath)
        if (self.hasSpecialDeath && !overrideSpecialDeath && ZeroHpAcceptor(self) is { } taker) {
            _zeroHpTaker = taker;
            _zeroHpTakenIn = taker.ActiveStateName;
        }

        // A host object that took over mid-fight never ran the init state that pre-spawns its corpse. A regular host
        // did, and an enemy that has no corpse set there is not supposed to leave a corpse
        if (TookOverAsHost) {
            EnsureCorpsePreInstantiated(_hostDeathEffects);
        }

        try {
            HandleHostDie();
        } catch (Exception e) {
            // Die is called from inside the game's Hit/TakeDamage, so an exception here surfaces as an exception of
            // the hit itself (seen as NullReferenceException of entities/damage in the entity checks) without any
            // stack trace. Log it, then let it propagate unchanged.
            Logger.Error($"Exception in host Die handling of entity {GameObject.Host?.name}:\n{e}");
            throw;
        }

        return;

        void HandleHostDie() {
            _hostCorpse = null;
            _inHostDie = true;
            try {
                InvokeOrig();
            } finally {
                _inHostDie = false;
            }

            // Count real deaths only: a special death enemy gets several non-fatal Die calls while its death sequence runs
            if (self.isDead && ++_hostDieCount == RepeatedDeathThreshold) {
                TestEventLog.Log(
                    "entity_repeated_death",
                    ("object", self.gameObject.name),
                    ("count", _hostDieCount),
                    ("hp", self.hp),
                    ("isDead", self.isDead),
                    ("active", self.gameObject.activeInHierarchy),
                    ("y", System.Math.Round(self.transform.position.y, 1))
                );
            }

            if (!self.isDead) {
                // Non-fatal: the FSM of the entity decides when it dies. The client copy only gets the death once it is
                // real (its FSMs are disabled, so a ZERO HP there does nothing), so no packet is sent.
                if (!_deferredDieLogged) {
                    _deferredDieLogged = true;
                    DeferredDieLog.Log(
                        ("object", self.gameObject.name),
                        ("hp", self.hp),
                        ("hasSpecialDeath", self.hasSpecialDeath)
                    );
                }

                // Also after a blow of this player: only wait, no repeated events
                if (self.hp <= 0 && !_remoteKillPending && !HandlesZeroHp(self.gameObject)) {
                    _remoteKillPending = true;
                    _remoteKillRetries = RemoteKillMaxRetries;
                }

                return;
            }

            var data = ObjectPool<EntityNetworkData>.Get();
            data.Type = EntityComponentType.Death;

            data.Packet.Write(KindDeath);

            if (attackDirection.HasValue) {
                data.Packet.Write(true);
                data.Packet.Write(attackDirection.Value);
            } else {
                data.Packet.Write(false);
            }

            data.Packet.Write((byte) attackType);

            data.Packet.Write(ignoreEvasion);

            data.Packet.Write(_hostCorpse != null);
            if (_hostCorpse != null) {
                var corpsePosition = _hostCorpse.transform.position;
                var corpseRigidbody = _hostCorpse.GetComponent<Rigidbody2D>();

                data.Packet.Write(corpsePosition.x);
                data.Packet.Write(corpsePosition.y);
                data.Packet.Write(_hostCorpse.transform.eulerAngles.z);
                data.Packet.Write(corpseRigidbody?.linearVelocity.x ?? 0f);
                data.Packet.Write(corpseRigidbody?.linearVelocity.y ?? 0f);
            }

            // A boss whose death leads to an interaction (Widow's bind) does not vanish: the host object or its corpse
            // stays and runs the sequence. The clients keep following it instead of ending their copy.
            var follow = FollowNone;
            var corpse = _hostCorpse;
            if (_isBoss) {
                Arena.ArenaSync.NoteBossDead(EntityId);
                if (self.gameObject.activeInHierarchy && (!EndsObjectOnDeath(self) || StaysAfterDeath(self))) {
                    follow = FollowObject;
                } else if (corpse != null && corpse.activeInHierarchy && HasInteraction(corpse)) {
                    follow = FollowCorpse;
                }

                TestEventLog.Log(
                    "boss_death_follow",
                    ("object", self.gameObject.name),
                    ("mode", follow == FollowCorpse ? "corpse" : follow == FollowObject ? "object" : "none"),
                    ("corpse", corpse != null ? corpse.name : null),
                    ("corpseInteraction", corpse != null && HasInteraction(corpse))
                );
            }

            data.Packet.Write(follow);
            // A special death that is real without the engine's death (the husks of The Unravelled, whose FSM keeps
            // them for later): no corpse here, so none on the copy either, whose Die is always the whole death
            data.Packet.Write(!_isBoss && self.hasSpecialDeath && !overrideSpecialDeath && corpse == null);
            data.Packet.Write(FlockVariant.Of(_healthManager.Host, _hostDeathEffects));
            if (follow == FollowCorpse) {
                _followHostCorpse = corpse;
                _followStart = Time.unscaledTime;
                _lastCorpseSignature = "";
            }

            _hostCorpse = null;

            // The death carries the corpse it emitted (or the client emits its own one): no standalone corpse for it
            _pendingCorpse = null;
            _lastDeathSentTime = Time.unscaledTime;

            _deathSent = true;
            SendData(data);
        }

        // Utility method to invoke the original method with all the original arguments
        void InvokeOrig() {
            orig(
                self, attackDirection, attackType, nailElements, gameObject, ignoreEvasion, corpseFlingMultiplier,
                overrideSpecialDeath, disallowDropFlying
            );
        }
    }

    /// <summary>
    /// Callback method for updates to check whether health or invincibility changes.
    /// </summary>
    /// <inheritdoc />
    public override void OnUpdate() {
        // The health manager of the client copy makes its own tag damage taker when it initialises, which can be after
        // the entity was created (the copy is inactive until the scene host is known)
        if (!_tagTakerFixed && Time.unscaledTime >= _nextTagTakerCheck) {
            _nextTagTakerCheck = Time.unscaledTime + 1f;
            if (_healthManager.Client != null && GameObject.Client != null) {
                _tagTakerFixed = EnemyDeathEffectsAccess.FixTagDamageTakers(GameObject.Client, _healthManager.Client);
            }
        }

        if (_remoteKillPending) {
            RetryRemoteKill();
        }

        if (!IsControlled && (_isBoss || HasDeathDecider())) {
            CheckUnhandledDeath();
        }

        MoveFollowedCorpse();

        if (!IsControlled) {
            FlushPendingCorpse();
        } else {
            if (!_nailImmunitySearched) {
                _nailImmunitySearched = true;
                _nailImmunity = NailImmunityRange.Create(GameObject.Host, _healthManager.Client);
            }

            _nailImmunity?.Update();
        }

        // Before the health manager check: a boss host object is destroyed by its death effects once the corpse is
        // emitted, so the health manager is gone while the host corpse is still moving and must keep being mirrored
        if (!IsControlled) {
            SendCorpseState();
        }

        var observedHealthManager = IsControlled ? _healthManager.Client : _healthManager.Host;
        if (observedHealthManager == null) {
            return;
        }

        var newHp = observedHealthManager.hp;
        if (newHp != _lastHp) {
            if (IsControlled && newHp > _lastHp) {
                if (_hasPendingControlledHealCorrection) {
                    if (Time.unscaledTime >= _pendingControlledHealCorrectionAt) {
                        _hasPendingControlledHealCorrection = false;
                        ApplyHp(_lastHp, triggerHostDeath: false);
                    }
                } else {
                    _hasPendingControlledHealCorrection = true;
                    _pendingControlledHealCorrectionAt = Time.unscaledTime + ControlledHealCorrectionDelaySeconds;
                }

                return;
            }

            _hasPendingControlledHealCorrection = false;

            // The scene host is told of a death only if this player caused it: anything else that hurts the copy
            // (a damager of an enemy, a script) hurts the original in the scene host's game, if it is real
            if (IsControlled && newHp <= 0 && _lastHp > 0 && !observedHealthManager.isDead &&
                !LocalHitForwarder.CausedByLocalHero(observedHealthManager, out var cause)) {
                observedHealthManager.hp = _lastHp;
                RefusedKillLog.Log(
                    ("object", observedHealthManager.gameObject.name), ("ssmpId", EntityId), ("hp", newHp),
                    ("restored", _lastHp), ("cause", cause)
                );
                return;
            }

            if (IsControlled && newHp <= 0 && _lastHp > 0) Room.FleaCredit.LocalKill(observedHealthManager.gameObject);

            var previousHp = _lastHp;
            _lastHp = newHp;
            NoteRaise(previousHp, newHp);

            // The scene host's refill was run on this copy too: it is no hit of this player
            if (IsControlled && IsRefill(previousHp, newHp)) {
                if (_healthManager.Host != null) _healthManager.Host.hp = newHp;
                TestEventLog.Log("entity_hp_refilled", ("ssmpId", EntityId), ("from", previousHp), ("to", newHp));
                return;
            }

            // Scene scripts poll the HP of the original (phases, second bosses), which never sees the local hits
            var original = _healthManager.Host;
            if (IsControlled && original != null && !original.isDead) {
                original.hp = newHp;
                OriginalHpLog.Log(("object", original.gameObject.name), ("ssmpId", EntityId), ("hp", newHp));
            }

            // What healed a boss: the scene host's HP has gone back up by itself after a takeover (Pinstress)
            if (!IsControlled && _isBoss && newHp > previousHp) {
                RaisedHpLog.Log(
                    ("object", observedHealthManager.gameObject.name), ("ssmpId", EntityId), ("from", previousHp),
                    ("to", newHp), ("states", string.Join(",", observedHealthManager.GetComponents<PlayMakerFSM>()
                        .Select(f => $"{f.FsmName}:{f.ActiveStateName}")))
                );
            }

            // Obtain a pooled network data instance to avoid new allocations
            var hpData = ObjectPool<EntityNetworkData>.Get();
            hpData.Type = EntityComponentType.Health;

            hpData.Packet.Write(previousHp);
            hpData.Packet.Write(newHp);
            hpData.Packet.Write(_currentHealthEpoch);

            SendData(hpData);
        }

        if (!IsControlled) {
            CheckHostRevive();
        }

        var newInvincible = _healthManager.Host.IsInvincible;
        var newInvincibleFromDir = _healthManager.Host.InvincibleFromDirection;

        // Only retrieve and populate invincibilityData from the pool if a value has actually changed,
        // preventing unnecessary allocations on 99.9% of frames.
        // The first values are always sent: the FSM of the scene host may have changed them before this component existed,
        // and the copies of the other players would keep the values of the scene file (e.g. block hits from all sides)
        if (!_invincibilitySent || newInvincible != _lastInvincible ||
            newInvincibleFromDir != _lastInvincibleFromDirection) {
            _invincibilitySent = true;
            _lastInvincible = newInvincible;
            _lastInvincibleFromDirection = newInvincibleFromDir;

            var invincibilityData = ObjectPool<EntityNetworkData>.Get();
            invincibilityData.Type = EntityComponentType.Invincibility;

            invincibilityData.Packet.Write(newInvincible);
            invincibilityData.Packet.Write((byte) newInvincibleFromDir);

            SendData(invincibilityData);
        }
    }

    private static readonly FieldInfo? DeathTypeField =
        typeof(EnemyDeathEffects).GetField("deathType", BindingFlags.NonPublic | BindingFlags.Instance);

    /// <summary>
    /// Whether the death effects of the object destroy or recycle it at the end of the death (destroying is deferred
    /// to the end of the frame, so the object still looks active right after Die).
    /// </summary>
    private static bool EndsObjectOnDeath(HealthManager healthManager) {
        // A death reset does not end the object: the FSM gets "CENTIPEDE DEATH" and decides (Widow's bind sequence)
        if (healthManager.deathReset) {
            return false;
        }

        var effects = healthManager.GetComponent<EnemyDeathEffects>();
        return effects != null && DeathTypeField != null && Convert.ToInt32(DeathTypeField.GetValue(effects)) != 2;
    }

    /// <summary>
    /// Makes the death effects of the client copy deactivate the object at the end of the death instead of destroying
    /// it (recycled objects are kept by the pool hook already), so the copy can come back when the host revives.
    /// </summary>
    private void KeepClientCopyOnDeath() {
        if (_clientDeathEffects == null || DeathTypeField == null) {
            return;
        }

        if (Convert.ToInt32(DeathTypeField.GetValue(_clientDeathEffects)) == 0) {
            DeathTypeField.SetValue(_clientDeathEffects, Enum.ToObject(DeathTypeField.FieldType, 2));
        }
    }

    /// <summary>
    /// Bosses whose object stays for their death sequence although their death effects destroy it by default (the
    /// FSM runs the bind sequence on the object itself).
    /// </summary>
    private static readonly string[] StayingBosses = ["Spinner Boss", DefeatedBossNpc];

    /// <summary>
    /// A staying boss that lives on as a character after the fight and stands there for everybody: the original of a
    /// client counts as dead, so that a takeover does not treat her as a boss that still fights.
    /// </summary>
    private const string DefeatedBossNpc = "Pinstress Boss";

    /// <summary>
    /// Whether the boss object is known to stay for its death sequence, see <see cref="StayingBosses"/>.
    /// </summary>
    private static bool StaysAfterDeath(HealthManager healthManager) =>
        Array.IndexOf(StayingBosses, healthManager.gameObject.name) >= 0;

    /// <summary>
    /// Whether the client copy of this object is never killed while the host object runs a death sequence.
    /// </summary>
    public static bool CopyOutlivesDeath(HealthManager copy) =>
        copy.deathReset || Array.IndexOf(StayingBosses, copy.gameObject.name.Replace("(Clone)", "")) >= 0;

    /// <summary>
    /// Whether a corpse contains something that acts on its own: an interaction (prompt) or a PlayMaker FSM.
    /// </summary>
    private static bool HasInteraction(GameObject corpse) =>
        corpse.GetComponentInChildren<InteractableBase>(true) != null ||
        corpse.GetComponentInChildren<PlayMakerFSM>(true) != null;

    /// <summary>
    /// Host: mirror the state of the followed corpse (position, facing, active children, animation clips) while it
    /// changes, at most every <see cref="CorpseStateInterval"/> seconds.
    /// </summary>
    private void SendCorpseState() {
        if (_followHostCorpse == null && _followStart == 0f) {
            return;
        }

        var now = Time.unscaledTime;
        if (now < _nextCorpseState) {
            return;
        }

        _nextCorpseState = now + CorpseStateInterval;

        var corpse = _followHostCorpse;
        var alive = corpse != null && corpse.activeInHierarchy && now - _followStart < CorpseFollowMaxSeconds;
        var position = alive ? corpse!.transform.position : Vector3.zero;
        var facing = alive && corpse!.transform.localScale.x < 0f;
        ushort mask = 0;
        var state = "";
        var clips = new System.Collections.Generic.List<string>();
        if (alive) {
            var tr = corpse!.transform;
            for (var i = 0; i < System.Math.Min(tr.childCount, 16); i++) {
                if (tr.GetChild(i).gameObject.activeSelf) mask |= (ushort) (1 << i);
            }

            var corpseFsm = corpse.GetComponent<PlayMakerFSM>();
            if (corpseFsm != null) state = corpseFsm.ActiveStateName ?? "";

            foreach (var animator in corpse.GetComponentsInChildren<tk2dSpriteAnimator>(true)) {
                if (clips.Count >= 4) break;
                clips.Add(animator.CurrentClip != null ? animator.CurrentClip.name : "");
            }
        }

        var signature = $"{alive}|{position.x:F2}|{position.y:F2}|{facing}|{mask}|{state}|{string.Join(",", clips)}";
        if (signature == _lastCorpseSignature) {
            return;
        }

        _lastCorpseSignature = signature;

        var data = ObjectPool<EntityNetworkData>.Get();
        data.Type = EntityComponentType.Death;
        data.Packet.Write(KindCorpseState);
        data.Packet.Write(alive);
        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(facing);
        data.Packet.Write(mask);
        data.Packet.Write(state);
        data.Packet.Write((byte) clips.Count);
        foreach (var clip in clips) {
            data.Packet.Write(clip);
        }

        SendData(data);
        _corpseStatesSent++;

        if (!alive) {
            TestEventLog.Log(
                "boss_corpse_follow_ended",
                ("object", GameObject.Host != null ? GameObject.Host.name : null),
                ("corpse", corpse != null ? corpse.name : null),
                ("reason", corpse == null ? "destroyed" : !corpse.activeInHierarchy ? "inactive" : "timeout"),
                ("statesSent", _corpseStatesSent),
                ("hostObjectGone", GameObject.Host == null)
            );
            _followHostCorpse = null;
            _followStart = 0f;
        }
    }

    /// <summary>
    /// Whether the host object of this entity took over the simulation while the scene was already running.
    /// </summary>
    public bool TookOverAsHost { private get; set; }

    /// <summary>
    /// Set with <see cref="TookOverAsHost"/> for bosses and arena enemies.
    /// </summary>
    public FallGuard? FallGuard { private get; set; }

    private static readonly FieldInfo? DeathEffectsPreInstantiatedField =
        typeof(EnemyDeathEffects).GetField("preInstantiated", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo? DeathEffectsManualPreInstantiateField =
        typeof(EnemyDeathEffects).GetField("manualPreInstantiate", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// Makes sure the corpse set of the given death effects exists before the death emits the corpse. Death effects
    /// with <c>manualPreInstantiate</c> only create their corpse when the FSM of the enemy runs the PreSpawnCorpse
    /// action in an init state. That never happens for a client copy (its FSMs are disabled, only supported actions
    /// are replayed) nor for a host object that took over mid-fight (its FSM is not restarted), and
    /// <c>EmitCorpse</c> then silently returns no corpse. <c>PreInstantiate</c> does nothing when the set exists.
    /// </summary>
    private static void EnsureCorpsePreInstantiated(EnemyDeathEffects? effects) {
        if (effects == null) {
            return;
        }

        try {
            effects.PreInstantiate();
        } catch (Exception e) {
            Logger.Error($"Exception while pre-instantiating the corpse of {effects.name}:\n{e}");
        }
    }

    /// <summary>
    /// Client, before the death of a boss that has to leave a corpse: log the state that decides whether the death
    /// effects emit one (the event after the death cannot tell which of these was set beforehand), and repair it. A
    /// client copy is a clone of the host object, so its corpse bookkeeping is its own: the corpse set can be missing or
    /// destroyed although <c>preInstantiated</c> is set, and <c>didFire</c> can already be set by an earlier emission.
    /// </summary>
    /// <returns>Whether a corpse was already emitted earlier (kept as the corpse of this death).</returns>
    private bool PrepareClientCorpse(EnemyDeathEffects effects) {
        var before = EnemyDeathEffectsAccess.Describe(effects);
        var early = _lastClientCorpse != null && EnemyDeathEffectsAccess.HasFired(effects);
        var rebuilt = EnemyDeathEffectsAccess.EnsureUsableSet(effects);
        // didFire set without a corpse to show for it: ReceiveDeathEvent would return at once
        var cleared = false;
        if (!early && EnemyDeathEffectsAccess.HasFired(effects)) {
            EnemyDeathEffectsAccess.ClearFired(effects);
            cleared = true;
        }

        TestEventLog.Log(
            "boss_death_client_before",
            [("object", GameObject.Client.name), ("earlyCorpse", early), ("setRebuilt", rebuilt), ("didFireCleared", cleared),
             ..before.Select(b => (b.Key, b.Value))]
        );
        if (early) {
            _clientCorpse = _lastClientCorpse;
        }

        return early;
    }

    /// <summary>
    /// Client, after the death of a boss that has to leave a corpse but whose death effects emitted none: emit it now
    /// (the corpse emission only, no second kill record), or take the corpse that an earlier emission produced.
    /// </summary>
    private void RecoverClientCorpse(
        EnemyDeathEffects effects, float? attackDirection, AttackTypes attackType
    ) {
        var source = "none";
        if (_lastClientCorpse != null) {
            _clientCorpse = _lastClientCorpse;
            source = "earlier";
        } else {
            var rebuilt = EnemyDeathEffectsAccess.EnsureUsableSet(effects);
            var corpse = EnemyDeathEffectsAccess.TryEmitCorpse(effects, attackDirection, attackType);
            // CorpseEmitted sets _clientCorpse when the emission worked
            if (corpse != null && _clientCorpse == null) {
                _clientCorpse = corpse;
                RestoreCorpsePhysics(corpse);
            }

            source = _clientCorpse != null ? (rebuilt ? "rebuilt_set" : "emitted") : "failed";
        }

        TestEventLog.Log(
            "boss_death_client_corpse_recovered",
            [("object", GameObject.Client.name), ("source", source), ("corpse", _clientCorpse != null ? _clientCorpse.name : null),
             ..EnemyDeathEffectsAccess.Describe(effects).Select(b => (b.Key, b.Value))]
        );
    }

    /// <summary>
    /// Test event <c>client_corpse_probe</c>: 0.3 s and 1.5 s after the client emitted the corpse of a death whose host
    /// emitted one, the physics state of the client corpse (a client corpse that falls through the floor ends up far
    /// from the entity and is not found by a corpse count near it).
    /// </summary>
    private static System.Collections.IEnumerator ProbeClientCorpse(GameObject? corpse, string owner, float hostY) {
        foreach (var delay in new[] { 0.3f, 1.2f }) {
            yield return new WaitForSeconds(delay);
            if (corpse == null) {
                TestEventLog.Log("client_corpse_probe", ("object", owner), ("corpse", null), ("destroyed", true));
                yield break;
            }

            var body = corpse.GetComponent<Rigidbody2D>();
            var colliders = corpse.GetComponentsInChildren<Collider2D>(true)
                                  .Select(c => $"{c.name}:{(c.enabled ? "on" : "off")}{(c.isTrigger ? ":trigger" : "")}:L{c.gameObject.layer}")
                                  .ToArray();
            TestEventLog.Log(
                "client_corpse_probe",
                ("object", owner),
                ("corpse", corpse.name),
                ("active", corpse.activeInHierarchy),
                ("y", System.Math.Round(corpse.transform.position.y, 1)),
                ("hostY", System.Math.Round(hostY, 1)),
                ("bodyType", body != null ? body.bodyType.ToString() : null),
                ("simulated", body != null ? body.simulated : null),
                ("gravityScale", body != null ? body.gravityScale : null),
                ("vy", body != null ? System.Math.Round(body.linearVelocity.y, 1) : null),
                ("colliders", string.Join(" ", colliders)),
                ("components", string.Join(",", corpse.GetComponents<MonoBehaviour>().Select(c => c != null ? c.GetType().Name : "null")))
            );
        }
    }

    private static readonly FieldInfo? DeathEffectsDidFireField =
        typeof(EnemyDeathEffects).GetField("didFire", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// Test event <c>boss_death_client_result</c>: what the client copy did when the host's boss death arrived. A host
    /// that follows a corpse (<c>boss_death_follow mode=corpse</c>) but a client that never logs
    /// <c>boss_death_follow_applied</c> is explained by <c>corpse</c> being null here (the client death effects emitted
    /// no corpse: <c>didFire</c> already set, <c>doNotSpawnCorpse</c>, or no spare corpse) or by this event missing
    /// altogether (the Death packet never arrived or the client entity was not controlled).
    /// </summary>
    private void LogClientBossDeath(HealthManager client, byte follow, bool clientDeadBefore) {
        var effects = _clientDeathEffects;
        TestEventLog.Log(
            "boss_death_client_result",
            ("object", client.gameObject.name),
            ("follow", follow == FollowCorpse ? "corpse" : "none"),
            ("deadBefore", clientDeadBefore),
            ("isDead", client.isDead),
            ("hasSpecialDeath", client.hasSpecialDeath),
            ("active", client.gameObject.activeInHierarchy),
            ("hasDeathEffects", effects != null),
            ("didFire", effects != null ? DeathEffectsDidFireField?.GetValue(effects) : null),
            ("doNotSpawnCorpse", effects != null ? effects.doNotSpawnCorpse : null),
            ("preInstantiated", effects != null ? DeathEffectsPreInstantiatedField?.GetValue(effects) : null),
            ("manualPreInstantiate", effects != null ? DeathEffectsManualPreInstantiateField?.GetValue(effects) : null),
            ("corpse", _clientCorpse != null ? _clientCorpse.name : null)
        );
    }

    /// <summary>
    /// Client: the corpse follows the host corpse. Its interactions, and FSMs that do more than stage the death, must
    /// not run (only the scene host may interact with the dying boss).
    /// </summary>
    private void FreezeClientCorpse(GameObject corpse) {
        var fsms = 0;
        var fsmsRunning = 0;
        string? unsafeAction = null;
        var interactions = 0;
        _followBodies.Clear();
        _followDisabled.Clear();
        _followTarget = null;
        // Everybody takes their own item from their own copy of the body, unless it is a shared reward
        var ownPickups = corpse.GetComponentsInChildren<CollectableItemPickup>(true).Where(BossRewardTable.IsOwnPickup).ToList();
        bool IsOwn(UnityEngine.Component part) => ownPickups.Any(pickup => part.transform.IsChildOf(pickup.transform));

        foreach (var interactable in corpse.GetComponentsInChildren<InteractableBase>(true)) {
            if (IsOwn(interactable)) continue;
            if (interactable.enabled) _followDisabled.Add(interactable);
            interactable.enabled = false;
            interactions++;
        }

        // A corpse with something to interact with or pick up stays completely frozen
        var interactive = interactions > 0 ||
                          corpse.GetComponentsInChildren<CollectableItemPickup>(true).Any(p => !ownPickups.Contains(p));
        _followStripped.Clear();
        var holders = 0;
        foreach (var fsm in corpse.GetComponentsInChildren<PlayMakerFSM>(true)) {
            // What holds this player's own item is this player's too and runs in full (Blue Angel's bubble floats it
            // down into reach)
            if (fsm.gameObject != corpse && ownPickups.Any(p => p.transform.IsChildOf(fsm.transform))) {
                holders++;
                continue;
            }

            unsafeAction ??= CorpseFsmCheck.FindUnsafeAction(fsm);
            if (!interactive) {
                // It runs without what only the scene host may do
                _followStripped.AddRange(CorpseFsmCheck.DisableUnsafeActions(fsm));
                fsmsRunning++;
                continue;
            }

            if (fsm.enabled) _followDisabled.Add(fsm);
            fsm.enabled = false;
            fsms++;
        }

        _followRunsItself = fsmsRunning > 0 && fsms == 0;
        _hostCorpseStates.Clear();
        _clientCorpseState = "";
        _followEffects.Clear();
        _followEndAt = 0f;

        // The corpse is driven by the host's position: its own physics (and the velocity it was thrown with) would only
        // move it away from where the host has it once the host corpse stops sending changes
        var bodies = 0;
        foreach (var body in corpse.GetComponentsInChildren<Rigidbody2D>(true)) {
            // A corpse that runs its own death flings its chunks
            if (_followRunsItself && body.gameObject != corpse) continue;
            _followBodies.Add((body, body.bodyType));
            body.linearVelocity = Vector2.zero;
            body.angularVelocity = 0f;
            body.bodyType = RigidbodyType2D.Kinematic;
            bodies++;
        }

        // Pickups on the corpse (Watcher's Giant Gull Remains) can also work by a trigger instead of an interaction: the
        // item reaches every player through the shared boss rewards (boss-rewards.json), so the copy must not give it
        // a second time
        var pickups = 0;
        foreach (var pickup in corpse.GetComponentsInChildren<CollectableItemPickup>(true)) {
            if (ownPickups.Contains(pickup)) continue;
            if (pickup.enabled) _followDisabled.Add(pickup);
            pickup.enabled = false;
            pickups++;
        }

        _followClientCorpse = corpse;
        _corpseStatesApplied = 0;
        BossDeathTracker.NoteDying(corpse.transform);
        TestEventLog.Log(
            "boss_death_follow_applied",
            ("object", GameObject.Client.name), ("mode", "corpse"), ("corpse", corpse.name),
            ("fsmsDisabled", fsms), ("fsmsRunning", fsmsRunning), ("unsafeAction", unsafeAction),
            ("actionsDisabled", _followStripped.Count),
            ("interactionsDisabled", interactions), ("pickupsDisabled", pickups), ("ownPickups", ownPickups.Count),
            ("ownHolders", holders), ("bodiesFrozen", bodies)
        );
    }

    /// <summary>
    /// The scene host left and this player is the scene host now: the followed corpse gets its own physics, FSMs,
    /// interactions and pickups back, at the position it has.
    /// </summary>
    private void ThawFollowedCorpse() {
        var corpse = _followClientCorpse;
        _followClientCorpse = null;
        _followTarget = null;
        if (corpse == null) {
            _followBodies.Clear();
            _followDisabled.Clear();
            return;
        }

        foreach (var (body, type) in _followBodies) {
            if (body != null) body.bodyType = type;
        }

        foreach (var behaviour in _followDisabled) {
            if (behaviour != null) behaviour.enabled = true;
        }

        // The rest of the death is this player's to run in full now
        foreach (var action in _followStripped) {
            action.Enabled = true;
        }

        _followStripped.Clear();

        // The client copy of a boss is destroyed by its death effects: its name is not readable any more (this threw
        // a NullReferenceException that aborted the rest of InitializeHost)
        TestEventLog.Log(
            "boss_corpse_thawed",
            ("object", GameObject.Client != null ? GameObject.Client.name : null), ("corpse", corpse.name),
            ("bodies", _followBodies.Count), ("components", _followDisabled.Count),
            ("statesApplied", _corpseStatesApplied)
        );
        _followBodies.Clear();
        _followDisabled.Clear();
    }

    /// <summary>
    /// Client: a corpse that runs its own death but waits in a state for something that does not happen here goes on
    /// when the host's has gone on. State by state, because the room hears from them (gates, rewards).
    /// </summary>
    private void UnstickFollowedCorpse(GameObject corpse) {
        if (!_followRunsItself || _hostCorpseStates.Count == 0) return;

        var fsm = corpse.GetComponent<PlayMakerFSM>();
        if (fsm == null || !fsm.isActiveAndEnabled || string.IsNullOrEmpty(fsm.ActiveStateName)) return;

        var now = Time.unscaledTime;
        var state = fsm.ActiveStateName;
        var target = _hostCorpseStates[^1];
        // Counted from when the host's went on: a state may last long on both
        if (state != _clientCorpseState || state == target) {
            _clientCorpseState = state;
            _behindSince = now;
            return;
        }

        // This body is moved by the host's, so it never lands by itself: no need to wait for that
        var waited = now - _behindSince;
        var lands = waited >= 0.2f && CorpseFsmCheck.FindStepTowards(fsm, state, target) == "LAND";
        if (waited < CorpseStuckSeconds && !lands) return;

        _behindSince = now;
        // Not when it is the host's that is behind
        if (!_hostCorpseStates.Contains(state) && CorpseFsmCheck.FindStepTowards(fsm, target, state) != null) return;

        var step = CorpseFsmCheck.FindStepTowards(fsm, state, target);
        TestEventLog.Log(
            "boss_corpse_unstuck", ("corpse", corpse.name), ("state", state), ("hostState", target), ("step", step)
        );
        if (step != null) fsm.SendEvent(step);
    }

    /// <summary>
    /// Client: move the followed corpse towards the last position of the host corpse (the host sends at most 10 per
    /// second).
    /// </summary>
    private void MoveFollowedCorpse() {
        var corpse = _followClientCorpse;
        if (corpse == null) {
            return;
        }

        if (_followEndAt > 0f && Time.unscaledTime >= _followEndAt) {
            _followEffects.Clear();
            corpse.SetActive(false);
            _followClientCorpse = null;
            _followTarget = null;
            return;
        }

        UnstickFollowedCorpse(corpse);
        _followEffects.Tick();

        // The corpse scripts of the game (ActiveCorpse, CorpseRegular, ...) make the body dynamic again, e.g. for a
        // bounce or after a stun
        foreach (var (body, _) in _followBodies) {
            if (body != null && body.bodyType != RigidbodyType2D.Kinematic) {
                body.bodyType = RigidbodyType2D.Kinematic;
            }

            if (body != null && body.linearVelocity != Vector2.zero) {
                body.linearVelocity = Vector2.zero;
            }
        }

        if (_followTarget == null) {
            return;
        }

        var tr = corpse.transform;
        var target = _followTarget.Value;
        var offset = target - tr.position;
        offset.z = 0f;
        tr.position = offset.sqrMagnitude > 64f || offset.sqrMagnitude < 0.0001f
            ? new Vector3(target.x, target.y, tr.position.z)
            : tr.position + offset * (1f - Mathf.Exp(-20f * Time.unscaledDeltaTime));
    }

    /// <summary>
    /// Client: apply a corpse state of the host.
    /// </summary>
    private void ApplyCorpseState(EntityNetworkData data) {
        var alive = data.Packet.ReadBool();
        var x = data.Packet.ReadFloat();
        var y = data.Packet.ReadFloat();
        var facing = data.Packet.ReadBool();
        var mask = data.Packet.ReadUShort();
        var hostState = data.Packet.ReadString();
        var clipCount = data.Packet.ReadByte();
        var clips = new string[clipCount];
        for (var i = 0; i < clipCount; i++) {
            clips[i] = data.Packet.ReadString();
        }

        var corpse = _followClientCorpse;
        if (corpse == null) {
            return;
        }

        if (!alive) {
            if (_followRunsItself) {
                // Its last states, e.g. the event that opens the gates, may still be to come
                _followEndAt = Time.unscaledTime + CorpseStuckSeconds;
                return;
            }

            corpse.SetActive(false);
            _followClientCorpse = null;
            _followTarget = null;
            return;
        }

        var newState = hostState != "" && (_hostCorpseStates.Count == 0 || _hostCorpseStates[^1] != hostState);
        if (newState) {
            _hostCorpseStates.Add(hostState);
        }

        var tr = corpse.transform;
        if (_followTarget == null) {
            tr.position = new Vector3(x, y, tr.position.z);
        }

        if (++_corpseStatesApplied == 1 || _corpseStatesApplied % 20 == 0) {
            TestEventLog.Log(
                "boss_corpse_state_applied",
                ("corpse", corpse.name), ("count", _corpseStatesApplied),
                ("x", System.Math.Round(x, 1)), ("y", System.Math.Round(y, 1))
            );
        }

        _followTarget = new Vector3(x, y, tr.position.z);
        var scale = tr.localScale;
        var wantNegative = facing;
        if ((scale.x < 0f) != wantNegative) {
            tr.localScale = new Vector3(-scale.x, scale.y, scale.z);
        }

        // A frozen corpse makes no blast or smoke of its own. Not once something else switched its FSM on again (the
        // ending of a heart boss)
        if (newState && corpse.GetComponent<PlayMakerFSM>() is { enabled: false } frozen &&
            _followDisabled.Contains(frozen)) {
            _followEffects.Advance(frozen, hostState);
        }

        // A corpse that runs its own death switches its children itself
        for (var i = 0; !_followRunsItself && i < System.Math.Min(tr.childCount, 16); i++) {
            tr.GetChild(i).gameObject.SetActive((mask & (1 << i)) != 0);
        }

        var animators = corpse.GetComponentsInChildren<tk2dSpriteAnimator>(true);
        for (var i = 0; i < System.Math.Min(animators.Length, clips.Length); i++) {
            if (string.IsNullOrEmpty(clips[i]) || animators[i].CurrentClip?.name == clips[i]) continue;
            var clip = animators[i].GetClipByName(clips[i]);
            if (clip != null) animators[i].Play(clip);
        }
    }

    /// <summary>
    /// Detects that the host object came back alive after its death was synced (the FSM of Slubberlug, Wraith,
    /// Pond Skipper or a wisp refills the health: isDead false, hp above zero, object active again) and tells the
    /// clients. Runs after the HP check of the same frame, so the HP delta packet precedes the absolute HP here.
    /// A special death in progress is not a revive: no Death packet was sent for it yet.
    /// </summary>
    private void CheckHostRevive() {
        if (!_deathSent) {
            return;
        }

        var host = _healthManager.Host;
        if (host == null || host.isDead || host.hp <= 0 || !host.gameObject.activeInHierarchy) {
            return;
        }

        _deathSent = false;
        _hostDieCount = 0;

        var data = ObjectPool<EntityNetworkData>.Get();
        data.Type = EntityComponentType.Death;
        data.Packet.Write(KindRevive);
        data.Packet.Write(host.hp);
        SendData(data);

        RevivedLog.Log(("object", host.gameObject.name), ("ssmpId", EntityId), ("hp", host.hp));
    }

    /// <summary>
    /// Restores the client copy after the host revived its entity.
    /// </summary>
    private void ApplyRevive(int hp) {
        _lastHp = hp;
        _hasPendingControlledHealCorrection = false;

        var host = _healthManager.Host;
        if (host != null) {
            host.hp = hp;
            host.isDead = false;
        }

        var client = _healthManager.Client;
        if (client == null) {
            return;
        }

        client.hp = hp;
        client.isDead = false;
        _allowDeath = false;

        // The death deactivated the client copy; the host object is active, so is the copy
        var clientObject = GameObject.Client;
        if (clientObject != null) {
            Entity.ActivateObject(clientObject, true);
        }

        ReviveAppliedLog.Log(
            ("object", client.gameObject.name),
            ("ssmpId", EntityId),
            ("hp", hp),
            ("active", client.gameObject.activeInHierarchy)
        );
    }

    /// <inheritdoc />
    public override void InitializeHost(uint sceneHostEpoch) {
        // The others may have older values than the ones this player sent when it was scene host before
        _invincibilitySent = false;
        _deathSent = false;
        ThawFollowedCorpse();
        BossDeathTracker.EndBlocking();
        ResetHealthOrderingForEpoch(sceneHostEpoch);

        // The client objects (here and on the other clients) still have the HP they were created with. If the host
        // object's HP changed before we became host (e.g. the black thread multiplier in its Start), no update was
        // sent for it, so send the difference now. After a host transfer both objects already have the synced HP.
        var clientHp = _healthManager.Client != null ? _healthManager.Client.hp : (int?) null;
        var currentHp = GetCurrentHp();
        ApplyHp(currentHp, triggerHostDeath: false);

        if (clientHp.HasValue && clientHp.Value != currentHp && currentHp > 0) {
            var hpData = ObjectPool<EntityNetworkData>.Get();
            hpData.Type = EntityComponentType.Health;
            hpData.Packet.Write(clientHp.Value);
            hpData.Packet.Write(currentHp);
            hpData.Packet.Write(_currentHealthEpoch);
            SendData(hpData);

            Logger.Debug($"Sent initial host HP {currentHp} (client object had {clientHp.Value}) for {GameObject.Host.name}");
        }
    }

    /// <summary>
    /// This player was the scene host and is a client now: the copy gets whether it can be hit from the original.
    /// </summary>
    public void ApplyToClientCopy() {
        var host = _healthManager.Host;
        var client = _healthManager.Client;
        if (host != null && client != null && host.hp > 0 && !host.isDead && client.hp != host.hp) {
            TestEventLog.Log(
                "entity_copy_state_taken", ("ssmpId", EntityId), ("what", "hp"), ("was", client.hp), ("now", host.hp)
            );
            client.hp = host.hp;
            _lastHp = host.hp;
        }

        if (host == null || client == null || client.IsInvincible == host.IsInvincible &&
            client.InvincibleFromDirection == host.InvincibleFromDirection) {
            return;
        }

        TestEventLog.Log(
            "entity_copy_state_taken", ("ssmpId", EntityId), ("what", "invincible"),
            ("was", $"{client.IsInvincible}/{client.InvincibleFromDirection}"),
            ("now", $"{host.IsInvincible}/{host.InvincibleFromDirection}")
        );
        client.IsInvincible = host.IsInvincible;
        client.InvincibleFromDirection = host.InvincibleFromDirection;
    }

    /// <inheritdoc />
    public override void InitializeClient(uint sceneHostEpoch) {
        _deathSent = false;
        ResetHealthOrderingForEpoch(sceneHostEpoch);

        // The HP of both objects now comes from the scene host. The host object has not started on this client, so
        // if we become scene host later, its start must not apply the black thread multiplier to the synced HP again
        BlackThreadHpGuard.Protect(_healthManager.Host, once: true);
        BlackThreadHpGuard.Protect(_healthManager.Client, once: false);

        var currentHp = GetCurrentHp();
        ApplyHp(currentHp, triggerHostDeath: false);
    }

    /// <summary>
    /// Resets health epoch tracking for a new scene-host epoch.
    /// </summary>
    /// <param name="sceneHostEpoch">The new scene-host epoch assigned by the server.</param>
    private void ResetHealthOrderingForEpoch(uint sceneHostEpoch) {
        _currentHealthEpoch = sceneHostEpoch;
        _lastReceivedHealthEpoch = sceneHostEpoch;
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        Logger.Debug("Received health manager update");

        if (!IsControlled && data.Type != EntityComponentType.Health) {
            Logger.Debug("  Entity was not controlled");
            return;
        }

        switch (data.Type) {
            case EntityComponentType.Death: {
                var kind = data.Packet.ReadByte();
                if (kind == KindRevive) {
                    ApplyRevive(data.Packet.ReadInt());
                    break;
                }

                if (kind == KindCorpseState) {
                    ApplyCorpseState(data);
                    break;
                }

                if (kind == KindCorpseEmit) {
                    ApplyStandaloneCorpse(data);
                    break;
                }

                var attackDirection = new float?();
                if (data.Packet.ReadBool()) {
                    attackDirection = data.Packet.ReadFloat();
                }

                var attackType = (AttackTypes) data.Packet.ReadByte();
                var ignoreEvasion = data.Packet.ReadBool();

                var hasCorpseSnapshot = data.Packet.ReadBool();
                var corpsePosition = Vector2.zero;
                var corpseRotation = 0f;
                var corpseVelocity = Vector2.zero;

                if (hasCorpseSnapshot) {
                    corpsePosition = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());
                    corpseRotation = data.Packet.ReadFloat();
                    corpseVelocity = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());
                }

                var follow = data.Packet.ReadByte();
                if (_isBoss) {
                    // Should this player become the scene host, the gates are theirs to report
                    Arena.ArenaSync.NoteBossDead(EntityId);
                }

                var noCorpse = data.Packet.ReadBool();
                var variant = data.Packet.ReadByte();

                if (follow == FollowObject) {
                    // The host object stays active (bind sequence): keep the client copy alive and visible, the entity
                    // sync mirrors it until the host object ends. No interaction of its own on this client.
                    BossDeathTracker.NoteDying(GameObject.Client.transform);
                    // The sender runs the sequence, everybody else waits for it
                    Reward.BindSequence.NoteDeath(GameObject.Client.name, data.SenderId);
                    // The copy never dies here, so its item drop would never fire
                    ClientItemDrops.Drop(_healthManager.Client, _healthManager.Host, EntityId);
                    if (GameObject.Host != null && GameObject.Host.name == DefeatedBossNpc) {
                        MarkOriginalDead();
                    }

                    TestEventLog.Log(
                        "boss_death_follow_applied",
                        ("object", GameObject.Client.name), ("mode", "object")
                    );
                    break;
                }

                // Set a boolean to indicate that the client health manager is allowed to execute the Die method
                _allowDeath = true;
                _clientCorpse = null;
                // Revivers (Stilkin, Driftlin, Slubberlug, ...) come back on the host, so their copy must survive the
                // death: it is deactivated instead of destroyed, ApplyRevive reactivates it
                if (!_isBoss) {
                    KeepClientCopyOnDeath();
                }

                // The host copy is dead for real. A special death client copy must skip its own ZERO HP path (its
                // FSMs are disabled, so Die would only return), so the death runs directly
                var client = _healthManager.Client;
                var clientDeadBefore = client.isDead;
                // A boss whose host emitted a corpse (or a corpse that stays) must leave one on this client too
                var expectCorpse = _isBoss && _clientDeathEffects != null && (follow == FollowCorpse || hasCorpseSnapshot);
                EnsureCorpsePreInstantiated(_clientDeathEffects);
                FlockVariant.Take(client, _clientDeathEffects, variant, EntityId);
                ClientItemDrops.Prepare(client, _healthManager.Host);
                // The corpse object of the copy's set can be gone although the set exists (the entity registry matches
                // by name part, so Entity's DestroyManagedChildren destroyed a corpse child such as "Corpse Tar Slug
                // Expl(Clone)" as a "registered child entity"): rebuild it for every enemy, not only bosses
                if (!expectCorpse && hasCorpseSnapshot && _clientDeathEffects != null) {
                    var rebuilt = EnemyDeathEffectsAccess.EnsureUsableSet(_clientDeathEffects);
                    if (rebuilt) {
                        TestEventLog.Log(
                            "client_corpse_set_rebuilt",
                            ("object", GameObject.Client.name),
                            ("hostCorpse", true)
                        );
                    }
                }

                if (expectCorpse) {
                    PrepareClientCorpse(_clientDeathEffects!);
                }

                var noCorpseEffects = noCorpse ? _clientDeathEffects : null;
                var noCorpseBefore = noCorpseEffects != null && noCorpseEffects.doNotSpawnCorpse;
                if (noCorpseEffects != null) {
                    noCorpseEffects.doNotSpawnCorpse = true;
                    TestEventLog.Log("client_corpse_left_out", ("object", client.gameObject.name), ("ssmpId", EntityId));
                }

                try {
                    client.Die(
                        attackDirection, attackType, NailElements.None, null, ignoreEvasion, 1f,
                        overrideSpecialDeath: client.hasSpecialDeath
                    );
                } catch (Exception e) {
                    Logger.Error($"Exception in client Die of entity {client.gameObject.name}:\n{e}");
                    throw;
                } finally {
                    if (noCorpseEffects != null) noCorpseEffects.doNotSpawnCorpse = noCorpseBefore;
                }

                if (expectCorpse && _clientCorpse == null) {
                    RecoverClientCorpse(_clientDeathEffects!, attackDirection, attackType);
                }

                if (_isBoss) {
                    MarkOriginalDead();
                    LogClientBossDeath(client, follow, clientDeadBefore);
                }

                if (hasCorpseSnapshot && _clientCorpse != null) {
                    ApplyCorpseSnapshot(_clientCorpse, corpsePosition, corpseRotation, corpseVelocity);
                }

                if (follow == FollowCorpse && _clientCorpse != null) {
                    FreezeClientCorpse(_clientCorpse);
                }

                if (hasCorpseSnapshot) {
                    var probed = _clientCorpse;
                    var probeObject = client.gameObject.name;
                    var probeHostY = corpsePosition.y;
                    MonoBehaviourUtil.Instance.StartCoroutine(ProbeClientCorpse(probed, probeObject, probeHostY));
                }

                // Only an emission between two death calls counts as "earlier" for the next one (revivers)
                _lastClientCorpse = null;
                break;
            }
            case EntityComponentType.Health:
                UpdateHealth(data, alreadyInSceneUpdate);
                break;
            case EntityComponentType.Hit:
                // Something that happened: an entrant gets nothing of the past
                if (!alreadyInSceneUpdate) {
                    ApplyRemoteHit(data.Packet.ReadInt(), data.SenderId);
                }

                break;
            case EntityComponentType.Invincibility: {
                var newInvincible = data.Packet.ReadBool();
                var newInvincibleFromDir = data.Packet.ReadByte();

                if (_healthManager.Host != null) {
                    _healthManager.Host.IsInvincible = newInvincible;
                    _healthManager.Host.InvincibleFromDirection = newInvincibleFromDir;
                }

                if (_healthManager.Client == null) {
                    return;
                }

                _healthManager.Client.IsInvincible = newInvincible;
                _healthManager.Client.InvincibleFromDirection = newInvincibleFromDir;
                break;
            }
        }
    }

    /// <summary>
    /// Client: the boss died, so scene scripts that poll the original must see it dead. Only the state: no death
    /// effects, drops, journal or PlayerData run for it, and it can not die again if this player takes over.
    /// </summary>
    private void MarkOriginalDead() {
        var original = _healthManager.Host;
        if (original == null || original.isDead) {
            return;
        }

        original.hp = System.Math.Min(original.hp, 0);
        original.isDead = true;
        TestEventLog.Log(
            "boss_original_marked_dead",
            ("object", original.gameObject.name), ("ssmpId", EntityId), ("hp", original.hp)
        );
    }

    /// <summary>
    /// Applies a health update from the network.
    /// Scene snapshots are applied as absolute HP,
    /// while live updates are merged as HP deltas
    /// so delayed packets do not overwrite local damage or healing.
    /// </summary>
    private void UpdateHealth(EntityNetworkData data, bool alreadyInSceneUpdate) {
        _hasPendingControlledHealCorrection = false;

        var previousHp = data.Packet.ReadInt();
        var newHp = data.Packet.ReadInt();
        var healthEpoch = data.Packet.ReadUInt();
        NoteRaise(previousHp, newHp);

        if (alreadyInSceneUpdate) {
            // The snapshot's epoch is the one the last HP update of this entity was stamped with, which can be many
            // scene host transfers old. The current epoch was already assigned by the scene entry packet (via
            // InitializeHost/InitializeClient), so the snapshot may only raise it, never lower it. Resetting to the
            // stale value made every later client hit carry an old epoch.
            if (healthEpoch > _lastReceivedHealthEpoch) {
                ResetHealthOrderingForEpoch(healthEpoch);
            }

            ApplyHp(newHp, triggerHostDeath: false);
        } else {
            // Cache once; avoids re-evaluating the IsControlled check twice below on every packet
            var isControlled = IsControlled;

            var staleEpoch = healthEpoch < _lastReceivedHealthEpoch;
            if (staleEpoch) {
                // A scene client that has not learned the newest scene host epoch yet (it entered or reloaded the
                // scene while the host role changed hands) still sends real hits. The scene host must not drop
                // those: the damage is only a delta and silently losing it left the entity untouched on the host while
                // the client copy died. Everything else that is stale (heals, absolute values, anything a client
                // receives) is dropped like before.
                if (isControlled || previousHp <= newHp) {
                    if (!isControlled) {
                        LogRemoteHealth(previousHp, newHp, healthEpoch, "dropped_stale_epoch", GetCurrentHp());
                    }

                    return;
                }
            }

            if (healthEpoch > _lastReceivedHealthEpoch) {
                _lastReceivedHealthEpoch = healthEpoch;
                if (isControlled) {
                    _currentHealthEpoch = healthEpoch;
                }
            }

            var currentHp = isControlled ? _lastHp : GetCurrentHp();
            if (!isControlled) {
                SendUnsentRaise(currentHp);
            }

            var damage = System.Math.Max(previousHp - newHp, 0);
            var healing = System.Math.Max(newHp - previousHp, 0);

            var targetHp = currentHp;
            if (IsRefill(previousHp, newHp)) {
                if (!isControlled) {
                    LogRemoteHealth(previousHp, newHp, healthEpoch, "dropped_refill", currentHp);
                    return;
                }

                // Often already done here by the refill itself
                damage = 0;
                targetHp = System.Math.Min(currentHp, newHp);
            }

            if (damage > 0) {
                targetHp -= damage;
            }

            if (healing > 0) {
                targetHp += healing;
                // Never above the scene host's own value: an entrant can have it from the scene snapshot already, and
                // adding the raise of the health scaling again gave Lace 626 HP instead of 438
                if (isControlled) {
                    targetHp = System.Math.Min(targetHp, newHp);
                }
            }

            var deliverHit = !isControlled && damage > 0 && _healthManager.Host != null;
            if (deliverHit) {
                DeliverRemoteHitEvents(_healthManager.Host!, afterDeath: false);
            }

            ApplyHp(targetHp, triggerHostDeath: true);

            if (deliverHit) {
                DeliverRemoteHitEvents(_healthManager.Host!, afterDeath: true);
            }

            if (!isControlled && damage > 0) {
                GamePatcher.NoteRemoteEnemyHit(GameObject.Host, data.SenderId);
                if (targetHp <= 0) Room.FleaCredit.RemoteKill(GameObject.Host);
            }

            if (!isControlled) {
                LogRemoteHealth(previousHp, newHp, healthEpoch, staleEpoch ? "applied_stale_epoch" : "applied", targetHp);
            }
        }
    }

    /// <summary>
    /// Scene host: a heal since the last <see cref="OnUpdate"/> is sent before another player's update is applied on top
    /// of it. <see cref="ApplyHp"/> takes the result as already known, so the others would never get the heal.
    /// </summary>
    private void SendUnsentRaise(int currentHp) {
        if (currentHp <= _lastHp || IsRefill(_lastHp, currentHp)) return;

        var data = ObjectPool<EntityNetworkData>.Get();
        data.Type = EntityComponentType.Health;
        data.Packet.Write(_lastHp);
        data.Packet.Write(currentHp);
        data.Packet.Write(_currentHealthEpoch);
        SendData(data);

        TestEventLog.Log("entity_heal_flushed", ("ssmpId", EntityId), ("from", _lastHp), ("to", currentHp));
        NoteRaise(_lastHp, currentHp);
        _lastHp = currentHp;
    }

    /// <summary>
    /// A hit of this player that left the HP of the copy as it was (see <see cref="LocalHitForwarder"/>).
    /// </summary>
    private void OnUnseenLocalHit(int passedOn) {
        if (!IsControlled) {
            return;
        }

        var data = new EntityNetworkData { Type = EntityComponentType.Hit };
        data.Packet.Write(passedOn);
        SendData(data);

        ForwardedHitLog.Log(("ssmpId", EntityId), ("object", _healthManager.Client!.name), ("passedOn", passedOn));
    }

    /// <summary>Scene host: does what the game's own hit does besides the HP change, for another player's hit.</summary>
    private void ApplyRemoteHit(int passedOn, ushort sender) {
        var host = _healthManager.Host;
        if (IsControlled || host == null || host.isDead || !host.gameObject.activeInHierarchy) {
            return;
        }

        DeliverRemoteHitEvents(host, afterDeath: false);
        var target = LocalHitForwarder.TargetOf(host);
        if (target != null && passedOn > 0) {
            target.hp = System.Math.Max(target.hp - passedOn, -1000);
        }

        if (host.hp <= 0 && host.hasSpecialDeath) {
            host.Die(null, AttackTypes.Generic, true);
            DeliverRemoteHitEvents(host, afterDeath: true);
        }

        GamePatcher.NoteRemoteEnemyHit(GameObject.Host, sender);
        AppliedHitLog.Log(
            ("ssmpId", EntityId), ("object", host.gameObject.name), ("passedOn", passedOn), ("hp", host.hp),
            ("targetHp", target != null ? target.hp : null)
        );
    }

    private static readonly RateLimitedEventLog ForwardedHitLog = new("entity_hit_forwarded", 5);
    private static readonly RateLimitedEventLog AppliedHitLog = new("entity_hit_applied", 5);

    /// <summary>
    /// Beaten enemies that stay are given 9999 HP, and their next fight starts by going back to the normal value. No
    /// hit takes that much and leaves the enemy alive.
    /// </summary>
    private static bool IsRefill(int previousHp, int newHp) => newHp > 0 && previousHp - newHp > RefillDrop;

    private const int RefillDrop = 5000;

    private void NoteRaise(int previousHp, int newHp) {
        if (previousHp > 0 && newHp - previousHp > RefillDrop) HpBeforeRaise = previousHp;
    }

    /// <summary>
    /// Scene host: reproduces the FSM events the game sends from <c>HealthManager.TakeDamage</c> for a hit of a remote
    /// player. The remote hit only changes the HP, so the FSMs of the host object never see the hit and e.g. a
    /// special death FSM that waits in a "Death Hit" state for <c>TOOK DAMAGE</c> stays there forever.
    /// </summary>
    /// <param name="host">The host health manager.</param>
    /// <param name="afterDeath">
    /// False before the HP is applied (vanilla order: events first, then HP and Die). True after the HP was applied:
    /// only for a special death enemy that is at or below zero HP but not dead, whose FSM entered its death state on
    /// <c>ZERO HP</c> in between and waits for the hit event there.
    /// </param>
    private static void DeliverRemoteHitEvents(HealthManager host, bool afterDeath) {
        var go = host.gameObject;
        if (go == null) {
            return;
        }

        if (afterDeath) {
            if (host.hp <= 0 && host.hasSpecialDeath && !host.isDead) {
                FSMUtility.SendEventToGameObject(go, "TOOK DAMAGE");
            }

            return;
        }

        FSMUtility.SendEventToGameObject(go, "HIT");
        FSMUtility.SendEventToGameObject(go, "TOOK DAMAGE");
        FSMUtility.SendEventToGameObject(go, "SING DURATION END");
    }

    /// <summary>
    /// Log the rate limited test event <c>entity_health_remote</c> on the scene host.
    /// </summary>
    private void LogRemoteHealth(int previousHp, int newHp, uint healthEpoch, string result, int hp) {
        RemoteHealthLog.Log(
            ("object", GameObject.Host != null ? GameObject.Host.name : null),
            ("previousHp", previousHp),
            ("newHp", newHp),
            ("epoch", healthEpoch),
            ("localEpoch", _lastReceivedHealthEpoch),
            ("result", result),
            ("hp", hp)
        );
    }

    /// <summary>
    /// Gets the health value from the locally active side of the entity.
    /// </summary>
    /// <returns>The current HP value.</returns>
    private int GetCurrentHp() {
        var healthManager = IsControlled ? _healthManager.Client : _healthManager.Host;
        return healthManager != null ? healthManager.hp : _lastHp;
    }

    /// <summary>
    /// Applies HP to both entity copies and optionally runs host death when a remote hit was lethal.
    /// </summary>
    /// <param name="newHp">The HP value to apply.</param>
    /// <param name="triggerHostDeath">Whether the scene host should run death when HP crosses zero.</param>
    private void ApplyHp(int newHp, bool triggerHostDeath) {
        var wasAlive = GetCurrentHp() > 0;

        _lastHp = newHp;

        if (_healthManager.Host != null) {
            _healthManager.Host.hp = newHp;
        }

        if (_healthManager.Client != null) {
            _healthManager.Client.hp = newHp;
        }

        if (!triggerHostDeath || IsControlled || newHp > 0 || _healthManager.Host == null) {
            return;
        }

        // A special death enemy that is below zero HP but not dead yet gets Die again on every further hit, like the
        // game does for hits on a host enemy with hp <= 0 (each call re-sends ZERO HP): the first one can arrive while
        // its FSM is in a state that ignores ZERO HP, and the remote lethal hit would otherwise never be repeated.
        // Die calls that reach the game are throttled in HealthManagerOnDie.
        var host = _healthManager.Host;
        if (wasAlive || (host.hasSpecialDeath && !host.isDead)) {
            if (wasAlive) {
                _remoteKillAccepted.Clear();
            }

            var accepted = host.hasSpecialDeath && NoteZeroHpAcceptance(host);
            host.Die(null, AttackTypes.Generic, true);
            if (accepted) {
                _remoteKillPending = false;
                TestEventLog.Log(
                    "remote_kill_accepted",
                    ("object", host.gameObject.name),
                    ("retries", 0),
                    ("isDead", host.isDead)
                );
            } else if (host.hasSpecialDeath && !host.isDead) {
                _remoteKillPending = true;
                _remoteKillRetries = 0;
                _nextRemoteKillRetry = Time.unscaledTime + RemoteKillRetryIntervalSeconds;
            }
        }
    }

    /// <summary>Seconds a boss stays at zero HP before a special death that no FSM handles is replaced by a death.</summary>
    private const float UnhandledDeathSeconds = 5f;

    /// <summary>
    /// The upper limit, when something speaks for a death still to come: an FSM handles <c>ZERO HP</c>, or one is in a
    /// state that sounds like dying. A helper FSM can wait in such a state for ever ("Death Checker: Ready To Die").
    /// </summary>
    private const float MissedDeathSeconds = 25f;

    /// <summary>With the main FSM going on attacking, a later hit or state may still end it the game's way.</summary>
    private const float CyclingDeathSeconds = 15f;

    /// <summary>Returns to states seen before (at zero HP) from which an FSM counts as going round its attacks.</summary>
    private const int CyclingReturns = 3;

    /// <summary>States that show that a death, or a change of phase, is under way.</summary>
    private static readonly Regex DyingStateName = new(
        @"death|\bdie\b|\bdead\b|defeat|corpse|stagger|transition|transform",
        RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    private static readonly FieldInfo? ZeroHpTargetField =
        typeof(HealthManager).GetField("zeroHPEventOverride", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// How much longer an ending that waits for the player may take (Phantom's parry) before the boss dies after all.
    /// </summary>
    private const float HeldEndingSeconds = 120f;

    /// <summary>The ending of the boss that is about to be forced, read once.</summary>
    private BossEnding.Plan? _ending;

    /// <summary>Seconds at zero HP, counted only while the boss could be killed.</summary>
    private float _zeroSeconds;

    /// <summary>The last check at zero HP, negative before the first.</summary>
    private float _zeroChecked = -1f;

    private float _nextZeroHpOffer;

    /// <summary>The FSM that was in a state that reacts to <c>ZERO HP</c> when it was sent, and that state.</summary>
    private PlayMakerFSM? _zeroHpTaker;

    private string _zeroHpTakenIn = "";

    /// <summary>What each FSM did since the HP reached zero.</summary>
    private readonly Dictionary<PlayMakerFSM, (string State, HashSet<string> Seen, int Returns)> _zeroStates = new();

    /// <summary>The object that gets <c>ZERO HP</c>: the boss itself unless it names another one.</summary>
    private static GameObject ZeroHpTarget(HealthManager host) {
        var other = ZeroHpTargetField?.GetValue(host) as GameObject;
        return other != null ? other : host.gameObject;
    }

    private const string DeathDeciderName = "Death Checker";

    private bool? _hasDeathDecider;

    /// <summary>
    /// Enemies outside the boss list that have their death decided by an FSM of its own need the safety net too (the
    /// Conchfly shares "Death Checker" with its raging form).
    /// </summary>
    private bool HasDeathDecider() => _hasDeathDecider ??= GameObject.Host != null &&
        GameObject.Host.GetComponents<PlayMakerFSM>().Any(fsm => fsm.FsmName == DeathDeciderName);

    /// <summary>Killable seconds in one state of a death decider without progress after which it is pushed on.</summary>
    private const float DeciderPushSeconds = 5f;

    /// <summary>Seconds in the reporting state after which the room is taken not to have heard it.</summary>
    private const float UntoldSeconds = 2f;

    /// <summary>Killable seconds after which a death that still has not happened is logged.</summary>
    private const float DeciderStuckSeconds = 60f;

    private static readonly Regex DeathReportName = new(@"KILL|DEAD|DEATH|\bDIE", RegexOptions.IgnoreCase);

    private string? _deciderState;
    private float _deciderTotal;
    private bool _deciderStuckLogged;

    /// <summary>
    /// The FSM that decides the death and reports it to an object of the room (the Conchflies' "Death Checker": their
    /// HP is shared and only "Boss Scene" ends the fight), or null.
    /// </summary>
    private static PlayMakerFSM? FindDecider(HealthManager host) => host.GetComponents<PlayMakerFSM>().FirstOrDefault(
        fsm => fsm.enabled && (fsm.FsmName == DeathDeciderName || fsm.FsmName != "Control" &&
            fsm.FsmStates.Any(s => s.Transitions.Any(t => t.EventName == "TOOK DAMAGE")) &&
            fsm.FsmStates.Any(s => Reports(host, fsm, s).Any(r => DeathReportName.IsMatch(r.Event))))
    );

    /// <summary>The events a state sends to other objects of the room that are no enemies.</summary>
    private static IEnumerable<(GameObject Target, string Event)> Reports(
        HealthManager host, PlayMakerFSM fsm, FsmState state
    ) {
        foreach (var send in state.Actions.OfType<SendEventByName>()) {
            if (send.eventTarget?.target != FsmEventTarget.EventTarget.GameObject) {
                continue;
            }

            var target = fsm.Fsm.GetOwnerDefaultTarget(send.eventTarget.gameObject);
            if (target != null && target != host.gameObject && target.GetComponent<HealthManager>() == null) {
                yield return (target, send.sendEvent.Value);
            }
        }
    }

    /// <summary>
    /// Scene host: a boss with a death decider is never killed by force, as that ends only one body and not the fight.
    /// The decider is pushed on instead: what it waits for is sent to it (the next hit's <c>TOOK DAMAGE</c>), and a
    /// report the room did not hear is made again.
    /// </summary>
    private void PushDecider(HealthManager host, PlayMakerFSM decider, float passed) {
        var state = decider.Fsm.ActiveState;
        if (state == null) {
            return;
        }

        if (state.Name != _deciderState) {
            _deciderState = state.Name;
            _zeroSeconds = 0f;
        }

        _zeroSeconds += passed;
        _deciderTotal += passed;

        if (_deciderTotal >= DeciderStuckSeconds && !_deciderStuckLogged && state.Name != "Idle") {
            _deciderStuckLogged = true;
            TestEventLog.Log(
                "boss_decider_stuck",
                ("ssmpId", EntityId), ("object", host.gameObject.name), ("hp", host.hp), ("fsm", decider.FsmName),
                ("state", state.Name)
            );
        }

        var reports = Reports(host, decider, state).Any();
        if (_zeroSeconds < (reports ? UntoldSeconds : DeciderPushSeconds)) {
            return;
        }

        // A state that reports and was heard ends the fight right away: still here means nobody heard it
        if (reports && DeliverDecision(host, decider, state)) {
            // Not again before the room had the time of a scripted end
            _zeroSeconds = -MissedDeathSeconds;
            return;
        }

        _zeroSeconds = 0f;
        if (!state.Transitions.Any(t => t.EventName == "TOOK DAMAGE")) {
            return;
        }

        TestEventLog.Log(
            "boss_decider_pushed",
            ("ssmpId", EntityId), ("object", host.gameObject.name), ("hp", host.hp), ("fsm", decider.FsmName),
            ("state", state.Name)
        );
        decider.Fsm.Event("TOOK DAMAGE");
    }

    /// <summary>
    /// The room's own FSM ran on the previous scene host only and may still wait at the start of the fight ("Boss
    /// Scene" in "Restart Ready"). It is put into the state that listens and the decider enters its state again, so
    /// that the report comes from the dying boss: the room kills the sender. Never for a state already passed.
    /// </summary>
    private bool DeliverDecision(HealthManager host, PlayMakerFSM decider, FsmState state) {
        foreach (var (target, name) in Reports(host, decider, state).ToList()) {
            foreach (var fsm in target.GetComponents<PlayMakerFSM>()) {
                var listening = fsm.FsmStates.FirstOrDefault(s => s.Transitions.Any(t => t.EventName == name));
                var from = fsm.Fsm.ActiveState;
                if (listening == null || from == null || !fsm.enabled ||
                    listening.Name != from.Name && !LeadsTo(fsm, from, listening.Name)) {
                    continue;
                }

                TestEventLog.Log(
                    "boss_decision_delivered",
                    ("ssmpId", EntityId), ("object", host.gameObject.name), ("target", target.name),
                    ("fsm", fsm.FsmName), ("from", from.Name), ("state", listening.Name), ("event", name)
                );
                if (listening.Name != from.Name) {
                    fsm.SetState(listening.Name);
                }

                decider.SetState(state.Name);
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a script of the room above the boss waits to be told of its death.</summary>
    private static bool RoomListens(HealthManager host) =>
        host.GetComponentsInParent<PlayMakerFSM>(true).Any(fsm => fsm.gameObject != host.gameObject &&
            fsm.FsmStates.Any(s => s.Transitions.Any(t => t.EventName == "KILL HIT")));

    private static bool LeadsTo(PlayMakerFSM fsm, FsmState from, string to) {
        var seen = new HashSet<string> { from.Name };
        var queue = new Queue<FsmState>();
        queue.Enqueue(from);
        while (queue.Count > 0) {
            foreach (var transition in queue.Dequeue().Transitions) {
                if (transition.ToState == to) {
                    return true;
                }

                if (transition.ToState != null && seen.Add(transition.ToState) &&
                    fsm.Fsm.GetState(transition.ToState) is { } next) {
                    queue.Enqueue(next);
                }
            }
        }

        return false;
    }

    /// <summary>The FSM that would take <c>ZERO HP</c> if it were sent now, or null.</summary>
    private static PlayMakerFSM? ZeroHpAcceptor(HealthManager host) =>
        ZeroHpTarget(host).GetComponents<PlayMakerFSM>().FirstOrDefault(fsm => fsm.enabled &&
            (fsm.FsmGlobalTransitions.Any(t => t.EventName == "ZERO HP") ||
             (fsm.Fsm.ActiveState?.Transitions.Any(t => t.EventName == "ZERO HP") ?? false)));

    private void ResetZeroHp() {
        _zeroSeconds = 0f;
        _zeroChecked = -1f;
        _zeroHpTaker = null;
        _zeroStates.Clear();
        _deciderState = null;
        _deciderTotal = 0f;
        _deciderStuckLogged = false;
        _ending = null;
    }

    /// <summary>
    /// Follows the states of the FSMs at zero HP. A state entered for the first time that sounds like dying is a step
    /// towards the end; going back to states seen before is not, whatever they are called.
    /// </summary>
    private bool TrackZeroStates(HealthManager host) {
        var step = false;
        foreach (var fsm in host.GetComponents<PlayMakerFSM>()) {
            if (!fsm.enabled || fsm.FsmName == "Stun Control") {
                continue;
            }

            var state = fsm.ActiveStateName;
            if (!_zeroStates.TryGetValue(fsm, out var track)) {
                _zeroStates[fsm] = (state, [state], 0);
                continue;
            }

            if (track.State == state) {
                continue;
            }

            var isNew = track.Seen.Add(state);
            _zeroStates[fsm] = (state, track.Seen, track.Returns + (isNew ? 0 : 1));
            step |= isNew && DyingStateName.IsMatch(state);
        }

        return step;
    }

    private bool IsCycling(PlayMakerFSM fsm) =>
        _zeroStates.TryGetValue(fsm, out var track) && track.Returns >= CyclingReturns;

    /// <summary>
    /// Safety net of the scene host: a boss that everybody saw reach zero HP and whose special death nobody runs would
    /// keep fighting for ever. The time counts from zero HP, while the boss could be killed. It dies after
    /// <see cref="UnhandledDeathSeconds"/> if nothing speaks for a death to come, and after
    /// <see cref="MissedDeathSeconds"/> if an FSM handles <c>ZERO HP</c> without having taken it, or waits in a state
    /// that sounds like dying; each new step towards an end starts that over. A boss whose FSM took the event and moved
    /// on (phase change, scripted end) is left alone, unless its main FSM goes on attacking.
    /// </summary>
    private void CheckUnhandledDeath() {
        var host = _healthManager.Host;
        if (host == null || host.isDead || host.hp > 0) {
            ResetZeroHp();
            return;
        }

        var now = Time.unscaledTime;
        var passed = _zeroChecked < 0f ? 0f : Mathf.Min(now - _zeroChecked, 0.5f);
        _zeroChecked = now;

        var step = TrackZeroStates(host);
        var main = host.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        var cycling = main != null && IsCycling(main);
        if (step && !cycling) {
            _zeroSeconds = 0f;
        }

        // Invincible or out of reach (a long ending, between phases, burrowed): the time stands still
        if (!host.hasSpecialDeath || !host.gameObject.activeInHierarchy || host.IsInvincible ||
            !host.GetComponents<Collider2D>().Any(collider => collider.enabled)) {
            return;
        }

        if (FindDecider(host) is { } decider) {
            PushDecider(host, decider, passed);
            return;
        }

        var handled = HandlesZeroHp(ZeroHpTarget(host));
        _zeroSeconds += passed;

        if (_zeroHpTaker != null && _zeroHpTaker.ActiveStateName != _zeroHpTakenIn &&
            !(cycling && main != _zeroHpTaker)) {
            return;
        }

        if (handled && _zeroHpTaker == null && now >= _nextZeroHpOffer && ZeroHpAcceptor(host) != null) {
            _nextZeroHpOffer = now + 1f;
            TestEventLog.Log(
                "boss_zero_hp_offered", ("ssmpId", EntityId), ("object", host.gameObject.name), ("hp", host.hp)
            );
            host.Die(null, AttackTypes.Generic, true);
            return;
        }

        var dying = !cycling && host.GetComponents<PlayMakerFSM>()
            .Any(fsm => fsm.enabled && DyingStateName.IsMatch(fsm.ActiveStateName));
        var limit = handled || dying || RoomListens(host) ? MissedDeathSeconds :
            cycling ? CyclingDeathSeconds : UnhandledDeathSeconds;
        if (_zeroSeconds < limit) {
            return;
        }

        var ending = _ending;
        if (ending == null) {
            ending = _ending = BossEnding.Decide(BossEnding.Read(host.gameObject), PlayerData.instance.GetBool);
            if (ending.Wait) {
                TestEventLog.Log(
                    "boss_special_death_held", ("ssmpId", EntityId), ("object", host.gameObject.name),
                    ("states", string.Join(",", host.GetComponents<PlayMakerFSM>().Select(f => $"{f.FsmName}:{f.ActiveStateName}")))
                );
            }
        }

        // The boss waits for the player (Phantom's parry): a forced death would take the win and its reward. Should it
        // hang there for good, the fight still ends, and the flags below keep both
        if (ending.Wait && (ending.Flags.Count == 0 || _zeroSeconds < limit + HeldEndingSeconds)) {
            return;
        }

        TestEventLog.Log(
            "boss_special_death_forced",
            ("ssmpId", EntityId), ("object", host.gameObject.name), ("hp", host.hp),
            ("reason", _zeroHpTaker != null ? "taken_not_ending" : handled ? "never_taken" :
                dying ? "waits_in_death_state" : "no_handler"),
            ("seconds", System.Math.Round(_zeroSeconds, 1)), ("cycling", cycling),
            ("states", string.Join(",", host.GetComponents<PlayMakerFSM>().Select(f => $"{f.FsmName}:{f.ActiveStateName}")))
        );
        ResetZeroHp();
        _remoteKillPending = false;
        host.hasSpecialDeath = false;
        host.Die(null, AttackTypes.Generic, true);

        // What the skipped states of the boss would have stored
        if (!host.isDead) return;
        foreach (var flag in ending.Flags) {
            PlayerData.instance.SetBool(flag, true);
            TestEventLog.Log("boss_flag_after_forced_death", ("object", host.gameObject.name), ("flag", flag));
        }
    }

    /// <summary>Whether any FSM of the object reacts to <c>ZERO HP</c> in some state.</summary>
    private static bool HandlesZeroHp(GameObject target) => target.GetComponents<PlayMakerFSM>().Any(fsm =>
        fsm.FsmGlobalTransitions.Any(t => t.EventName == "ZERO HP") ||
        fsm.FsmStates.Any(s => s.Transitions.Any(t => t.EventName == "ZERO HP")));

    /// <summary>
    /// Records which FSMs of the host object react to <c>ZERO HP</c> in their current state. Call right before the event
    /// is sent.
    /// </summary>
    /// <returns>True if every FSM that handles the event at all has now received it in such a state.</returns>
    private bool NoteZeroHpAcceptance(HealthManager host) {
        const string zeroHp = "ZERO HP";
        var anyHandler = false;
        var allAccepted = true;

        foreach (var fsm in host.GetComponents<PlayMakerFSM>()) {
            if (!fsm.enabled) {
                continue;
            }

            var global = fsm.FsmGlobalTransitions.Any(t => t.EventName == zeroHp);
            if (!global && !fsm.FsmStates.Any(s => s.Transitions.Any(t => t.EventName == zeroHp))) {
                continue;
            }

            anyHandler = true;
            var activeState = fsm.Fsm.ActiveState;
            if (global || (activeState != null && activeState.Transitions.Any(t => t.EventName == zeroHp))) {
                _remoteKillAccepted.Add(fsm);
            }

            allAccepted &= _remoteKillAccepted.Contains(fsm);
        }

        return anyHandler && allAccepted;
    }

    /// <summary>
    /// Scene host: repeats the lethal hit of a remote player on a special death entity that has not died yet. The FSM
    /// of such a boss can be in a state that ignores ZERO HP (e.g. a charge) when the hit lands, and the remote player
    /// does not hit again, so the boss would stay alive forever at negative HP.
    /// </summary>
    private void RetryRemoteKill() {
        var host = _healthManager.Host;
        // Some bosses have a special death only during one attack (Lace's cross slash): nothing in their FSM reacts to
        // it, the game's own answer is that the next hit after the attack kills. That hit does not come for a boss
        // that everybody saw reach zero
        if (host != null && !IsControlled && !host.isDead && host.hp <= 0 && !host.hasSpecialDeath) {
            // Only while a player could land that hit too (the Unravelled is out of reach between her phases)
            if (host.IsInvincible || !host.gameObject.activeInHierarchy ||
                !host.GetComponents<Collider2D>().Any(collider => collider.enabled)) {
                return;
            }

            _remoteKillPending = false;
            host.Die(null, AttackTypes.Generic, true);
            TestEventLog.Log(
                "deferred_kill_done",
                ("object", host.gameObject.name), ("retries", _remoteKillRetries), ("isDead", host.isDead)
            );
            return;
        }

        if (host == null || IsControlled || host.isDead || host.hp > 0) {
            if (host != null) {
                TestEventLog.Log(
                    "remote_kill_retry_end",
                    ("object", host.gameObject.name),
                    ("retries", _remoteKillRetries),
                    ("isDead", host.isDead),
                    ("invincible", host.IsInvincible),
                    ("hp", host.hp)
                );
            }

            _remoteKillPending = false;
            return;
        }

        // After the last one it only waits for the end of the special death
        if (_remoteKillRetries >= RemoteKillMaxRetries || Time.unscaledTime < _nextRemoteKillRetry ||
            !host.gameObject.activeInHierarchy) {
            return;
        }

        _nextRemoteKillRetry = Time.unscaledTime + RemoteKillRetryIntervalSeconds;
        _remoteKillRetries++;
        DeliverRemoteHitEvents(host, afterDeath: false);
        var accepted = NoteZeroHpAcceptance(host);
        host.Die(null, AttackTypes.Generic, true);
        DeliverRemoteHitEvents(host, afterDeath: true);

        if (accepted) {
            _remoteKillPending = false;
            TestEventLog.Log(
                "remote_kill_accepted",
                ("object", host.gameObject.name),
                ("retries", _remoteKillRetries),
                ("isDead", host.isDead)
            );
        }
    }

    /// <inheritdoc />
    public override void Destroy() {
        if (_hostDeathEffects != null) {
            _hostDeathEffects.CorpseEmitted -= OnHostCorpseEmitted;
        }

        if (_clientDeathEffects != null) {
            _clientDeathEffects.CorpseEmitted -= OnClientCorpseEmitted;
        }

        _healthManagerDieHook?.Dispose();
        _healthManagerDieHook = null;

        if (_healthManager.Client is { } copy) {
            LocalHitForwarder.Unregister(copy);
        }

        BlackThreadHpGuard.Unprotect(_healthManager.Host);
        BlackThreadHpGuard.Unprotect(_healthManager.Client);
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
    }
}
