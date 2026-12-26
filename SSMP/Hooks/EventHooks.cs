// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-11-15: Added a GameManager.SaveGame hook and event
// 2026-12-19 to 2026-12-21: Menu-return hooks: duplicate guard, hero protection, held-back loads, slot 0 block
// 2026-12-22 to 2026-12-24: Language hooks no longer stack; return and save can be replaced or delayed
// 2026-12-23: Map icon hook moved to also cover the quick map; added an overview map hook
// 2026-12-23 to 2026-12-25: A death can be made non-lethal or replaced (duels, downed state)
// 2026-12-25: Guards act only in a session; a failing handler no longer skips the game's own method

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using SSMP.Logging;
using TeamCherry.Localization;

// ReSharper disable NotAccessedField.Local

namespace SSMP.Hooks;

/// <summary>
/// Static class that exposes simple to subscribe to events by using MonoDetour for the underlying hooking
/// functionality.
/// </summary>
public static class EventHooks {
    /// <summary>
    /// The binding flags for obtaining certain types for hooking.
    /// </summary>
    private const BindingFlags BindingFlags = System.Reflection.BindingFlags.Public |
                                              System.Reflection.BindingFlags.NonPublic |
                                              System.Reflection.BindingFlags.Instance;

    /// <summary>
    /// Hook for UIManager.Awake.
    /// </summary>
    private static Hook? _uiManagerAwakeHook;

    /// <summary>
    /// Hook for UIManager.SetState.
    /// </summary>
    private static Hook? _uiManagerSetStateHook;

    /// <summary>
    /// Hook for UIManager.UIGoToMainMenu.
    /// </summary>
    private static Hook? _uiManagerUIGoToMainMenuHook;

    /// <summary>
    /// Hook for UIManager.ReturnToMainMenu.
    /// </summary>
    private static Hook? _uiManagerReturnToMainMenuHook;

    /// <summary>
    /// Hook for Language.Has.
    /// </summary>
    private static Hook? _languageHasHook;

    /// <summary>
    /// Hook for Language.Get.
    /// </summary>
    private static Hook? _languageGetHook;

    /// <summary>
    /// Hook for GameManager.StartNewGame.
    /// </summary>
    private static Hook? _gameManagerStartNewGameHook;

    /// <summary>
    /// Hook for GameManager.ContinueGame.
    /// </summary>
    private static Hook? _gameManagerContinueGameHook;

    /// <summary>
    /// Hook for GameManager.QuitGame.
    /// </summary>
    private static Hook? _gameManagerQuitGameHook;

    /// <summary>
    /// Hook for GameManager.ReturnToMainMenu.
    /// </summary>
    private static Hook? _gameManagerReturnToMainMenuHook;

    /// <summary>
    /// Hook for GameManager.BeginSceneTransition (held back while the game returns to the main menu).
    /// </summary>
    private static Hook? _gameManagerBeginSceneTransitionHook;

    /// <summary>
    /// Hook for ScenePreloader.SpawnPreloader (skipped while the game returns to the main menu).
    /// </summary>
    private static Hook? _scenePreloaderSpawnHook;

    /// <summary>
    /// Hook for GameManager.SaveGame.
    /// </summary>
    private static Hook? _gameManagerSaveGameHook;

    /// <summary>
    /// Hook for tk2dSpriteAnimator.Play.
    /// </summary>
    private static Hook? _spriteAnimatorPlayHook;

    /// <summary>
    /// Hook for tk2dSpriteAnimator.WarpClipToLocalTime.
    /// </summary>
    private static Hook? _spriteAnimatorWarpClipToLocalTimeHook;

    /// <summary>
    /// Hook for tk2dSpriteAnimator.ProcessEvents.
    /// </summary>
    private static Hook? _spriteAnimatorProcessEventsHook;

    /// <summary>
    /// Hook for HeroController.Update.
    /// </summary>
    private static Hook? _heroControllerUpdateHook;

    /// <summary>
    /// Hook for HeroController.Die
    /// </summary>
    private static Hook? _heroControllerDieHook;

    /// <summary>
    /// Hook for HeroControllerUseLavaBell
    /// </summary>
    private static Hook? _heroControllerUseLavaBellHook;

    /// <summary>
    /// Hook for GameMap.PositionCompassAndCorpse.
    /// </summary>
    private static Hook? _gameMapPositionCompassAndCorpseHook;

    /// <summary>
    /// Hook for GameMap.CloseQuickMap.
    /// </summary>
    private static Hook? _gameMapCloseQuickMapHook;

    /// <summary>
    /// Hook for InventoryWideMap.UpdatePositions.
    /// </summary>
    private static Hook? _inventoryWideMapUpdatePositionsHook;

    /// <summary>
    /// Hook for ToolItemManager.SetEquippedCrest.
    /// </summary>
    private static Hook? _toolItemManagerSetEquippedCrestHook;

    /// <summary>
    /// Hook for <see cref="CameraLockArea"/>.<see cref="CameraLockArea.Awake"/>.
    /// </summary>
    private static Hook? _cameraLockAreaAwakeHook;

    /// <summary>
    /// Hooks for InteractableBase.AddInside.
    /// </summary>
    private static readonly Dictionary<Action<ILContext>, ILHook> InteractableBaseAddInsideHooks = new();

    /// <summary>
    /// Hooks for InteractableBase.LocalAddInside.
    /// </summary>
    private static readonly Dictionary<Action<ILContext>, ILHook> InteractableBaseLocalAddInsideHooks = new();

    /// <summary>
    /// Hooks for TransitionPoint.OnTriggerEnter2D.
    /// </summary>
    private static readonly Dictionary<Action<ILContext>, ILHook> TransitionPointOnTriggerEnter2DHooks = new();

    /// <summary>
    /// Hooks for TransitionPoint.OnTriggerStay2D.
    /// </summary>
    private static readonly Dictionary<Action<ILContext>, ILHook> TransitionPointOnTriggerStay2DHooks = new();

    /// <summary>
    /// Event that is called after UIManager.SetState is called.
    /// </summary>
    public static event Action<UIManager, UIState>? UIManagerSetState;

    /// <summary>
    /// Event that is called after UIManager.UIGoToMainMenu is called.
    /// </summary>
    public static event Action? UIManagerUIGoToMainMenu;

    /// <summary>
    /// Event that is called after UIManager.ReturnToMainMenu is called.
    /// </summary>
    public static event Action? UIManagerReturnToMainMenu;

    /// <summary>
    /// Event that is called when Language.Has is called. Can be used to modify the return value of the call.
    /// </summary>
    public static event Func<string, string, bool?>? LanguageHas;

    /// <summary>
    /// Event that is called when Language.Get is called. Can be used to modify the return value of the call.
    /// </summary>
    public static event Func<string, string, string?>? LanguageGet;

    /// <summary>
    /// Event that is called when GameManager.StartNewGame is called.
    /// </summary>
    public static event Action? GameManagerStartNewGame;

    /// <summary>
    /// Event that is called when GameManager.ContinueGame is called.
    /// </summary>
    public static event Action? GameManagerContinueGame;

    /// <summary>
    /// Event that is called before GameManager.QuitGame is called.
    /// </summary>
    public static event Action? GameManagerQuitGame;

    /// <summary>
    /// Asked before a return to the main menu (whether it saves, its callback): what runs instead, or null for the
    /// menu. Used after the ending, when the session goes on.
    /// </summary>
    internal static Func<bool, Action<bool>?, IEnumerator?>? ReturnToMenuInstead;

    /// <summary>
    /// Event that is called at the start of GameManager.ReturnToMainMenu (every path back to the menu), before the
    /// game resets its save state.
    /// </summary>
    public static event Action? GameManagerReturnToMainMenu;

    /// <summary>
    /// Set by a session that has to save and hand the save over before the game leaves: given whether the game would
    /// save, returns the routine that does it (the return then goes on without saving again), or null.
    /// </summary>
    internal static Func<bool, IEnumerator?>? SaveBeforeLeaving;

    /// <summary>
    /// Event that is called when GameManager.SaveGame is called.
    /// </summary>
    public static event Action<int>? GameManagerSaveGame;

    /// <summary>
    /// Event that is called when tk2dSpriteAnimator.Play is called.
    /// </summary>
    public static event Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float, float>? SpriteAnimatorPlay;

    /// <summary>
    /// Event that is called when tk2dSpriteAnimator.WarpClipToLocalTime is called.
    /// </summary>
    public static event Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float>? SpriteAnimatorWarpClipToLocalTime;

    /// <summary>
    /// Event that is called when tk2dSpriteAnimator.ProcessEvents is called.
    /// </summary>
    public static event Action<tk2dSpriteAnimator, int, int, int>? SpriteAnimatorProcessEvents;

    /// <summary>
    /// Event that is called when HeroController.Update is called.
    /// </summary>
    public static event Action<HeroController>? HeroControllerUpdate;

    /// <summary>
    /// Asked as the hero dies, before anybody is told: true from any of them makes a death that does not kill out of
    /// one that would.
    /// </summary>
    public static readonly List<Func<bool>> SparesDeath = [];

    /// <summary>
    /// Event that executes when HeroController.Die is called
    /// The first parameter is nonLethal, the second is frostDeath.
    /// </summary>
    public static event Action<bool, HeroController.DeathTypes>? HeroControllerDie;

    /// <summary>What runs in place of a death of the hero (downed in a boss fight), null for the death itself.</summary>
    public static Func<HeroController, bool, HeroController.DeathTypes, IEnumerator?>? InterceptsDeath;

    /// <summary>
    /// Event that is called when HeroController.UseLavaBell is called.
    /// </summary>
    public static event Action? UseLavaBell;

    /// <summary>
    /// Event that is called when GameMap.PositionCompassAndCorpse is called.
    /// </summary>
    public static event Action<GameMap>? GameMapPositionCompassAndCorpse;

    /// <summary>
    /// Event that is called when GameMap.CloseQuickMap is called.
    /// </summary>
    public static event Action<GameMap>? GameMapCloseQuickMap;

    /// <summary>
    /// Event that is called when the overview of all map areas places its icons.
    /// </summary>
    public static event Action<InventoryWideMap>? InventoryWideMapUpdatePositions;

    /// <summary>
    /// Event that is called when ToolItemManager.SetEquippedCrest is called.
    /// </summary>
    public static event Action<Action<string>, string>? ToolItemManagerSetEquippedCrest;

    /// <summary>
    /// Event that is called when <see cref="CameraLockArea"/>.<see cref="CameraLockArea.Awake"/> is called.
    /// </summary>
    public static event Action<CameraLockArea>? CameraLockAreaAwake;

    /// <summary>
    /// Event that is called when the IL for InteractableBase.AddInside is generated.
    /// </summary>
    public static event Action<ILContext>? InteractableBaseAddInsideIL {
        add => AddIlHookEvent(
            value,
            typeof(InteractableBase).GetMethod(nameof(InteractableBase.AddInside), BindingFlags),
            InteractableBaseAddInsideHooks
        );
        remove => RemoveIlHookEvent(value, InteractableBaseAddInsideHooks);
    }

    /// <summary>
    /// Event that is called when the IL for InteractableBase.LocalAddInside is generated.
    /// </summary>
    public static event Action<ILContext>? InteractableBaseLocalAddInsideIL {
        add => AddIlHookEvent(
            value,
            typeof(InteractableBase).GetMethod(nameof(InteractableBase.LocalAddInside), BindingFlags),
            InteractableBaseLocalAddInsideHooks
        );
        remove => RemoveIlHookEvent(value, InteractableBaseLocalAddInsideHooks);
    }

    /// <summary>
    /// Event that is called when the IL for TransitionPoint.OnTriggerEnter2D is generated.
    /// </summary>
    // ReSharper disable once InconsistentNaming
    public static event Action<ILContext>? TransitionPointOnTriggerEnter2DIL {
        add => AddIlHookEvent(
            value,
            typeof(TransitionPoint).GetMethod(nameof(TransitionPoint.OnTriggerEnter2D), BindingFlags),
            TransitionPointOnTriggerEnter2DHooks
        );
        remove => RemoveIlHookEvent(value, TransitionPointOnTriggerEnter2DHooks);
    }

    /// <summary>
    /// Event that is called when the IL for TransitionPoint.OnTriggerStay2D is generated.
    /// </summary>
    // ReSharper disable once InconsistentNaming
    public static event Action<ILContext>? TransitionPointOnTriggerStay2DIL {
        add => AddIlHookEvent(
            value,
            typeof(TransitionPoint).GetMethod(nameof(TransitionPoint.OnTriggerStay2D), BindingFlags),
            TransitionPointOnTriggerStay2DHooks
        );
        remove => RemoveIlHookEvent(value, TransitionPointOnTriggerStay2DHooks);
    }

    /// <summary>
    /// Initializes all the hooks. 
    /// </summary>
    internal static void Initialize() {
        _uiManagerAwakeHook = new Hook(
            typeof(UIManager).GetMethod(nameof(UIManager.Awake), BindingFlags),
            OnUIManagerAwake
        );

        _uiManagerSetStateHook = new Hook(
            typeof(UIManager).GetMethod(nameof(UIManager.SetState)),
            OnUIManagerSetState
        );
        _uiManagerUIGoToMainMenuHook = new Hook(
            typeof(UIManager).GetMethod(nameof(UIManager.UIGoToMainMenu)),
            OnUIManagerUIGoToMainMenu
        );
        _uiManagerReturnToMainMenuHook = new Hook(
            typeof(UIManager).GetMethod(nameof(UIManager.ReturnToMainMenu)),
            OnUIManagerReturnToMainMenu
        );

        _gameManagerStartNewGameHook = new Hook(
            typeof(GameManager).GetMethod(nameof(GameManager.StartNewGame)),
            OnGameManagerStartNewGame
        );
        _gameManagerContinueGameHook = new Hook(
            typeof(GameManager).GetMethod(nameof(GameManager.ContinueGame)),
            OnGameManagerContinueGame
        );
        _gameManagerQuitGameHook = new Hook(
            typeof(GameManager).GetMethod(nameof(GameManager.QuitGame)),
            OnGameManagerQuitGame
        );
        _gameManagerReturnToMainMenuHook = new Hook(
            typeof(GameManager).GetMethod(nameof(GameManager.ReturnToMainMenu)),
            OnGameManagerReturnToMainMenu
        );
        _gameManagerBeginSceneTransitionHook = new Hook(
            typeof(GameManager).GetMethod(nameof(GameManager.BeginSceneTransition)),
            OnGameManagerBeginSceneTransition
        );
        _scenePreloaderSpawnHook = new Hook(
            typeof(ScenePreloader).GetMethod(nameof(ScenePreloader.SpawnPreloader)),
            OnScenePreloaderSpawnPreloader
        );
        _gameManagerSaveGameHook = new Hook(
            typeof(GameManager).GetMethod(
                nameof(GameManager.SaveGame),
                BindingFlags,
                null,
                [typeof(int), typeof(Action<bool>), typeof(bool), typeof(AutoSaveName)],
                null
            ),
            OnGameManagerSaveGame
        );

        _spriteAnimatorPlayHook = new Hook(
            typeof(tk2dSpriteAnimator).GetMethod(
                nameof(tk2dSpriteAnimator.Play),
                [typeof(tk2dSpriteAnimationClip), typeof(float), typeof(float)]
            ),
            OnSpriteAnimatorPlay
        );
        _spriteAnimatorWarpClipToLocalTimeHook = new Hook(
            typeof(tk2dSpriteAnimator).GetMethod(
                nameof(tk2dSpriteAnimator.WarpClipToLocalTime),
                BindingFlags
            ),
            OnSpriteAnimatorWarpClipToLocalTime
        );
        _spriteAnimatorProcessEventsHook = new Hook(
            typeof(tk2dSpriteAnimator).GetMethod(
                nameof(tk2dSpriteAnimator.ProcessEvents),
                BindingFlags
            ),
            OnSpriteAnimatorProcessEvents
        );

        _heroControllerUpdateHook = new Hook(
            typeof(HeroController).GetMethod(nameof(HeroController.Update), BindingFlags),
            OnHeroControllerUpdate
        );

        _heroControllerDieHook = new Hook(
            typeof(HeroController).GetMethod(nameof(HeroController.Die), BindingFlags),
            OnHeroControllerDie
        );

        _heroControllerUseLavaBellHook = new Hook(
            typeof(HeroController).GetMethod(nameof(HeroController.UseLavaBell), BindingFlags),
            OnUseLavaBell
        );

        _gameMapPositionCompassAndCorpseHook = new Hook(
            // The variant that both the world map and the quick map go through (the quick map skips the public one)
            typeof(GameMap).GetMethod(nameof(GameMap.PositionCompassAndCorpseNoUpdate), BindingFlags),
            OnGameMapPositionCompassAndCorpse
        );
        _gameMapCloseQuickMapHook = new Hook(
            typeof(GameMap).GetMethod(nameof(GameMap.CloseQuickMap)),
            OnGameMapCloseQuickMap
        );
        _inventoryWideMapUpdatePositionsHook = new Hook(
            typeof(InventoryWideMap).GetMethod(nameof(InventoryWideMap.UpdatePositions)),
            OnInventoryWideMapUpdatePositions
        );

        _toolItemManagerSetEquippedCrestHook = new Hook(
            typeof(ToolItemManager).GetMethod(nameof(ToolItemManager.SetEquippedCrest)),
            OnToolItemManagerSetEquippedCrest
        );

        _cameraLockAreaAwakeHook = new Hook(
            typeof(CameraLockArea).GetMethod(nameof(CameraLockArea.Awake), BindingFlags),
            OnCameraLockAreaAwake
        );
    }

    /// <summary>
    /// Add a subscriber to an IL Hook event with the given value for the event subscription and the given dictionary
    /// that backs the subscriptions.
    /// </summary>
    /// <param name="value">The action to invoke for modifying the IL.</param>
    /// <param name="methodBase">The method base to IL hook.</param>
    /// <param name="backingDict">The dictionary containing subscriptions for this event.</param>
    private static void AddIlHookEvent(
        Action<ILContext>? value,
        MethodBase? methodBase,
        Dictionary<Action<ILContext>, ILHook> backingDict
    ) {
        if (value == null || methodBase == null) {
            return;
        }

        if (backingDict.TryGetValue(value, out var hook)) {
            hook.Dispose();
        }

        backingDict[value] = new ILHook(
            methodBase,
            value.Invoke
        );
    }

    /// <summary>
    /// Remove a subscriber from an IL Hook event with the given value for the event subscription and the given
    /// dictionary that backs the subscriptions.
    /// </summary>
    /// <param name="value">The action that was used for modifying the IL.</param>
    /// <param name="backingDict">The dictionary containing subscriptions for this event.</param>
    private static void RemoveIlHookEvent(
        Action<ILContext>? value,
        Dictionary<Action<ILContext>, ILHook> backingDict
    ) {
        if (value == null) {
            return;
        }

        if (backingDict.TryGetValue(value, out var hook)) {
            hook.Dispose();
            backingDict.Remove(value);
        }
    }

    private static void OnUIManagerAwake(Action<UIManager> orig, UIManager self) {
        orig(self);

        // Should the UI manager be made again, the hooks of the old one must not stack
        _languageHasHook?.Dispose();
        _languageGetHook?.Dispose();
        _languageHasHook = new Hook(
            typeof(Language).GetMethod("Has", [typeof(string), typeof(string)]),
            OnLanguageHas
        );
        _languageGetHook = new Hook(
            typeof(Language).GetMethod("Get", [typeof(string), typeof(string)]),
            OnLanguageGet
        );
    }

    /// <summary>
    /// Run the handlers of an event. A fault in one of them must neither skip the game's own method nor reach the game.
    /// </summary>
    private static void Raise(string name, Action raise) {
        try {
            raise();
        } catch (Exception e) {
            Logger.Error($"Exception thrown in {name} event:\n{e}");
        }
    }

    private static void OnUIManagerSetState(Action<UIManager, UIState> orig, UIManager self, UIState state) {
        orig(self, state);

        Raise(nameof(UIManagerSetState), () => UIManagerSetState?.Invoke(self, state));
    }

    private static void OnUIManagerUIGoToMainMenu(Action<UIManager> orig, UIManager self) {
        orig(self);

        Raise(nameof(UIManagerUIGoToMainMenu), () => UIManagerUIGoToMainMenu?.Invoke());
    }

    private static IEnumerator OnUIManagerReturnToMainMenu(Func<UIManager, IEnumerator> orig, UIManager self) {
        Raise(nameof(UIManagerReturnToMainMenu), () => UIManagerReturnToMainMenu?.Invoke());

        return orig(self);
    }

    private static bool OnLanguageHas(Func<string, string, bool> orig, string key, string sheet) {
        bool? result = null;
        try {
            result = LanguageHas?.Invoke(key, sheet);
        } catch (Exception e) {
            Logger.Error($"Exception thrown in LanguageHas event:\n{e}");
        }

        return result ?? orig(key, sheet);
    }

    private static string OnLanguageGet(Func<string, string, string> orig, string key, string sheet) {
        string? result = null;
        try {
            result = LanguageGet?.Invoke(key, sheet);
        } catch (Exception e) {
            Logger.Error($"Exception thrown in LanguageGet event:\n{e}");
        }

        return result ?? orig(key, sheet);
    }

    private static void OnGameManagerStartNewGame(
        Action<GameManager, bool, bool> orig,
        GameManager self,
        bool permaDeathMode,
        bool bossRushMode
    ) {
        orig(self, permaDeathMode, bossRushMode);

        Raise(nameof(GameManagerStartNewGame), () => GameManagerStartNewGame?.Invoke());
    }

    private static void OnGameManagerContinueGame(Action<GameManager> orig, GameManager self) {
        orig(self);

        Raise(nameof(GameManagerContinueGame), () => GameManagerContinueGame?.Invoke());
    }

    private static IEnumerator OnGameManagerQuitGame(Func<GameManager, IEnumerator> orig, GameManager self) {
        Raise(nameof(GameManagerQuitGame), () => GameManagerQuitGame?.Invoke());

        return orig(self);
    }

    private static IEnumerator OnGameManagerReturnToMainMenu(
        Func<GameManager, bool, Action<bool>, bool, bool, IEnumerator> orig,
        GameManager self,
        bool willSave,
        Action<bool> callback,
        bool isEndGame,
        bool forceMainMenu
    ) {
        try {
            if (ReturnToMenuInstead?.Invoke(willSave, callback) is { } instead) return instead;
        } catch (Exception e) {
            Logger.Error($"Error in ReturnToMenuInstead handler:\n{e}");
        }

        // Outside multiplayer the return is the game's own: no guard, no protection of the hero, no held back loads
        if (!Util.SessionState.IsActive) return Leave(willSave, callback!);

        // A second GameManager.ReturnToMainMenu while one is running (e.g. the host left just as the player pressed quit)
        // loads Quit_To_Menu twice and leaves the game hung in that scene, so duplicates are dropped. The guard expires
        // so that an abandoned coroutine (stopped by StopAllCoroutines) cannot block the way back to the menu forever.
        if (UnityEngine.Time.realtimeSinceStartup < _returnToMainMenuUntil) {
            Logger.Warn("GameManager.ReturnToMainMenu already running, ignoring duplicate call");
            callback?.Invoke(false);
            return EmptyEnumerator();
        }

        _returnToMainMenuUntil = UnityEngine.Time.realtimeSinceStartup + ReturnToMainMenuGuardSeconds;
        SSMP.Util.SceneEvents.ActiveSceneChanged -= ReleaseReturnToMainMenuGuard;
        SSMP.Util.SceneEvents.ActiveSceneChanged += ReleaseReturnToMainMenuGuard;
        Util.MonoBehaviourUtil.Instance.StartCoroutine(WatchReturnToMainMenu());
        _heldBackTransition = null;
        ProtectHero();

        IEnumerator? before = null;
        try {
            before = SaveBeforeLeaving?.Invoke(willSave);
        } catch (Exception e) {
            Logger.Error($"Error in SaveBeforeLeaving handler:\n{e}");
        }

        // The original calls the callback once the save has finished (or at once without a save)
        var saveFinished = false;
        void OnSaveFinished(bool didSave) {
            saveFinished = true;
            callback?.Invoke(didSave);
        }

        return GuardReturnToMainMenu(
            before == null ? Leave(willSave, OnSaveFinished) : SaveThenLeave(), () => saveFinished
        );

        IEnumerator Leave(bool save, Action<bool> finished) {
            try {
                GameManagerReturnToMainMenu?.Invoke();
            } catch (Exception e) {
                Logger.Error($"Error in GameManagerReturnToMainMenu handler:\n{e}");
            }

            yield return orig(self, save, finished, isEndGame, forceMainMenu);
        }

        IEnumerator SaveThenLeave() {
            yield return before;
            OnSaveFinished(true);
            yield return Leave(false, _ => { });
        }
    }

    /// <summary>
    /// The hero object that cannot be damaged because the player is on the way to the main menu.
    /// </summary>
    private static UnityEngine.GameObject? _protectedHero;

    /// <summary>
    /// The game protects a player who quits through the pause menu. The mod also returns to the menu while the hero
    /// stands among enemies (the host left, the connection was lost). Dying there costs the player's rosaries and starts
    /// the respawn while the game is being torn down. The protection ends with the hero object or in
    /// <see cref="UnprotectHero"/>.
    /// </summary>
    private static void ProtectHero() {
        UnprotectHero();
        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return;
        }

        _protectedHero = hero.gameObject;
        HeroInvincibilitySource.Add((UnityEngine.Object) _protectedHero);
    }

    private static void UnprotectHero() {
        if (_protectedHero is not null) {
            HeroInvincibilitySource.Remove((UnityEngine.Object) _protectedHero);
        }

        _protectedHero = null;
    }

    /// <summary>
    /// Whether a <c>GameManager.ReturnToMainMenu</c> started by this mod's guard is running.
    /// </summary>
    internal static bool IsReturningToMainMenu => UnityEngine.Time.realtimeSinceStartup < _returnToMainMenuUntil;

    /// <summary>
    /// Detour for <c>ScenePreloader.SpawnPreloader</c>. The hero's death sequence (<c>GameManager.PlayerDead</c>) starts
    /// an additive load of the respawn scene that is held at 90 % until a scene load takes it over. When the hero dies
    /// while the game returns to the menu (the host left or the player quit with enemies around), nothing ever takes
    /// that load over; it stays pending, and the load of Menu_Title that Quit_To_Menu starts after the game manager
    /// was destroyed queues behind it forever (stuck in Quit_To_Menu, "Couldn't find a Game Manager"). Nothing respawns
    /// after the return, so the preload is not started while the return runs. The save and the world merge are not
    /// touched.
    /// </summary>
    private static void OnScenePreloaderSpawnPreloader(
        Action<string, UnityEngine.SceneManagement.LoadSceneMode> orig,
        string sceneName,
        UnityEngine.SceneManagement.LoadSceneMode mode
    ) {
        if (IsReturningToMainMenu) {
            Util.TestEventLog.Log(
                "menu_return",
                ("stage", "preload_skipped"),
                ("scene", sceneName),
                ("activeScene", UnityEngine.SceneManagement.SceneManager.GetActiveScene().name),
                ("preloadPending", ScenePreloader.HasPendingOperations)
            );
            return;
        }

        orig(sceneName, mode);
    }

    /// <summary>
    /// The scene transition that was held back because the game returns to the main menu.
    /// </summary>
    private static GameManager.SceneLoadInfo? _heldBackTransition;

    /// <summary>
    /// Detour for <c>GameManager.BeginSceneTransition</c>. <c>GameManager.PlayerDead</c> starts the transition to the
    /// respawn scene about 5 s after the death, and the hero can still walk into an exit. When that happens during the
    /// 2.5 s fade of a return to the menu, the scene load and the load of Quit_To_Menu run against each other and the
    /// game hangs in Quit_To_Menu. No transition starts once the return runs. It is made up for if the return ends
    /// without leaving the game (the save failed), because a dead hero would never respawn otherwise.
    /// </summary>
    private static void OnGameManagerBeginSceneTransition(
        Action<GameManager, GameManager.SceneLoadInfo> orig,
        GameManager self,
        GameManager.SceneLoadInfo info
    ) {
        if (IsReturningToMainMenu) {
            _heldBackTransition = info;
            Util.TestEventLog.Log("menu_return", ("stage", "transition_held_back"), ("scene", info.SceneName));
            return;
        }

        orig(self, info);
    }

    /// <summary>
    /// Start the transition that was held back if the return to the menu ended and the player is still in the game.
    /// </summary>
    private static void ReleaseHeldBackTransition() {
        var info = _heldBackTransition;
        _heldBackTransition = null;
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
        var gm = GameManager.SilentInstance;
        if (info == null || gm == null || scene is "Quit_To_Menu" or "Menu_Title") {
            return;
        }

        Util.TestEventLog.Log("menu_return", ("stage", "transition_released"), ("scene", info.SceneName));
        gm.BeginSceneTransition(info);
    }

    /// <summary>
    /// Reports (without changing anything) a return to the menu that has not reached Menu_Title after
    /// <see cref="ReturnStuckSeconds"/>: the scene, whether a game manager exists and the scene preloads still pending.
    /// </summary>
    private static IEnumerator WatchReturnToMainMenu() {
        var start = UnityEngine.Time.realtimeSinceStartup;
        while (UnityEngine.Time.realtimeSinceStartup - start < ReturnStuckSeconds) {
            yield return null;
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Menu_Title") {
                yield break;
            }
        }

        // An aborted return leaves the player in the game: no lasting protection
        UnprotectHero();

        var gm = GameManager.SilentInstance;
        Util.TestEventLog.Log(
            "menu_return",
            ("stage", "stuck"),
            ("seconds", UnityEngine.Time.realtimeSinceStartup - start),
            ("activeScene", UnityEngine.SceneManagement.SceneManager.GetActiveScene().name),
            ("sceneCount", UnityEngine.SceneManagement.SceneManager.sceneCount),
            ("gameManager", gm != null),
            ("preloadPending", ScenePreloader.HasPendingOperations),
            ("heroExists", HeroController.SilentInstance != null),
            ("saveTaskRunning", SaveDataUtility._runningSaveTask is { IsCompleted: false })
        );
    }

    /// <summary>
    /// Seconds after which a return to the menu that has not reached Menu_Title is reported as stuck.
    /// </summary>
    private const float ReturnStuckSeconds = 15f;

    /// <summary>
    /// Seconds after which a <c>GameManager.ReturnToMainMenu</c> is no longer considered to be running.
    /// </summary>
    private const float ReturnToMainMenuGuardSeconds = 30f;

    /// <summary>
    /// Value of <see cref="UnityEngine.Time.realtimeSinceStartup"/> until which a started <c>GameManager.ReturnToMainMenu</c>
    /// blocks further calls.
    /// </summary>
    private static float _returnToMainMenuUntil;

    private static IEnumerator EmptyEnumerator() {
        yield break;
    }

    /// <summary>
    /// Releases the duplicate guard once the title menu is loaded: the return is complete then. The routine itself often
    /// never gets to its end, because the scene change stops it, which kept the guard up and swallowed the next quit of a
    /// player who rejoined within the guard time.
    /// </summary>
    private static void ReleaseReturnToMainMenuGuard(
        UnityEngine.SceneManagement.Scene from,
        UnityEngine.SceneManagement.Scene to
    ) {
        if (to.name != "Menu_Title") {
            return;
        }

        _returnToMainMenuUntil = 0f;
        SSMP.Util.SceneEvents.ActiveSceneChanged -= ReleaseReturnToMainMenuGuard;
    }

    /// <summary>
    /// Run the original return to menu routine and release the duplicate guard when it ends (also if it ends early).
    /// </summary>
    /// <remarks>
    /// Once the save has finished, scene preloads that are still pending are ended with the game's own
    /// <c>ScenePreloader.ForceEndPendingOperations</c>. The game does not offer "Save &amp; Quit" while one is pending
    /// (<c>MenuButtonSaveQuitListCondition</c>), because it blocks every later scene load, but the mod also returns to
    /// the menu on its own: while the hero is dying or stands near an exit that preloads the next scene. It must not
    /// happen before the save, which stores the objects of all loaded scenes.
    /// </remarks>
    private static IEnumerator GuardReturnToMainMenu(IEnumerator inner, Func<bool> saveFinished) {
        var preloadsEnded = false;
        try {
            while (inner.MoveNext()) {
                if (!preloadsEnded && saveFinished() && ScenePreloader.HasPendingOperations) {
                    preloadsEnded = true;
                    Util.TestEventLog.Log("menu_return", ("stage", "preload_ended"));
                    // Not on the game manager: it is destroyed on the way to the menu
                    Util.MonoBehaviourUtil.Instance.StartCoroutine(ScenePreloader.ForceEndPendingOperations());
                }

                yield return inner.Current;
            }
        } finally {
            _returnToMainMenuUntil = 0f;
            UnprotectHero();
            ReleaseHeldBackTransition();
        }
    }

    private static void OnGameManagerSaveGame(
        Action<GameManager, int, Action<bool>, bool, AutoSaveName> orig,
        GameManager self,
        int saveSlot,
        Action<bool> ogCallback,
        bool withAutoSave,
        AutoSaveName autoSaveName
    ) {
        // Save slot 0 ("user.dat") is never a profile the player loaded (profiles are 1-4); a save to it means the game
        // saves without a loaded profile (e.g. after a failed return to the menu). In the multiplayer save folder this
        // created user.dat, user.dat.bak1 and user0_<version>.dat, so it is skipped there. Joining clients choose
        // their own slot 1-4 (join_slot_selected), so this no longer fires for them in normal play.
        if (saveSlot <= 0 && Game.Client.Save.MultiplayerSaveLocation.IsMultiplayerActive) {
            Util.TestEventLog.Log(
                "save_slot0_blocked",
                ("slot", saveSlot),
                ("scene", self.sceneName),
                ("gameState", self.GameState.ToString()),
                ("autoSave", withAutoSave),
                ("stack", Util.SaveSlotDiagnostics.ShortStackTrace())
            );

            ogCallback?.Invoke(true);
            return;
        }

        orig(self, saveSlot, ogCallback, withAutoSave, autoSaveName);

        try {
            GameManagerSaveGame?.Invoke(saveSlot);
        } catch (Exception e) {
            Logger.Error($"Exception thrown in GameManagerSaveGame event:\n{e}");
        }
    }

    private static void OnSpriteAnimatorPlay(
        Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float, float> orig,
        tk2dSpriteAnimator self,
        tk2dSpriteAnimationClip clip,
        float clipStartTime,
        float overrideFps
    ) {
        orig(self, clip, clipStartTime, overrideFps);

        SpriteAnimatorPlay?.Invoke(self, clip, clipStartTime, overrideFps);
    }

    private static void OnSpriteAnimatorWarpClipToLocalTime(
        Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, float> orig,
        tk2dSpriteAnimator self,
        tk2dSpriteAnimationClip clip,
        float time
    ) {
        orig(self, clip, time);

        SpriteAnimatorWarpClipToLocalTime?.Invoke(self, clip, time);
    }

    private static void OnSpriteAnimatorProcessEvents(
        Action<tk2dSpriteAnimator, int, int, int> orig,
        tk2dSpriteAnimator self,
        int start,
        int last,
        int direction
    ) {
        orig(self, start, last, direction);

        SpriteAnimatorProcessEvents?.Invoke(self, start, last, direction);
    }

    private static void OnHeroControllerUpdate(Action<HeroController> orig, HeroController self) {
        orig(self);

        HeroControllerUpdate?.Invoke(self);
    }

    private static IEnumerator OnHeroControllerDie(
        Func<HeroController, bool, HeroController.DeathTypes, IEnumerator> orig,
        HeroController self,
        bool nonLethal,
        HeroController.DeathTypes deathTypes
    ) {
        try {
            foreach (var spares in SparesDeath) {
                nonLethal |= spares();
            }

            // Before anybody hears of a death: this one may not happen
            if (InterceptsDeath?.Invoke(self, nonLethal, deathTypes) is { } instead) return instead;

            HeroControllerDie?.Invoke(nonLethal, deathTypes);
        } catch (Exception e) {
            // Without the game's own method the hero would stay dead for good
            Logger.Error($"Exception thrown in a handler of the hero's death:\n{e}");
        }

        return orig(self, nonLethal, deathTypes);
    }

    private static void OnUseLavaBell(Action<HeroController> orig, HeroController self) {
        orig(self);

        UseLavaBell?.Invoke();
    }

    private static void OnGameMapPositionCompassAndCorpse(Action<GameMap> orig, GameMap self) {
        orig(self);

        GameMapPositionCompassAndCorpse?.Invoke(self);
    }

    private static void OnGameMapCloseQuickMap(Action<GameMap> orig, GameMap self) {
        orig(self);

        GameMapCloseQuickMap?.Invoke(self);
    }

    private static void OnInventoryWideMapUpdatePositions(Action<InventoryWideMap> orig, InventoryWideMap self) {
        orig(self);

        InventoryWideMapUpdatePositions?.Invoke(self);
    }

    private static void OnToolItemManagerSetEquippedCrest(Action<string> orig, string crestId) {
        if (ToolItemManagerSetEquippedCrest == null) {
            orig(crestId);
            return;
        }

        ToolItemManagerSetEquippedCrest.Invoke(orig, crestId);
    }

    private static void OnCameraLockAreaAwake(Action<CameraLockArea> orig, CameraLockArea self) {
        orig(self);

        CameraLockAreaAwake?.Invoke(self);
    }
}
