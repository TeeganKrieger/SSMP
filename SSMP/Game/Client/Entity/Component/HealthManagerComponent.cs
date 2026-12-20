using System;
using System.Reflection;
using MonoMod.RuntimeDetour;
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
    /// The last synced HP value of the health manager.
    /// </summary>
    private int _lastHp;

    /// <summary>
    /// How often Die was called on the host object, to detect entities that die repeatedly.
    /// </summary>
    private int _hostDieCount;

    /// <summary>
    /// Unscaled time of the last non-fatal (special death) Die call on the host object that reached the game.
    /// </summary>
    private float _lastNonFatalDieTime = float.NegativeInfinity;

    /// <summary>
    /// Whether the <c>entity_die_deferred</c> test event was logged for this entity already.
    /// </summary>
    private bool _deferredDieLogged;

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
        HostClientPair<HealthManager> healthManager
    ) : base(netClient, entityId, gameObject) {
        _healthManager = healthManager;

        _hostDeathEffects = gameObject.Host.GetComponent<EnemyDeathEffects>();
        if (_hostDeathEffects != null) {
            _hostDeathEffects.CorpseEmitted += OnHostCorpseEmitted;
        }

        _clientDeathEffects = gameObject.Client.GetComponent<EnemyDeathEffects>();
        if (_clientDeathEffects != null) {
            _clientDeathEffects.CorpseEmitted += OnClientCorpseEmitted;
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
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
    }

    /// <summary>
    /// Captures the corpse emitted by the host death lifecycle.
    /// </summary>
    private void OnHostCorpseEmitted(GameObject corpse) {
        _hostCorpse = corpse;
    }

    /// <summary>
    /// Enables local physics for a remote corpse and all of its body parts.
    /// </summary>
    private void OnClientCorpseEmitted(GameObject corpse) {
        if (corpse == null) {
            return;
        }

        _clientCorpse = corpse;
        RestoreCorpsePhysics(corpse);
    }

    /// <summary>
    /// Restores dynamic simulation for a corpse and all of its body parts on the local client.
    /// </summary>
    /// <param name="corpse">The emitted corpse to make physics-driven.</param>
    private static void RestoreCorpsePhysics(GameObject corpse) {
        if (corpse == null) {
            return;
        }

        foreach (var rigidbody in corpse.GetComponentsInChildren<Rigidbody2D>(true)) {
            if (rigidbody == null) {
                continue;
            }

            rigidbody.simulated = true;
            rigidbody.bodyType = RigidbodyType2D.Dynamic;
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
        rigidbody.linearVelocity = velocity;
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
            InvokeOrig();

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

                return;
            }

            var data = ObjectPool<EntityNetworkData>.Get();
            data.Type = EntityComponentType.Death;

            // Not a revive
            data.Packet.Write(false);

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

            _hostCorpse = null;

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
            var previousHp = _lastHp;
            _lastHp = newHp;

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
        if (newInvincible != _lastInvincible || newInvincibleFromDir != _lastInvincibleFromDirection) {
            _lastInvincible = newInvincible;
            _lastInvincibleFromDirection = newInvincibleFromDir;

            var invincibilityData = ObjectPool<EntityNetworkData>.Get();
            invincibilityData.Type = EntityComponentType.Invincibility;

            invincibilityData.Packet.Write(newInvincible);
            invincibilityData.Packet.Write((byte) newInvincibleFromDir);

            SendData(invincibilityData);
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
        data.Packet.Write(true);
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
        _deathSent = false;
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
                if (data.Packet.ReadBool()) {
                    ApplyRevive(data.Packet.ReadInt());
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

                // Set a boolean to indicate that the client health manager is allowed to execute the Die method
                _allowDeath = true;
                _clientCorpse = null;
                // The host copy is dead for real. A special death client copy must skip its own ZERO HP path (its
                // FSMs are disabled, so Die would only return), so the death runs directly
                var client = _healthManager.Client;
                client.Die(
                    attackDirection, attackType, NailElements.None, null, ignoreEvasion, 1f,
                    overrideSpecialDeath: client.hasSpecialDeath
                );

                if (hasCorpseSnapshot && _clientCorpse != null) {
                    ApplyCorpseSnapshot(_clientCorpse, corpsePosition, corpseRotation, corpseVelocity);
                }

                break;
            }
            case EntityComponentType.Health:
                UpdateHealth(data, alreadyInSceneUpdate);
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

        if (alreadyInSceneUpdate) {
            ResetHealthOrderingForEpoch(healthEpoch);
            ApplyHp(newHp, triggerHostDeath: false);
        } else {
            // Cache once; avoids re-evaluating the IsControlled check twice below on every packet
            var isControlled = IsControlled;

            if (healthEpoch < _lastReceivedHealthEpoch) {
                if (!isControlled) {
                    LogRemoteHealth(previousHp, newHp, healthEpoch, "dropped_stale_epoch", GetCurrentHp());
                }

                return;
            }

            if (healthEpoch > _lastReceivedHealthEpoch) {
                _lastReceivedHealthEpoch = healthEpoch;
                if (isControlled) {
                    _currentHealthEpoch = healthEpoch;
                }
            }

            var currentHp = isControlled ? _lastHp : GetCurrentHp();
            var damage = System.Math.Max(previousHp - newHp, 0);
            var healing = System.Math.Max(newHp - previousHp, 0);

            var targetHp = currentHp;
            if (damage > 0) {
                targetHp -= damage;
            }

            if (healing > 0) {
                targetHp += healing;
            }

            ApplyHp(targetHp, triggerHostDeath: true);

            if (!isControlled && damage > 0) {
                GamePatcher.NoteRemoteEnemyHit(GameObject.Host, data.SenderId);
            }

            if (!isControlled) {
                LogRemoteHealth(previousHp, newHp, healthEpoch, "applied", targetHp);
            }
        }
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
            host.Die(null, AttackTypes.Generic, true);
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

        BlackThreadHpGuard.Unprotect(_healthManager.Host);
        BlackThreadHpGuard.Unprotect(_healthManager.Client);
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
    }
}
