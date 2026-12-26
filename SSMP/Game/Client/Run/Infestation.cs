// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Whoever carries a cocoon that is not full is infested by the one whose cocoon it is, with what the game has for the
/// Cursed crest: the overgrown silk bar with room for 3 silk and the Bind that fails. The crest itself is never equipped
/// and the game is never told so beyond the few calls that draw and run these: conversations, the corpse, saves,
/// achievements and the map stay as they are.
/// </summary>
internal static class Infestation {
    /// <summary>The silk the game allows with the Cursed crest.</summary>
    private const int CursedSilk = 3;

    private const string BindName = "Bind";

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly List<Hook> Hooks = [];

    private static readonly FieldInfo? CursedParent = typeof(SilkSpool).GetField("cursedParent", Members),
        CursedAnimator = typeof(SilkSpool).GetField("cursedAnimator", Members);

    private static readonly List<Renderer> Hidden = [];
    private static Renderer[]? _extender;

    private static bool _ready;

    /// <summary>Whether the bar on the screen is to be infested: the own, or that of who is watched.</summary>
    private static bool _bar;

    private static bool _drawn;

    /// <summary>Whether the own player is infested, and whether only for a try, which costs nothing.</summary>
    private static bool _own, _tried;

    /// <summary>Above 0 while the game is to take the Cursed crest as equipped, and while a save is summed up.</summary>
    private static int _drawing, _saving;

    private static bool _probing;

    private static PlayMakerFSM? _bindFsm;

    /// <summary>The Bind that runs now is an infested one.</summary>
    public static bool Binding { get; private set; }

    public static void Register() {
        _ready = false;
        try {
            // The crest question first: what draws the bar is to ask the hooked one
            Add(Getter(typeof(PlayerData), nameof(PlayerData.IsAnyCursed)), OnIsAnyCursed);
            Add(Getter(typeof(PlayerData), nameof(PlayerData.CurrentSilkMaxBasic)), OnSilkMaxBasic);
            Add(Getter(typeof(PlayerData), nameof(PlayerData.CurrentSilkMax)), OnSilkMax);
            Add(Getter(typeof(SilkSpool), nameof(SilkSpool.BindCost)), OnBindCost);
            Add(typeof(SilkSpool).GetMethod(nameof(SilkSpool.DrawSpool), [typeof(int)]), OnDrawSpool);
            Add(typeof(SilkSpool).GetMethod(nameof(SilkSpool.AddUsing)), OnAddUsing);
            Add(typeof(SilkSpool).GetMethod(nameof(SilkSpool.RemoveUsing)), OnRemoveUsing);
            Add(typeof(SaveStats).GetConstructor([typeof(PlayerData), typeof(SaveGameData)]), OnSaveStats);
            Add(typeof(PlayerDataVariableTest).GetMethod(nameof(PlayerDataVariableTest.OnEnter)), OnCrestTest);
            Add(typeof(HeroController).GetMethod(nameof(HeroController.DamageSelf)), OnDamageSelf);
            Add(
                typeof(HeroController).GetMethod(
                    nameof(HeroController.TakeSilk), [typeof(int), typeof(SilkSpool.SilkTakeSource)]
                ), OnTakeSilk
            );
            Add(typeof(SpawnObjectFromGlobalPool).GetMethod(nameof(SpawnObjectFromGlobalPool.OnEnter)), OnSpawn);
            _ready = true;
        } catch (Exception e) {
            // Without all of them carriers only lose the Bind, as before
            Logger.Error($"Could not hook what infests a carrier:\n{e}");
            DisposeHooks();
        }
    }

    public static void Deregister() {
        Guarded(() => Update(false, false, false, false, false));
        DisposeHooks();
        InfestMetal.Free();
        _ready = Binding = false;
        _bindFsm = null;
    }

    private static void DisposeHooks() {
        foreach (var hook in Hooks) hook.Dispose();
        Hooks.Clear();
    }

    private static MethodInfo? Getter(Type type, string name) =>
        type.GetProperty(name, Members | BindingFlags.Static)?.GetGetMethod(true);

    private static void Add(MethodBase? method, Delegate detour) {
        if (method == null) throw new MissingMethodException(detour.Method.Name);

        Hooks.Add(new Hook(method, detour));
    }

    /// <summary>Once a frame.</summary>
    /// <param name="own">The own player carries a cocoon that is not full.</param>
    /// <param name="tried">The own player only tries it out with <c>/debug looks</c>.</param>
    /// <param name="watching">The display is that of somebody who is watched.</param>
    /// <param name="watched">That one carries a cocoon that is not full.</param>
    /// <param name="world">A world in which somebody can become infested is played.</param>
    public static void Update(bool own, bool tried, bool watching, bool watched, bool world) {
        var on = _ready && LooksSettings.Current.InfestColour != "off";
        _own = on && !watching && (own || tried);
        _tried = !own;
        _bar = on && (watching ? watched : _own);

        var hero = HeroController.SilentInstance;
        // A bind that is over
        if (Binding && BindFsm(hero) is { ActiveStateName: "Idle" }) Binding = false;

        var cameras = GameCameras.SilentInstance;
        var spool = cameras == null ? null : cameras.silkSpool;
        if (spool == null) return;

        var pd = PlayerData.instance;
        // As with the crest: what is over the three is gone. Never that of somebody who is watched
        if (_own && hero != null && pd != null && !pd.UnlockSilkFinalCutscene && pd.silk > pd.CurrentSilkMax) {
            hero.RefreshSilk();
        }

        if (_bar != _drawn) {
            _drawn = _bar;
            spool.DrawSpool();
            TestEventLog.Log(
                "run_infest", ("on", _bar), ("watching", watching), ("tried", _own && _tried), ("silk", pd?.silk)
            );
        }

        var cursed = CursedParent?.GetValue(spool) as GameObject;
        // Ahead of the first cocoon: its pictures take a while to make
        if (on && (world || _bar)) InfestMetal.Prepare(cursed, BindFsm(hero));
        InfestTint.Set(cursed, _bar, false);
        InfestMetal.Watch(LooksSettings.Current.InfestColour);
        HideExtender(spool);
    }

    /// <summary>
    /// The Spool Extender's end of the bar: the game never has it together with the Cursed crest, which has no place for
    /// tools.
    /// </summary>
    private static void HideExtender(SilkSpool spool) {
        if (!_bar) {
            foreach (var renderer in Hidden) {
                if (renderer != null) renderer.enabled = true;
            }

            Hidden.Clear();
            _extender = null;
            return;
        }

        // Looked up once for each time the bar is infested
        _extender ??= spool.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Extender Tool")
                          ?.GetComponentsInChildren<Renderer>(true) ?? [];
        foreach (var renderer in _extender) {
            if (renderer == null) continue;

            if (!renderer.enabled) continue;

            renderer.enabled = false;
            if (!Hidden.Contains(renderer)) Hidden.Add(renderer);
        }
    }

    /// <summary>
    /// Whether <c>CanBind</c> is to stay as the game says: an infested player may start a Bind, which the hero's script
    /// then runs as the failing one. Only that script gets this answer.
    /// </summary>
    public static bool LetsBind() =>
        _probing || _own && FsmExecutionStack.ExecutingFsm is { Name: BindName, ActiveStateName: "Can Bind?" };

    /// <summary>The failing Bind for its own sake, for <c>/debug looks</c>: it costs nothing.</summary>
    public static void TryBind() => Guarded(() => {
        var hero = HeroController.SilentInstance;
        if (!_ready || hero == null || hero.cState.dead || LooksSettings.Current.InfestColour == "off" ||
            BindFsm(hero) is not { ActiveStateName: "Idle" } fsm ||
            fsm.FsmVariables.GetFsmBool("Bind Unbound") is { Value: true }) return;

        _probing = true;
        try {
            if (!hero.CanBind()) return;
        } finally {
            _probing = false;
        }

        Binding = true;
        TintBind(fsm.Fsm);
        // The script's own way into the failing Bind from anywhere
        fsm.SendEvent("FORCE CURSED BIND");
        TestEventLog.Log("run_infest_bind", ("way", "try"), ("state", fsm.ActiveStateName));
    });

    private static PlayMakerFSM? BindFsm(HeroController? hero) {
        if (_bindFsm == null && hero != null) {
            _bindFsm = hero.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == BindName);
        }

        return _bindFsm;
    }

    private static void TintBind(HutongGames.PlayMaker.Fsm fsm) =>
        InfestTint.Set(fsm.Variables.GetFsmGameObject("Cursed Bind")?.Value, Binding);

    private static bool InBind() => Binding && FsmExecutionStack.ExecutingFsm is { Name: BindName };

    private static bool OnIsAnyCursed(Func<PlayerData, bool> orig, PlayerData self) => _drawing > 0 || orig(self);

    private static int OnSilkMaxBasic(Func<PlayerData, int> orig, PlayerData self) =>
        _bar && _saving == 0 && !self.UnlockSilkFinalCutscene ? CursedSilk : orig(self);

    private static int OnSilkMax(Func<PlayerData, int> orig, PlayerData self) =>
        _bar && !self.UnlockSilkFinalCutscene ? CursedSilk : orig(self);

    private static float OnBindCost(Func<float> orig) => _bar ? float.MaxValue : orig();

    private static void OnDrawSpool(Action<SilkSpool, int> orig, SilkSpool self, int maxOffset) {
        if (!_bar) {
            orig(self, maxOffset);
            return;
        }

        _drawing++;
        try {
            orig(self, maxOffset);
        } finally {
            _drawing--;
        }
    }

    private static bool OnAddUsing(
        Func<SilkSpool, SilkSpool.SilkUsingFlags, int, bool> orig, SilkSpool self, SilkSpool.SilkUsingFlags flags,
        int amount
    ) {
        var result = orig(self, flags, amount);
        Bob(self, "Spool Cursed Bobbing");
        return result;
    }

    private static bool OnRemoveUsing(
        Func<SilkSpool, SilkSpool.SilkUsingFlags, int, bool> orig, SilkSpool self, SilkSpool.SilkUsingFlags flags,
        int amount
    ) {
        var result = orig(self, flags, amount);
        Bob(self, "Spool Cursed");
        return result;
    }

    private static void Bob(SilkSpool spool, string clip) {
        if (_bar && CursedAnimator?.GetValue(spool) is tk2dSpriteAnimator animator && animator != null &&
            animator.isActiveAndEnabled) {
            animator.Play(clip);
        }
    }

    /// <summary>The summary on the save slot keeps the own spool.</summary>
    private static void OnSaveStats(
        Action<SaveStats, PlayerData, SaveGameData> orig, SaveStats self, PlayerData playerData,
        SaveGameData saveGameData
    ) {
        _saving++;
        try {
            orig(self, playerData, saveGameData);
        } finally {
            _saving--;
        }
    }

    /// <summary>
    /// The script of the Bind asks twice whether the Cursed crest is worn: before it asks for enough silk, and before it
    /// starts. The first answer holds for both.
    /// </summary>
    private static void OnCrestTest(Action<PlayerDataVariableTest> orig, PlayerDataVariableTest self) {
        if (self.Fsm is { Name: BindName } fsm && self.VariableName?.Value == "IsAnyCursed") {
            var first = self.State.Name == "Can Bind?";
            if (first) {
                Binding = _own;
                TintBind(fsm);
                // The script leaves before it would reset this
                if (Binding && fsm.Variables.GetFsmBool("Used Reserve Bind") is { } reserve) reserve.Value = false;
            }

            if (Binding && (first || self.State.Name == "Do Bind")) {
                if (!first) TestEventLog.Log("run_infest_bind", ("way", "button"));
                fsm.Event(self.IsExpectedEvent);
                self.Finish();
                return;
            }
        }

        orig(self);
    }

    private static void OnDamageSelf(Action<HeroController, int> orig, HeroController self, int amount) {
        // The game's takes a mask and all silk. Here it only shows why she cannot Bind: carrying is hard enough
        if (!InBind()) orig(self, amount);
    }

    private static void OnTakeSilk(
        Action<HeroController, int, SilkSpool.SilkTakeSource> orig, HeroController self, int amount,
        SilkSpool.SilkTakeSource source
    ) {
        if (source == SilkSpool.SilkTakeSource.Curse && InBind()) return;

        orig(self, amount, source);
    }

    private static void OnSpawn(Action<SpawnObjectFromGlobalPool> orig, SpawnObjectFromGlobalPool self) {
        orig(self);
        if (self.Fsm is { Name: BindName } && self.State.Name == "Cursed Damage") {
            InfestTint.Set(self.storeObject?.Value, Binding);
        }
    }

    private static void Guarded(Action action) {
        try {
            action();
        } catch (Exception e) {
            Logger.Error($"The infestation failed:\n{e}");
        }
    }
}
