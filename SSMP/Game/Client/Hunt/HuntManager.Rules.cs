// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Hunt;

/// <summary>
/// The rules of the teams: what hunters cannot do and what they are given, what runners report and earn, benches and
/// damage between players.
/// </summary>
internal partial class HuntManager {
    private const float SilkSeconds = 2f;

    /// <summary>Seconds of protection after resting, talking, riding or changing rooms.</summary>
    private const float ProtectSeconds = 1.5f;

    private const float BenchProtectSeconds = 5f;
    private const float BenchProtectEvery = 60f;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly List<Hook> _ruleHooks = [];

    /// <summary>What this runner has told the server of since the character was loaded.</summary>
    private readonly HashSet<string> _told = [];

    private int _endingsTold;
    private float _nextSilk;
    private float _protectedUntil;
    private float _benchProtectedUntil;
    private float _benchProtectedAt = float.NegativeInfinity;
    private bool _sitting;
    private int _healthAway;

    private void ResetRuleState() {
        _told.Clear();
        _endingsTold = 0;
        _sitting = false;
        _protectedUntil = _benchProtectedUntil = 0f;
        _benchProtectedAt = float.NegativeInfinity;
        _healthAway = 0;
    }

    private void RegisterRuleHooks() {
        Add(typeof(InteractableBase), nameof(InteractableBase.QueueInteraction), OnInteraction);
        Add(typeof(CollectableItemPickup), "DoPickup", OnPickup);
        Add(typeof(CollectableItemPickup), "DoPickupInstant", OnPickup);
        Add(typeof(Lever), nameof(Lever.Hit), OnLever);
        Add(typeof(Lever_tk2d), nameof(Lever_tk2d.Hit), OnLeverTk2d);
        Add(typeof(PlayerData), nameof(PlayerData.AddGeo), OnAddCurrency);
        Add(typeof(PlayerData), nameof(PlayerData.AddShards), OnAddCurrency);
        Add(typeof(HeroController), nameof(HeroController.TakeDamage), OnTakeDamage, [
            typeof(GameObject), typeof(CollisionSide), typeof(int), typeof(HazardType), typeof(DamagePropertyFlags),
            typeof(bool)
        ]);
    }

    private void DeregisterRuleHooks() {
        foreach (var hook in _ruleHooks) hook.Dispose();
        _ruleHooks.Clear();
    }

    private void Add(Type type, string name, Delegate detour, Type[]? parameters = null) {
        try {
            var method = parameters != null
                ? type.GetMethod(name, Members, null, parameters, null)
                : type.GetMethod(name, Members);
            if (method == null) {
                Logger.Error($"Could not find {type.Name}.{name} for Manhunt");
                return;
            }

            _ruleHooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.Name}.{name} for Manhunt:\n{e}");
        }
    }

    #region Hunters leave the world alone

    /// <summary>
    /// Doors and benches work for hunters. Everything else that is used with a button (people, shops, boards, things to
    /// take or read, memories) does not.
    /// </summary>
    private void OnInteraction(Action<InteractableBase> orig, InteractableBase self) {
        if (Hunter && self is not TransitionPoint &&
            !self.GetComponentsInParent<PlayMakerFSM>(true).Any(f => f.FsmName == "Bench Control")) {
            TestEventLog.Log("hunt_blocked", ("what", "interaction"), ("object", self.name));
            return;
        }

        orig(self);
    }

    private void OnPickup(Action<CollectableItemPickup> orig, CollectableItemPickup self) {
        if (!Hunter) orig(self);
    }

    private IHitResponder.HitResponse OnLever(Func<Lever, HitInstance, IHitResponder.HitResponse> orig, Lever self, HitInstance hit) =>
        Hunter ? IHitResponder.Response.None : orig(self, hit);

    private IHitResponder.HitResponse OnLeverTk2d(
        Func<Lever_tk2d, HitInstance, IHitResponder.HitResponse> orig, Lever_tk2d self, HitInstance hit
    ) => Hunter ? IHitResponder.Response.None : orig(self, hit);

    #endregion

    #region Damage between players

    /// <summary>The player whose attack or body this is, null for anything of the room.</summary>
    private ushort? PlayerOf(GameObject go) {
        foreach (var player in _playerData.Values) {
            if (player.PlayerContainer != null && go.transform.IsChildOf(player.PlayerContainer.transform)) {
                return player.Id;
            }
        }

        return null;
    }

    private void OnTakeDamage(
        Action<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool> orig,
        HeroController self, GameObject go, CollisionSide side, int amount, HazardType hazard,
        DamagePropertyFlags flags, bool sound
    ) {
        // Decided: nobody can die or be hurt any more
        if (Active && _link.IsDecided) return;

        if (Active && go != null) {
            var by = PlayerOf(go);
            var ofPlayer = by != null || RemoteAttackComponent.IsRemoteAttack(go);
            if (ofPlayer) {
                if (IsProtected) return;

                amount = HuntRules.Damage(_link.Rules, amount);
            }

            var health = PlayerData.instance.health + PlayerData.instance.healthBlue;
            // Before the game: a death happens inside of it
            if (ofPlayer) {
                _attacker = by;
                _attackedAt = Time.unscaledTime;
            }

            var alive = !self.cState.dead && _life == Life.Alive;
            _cause = ofPlayer ? "player" : hazard.ToString();
            orig(self, go, side, amount, hazard, flags, sound);
            // A death fills the health again before this goes on
            var hit = PlayerData.instance.health + PlayerData.instance.healthBlue < health ||
                      alive && (self.cState.dead || _life != Life.Alive);
            if (by is { } attacker && hit &&
                _link.TeamOf(attacker) != Team) {
                OnAction(new HuntAction { Kind = HuntActionKind.HitTaken, By = attacker });
            }

            return;
        }

        orig(self, go!, side, amount, hazard, flags, sound);
    }

    private bool IsProtected => Time.unscaledTime < _protectedUntil || Time.unscaledTime < _benchProtectedUntil;

    private void Protect() => _protectedUntil = Time.unscaledTime + ProtectSeconds;

    private void UpdateProtection(HeroController hero, bool sitting) {
        // Attacking ends it
        if (hero.cState.attacking) {
            _protectedUntil = _benchProtectedUntil = 0f;
            return;
        }

        if (sitting) {
            if (!_sitting && Time.unscaledTime - _benchProtectedAt >= BenchProtectEvery) {
                _benchProtectedAt = Time.unscaledTime;
                _benchProtectedUntil = Time.unscaledTime + BenchProtectSeconds;
            }

            return;
        }

        _benchProtectedUntil = 0f;
        var gameManager = global::GameManager.instance;
        if (_sitting || gameManager.IsInSceneTransition || !hero.cState.dead && !hero.acceptingInput &&
            !gameManager.isPaused) {
            Protect();
        }
    }

    #endregion

    private void OnAddCurrency(Action<PlayerData, int> orig, PlayerData self, int amount) {
        if (Active && Team == HuntTeam.Runner && amount > 0) {
            amount = (int) System.Math.Min(int.MaxValue / 2L, amount * (long) _link.Rules.HuntCurrencyPercent / 100);
        }

        orig(self, amount);
    }

    private void UpdateRules() {
        var hero = HeroController.SilentInstance;
        if (hero == null || _link.Status == null || _spectator.IsActive) return;

        var pd = PlayerData.instance;
        var sitting = pd.atBench && _life == Life.Alive;
        UpdateProtection(hero, sitting);

        // A bench that does not heal this team: what was there before stays
        if (!sitting) {
            // Not on the way onto the bench, which may heal before the game calls it sitting
            if (hero.acceptingInput) _healthAway = pd.health;
        } else if (!HuntRules.BenchHeals(_link.Rules, Team) && _healthAway > 0 && pd.health > _healthAway) {
            pd.health = _healthAway;
            EventRegister.SendEvent(EventRegisterEvents.HealthUpdate);
        }

        _sitting = sitting;

        // Never more health than masks, also where nothing else looks, as between two rooms
        if (Team == HuntTeam.Hunter && pd.health > pd.CurrentMaxHealth) {
            TestEventLog.Log("hunt_clamped", ("health", pd.health), ("max", pd.CurrentMaxHealth));
            pd.health = pd.CurrentMaxHealth;
            Run.HealthDisplay.RefreshWhenBack();
        }

        if (Team == HuntTeam.Runner) {
            Tell(pd);
        } else if (Team == HuntTeam.Hunter && InRoom()) {
            Grow(hero, pd);
            if (_life == Life.Alive && !_held && !pd.atBench && Time.unscaledTime >= _nextSilk) {
                _nextSilk = Time.unscaledTime + SilkSeconds;
                if (pd.silk < pd.CurrentSilkMax) hero.AddSilk(1, false);
            }
        }
    }

    /// <summary>A runner tells of abilities, upgrades and endings.</summary>
    private void Tell(PlayerData pd) {
        foreach (var id in HuntRules.Gained(pd.GetBool, pd.nailUpgrades, pd.maxHealthBase)) {
            if (_told.Add(id)) Send(HuntActionKind.Gained, id);
        }

        var endings = (int) pd.CompletedEndings;
        for (var flag = 1; flag <= endings; flag <<= 1) {
            if ((endings & flag) == 0 || (_endingsTold & flag) != 0) continue;

            _endingsTold |= flag;
            OnAction(new HuntAction { Kind = HuntActionKind.Ending, Amount = flag });
        }
    }

    /// <summary>A hunter gets what the runners have gained, also what was gained before they joined.</summary>
    private void Grow(HeroController hero, PlayerData pd) {
        var masks = pd.maxHealthBase;
        GiveHunter(pd);
        if (pd.maxHealthBase == masks) return;

        hero.CharmUpdate();
        pd.health = pd.CurrentMaxHealth;
        Run.HealthDisplay.RefreshWhenBack();
        TestEventLog.Log("hunt_grown", ("masks", pd.maxHealthBase));
    }

    private void GiveHunter(PlayerData pd) {
        var rules = _link.Rules;
        var gained = rules.HuntShareAbilities ? _link.Status?.Abilities ?? [] : [];
        foreach (var id in gained) {
            if (!HuntRules.Abilities.Contains(id) || pd.GetBool(id)) continue;

            pd.SetBool(id, true);
            TestEventLog.Log("hunt_gained", ("ability", id));
        }

        var masks = HuntRules.HunterMasks(rules, gained);
        // Both, also when only one of them is off
        pd.maxHealthBase = pd.maxHealth = masks;
        pd.health = System.Math.Min(pd.health, masks);
    }

    /// <summary>The data of the character before the game loads it.</summary>
    private void OnLoading(PlayerData pd) {
        if (_worldSession.Gamemode != Gamemode.Manhunt || Team != HuntTeam.Hunter) return;

        var fresh = pd.playTime <= 0f;
        GiveHunter(pd);
        if (fresh) pd.health = pd.maxHealth;
    }
}
