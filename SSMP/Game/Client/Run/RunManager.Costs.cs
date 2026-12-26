// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>
/// What a revival costs for good (lost masks, weaker Bind) and what carrying a cocoon takes away (Bind, fast travel,
/// silk).
/// </summary>
internal partial class RunManager {
    /// <summary>Kept among the wishes, which the game ignores: they travel with the save of the character.</summary>
    private const string CountedMarker = "SSMP masks counted";

    private const string LostMarker = "SSMP masks lost";

    /// <summary>One Bind heals in one go, or in single masks right after each other.</summary>
    private const float BindSeconds = 1f;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly List<Hook> _costHooks = [];

    private float _bindCutAt = float.NegativeInfinity;

    private void RegisterCostHooks() {
        Add(typeof(HeroController), nameof(HeroController.CharmUpdate), OnCharmUpdate);
        Add(typeof(PlayerData), nameof(PlayerData.AddToMaxHealth), OnAddToMaxHealth);
        Add(typeof(HeroController), nameof(HeroController.CanBind), OnCanBind);
        Add(typeof(HeroController), nameof(HeroController.AddHealth), OnAddHealth);
        Add(typeof(HeroController), nameof(HeroController.GetRageModeHealCap), OnHealCap);
        Add(typeof(HeroController), nameof(HeroController.GetWitchHealCap), OnHealCap);
        Add(typeof(HeroRegenGainHealth), nameof(HeroRegenGainHealth.OnEnter), OnRegenHealth);
        Add(typeof(HeroController), nameof(HeroController.SilkGain), OnSilkGain, typeof(HitInstance));
        Add(typeof(PlayerData), nameof(PlayerData.TakeHealth), OnTakeHealth);
        Add(typeof(OpenFastTravelUI), nameof(OpenFastTravelUI.OnEnter), OnOpenBellway);
        Add(typeof(OpenTubeTravelMap), nameof(OpenTubeTravelMap.OnEnter), OnOpenVentrica);
    }

    private void DeregisterCostHooks() {
        foreach (var hook in _costHooks) hook.Dispose();
        _costHooks.Clear();
    }

    private void Add(Type type, string name, Delegate detour, params Type[] parameters) {
        try {
            var method = parameters.Length > 0
                ? type.GetMethod(name, Members, null, parameters, null)
                : type.GetMethod(name, Members);
            if (method == null) {
                Logger.Error($"Could not find {type.Name}.{name} for Steel Soul");
                return;
            }

            _costHooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.Name}.{name} for Steel Soul:\n{e}");
        }
    }

    #region Lost masks

    /// <summary>
    /// The maximum masks of the character without the lost ones. Never <c>maxHealthBase</c>: the game derives mask
    /// progress, achievements and completion from it.
    /// </summary>
    private void ApplyMasks() {
        if (!Active || _mine == null || PlayerData.instance is not { } pd) return;

        var counted = pd.QuestCompletionData.GetData(CountedMarker);
        var lost = pd.QuestCompletionData.GetData(LostMarker);
        if (_mine.LostMasks > counted.CompletedCount) {
            lost.CompletedCount = RunRules.Lost(
                pd.maxHealthBase, lost.CompletedCount, counted.CompletedCount, _mine.LostMasks
            );
            counted.CompletedCount = _mine.LostMasks;
            pd.QuestCompletionData.SetData(CountedMarker, counted);
            pd.QuestCompletionData.SetData(LostMarker, lost);
        }

        var max = RunRules.MaxMasks(pd.maxHealthBase, lost.CompletedCount);
        if (pd.maxHealth == max) return;

        pd.maxHealth = max;
        pd.health = System.Math.Min(pd.health, pd.CurrentMaxHealth);
        TestEventLog.Log(
            "run_masks", ("max", max), ("base", pd.maxHealthBase), ("lost", lost.CompletedCount),
            ("serverLost", _mine.LostMasks)
        );
        HealthDisplay.RefreshWhenBack();
    }

    /// <summary>Should the count have come later than the game's last <c>CharmUpdate</c>.</summary>
    private void UpdateMasks() {
        if (_phase != Phase.Playing || HeroController.SilentInstance == null) return;

        ApplyMasks();
    }

    private void OnCharmUpdate(Action<HeroController> orig, HeroController self) {
        orig(self);
        Guarded("masks", ApplyMasks);
    }

    private void OnAddToMaxHealth(Action<PlayerData, int> orig, PlayerData self, int amount) {
        orig(self, amount);
        Guarded("masks", () => {
            ApplyMasks();
            self.health = self.CurrentMaxHealth;
        });
    }

    #endregion

    #region Bind

    private bool Weakened => Active && _mine != null && RunRules.BindWeakened(Rules, _mine.Revivals);

    private bool OnCanBind(Func<HeroController, bool> orig, HeroController self) {
        var can = orig(self);
        // An infested carrier starts the game's failing Bind
        if (can && Infestation.LetsBind()) return true;

        // Only while one of the carried cocoons still wants silk
        if (!can || !Active || Rules.CarrierCanBind || Carried.All(Filled)) return can;

        return false;
    }

    /// <summary>A Bind's own healing: the script of the hero's Bind asks for it.</summary>
    private static bool IsBindScript(HutongGames.PlayMaker.Fsm? fsm) => fsm is { Name: "Bind" };

    private void OnAddHealth(Action<HeroController, int> orig, HeroController self, int amount) {
        // Two crests heal by their hits, which their caps weaken
        if (amount > 0 && Weakened && IsBindScript(FsmExecutionStack.ExecutingFsm) &&
            !GlobalSettings.Gameplay.WarriorCrest.IsEquipped && !GlobalSettings.Gameplay.WitchCrest.IsEquipped &&
            Time.time - _bindCutAt > BindSeconds) {
            _bindCutAt = Time.time;
            TestEventLog.Log("run_bind_penalty", ("way", "heal"), ("amount", amount));
            if (--amount == 0) return;
        }

        orig(self, amount);
    }

    private void OnRegenHealth(Action<HeroRegenGainHealth> orig, HeroRegenGainHealth self) {
        var amount = self.ExtraHealthAmount?.Value ?? 0;
        if (amount <= 0 || !Weakened || !IsBindScript(self.Fsm) || Time.time - _bindCutAt <= BindSeconds) {
            orig(self);
            return;
        }

        _bindCutAt = Time.time;
        TestEventLog.Log("run_bind_penalty", ("way", "regen"), ("amount", amount));
        self.ExtraHealthAmount!.Value = amount - 1;
        try {
            orig(self);
        } finally {
            self.ExtraHealthAmount.Value = amount;
        }
    }

    private int OnHealCap(Func<HeroController, int> orig, HeroController self) {
        var cap = orig(self);
        return Weakened ? System.Math.Max(0, cap - 1) : cap;
    }

    #endregion

    #region Carrying

    /// <summary>Needle hits fill the carried cocoon instead of the own spool.</summary>
    private void OnSilkGain(Action<HeroController, HitInstance> orig, HeroController self, HitInstance hit) {
        var gives = hit.SilkGeneration == HitSilkGeneration.Full ||
                    hit.SilkGeneration == HitSilkGeneration.FirstHit && hit.IsFirstHit;
        if (gives && TryFill(hit)) return;

        orig(self, hit);
    }

    private void OnTakeHealth(
        Action<PlayerData, int, bool, bool> orig, PlayerData self, int amount, bool hasBlueHealth, bool breakMask
    ) {
        // The hurt of a failed Bind never takes the last mask: a press must not end a Steel Soul character
        if (Infestation.HurtingItself) {
            amount = System.Math.Min(amount, System.Math.Max(0, self.health + self.healthBlue - 1));
            TestEventLog.Log("run_infest_hurt", ("amount", amount), ("health", self.health));
        }

        orig(self, amount, hasBlueHealth, breakMask);
        if (Infestation.HurtingItself) return;

        // A hit that kills spills nothing of its own: the death halves the cocoon
        if (amount > 0 && self.health > 0) Guarded("hit", OnCarrierHit);
    }

    private void OnOpenBellway(Action<OpenFastTravelUI> orig, OpenFastTravelUI self) {
        if (!BlocksTravel("bellway")) {
            orig(self);
            return;
        }

        // As the script goes on when the map is closed without a choice
        self.Fsm.Event(self.ClosedEvent);
        self.Finish();
    }

    private void OnOpenVentrica(Action<OpenTubeTravelMap> orig, OpenTubeTravelMap self) {
        if (!BlocksTravel("ventrica")) {
            orig(self);
            return;
        }

        self.Fsm.Event(self.ClosedEvent);
        self.Finish();
    }

    private bool BlocksTravel(string way) {
        if (!Active || Carried.Count == 0) return false;

        Reply("You cannot travel while you carry a cocoon.");
        TestEventLog.Log("run_travel_blocked", ("way", way));
        return true;
    }

    /// <summary>Why <c>/return</c> is not possible now, or null.</summary>
    public string? NoReturn() =>
        !Active ? null
        : IsOut ? "The dead cannot return"
        : Carried.Count > 0 ? "You cannot return while you carry a cocoon"
        : null;

    #endregion

    private static void Guarded(string what, Action action) {
        try {
            action();
        } catch (Exception e) {
            Logger.Error($"Steel Soul failed at {what}:\n{e}");
        }
    }
}
