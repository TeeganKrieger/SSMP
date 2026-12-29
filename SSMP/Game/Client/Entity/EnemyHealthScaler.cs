// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Settings;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Scales enemy health by the number of players in the scene.
/// <para>
/// Every client tracks, per registered entity, the health factor that is currently applied to it:
/// <c>factor = 1 + percent / 100 * (min(players, cap) - 1)</c>, with a separate percentage for bosses (see
/// <see cref="BossRegistry"/>). Only the scene host changes HP: when the target factor for the current number of
/// players differs from the applied factor, the host sets <c>hp = round(hp * target / applied)</c> (so the
/// current/max ratio is preserved) and scales <see cref="HealthManager.initHp"/> as well. The existing entity sync
/// (<see cref="Component.HealthManagerComponent"/>) then propagates the HP change to the other clients as a normal
/// health update, and the server stores it for players entering later. Non-host clients only adopt the target factor
/// without touching HP. Because every client tracks the factor, a client that becomes scene host after a host
/// transfer already knows what is applied, so HP is never scaled twice.
/// </para>
/// <para>
/// When players leave, HP is scaled down again (ratio preserved, minimum 1) unless
/// <see cref="ServerSettings.EnemyHealthScaleDown"/> is disabled, in which case the factor never decreases while the
/// entity lives. Disabling the feature scales everything back to factor 1.
/// </para>
/// <para>
/// Boss FSMs often compare HP against absolute thresholds for phase changes or set HP to absolute values. To keep
/// those working, the HP related FSM actions (<see cref="SetHP"/>, <see cref="GetHP"/>, <see cref="GetHPEveryFrame"/>,
/// <see cref="CompareHP"/>, <see cref="CompareHPBool"/>, <see cref="AddHP"/>, <see cref="SubtractHP"/>) are hooked
/// so that FSMs work in "unscaled HP space": values written to HP are multiplied by the factor, values read from HP
/// are divided by it, and thresholds compared against HP are multiplied by it. Thresholds checked in C# code
/// (not FSM actions) or via other actions are not handled.
/// </para>
/// </summary>
internal class EnemyHealthScaler {
    /// <summary>
    /// Interval in seconds between checks of the player count and registered entities.
    /// </summary>
    private const float UpdateIntervalSeconds = 0.25f;

    /// <summary>
    /// Factors closer together than this are considered equal.
    /// </summary>
    private const float FactorEpsilon = 0.001f;

    /// <summary>
    /// Binding flags for finding methods to hook.
    /// </summary>
    private const BindingFlags HookFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>
    /// The entity manager with the registered entities.
    /// </summary>
    private readonly EntityManager _entityManager;

    /// <summary>
    /// The current server settings.
    /// </summary>
    private readonly ServerSettings _serverSettings;

    /// <summary>
    /// The client player data of remote players, for counting players in the scene.
    /// </summary>
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;

    /// <summary>
    /// Scaling records of the entities in the current scene, keyed by entity ID.
    /// </summary>
    private readonly Dictionary<ushort, ScaleRecord> _records = new();

    /// <summary>
    /// The applied factor per health manager, used by the FSM action hooks. Only contains factors other than 1.
    /// </summary>
    private readonly Dictionary<HealthManager, float> _factors = new();

    /// <summary>The scaler of this session, for <see cref="UnscaledMaxHp"/>.</summary>
    private static EnemyHealthScaler? _current;

    /// <summary>
    /// The FSM action hooks.
    /// </summary>
    private readonly List<Hook> _hooks = [];

    /// <summary>
    /// Unscaled time of the next update.
    /// </summary>
    private float _nextUpdate;

    /// <summary>
    /// Whether the first update after the scene role was determined has run for the current scene.
    /// </summary>
    private bool _sceneInitialized;

    public EnemyHealthScaler(
        EntityManager entityManager,
        ServerSettings serverSettings,
        Dictionary<ushort, ClientPlayerData> playerData
    ) {
        _current = this;
        _entityManager = entityManager;
        _serverSettings = serverSettings;
        _playerData = playerData;
    }

    /// <summary>
    /// Register the hooks. Called when connecting to a server with full synchronisation.
    /// </summary>
    public void RegisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnActiveSceneChanged;

        AddHook(typeof(SetHP), "OnEnter", SetHPOnEnter);
        AddHook(typeof(AddHP), "OnEnter", AddHPOnEnter);
        AddHook(typeof(SubtractHP), "OnEnter", SubtractHPOnEnter);
        AddHook(typeof(GetHP), "OnEnter", GetHPOnEnter);
        // Not OnEnter: it writes no value, so the old one (already unscaled) would be divided again
        AddHook(typeof(GetHPEveryFrame), "OnUpdate", GetHPEveryFrameOnEnterOrUpdate);
        AddHook(typeof(CompareHP), "OnEnter", CompareHPOnEnterOrUpdate);
        AddHook(typeof(CompareHP), "OnUpdate", CompareHPOnEnterOrUpdate);
        AddHook(typeof(CompareHPBool), "OnEnter", CompareHPBoolOnEnterOrUpdate);
        AddHook(typeof(CompareHPBool), "OnUpdate", CompareHPBoolOnEnterOrUpdate);
    }

    /// <summary>
    /// Deregister the hooks and clear all state. Called when disconnecting.
    /// </summary>
    public void DeregisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnActiveSceneChanged;

        foreach (var hook in _hooks) {
            hook.Dispose();
        }

        _hooks.Clear();
        _records.Clear();
        _factors.Clear();
    }

    /// <summary>
    /// Clear the records when the scene changes, since all entities are re-registered.
    /// </summary>
    private void OnActiveSceneChanged(Scene oldScene, Scene newScene) {
        _records.Clear();
        _factors.Clear();
        _sceneInitialized = false;
    }

    /// <summary>
    /// Compute the health factor for the given number of players.
    /// </summary>
    /// <param name="players">The number of players in the scene, including the local player.</param>
    /// <param name="isBoss">Whether the entity is a boss.</param>
    /// <returns>The health factor.</returns>
    private float GetTargetFactor(int players, bool isBoss) {
        if (!_serverSettings.EnemyHealthScaling) {
            return 1f;
        }

        // Manhunt: a boss is only as tough as the runners who fight it
        if (isBoss && Arena.HuntFights.InMatch) {
            players = System.Math.Max(1, (Arena.HuntFights.LocalIsRunner ? 1 : 0) +
                                         _playerData.Values.Count(p => Counts(p) && !Arena.HuntFights.IsHunter(p.Id)));
        }

        var cap = _serverSettings.EnemyHealthScalingMaxPlayers;
        if (cap > 0) {
            players = System.Math.Min(players, cap);
        }

        var percent = isBoss ? _serverSettings.BossHealthScalingPercent : _serverSettings.EnemyHealthScalingPercent;
        return 1f + percent / 100f * System.Math.Max(0, players - 1);
    }

    /// <summary>
    /// Count the players in the local scene, including the local player.
    /// </summary>
    private int CountPlayersInScene() {
        return 1 + _playerData.Values.Count(Counts);
    }

    /// <summary>
    /// Whether a remote player counts: in the room and not dead in a Steel Soul run. Who watches from afar is in none.
    /// </summary>
    private static bool Counts(ClientPlayerData player) =>
        player.IsInLocalScene && PlayerTargetRegistry.DeadForGood?.Invoke(player.Id) != true;

    /// <summary>
    /// Periodic update that registers new entities and applies factor changes.
    /// </summary>
    private void OnUpdate() {
        var now = Time.unscaledTime;
        if (now < _nextUpdate) {
            return;
        }

        _nextUpdate = now + UpdateIntervalSeconds;

        if (!_entityManager.IsSceneRoleDetermined) {
            return;
        }

        var isHost = _entityManager.IsSceneHost;
        var players = CountPlayersInScene();
        var sceneName = SceneManager.GetActiveScene().name;

        var firstPass = !_sceneInitialized;
        _sceneInitialized = true;

        foreach (var entity in _entityManager.ActiveEntities) {
            var isNew = !_records.TryGetValue(entity.Id, out var record) || record.Entity != entity;
            if (isNew) {
                record = CreateRecord(entity);
                _records[entity.Id] = record;

                if (record.HasHealth) {
                    SetFactor(record, GetAssumedFactor(record, isHost, firstPass, players));
                }
            }

            if (!record!.HasHealth) {
                continue;
            }

            var target = GetTargetFactor(players, record.IsBoss);

            // Unless scaling down is allowed, the factor never decreases while scaling is enabled
            if (_serverSettings.EnemyHealthScaling &&
                !_serverSettings.EnemyHealthScaleDown &&
                target < record.Factor) {
                target = record.Factor;
            }

            if (System.Math.Abs(target - record.Factor) < FactorEpsilon) {
                continue;
            }

            if (!isHost) {
                // Scene clients only track the factor, the host's HP changes arrive through entity sync
                SetFactor(record, target);
                continue;
            }

            var reason = isNew ? "register" : !_serverSettings.EnemyHealthScaling ? "disabled" : "players_changed";
            ScaleHostHealth(entity, record, target, players, sceneName, reason);
        }
    }

    /// <summary>
    /// Get the factor that is assumed to be already applied to the HP of a newly registered entity.
    /// <list type="bullet">
    /// <item>Scene client: the target factor for the current player count. The client never changes HP itself; the
    /// HP it has (from the server's scene snapshot and/or later host updates) is the host's responsibility.</item>
    /// <item>Scene host, in the first update after entering a scene that already had players (the server makes a
    /// player that returns to a scene it hosted before host again): the entity HP came from the scene snapshot,
    /// which the previous host scaled for the players present before we entered.</item>
    /// <item>Scene host otherwise (we loaded the scene alone, or the entity spawned later): unscaled.</item>
    /// </list>
    /// </summary>
    private float GetAssumedFactor(ScaleRecord record, bool isHost, bool firstPass, int players) {
        if (!isHost) {
            return GetTargetFactor(players, record.IsBoss);
        }

        // Not when the HP is still the full unscaled one: in a room that was just loaded for everybody at once, the
        // others count as present before anyone has scaled anything (Last Judge then had 1338 HP for four players
        // instead of 2340 and began in her second phase)
        var healthManager = record.HostHealthManager;
        var untouched = healthManager != null && record.BaseInitHpHost > 0 &&
                        healthManager.hp == record.BaseInitHpHost;
        if (firstPass && players > 1 && !untouched) {
            return GetTargetFactor(players - 1, record.IsBoss);
        }

        return 1f;
    }

    /// <summary>
    /// Log the current scaling state of all tracked entities (test event <c>health_scale_state</c>) and write a short
    /// summary to the chat. Used by the <c>/enemyhp</c> client command.
    /// </summary>
    public void ReportState() {
        var isHost = _entityManager.IsSceneHost;
        var players = CountPlayersInScene();
        var sceneName = SceneManager.GetActiveScene().name;

        var entries = _records.Values
                              .Where(r => r.HasHealth)
                              .Select(r => {
                                  var healthManager = isHost ? r.HostHealthManager : r.ClientHealthManager;
                                  return new {
                                      entity = r.Entity.Id,
                                      type = r.Entity.Type.ToString(),
                                      boss = r.IsBoss,
                                      factor = System.Math.Round(r.Factor, 3),
                                      hp = healthManager != null ? healthManager.hp : -1,
                                      initHp = healthManager != null ? healthManager.initHp : -1
                                  };
                              })
                              .ToList();

        TestEventLog.Log(
            "health_scale_state",
            ("scene", sceneName),
            ("isHost", isHost),
            ("roleDetermined", _entityManager.IsSceneRoleDetermined),
            ("players", players),
            ("enabled", _serverSettings.EnemyHealthScaling),
            ("enemyFactor", System.Math.Round(GetTargetFactor(players, false), 3)),
            ("bossFactor", System.Math.Round(GetTargetFactor(players, true), 3)),
            ("entities", entries)
        );

        var scaledCount = entries.Count(e => System.Math.Abs(e.factor - 1) > FactorEpsilon);
        Ui.UiManager.InternalChatBox.AddMessage(
            $"Enemy HP scaling {(_serverSettings.EnemyHealthScaling ? "on" : "off")}, players: {players}, " +
            $"enemy x{GetTargetFactor(players, false):0.##}, boss x{GetTargetFactor(players, true):0.##}, " +
            $"{scaledCount}/{entries.Count} entities scaled (details in log)"
        );
    }

    /// <summary>
    /// Create a scaling record for the given entity.
    /// </summary>
    private ScaleRecord CreateRecord(Entity entity) {
        var hostHealthManager = entity.Object.Host != null ? entity.Object.Host.GetComponent<HealthManager>() : null;
        var clientHealthManager = entity.Object.Client != null
            ? entity.Object.Client.GetComponent<HealthManager>()
            : null;

        // Only entities with health managers on both sides have a synced health component, and damage proxies
        // (sendDamageTo) do not own their own health pool
        var hasHealth = hostHealthManager != null &&
                        clientHealthManager != null &&
                        hostHealthManager.sendDamageTo == null;

        return new ScaleRecord {
            Entity = entity,
            HostHealthManager = hostHealthManager,
            ClientHealthManager = clientHealthManager,
            HasHealth = hasHealth,
            // Enemies of a gauntlet scale as bosses do, but not those in the waves of a boss room
            IsBoss = BossRegistry.IsFoughtAsBoss(entity.Type) || Arena.GauntletRooms.IsWaveEnemy(entity.Object.Host) &&
                !_entityManager.ActiveEntities.Any(BossRegistry.IsFightableBoss),
            Factor = 1f,
            BaseInitHpHost = hostHealthManager != null ? hostHealthManager.initHp : 0,
            BaseInitHpClient = clientHealthManager != null ? clientHealthManager.initHp : 0
        };
    }

    /// <summary>
    /// As scene host, scale the HP of the given entity from its applied factor to the target factor.
    /// </summary>
    private void ScaleHostHealth(
        Entity entity,
        ScaleRecord record,
        float target,
        int players,
        string sceneName,
        string reason
    ) {
        var healthManager = record.HostHealthManager;
        if (healthManager == null) {
            return;
        }

        var oldHp = healthManager.hp;
        var oldFactor = record.Factor;

        if (oldHp <= 0 || healthManager.isDead) {
            // Dead entities are not resurrected or changed, but the factor is still tracked
            SetFactor(record, target);
            return;
        }

        var newHp = System.Math.Max(1, (int) System.Math.Round(oldHp * target / oldFactor));

        healthManager.hp = newHp;
        if (record.ClientHealthManager != null) {
            record.ClientHealthManager.hp = newHp;
        }

        SetFactor(record, target);

        Logger.Info(
            $"Scaled HP of entity {entity.Id} ({entity.Type}) from {oldHp} to {newHp} " +
            $"(factor {oldFactor} -> {target}, players: {players}, boss: {record.IsBoss}, reason: {reason})"
        );
        TestEventLog.Log(
            "health_scaled",
            ("entity", entity.Id),
            ("type", entity.Type.ToString()),
            ("scene", sceneName),
            ("players", players),
            ("boss", record.IsBoss),
            ("oldFactor", System.Math.Round(oldFactor, 3)),
            ("factor", System.Math.Round(target, 3)),
            ("baseHp", record.BaseInitHpHost),
            ("oldHp", oldHp),
            ("newHp", newHp),
            ("reason", reason)
        );
    }

    /// <summary>
    /// The full HP of an enemy as its FSMs count it, without the scaling for the number of players.
    /// </summary>
    public static int UnscaledMaxHp(HealthManager healthManager) =>
        _current != null && _current._factors.TryGetValue(healthManager, out var factor)
            ? ToFsmHp(healthManager.initHp, factor)
            : healthManager.initHp;

    /// <summary>
    /// The HP an enemy has left as its FSMs count it, without the scaling for the number of players.
    /// </summary>
    public static int UnscaledHp(HealthManager healthManager) =>
        _current != null && _current._factors.TryGetValue(healthManager, out var factor)
            ? ToFsmHp(healthManager.hp, factor)
            : healthManager.hp;

    /// <summary>An amount of HP that FSMs work with, in the real HP of this enemy.</summary>
    public static int RealHp(HealthManager healthManager, int value) =>
        _current != null && _current._factors.TryGetValue(healthManager, out var factor)
            ? ToRealHp(value, factor)
            : value;

    /// <summary>
    /// Set the applied factor of a record, scaling initHp and updating the factor lookup for the FSM hooks.
    /// </summary>
    private void SetFactor(ScaleRecord record, float factor) {
        record.Factor = factor;

        UpdateHealthManagerFactor(record.HostHealthManager, record.BaseInitHpHost, factor);
        UpdateHealthManagerFactor(record.ClientHealthManager, record.BaseInitHpClient, factor);
    }

    /// <summary>
    /// Update the factor lookup and initHp for a single health manager.
    /// </summary>
    private void UpdateHealthManagerFactor(HealthManager? healthManager, int baseInitHp, float factor) {
        if (healthManager == null) {
            return;
        }

        if (baseInitHp > 0) {
            healthManager.initHp = System.Math.Max(1, (int) System.Math.Round(baseInitHp * factor));
        }

        if (System.Math.Abs(factor - 1f) < FactorEpsilon) {
            _factors.Remove(healthManager);
        } else {
            _factors[healthManager] = factor;
        }
    }

    /// <summary>
    /// Try to get the applied factor for the health manager on the given game object.
    /// </summary>
    /// <param name="gameObject">The game object.</param>
    /// <param name="healthManager">The health manager if found.</param>
    /// <param name="factor">The applied factor if found.</param>
    /// <returns>True if the game object has a health manager with a factor other than 1.</returns>
    private bool TryGetFactor(GameObject? gameObject, out HealthManager healthManager, out float factor) {
        healthManager = null!;
        factor = 1f;

        if (_factors.Count == 0 || gameObject == null) {
            return false;
        }

        healthManager = gameObject.GetComponent<HealthManager>();
        return healthManager != null && _factors.TryGetValue(healthManager, out factor);
    }

    /// <summary>
    /// Get the target game object of an FSM action's owner default.
    /// </summary>
    private static GameObject? GetTarget(FsmStateAction action, FsmOwnerDefault ownerDefault) {
        try {
            return action.Fsm?.GetOwnerDefaultTarget(ownerDefault);
        } catch (Exception) {
            return null;
        }
    }

    /// <summary>
    /// Scale an FSM-space HP value into real HP space.
    /// </summary>
    private static int ToRealHp(int value, float factor) {
        return (int) System.Math.Round(value * factor);
    }

    /// <summary>
    /// Scale a real HP value into FSM HP space. A positive HP value never becomes 0, so FSMs do not consider a living
    /// enemy dead because of rounding.
    /// </summary>
    private static int ToFsmHp(int value, float factor) {
        var scaled = (int) System.Math.Round(value / factor);
        return value > 0 ? System.Math.Max(1, scaled) : scaled;
    }

    /// <summary>
    /// Hook for <see cref="SetHP"/>: values written to HP are multiplied by the factor.
    /// </summary>
    private void SetHPOnEnter(Action<SetHP> orig, SetHP self) {
        orig(self);

        if (!TryGetFactor(GetTarget(self, self.target), out var healthManager, out var factor)) {
            return;
        }

        var fsmValue = self.hp.Value;
        if (fsmValue <= 0) {
            return;
        }

        healthManager.hp = ToRealHp(fsmValue, factor);

        TestEventLog.Log(
            "health_fsm_scaled",
            ("action", nameof(SetHP)),
            ("target", healthManager.gameObject.name),
            ("fsmValue", fsmValue),
            ("factor", System.Math.Round(factor, 3)),
            ("hp", healthManager.hp)
        );
    }

    /// <summary>
    /// Hook for <see cref="AddHP"/>: the added amount is multiplied by the factor.
    /// </summary>
    private void AddHPOnEnter(Action<AddHP> orig, AddHP self) {
        if (self.healToMax.Value || !TryGetFactor(GetTarget(self, self.target), out _, out var factor)) {
            orig(self);
            return;
        }

        var original = self.amount.Value;
        self.amount.Value = ToRealHp(original, factor);

        try {
            orig(self);
        } finally {
            self.amount.Value = original;
        }
    }

    /// <summary>
    /// Hook for <see cref="SubtractHP"/>: the subtracted amount is multiplied by the factor.
    /// </summary>
    private void SubtractHPOnEnter(Action<SubtractHP> orig, SubtractHP self) {
        if (!TryGetFactor(GetTarget(self, self.target), out _, out var factor)) {
            orig(self);
            return;
        }

        var original = self.amount.Value;
        self.amount.Value = ToRealHp(original, factor);

        try {
            orig(self);
        } finally {
            self.amount.Value = original;
        }
    }

    /// <summary>
    /// Hook for <see cref="GetHP"/>: the stored HP value is divided by the factor.
    /// </summary>
    private void GetHPOnEnter(Action<GetHP> orig, GetHP self) {
        orig(self);

        if (!TryGetFactor(GetTarget(self, self.target), out _, out var factor)) {
            return;
        }

        self.storeValue.Value = ToFsmHp(self.storeValue.Value, factor);
    }

    /// <summary>
    /// Hook for <see cref="GetHPEveryFrame"/>: the stored HP value is divided by the factor.
    /// </summary>
    private void GetHPEveryFrameOnEnterOrUpdate(Action<GetHPEveryFrame> orig, GetHPEveryFrame self) {
        orig(self);

        if (!TryGetFactor(GetTarget(self, self.target), out _, out var factor)) {
            return;
        }

        self.storeValue.Value = ToFsmHp(self.storeValue.Value, factor);
    }

    /// <summary>
    /// Hook for <see cref="CompareHP"/>: the threshold is temporarily multiplied by the factor.
    /// </summary>
    private void CompareHPOnEnterOrUpdate(Action<CompareHP> orig, CompareHP self) {
        if (self.integer2 == null || !TryGetFactor(self.enemy?.Value, out _, out var factor)) {
            orig(self);
            return;
        }

        var original = self.integer2.Value;
        self.integer2.Value = ToRealHp(original, factor);

        try {
            orig(self);
        } finally {
            self.integer2.Value = original;
        }
    }

    /// <summary>
    /// Hook for <see cref="CompareHPBool"/>: the threshold is temporarily multiplied by the factor.
    /// </summary>
    private void CompareHPBoolOnEnterOrUpdate(Action<CompareHPBool> orig, CompareHPBool self) {
        if (self.compareTo == null || !TryGetFactor(self.enemy?.Value, out _, out var factor)) {
            orig(self);
            return;
        }

        var original = self.compareTo.Value;
        self.compareTo.Value = ToRealHp(original, factor);

        try {
            orig(self);
        } finally {
            self.compareTo.Value = original;
        }
    }

    /// <summary>
    /// Create a hook for the given method declared on the given type and store it so that it can be disposed later.
    /// </summary>
    private void AddHook(Type type, string methodName, Delegate detour) {
        var method = type.GetMethod(methodName, HookFlags | BindingFlags.DeclaredOnly);
        if (method == null) {
            Logger.Error($"Could not find {type.FullName}#{methodName} for health scaling hooks");
            return;
        }

        try {
            _hooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.FullName}#{methodName} for health scaling:\n{e}");
        }
    }

    /// <summary>
    /// Scaling state of a single entity.
    /// </summary>
    private class ScaleRecord {
        /// <summary>The entity.</summary>
        public Entity Entity { get; init; } = null!;

        /// <summary>The health manager of the host object.</summary>
        public HealthManager? HostHealthManager { get; init; }

        /// <summary>The health manager of the client object.</summary>
        public HealthManager? ClientHealthManager { get; init; }

        /// <summary>Whether the entity has a synced health pool that can be scaled.</summary>
        public bool HasHealth { get; init; }

        /// <summary>Whether the entity is a boss.</summary>
        public bool IsBoss { get; init; }

        /// <summary>The currently applied factor.</summary>
        public float Factor { get; set; }

        /// <summary>The unscaled initHp of the host health manager.</summary>
        public int BaseInitHpHost { get; init; }

        /// <summary>The unscaled initHp of the client health manager.</summary>
        public int BaseInitHpClient { get; init; }
    }
}
