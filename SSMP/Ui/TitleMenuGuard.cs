// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using GlobalEnums;
using InControl;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Save;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Ui;

/// <summary>
/// Keeps the game's own menu from reacting to a press that belonged to a menu of the mod. The title menu lies under
/// our screens and has "Start Game" selected, so one press on "Back" once opened the single-player profiles. While a
/// menu of ours is open, and after it until the buttons are let go, the game's menu takes no controller or keyboard
/// input; coming back to the title, the selection is on the multiplayer button.
/// </summary>
internal class TitleMenuGuard {
    /// <summary>Frames with everything released before the game's menu listens again.</summary>
    private const int FreeFrames = 5;

    /// <summary>The longest wait for the single-player save folder, so that the title can never stay dead.</summary>
    private const float FolderWait = 10f;

    /// <summary>The game may select "Start Game" again shortly after its menu appears.</summary>
    private const float HomeSettle = 0.5f;

    private readonly Func<bool> _oursOpen;
    private readonly Func<bool> _inMultiplayerFlow;
    private readonly Func<GameObject?> _homeButton;
    /// <summary>A move of the selection that leads to an entry of ours, not where the game would go.</summary>
    private readonly Func<HollowKnightInputModule, bool> _takeMove;

    private bool _holding;
    private int _freeFrames;
    private float _releasedSince;
    private bool _homePending;
    private float _homeSince;
    private Vector3 _homeMouse;

    private Hook? _buttonHook;
    private Hook? _moveHook;

    public TitleMenuGuard(
        Func<bool> oursOpen, Func<bool> inMultiplayerFlow, Func<GameObject?> homeButton,
        Func<HollowKnightInputModule, bool> takeMove
    ) {
        _oursOpen = oursOpen;
        _inMultiplayerFlow = inMultiplayerFlow;
        _homeButton = homeButton;
        _takeMove = takeMove;
    }

    /// <summary>Hook the two places where the game's input module hands presses to the selected button.</summary>
    public void Initialize() {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                                                     System.Reflection.BindingFlags.Public |
                                                     System.Reflection.BindingFlags.NonPublic;
        try {
            _buttonHook = new Hook(
                typeof(HollowKnightInputModule).GetMethod("SendButtonEventToSelectedObject", flags),
                (Action<Action<HollowKnightInputModule>, HollowKnightInputModule>) ((orig, self) => {
                    if (!Blocked) orig(self);
                })
            );
            _moveHook = new Hook(
                typeof(HollowKnightInputModule).GetMethod("SendVectorEventToSelectedObject", flags),
                (Func<Func<HollowKnightInputModule, bool>, HollowKnightInputModule, bool>) ((orig, self) =>
                    !Blocked && (_takeMove(self) || orig(self)))
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook the menu input, a press may reach the title menu:\n{e}");
        }
    }

    /// <summary>Whether the game's menu has to ignore controller and keyboard right now.</summary>
    private bool Blocked {
        get {
            if (_holding || _oursOpen()) return true;
            if (!_homePending) return false;

            // Back on the title, but the selection is not moved yet
            var um = global::UIManager.instance;
            var events = EventSystem.current;
            return um != null && events != null && um.mainMenuButtons != null &&
                   um.mainMenuButtons.startButton != null &&
                   events.currentSelectedGameObject == um.mainMenuButtons.startButton.gameObject;
        }
    }

    /// <summary>Call every frame.</summary>
    /// <param name="atTitle">Whether the title scene is loaded.</param>
    public void Update(bool atTitle) {
        if (!atTitle) {
            _holding = false;
            _homePending = false;
            return;
        }

        if (_oursOpen()) {
            if (!_holding) TestEventLog.Log("title_input_held");
            _holding = true;
            _homePending = true;
            _homeSince = 0f;
            _freeFrames = 0;
            _releasedSince = 0f;
            return;
        }

        if (_holding) Release();
        if (_homePending) SelectHome();
    }

    private void Release() {
        if (AnyHeld()) {
            _freeFrames = 0;
            return;
        }

        if (++_freeFrames < FreeFrames) return;

        // Outside the multiplayer menus the game's screens have to show the single-player saves again
        if (MultiplayerSaveLocation.IsMultiplayerActive && !_inMultiplayerFlow()) {
            if (_releasedSince == 0f) _releasedSince = Time.unscaledTime;
            if (Time.unscaledTime - _releasedSince < FolderWait) return;

            Logger.Warn("The single-player save folder is still not back, the title menu takes input again");
        }

        _holding = false;
        TestEventLog.Log("title_input_released", ("folder",
            MultiplayerSaveLocation.IsMultiplayerActive ? "multiplayer" : "default"));
    }

    /// <summary>Whether a button that presses something in a menu is down.</summary>
    internal static bool AnyHeld() {
        if (Input.GetKey(KeyCode.Return) || Input.GetKey(KeyCode.KeypadEnter) || Input.GetKey(KeyCode.Escape) ||
            Input.GetMouseButton(0)) {
            return true;
        }

        var actions = global::InputHandler.Instance != null ? global::InputHandler.Instance.inputActions : null;
        return actions != null && (actions.MenuSubmit.IsPressed || actions.MenuCancel.IsPressed ||
                                   actions.Jump.IsPressed || actions.Attack.IsPressed || actions.Cast.IsPressed ||
                                   actions.Pause.IsPressed);
    }

    /// <summary>
    /// Move the selection of the returned title menu to the multiplayer button. The game selects the entry it knows as
    /// the last one, which is never ours: "Start Game", or "Options" if the player came by from there.
    /// </summary>
    private void SelectHome() {
        var um = global::UIManager.instance;
        var events = EventSystem.current;
        if (um == null || events == null) return;

        // The player went on to another of the game's screens
        if (um.menuState is MainMenuState.SAVE_PROFILES or MainMenuState.OPTIONS_MENU
            or MainMenuState.ACHIEVEMENTS_MENU or MainMenuState.EXTRAS_MENU) {
            _homePending = false;
            return;
        }

        var screen = um.mainMenuScreen;
        if (um.menuState != MainMenuState.MAIN_MENU || screen == null || !screen.gameObject.activeInHierarchy ||
            !screen.interactable) {
            _homeSince = 0f;
            return;
        }

        var button = _homeButton();
        var selectable = button != null ? button.GetComponent<Selectable>() : null;
        if (selectable == null) {
            _homePending = false;
            return;
        }

        // From here on the player may choose; what he selects stays
        if (!_holding) {
            if (_homeSince == 0f) {
                _homeSince = Time.unscaledTime;
                _homeMouse = Input.mousePosition;
            }

            var actions = global::InputHandler.Instance != null ? global::InputHandler.Instance.inputActions : null;
            if (actions != null && (actions.Up.IsPressed || actions.Down.IsPressed) ||
                (Input.mousePosition - _homeMouse).sqrMagnitude > 1f ||
                Time.unscaledTime - _homeSince >= HomeSettle) {
                _homePending = false;
                return;
            }
        }

        var selected = events.currentSelectedGameObject;
        if (selected == button || selected != null && !selected.transform.IsChildOf(screen.transform)) return;

        global::UIManager.HighlightSelectableNoSound(selectable);
        TestEventLog.Log("title_selection_moved", ("from", selected == null ? "nothing" : selected.name));
    }
}
