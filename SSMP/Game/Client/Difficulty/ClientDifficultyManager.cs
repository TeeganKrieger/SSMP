// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Difficulty;

/// <summary>
/// Client-side manager that applies the difficulty (assist) profile of the local character. With a world open it is
/// the character's, as the server tells it. Without one it is the player's own, stored in
/// <see cref="ModSettings.Difficulty"/>, sent to the server after connecting and whenever it changes. Either applies
/// only while connected, and only the local character is affected:
/// <list type="bullet">
/// <item>Damage taken: <see cref="HeroController.TakeDamage"/> is detoured to scale the damage amount.</item>
/// <item>Hazard protection: while a protected hazard hit is processed, <see cref="PlayerData.TakeHealth"/> is skipped
/// and <see cref="HeroController.WillDamageCauseDeath"/> returns false, so the game still performs its hazard
/// respawn but no health is lost.</item>
/// <item>Invulnerability: <see cref="HeroController.INVUL_TIME"/> is multiplied.</item>
/// <item>Damage dealt: <see cref="HealthManager.TakeDamage"/> is detoured to scale damage of hits from the local
/// hero. Since entity sync applies damage on the attacker's machine (to the host entity when scene host, to the
/// client copy otherwise) and then syncs the HP change, this is correct for both host and non-host.</item>
/// </list>
/// </summary>
internal class ClientDifficultyManager {
    /// <summary>
    /// Binding flags for finding methods to hook.
    /// </summary>
    private const BindingFlags HookFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>
    /// How long after a protected hazard hit health loss is still suppressed, for game code that applies the health
    /// loss in a coroutine instead of synchronously. Any new non-hazard hit ends this window immediately.
    /// </summary>
    private const float HazardProtectionWindowSeconds = 1f;

    /// <summary>
    /// The hazard types that are considered environmental hazards that respawn the player, and thus are covered by
    /// <see cref="DifficultyProfile.HazardProtection"/>.
    /// </summary>
    private static readonly HashSet<HazardType> ProtectedHazards = [
        HazardType.SPIKES,
        HazardType.ACID,
        HazardType.LAVA,
        HazardType.PIT,
        HazardType.SINK,
        HazardType.RESPAWN_PIT,
        HazardType.COAL_SPIKES
    ];

    /// <summary>
    /// Function to obtain the username of the local player for logging.
    /// </summary>
    private readonly Func<string?> _usernameFunc;

    /// <summary>
    /// The mod settings that store the profile.
    /// </summary>
    private readonly ModSettings _modSettings;

    /// <summary>
    /// The net client for sending the profile to the server.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// Whether the hooks are registered, i.e. we are connected to a server and the profile is applied.
    /// </summary>
    private bool _active;

    /// <summary>
    /// Whether the server has a world open: the profile then comes from the character, the own setting does not count.
    /// </summary>
    private bool _worldOpen;

    /// <summary>
    /// The hooks that are registered while connected.
    /// </summary>
    private readonly List<Hook> _hooks = [];

    /// <summary>
    /// The currently active profile.
    /// </summary>
    private DifficultyProfile _profile = new();

    /// <summary>
    /// Whether a protected hazard hit is currently being processed synchronously.
    /// </summary>
    private bool _inProtectedHazardHit;

    /// <summary>
    /// Unscaled time until which health loss is still suppressed after a protected hazard hit.
    /// </summary>
    private float _hazardProtectionUntil;

    /// <summary>
    /// The hazard type of the last protected hazard hit, for logging suppressed health loss.
    /// </summary>
    private HazardType _lastProtectedHazard;

    /// <summary>
    /// The hero controller instance for which <see cref="_baseInvulnerabilityTime"/> was recorded.
    /// </summary>
    private HeroController? _invulnerabilityOwner;

    /// <summary>
    /// The original value of <see cref="HeroController.INVUL_TIME"/> of <see cref="_invulnerabilityOwner"/>.
    /// </summary>
    private float _baseInvulnerabilityTime;

    public ClientDifficultyManager(Func<string?> usernameFunc, ModSettings modSettings, NetClient netClient) {
        _usernameFunc = usernameFunc;
        _modSettings = modSettings;
        _netClient = netClient;

        _modSettings.ChangedEvent += OnModSettingsChanged;
    }

    /// <summary>
    /// Register the game hooks. Without a world, apply the profile from the mod settings and send it to the server.
    /// Called after connecting to a server.
    /// </summary>
    /// <param name="worldOpen">Whether the server has a world open.</param>
    public void RegisterHooks(bool worldOpen) {
        _worldOpen = worldOpen;
        AddHook(
            typeof(HeroController),
            nameof(HeroController.TakeDamage),
            HeroControllerOnTakeDamage,
            typeof(GameObject), typeof(CollisionSide), typeof(int), typeof(HazardType), typeof(DamagePropertyFlags),
            typeof(bool)
        );
        AddHook(
            typeof(HeroController),
            nameof(HeroController.WillDamageCauseDeath),
            HeroControllerOnWillDamageCauseDeath,
            typeof(int)
        );
        AddHook(
            typeof(PlayerData),
            nameof(PlayerData.TakeHealth),
            PlayerDataOnTakeHealth,
            typeof(int), typeof(bool), typeof(bool)
        );
        AddHook(
            typeof(HealthManager),
            nameof(HealthManager.TakeDamage),
            HealthManagerOnTakeDamage,
            typeof(HitInstance)
        );

        CustomHooks.HeroControllerStartAction += ApplyInvulnerabilityTime;

        _active = true;
        // Unmodified until the character is picked
        if (_worldOpen) return;

        TestEventLog.Log(
            "difficulty_set",
            ("player", _usernameFunc()),
            ("source", "connect"),
            ("profile", _modSettings.Difficulty.ToLogObject())
        );
        ApplyProfile(false);
    }

    /// <summary>
    /// Deregister the game hooks and reset the profile to default. Called when disconnecting from a server, so that
    /// single player is never affected.
    /// </summary>
    public void DeregisterHooks() {
        foreach (var hook in _hooks) {
            hook.Dispose();
        }

        _hooks.Clear();

        CustomHooks.HeroControllerStartAction -= ApplyInvulnerabilityTime;

        _active = false;
        _worldOpen = false;
        _profile = new DifficultyProfile();
        _inProtectedHazardHit = false;
        _hazardProtectionUntil = 0f;
        RestoreInvulnerabilityTime();
    }

    /// <summary>
    /// Callback for when a mod setting changed. Applies and re-sends the difficulty profile while connected.
    /// </summary>
    /// <param name="name">The name of the changed setting.</param>
    private void OnModSettingsChanged(string name) {
        if (name != nameof(ModSettings.Difficulty) || !_active || _worldOpen) {
            return;
        }

        ApplyProfile(true);
    }

    /// <summary>
    /// The profile of the character, from the pick or changed by an admin. Only with a world open.
    /// </summary>
    /// <param name="profile">What the server says.</param>
    /// <param name="announce">Whether to announce the change in chat.</param>
    public void SetCharacterProfile(DifficultyProfile profile, bool announce) {
        if (!_active || !_worldOpen) return;

        _profile = profile.Clone();
        ApplyInvulnerabilityTime();
        Logger.Info($"Applied the character's difficulty: {_profile.ToDisplayString()}");
        TestEventLog.Log(
            "difficulty_applied",
            ("player", _usernameFunc()),
            ("source", "character"),
            ("profile", _profile.ToLogObject())
        );

        if (announce) {
            UiManager.InternalChatBox.AddMessage(Texts.Get("chat_news.difficulty_of_character", ("preset", _profile.Preset)));
        }
    }

    /// <summary>
    /// Apply the profile from the mod settings locally and send it to the server.
    /// </summary>
    /// <param name="announce">Whether to announce the change in chat.</param>
    private void ApplyProfile(bool announce) {
        _profile = _modSettings.Difficulty.Clone();

        ApplyInvulnerabilityTime();

        Logger.Info($"Applied difficulty profile: {_profile.ToDisplayString()}");
        TestEventLog.Log(
            "difficulty_applied",
            ("player", _usernameFunc()),
            ("profile", _profile.ToLogObject())
        );

        if (announce) {
            UiManager.InternalChatBox.AddMessage(Texts.Get("chat_news.difficulty_now", ("preset", _profile.Preset)));
        }

        if (_netClient.IsConnected) {
            _netClient.UpdateManager.SetPacketData(
                ServerUpdatePacketId.DifficultyProfile,
                new DifficultyProfileUpdate { Profile = _profile.Clone() }
            );
        }
    }

    /// <summary>
    /// Apply the invulnerability multiplier to the current hero controller, recording the base value the first time
    /// a hero controller instance is seen.
    /// </summary>
    private void ApplyInvulnerabilityTime() {
        var heroController = HeroController.SilentInstance;
        if (heroController == null) {
            return;
        }

        if (_invulnerabilityOwner != heroController) {
            _invulnerabilityOwner = heroController;
            _baseInvulnerabilityTime = heroController.INVUL_TIME;
        }

        heroController.INVUL_TIME = _baseInvulnerabilityTime * _profile.InvulnerabilityMultiplier;
    }

    /// <summary>
    /// Restore the original invulnerability time on the hero controller, if we changed it.
    /// </summary>
    private void RestoreInvulnerabilityTime() {
        if (_invulnerabilityOwner != null) {
            _invulnerabilityOwner.INVUL_TIME = _baseInvulnerabilityTime;
        }

        _invulnerabilityOwner = null;
    }

    /// <summary>
    /// Detour for <see cref="HeroController.TakeDamage"/> that applies damage scaling and hazard protection.
    /// </summary>
    private void HeroControllerOnTakeDamage(
        Action<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool> orig,
        HeroController self,
        GameObject go,
        CollisionSide damageSide,
        int damageAmount,
        HazardType hazardType,
        DamagePropertyFlags damagePropertyFlags,
        bool playWoundAudio
    ) {
        if (_profile.IsDefault) {
            // No modification, but still log the hit so tests can check normal damage too
            var defaultPlayerData = PlayerData.instance;
            var defaultHpBefore = defaultPlayerData?.health ?? -1;
            var defaultCanTakeDamage = self.CanTakeDamage();

            orig(self, go, damageSide, damageAmount, hazardType, damagePropertyFlags, playWoundAudio);

            if (damageAmount > 0 && defaultCanTakeDamage) {
                LogDamageTaken(
                    go, damageAmount, damageAmount, hazardType, false, defaultHpBefore, defaultPlayerData?.health ?? -1
                );
            }

            return;
        }

        // Make sure the invulnerability time is applied before the game starts the invulnerability coroutine
        if (_invulnerabilityOwner != self) {
            ApplyInvulnerabilityTime();
        }

        var playerData = PlayerData.instance;
        var hpBefore = playerData?.health ?? -1;
        var canTakeDamage = self.CanTakeDamage();
        // Hazards are processed by the game even while the hero is invulnerable (e.g. right after another hit), as
        // long as no hazard death/respawn is already in progress
        var wasInHazardDeath = self.cState.hazardDeath;

        var isProtectedHazard = _profile.HazardProtection && ProtectedHazards.Contains(hazardType);
        var appliedDamage = _profile.ApplyDamageTaken(damageAmount);

        if (isProtectedHazard) {
            // Still pass a positive damage amount, since the game skips hits of zero damage entirely (including the
            // hazard respawn), and suppress the actual health loss instead
            _inProtectedHazardHit = true;
            _hazardProtectionUntil = Time.unscaledTime + HazardProtectionWindowSeconds;
            _lastProtectedHazard = hazardType;
        } else {
            _hazardProtectionUntil = 0f;
        }

        try {
            orig(self, go, damageSide, appliedDamage, hazardType, damagePropertyFlags, playWoundAudio);
        } finally {
            _inProtectedHazardHit = false;
        }

        if (damageAmount <= 0) {
            return;
        }

        if (!canTakeDamage && !(isProtectedHazard && !wasInHazardDeath)) {
            return;
        }

        LogDamageTaken(
            go,
            damageAmount,
            isProtectedHazard ? 0 : appliedDamage,
            hazardType,
            isProtectedHazard,
            hpBefore,
            playerData?.health ?? -1
        );
    }

    /// <summary>
    /// Log the test event <c>damage_taken</c>.
    /// </summary>
    private void LogDamageTaken(
        GameObject? go, int raw, int applied, HazardType hazardType, bool isProtected, int hpBefore, int hpAfter
    ) {
        // Names what hurt, with its parent: a child is often just "Damager"
        var parent = go == null ? null : go.transform.parent;
        TestEventLog.Log(
            "damage_taken",
            ("source", go == null ? "" : parent == null ? go.name : $"{parent.name}/{go.name}"),
            ("layer", go == null ? -1 : go.layer),
            ("raw", raw),
            ("applied", applied),
            ("hazard", hazardType.ToString()),
            ("protected", isProtected),
            ("hpBefore", hpBefore),
            ("hpAfter", hpAfter),
            ("preset", _profile.Preset)
        );
    }

    /// <summary>
    /// Detour for <see cref="HeroController.WillDamageCauseDeath"/> that prevents a protected hazard hit from being
    /// treated as lethal.
    /// </summary>
    private bool HeroControllerOnWillDamageCauseDeath(
        Func<HeroController, int, bool> orig,
        HeroController self,
        int damageAmount
    ) {
        if (IsHazardProtectionActive()) {
            return false;
        }

        return orig(self, damageAmount);
    }

    /// <summary>
    /// Detour for <see cref="PlayerData.TakeHealth"/> that skips health loss during a protected hazard hit.
    /// </summary>
    private void PlayerDataOnTakeHealth(
        Action<PlayerData, int, bool, bool> orig,
        PlayerData self,
        int amount,
        bool hasBlueHealth,
        bool allowFracturedMaskBreak
    ) {
        if (amount > 0 && IsHazardProtectionActive()) {
            Logger.Debug($"Hazard protection prevented loss of {amount} health");
            TestEventLog.Log(
                "hazard_protected",
                ("hazard", _lastProtectedHazard.ToString()),
                ("amount", amount),
                ("deferred", !_inProtectedHazardHit),
                ("hp", self.health)
            );
            return;
        }

        orig(self, amount, hasBlueHealth, allowFracturedMaskBreak);
    }

    /// <summary>
    /// Whether hazard protection should currently suppress health loss.
    /// </summary>
    private bool IsHazardProtectionActive() {
        if (!_profile.HazardProtection) {
            return false;
        }

        return _inProtectedHazardHit || Time.unscaledTime < _hazardProtectionUntil;
    }

    /// <summary>
    /// Detour for <see cref="HealthManager.TakeDamage"/> that scales damage dealt by the local hero.
    /// </summary>
    private void HealthManagerOnTakeDamage(
        Action<HealthManager, HitInstance> orig,
        HealthManager self,
        HitInstance hitInstance
    ) {
        if (System.Math.Abs(_profile.DamageDealtMultiplier - 1f) < 0.0001f ||
            hitInstance.DamageDealt <= 0 ||
            !IsLocalHeroHit(hitInstance)) {
            orig(self, hitInstance);
            return;
        }

        var rawDamage = hitInstance.DamageDealt;
        var hpBefore = self.hp;
        hitInstance.DamageDealt = _profile.ApplyDamageDealt(rawDamage);

        orig(self, hitInstance);

        TestEventLog.Log(
            "damage_dealt",
            ("target", self.gameObject.name),
            ("raw", rawDamage),
            ("applied", hitInstance.DamageDealt),
            ("hpBefore", hpBefore),
            ("hpAfter", self.hp)
        );
    }

    /// <summary>
    /// Whether the given hit was caused by the local hero (and not by a replicated attack of a remote player).
    /// </summary>
    /// <param name="hitInstance">The hit instance.</param>
    /// <returns>True if the hit is from the local hero, false otherwise.</returns>
    private static bool IsLocalHeroHit(HitInstance hitInstance) {
        if (RemoteAttackComponent.IsRemoteAttack(hitInstance.Source)) {
            return false;
        }

        if (hitInstance.IsHeroDamage) {
            return true;
        }

        var heroController = HeroController.SilentInstance;
        var root = hitInstance.Source.GetHitSourceRoot();
        return heroController != null && root != null && root.gameObject == heroController.gameObject;
    }

    /// <summary>
    /// Create a hook for the given method and store it so that it can be disposed later.
    /// </summary>
    private void AddHook(Type type, string methodName, Delegate detour, params Type[] parameterTypes) {
        var method = type.GetMethod(methodName, HookFlags, null, parameterTypes, null);
        if (method == null) {
            Logger.Error($"Could not find {type.FullName}#{methodName} for difficulty hooks");
            return;
        }

        try {
            _hooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.FullName}#{methodName} for difficulty:\n{e}");
        }
    }
}
