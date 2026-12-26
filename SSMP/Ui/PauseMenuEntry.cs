// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using TeamCherry.Localization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Ui;

/// <summary>
/// The "Server Settings" entry of the game's pause menu: a copy of "Options" below it. During a Manhunt match it is
/// "Match". While it is not wanted, it does not exist and the pause menu is the game's own.
/// </summary>
internal class PauseMenuEntry {
    public const string TextKey = "SSMP_SERVER_SETTINGS";
    public const string TextSheet = "MainMenu";
    public const string Text = "Server Settings";
    public const string MatchTextKey = "SSMP_MATCH";
    public const string MatchText = Hunt.HuntUiTexts.MatchEntry;

    private readonly Action _open;
    private Hook? _submitHook;

    private GameObject? _entry;
    private PauseMenuButton? _button;
    private PauseMenuButton? _options;
    private PauseMenuButton? _quit;

    /// <summary>The "Quit" entry that was moved down to make room, and where it was.</summary>
    private RectTransform? _moved;

    private Vector2 _movedFrom;
    private bool _failed;

    /// <summary>The entry reads "Match".</summary>
    private bool _match;

    public PauseMenuEntry(Action open) {
        _open = open;
    }

    public GameObject? Button => _button != null ? _button.gameObject : null;

    public void Initialize() {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                                                     System.Reflection.BindingFlags.Public |
                                                     System.Reflection.BindingFlags.NonPublic;
        try {
            // A click ends up here too
            _submitHook = new Hook(
                typeof(PauseMenuButton).GetMethod("OnSubmit", flags),
                (Action<Action<PauseMenuButton, BaseEventData>, PauseMenuButton, BaseEventData>) ((orig, self, data) => {
                    if (_button == null || self != _button) {
                        orig(self, data);
                        return;
                    }

                    if (!self.interactable) return;

                    var ui = global::UIManager.instance;
                    if (ui != null && ui.uiAudioPlayer != null) ui.uiAudioPlayer.PlaySubmit();
                    _open();
                })
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook the pause menu, it gets no entry for the server settings:\n{e}");
        }
    }

    /// <summary>Call every frame.</summary>
    public void Update(bool wanted, bool match = false) {
        // Made anew with the other text
        if (match != _match) Remove();
        _match = match;
        if (!wanted || _submitHook == null) {
            Remove();
            return;
        }

        if (_entry == null) Add();
        if (_entry != null) Link();
    }

    private void Add() {
        var ui = global::UIManager.instance;
        if (ui == null || ui.pauseMenuScreen == null || _failed) return;

        var buttons = ui.pauseMenuScreen.GetComponentsInChildren<PauseMenuButton>(true);
        _options = buttons.FirstOrDefault(b => b.pauseButtonType == PauseMenuButton.PauseButtonType.Options);
        _quit = buttons.FirstOrDefault(b => b.pauseButtonType == PauseMenuButton.PauseButtonType.Quit);
        if (_options == null || _quit == null) {
            _failed = true;
            Logger.Error("The pause menu has no Options or Quit button, no entry for the server settings");
            return;
        }

        // The list that holds both, and the items of it that they are in
        var list = _options.transform.parent;
        while (list != null && !_quit.transform.IsChildOf(list)) list = list.parent;
        if (list == null) return;

        var optionsItem = Item(_options.transform);
        var quitItem = Item(_quit.transform);
        _entry = Object.Instantiate(optionsItem.gameObject, list);
        _entry.name = "SSMP_ServerSettingsEntry";
        _entry.transform.SetSiblingIndex(optionsItem.GetSiblingIndex() + 1);
        _button = _entry.GetComponentInChildren<PauseMenuButton>(true);

        var localized = _entry.GetComponentsInChildren<AutoLocalizeTextUI>(true);
        foreach (var label in localized) {
            label.textKey = _match ? MatchTextKey : TextKey;
            label.sheetTitle = TextSheet;
            label.OnValidate();
            label.RefreshTextFromLocalization();
        }

        if (localized.Length == 0) {
            foreach (var label in _entry.GetComponentsInChildren<Text>(true)) label.text = _match ? MatchText : Text;
        }

        foreach (var trigger in _entry.GetComponentsInChildren<EventTrigger>(true)) trigger.triggers.Clear();

        var layout = list.GetComponent<LayoutGroup>() != null;
        if (!layout && _entry.transform is RectTransform own && optionsItem is RectTransform above &&
            quitItem is RectTransform below) {
            // Takes the place of Quit, which moves down by one step
            _moved = below;
            _movedFrom = below.anchoredPosition;
            own.anchoredPosition = _movedFrom;
            below.anchoredPosition = _movedFrom + (_movedFrom - above.anchoredPosition);
        }

        TestEventLog.Log("server_settings_menu", ("action", "entry_added"), ("layout", layout));
        return;

        Transform Item(Transform item) {
            while (item.parent != list) item = item.parent;
            return item;
        }
    }

    /// <summary>Up and down lead over the entry; the game links its own buttons anew each time it shows them.</summary>
    private void Link() {
        if (_button == null || _options == null || _quit == null) return;

        _button.interactable = _options.interactable;
        Set(_options, null, _button);
        Set(_button, _options, _quit);
        Set(_quit, _button, null);
    }

    private static void Set(Selectable item, Selectable? up, Selectable? down) {
        var navigation = item.navigation;
        if ((up == null || navigation.selectOnUp == up) && (down == null || navigation.selectOnDown == down)) return;

        if (up != null) navigation.selectOnUp = up;
        if (down != null) navigation.selectOnDown = down;
        item.navigation = navigation;
    }

    private void Remove() {
        if (ReferenceEquals(_entry, null)) return;

        if (_entry != null) {
            var events = EventSystem.current;
            if (_button != null && events != null && events.currentSelectedGameObject == _button.gameObject &&
                _options != null) {
                global::UIManager.HighlightSelectableNoSound(_options);
            }

            _entry.SetActive(false);
            Object.Destroy(_entry);
            TestEventLog.Log("server_settings_menu", ("action", "entry_removed"));
        }

        if (_moved != null) _moved.anchoredPosition = _movedFrom;
        if (_options != null && _quit != null) {
            var down = _options.navigation;
            down.selectOnDown = _quit;
            _options.navigation = down;
            var up = _quit.navigation;
            up.selectOnUp = _options;
            _quit.navigation = up;
        }

        _entry = null;
        _button = null;
        _moved = null;
    }
}
