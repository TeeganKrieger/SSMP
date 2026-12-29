// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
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
/// The entries of the mod in the game's pause menu, copies of "Options" below it: "Server Settings" for admins and
/// "Your Settings" for everybody else, during a Manhunt match "Match" instead for who has something to do there, and
/// "Run" for a dead player. What is not wanted does not exist, and without any the pause menu is the game's own.
/// </summary>
internal class PauseMenuEntry {
    public const string TextKey = "SSMP_SERVER_SETTINGS";
    public const string TextSheet = "MainMenu";
    public static string Text => Util.Texts.Get("pause_menu.server_settings");
    public const string MatchTextKey = "SSMP_MATCH";
    public static string MatchText => Hunt.HuntUiTexts.MatchEntry;
    public const string RunTextKey = "SSMP_RUN";
    public static string RunText => Util.Texts.Get("pause_menu.run");
    public const string OwnTextKey = "SSMP_OWN_SETTINGS";
    public static string OwnText => Util.Texts.Get("pause_menu.own_settings");

    /// <summary>The entries there can be.</summary>
    public enum Kind {
        Settings,
        Match,
        Run,
        Own
    }

    private readonly Action<Kind> _open;
    private Hook? _submitHook;

    private readonly List<(Kind Kind, GameObject Entry, PauseMenuButton Button)> _entries = [];
    private PauseMenuButton? _options;
    private PauseMenuButton? _quit;

    /// <summary>The "Quit" entry that was moved down to make room, and where it was.</summary>
    private RectTransform? _moved;

    private Vector2 _movedFrom;
    private bool _failed;

    /// <summary>The entry that was used last.</summary>
    private Kind _used;

    public PauseMenuEntry(Action<Kind> open) {
        _open = open;
    }

    /// <summary>The button to come back to: of the entry used last, else the first one.</summary>
    public GameObject? Button {
        get {
            var found = _entries.FirstOrDefault(e => e.Kind == _used);
            if (found.Button == null && _entries.Count > 0) found = _entries[0];
            return found.Button != null ? found.Button.gameObject : null;
        }
    }

    public void Initialize() {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                                                     System.Reflection.BindingFlags.Public |
                                                     System.Reflection.BindingFlags.NonPublic;
        try {
            // A click ends up here too
            _submitHook = new Hook(
                typeof(PauseMenuButton).GetMethod("OnSubmit", flags),
                (Action<Action<PauseMenuButton, BaseEventData>, PauseMenuButton, BaseEventData>) ((orig, self, data) => {
                    var index = _entries.FindIndex(e => e.Button == self);
                    if (index < 0) {
                        orig(self, data);
                        return;
                    }

                    if (!self.interactable) return;

                    var ui = global::UIManager.instance;
                    if (ui != null && ui.uiAudioPlayer != null) ui.uiAudioPlayer.PlaySubmit();
                    _used = _entries[index].Kind;
                    _open(_used);
                })
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook the pause menu, it gets no entries of the mod:\n{e}");
        }
    }

    /// <summary>Call every frame with the entries there should be, in their order.</summary>
    public void Update(IReadOnlyList<Kind> wanted) {
        if (_submitHook == null) return;

        // Made anew if anything differs, also if the game has taken them away
        if (_entries.Count != wanted.Count || _entries.Where((e, i) => e.Kind != wanted[i] || e.Entry == null).Any()) {
            Remove();
            if (wanted.Count > 0) Add(wanted);
        }

        if (_entries.Count > 0) Link();
    }

    private void Add(IReadOnlyList<Kind> wanted) {
        var ui = global::UIManager.instance;
        if (ui == null || ui.pauseMenuScreen == null || _failed) return;

        var buttons = ui.pauseMenuScreen.GetComponentsInChildren<PauseMenuButton>(true);
        _options = buttons.FirstOrDefault(b => b.pauseButtonType == PauseMenuButton.PauseButtonType.Options);
        _quit = buttons.FirstOrDefault(b => b.pauseButtonType == PauseMenuButton.PauseButtonType.Quit);
        if (_options == null || _quit == null) {
            _failed = true;
            Logger.Error("The pause menu has no Options or Quit button, no entries of the mod");
            return;
        }

        // The list that holds both, and the items of it that they are in
        var list = _options.transform.parent;
        while (list != null && !_quit.transform.IsChildOf(list)) list = list.parent;
        if (list == null) return;

        var optionsItem = Item(_options.transform);
        var quitItem = Item(_quit.transform);
        var layout = list.GetComponent<LayoutGroup>() != null;
        var above = optionsItem as RectTransform;
        var below = quitItem as RectTransform;
        var placed = !layout && above != null && below != null;
        if (placed) {
            _moved = below;
            _movedFrom = below!.anchoredPosition;
        }

        var after = optionsItem.GetSiblingIndex();
        foreach (var kind in wanted) {
            var entry = Object.Instantiate(optionsItem.gameObject, list);
            entry.name = kind switch {
                Kind.Run => "SSMP_RunEntry",
                Kind.Own => "SSMP_OwnSettingsEntry",
                _ => "SSMP_ServerSettingsEntry"
            };
            entry.transform.SetSiblingIndex(++after);
            var (key, text) = kind switch {
                Kind.Match => (MatchTextKey, MatchText),
                Kind.Run => (RunTextKey, RunText),
                Kind.Own => (OwnTextKey, OwnText),
                _ => (TextKey, Text)
            };

            var localized = entry.GetComponentsInChildren<AutoLocalizeTextUI>(true);
            foreach (var label in localized) {
                label.textKey = key;
                label.sheetTitle = TextSheet;
                label.OnValidate();
                label.RefreshTextFromLocalization();
            }

            if (localized.Length == 0) {
                foreach (var label in entry.GetComponentsInChildren<Text>(true)) label.text = text;
            }

            foreach (var trigger in entry.GetComponentsInChildren<EventTrigger>(true)) trigger.triggers.Clear();

            // Takes the place of Quit, which moves down by one step for each
            if (placed && entry.transform is RectTransform own) {
                var step = _movedFrom - above!.anchoredPosition;
                own.anchoredPosition = _movedFrom + step * _entries.Count;
                below!.anchoredPosition = _movedFrom + step * (_entries.Count + 1);
            }

            _entries.Add((kind, entry, entry.GetComponentInChildren<PauseMenuButton>(true)));
        }

        TestEventLog.Log(
            "server_settings_menu", ("action", "entry_added"), ("layout", layout),
            ("entries", string.Join(",", wanted))
        );
        return;

        Transform Item(Transform item) {
            while (item.parent != list) item = item.parent;
            return item;
        }
    }

    /// <summary>Up and down lead over the entries; the game links its own buttons anew each time it shows them.</summary>
    private void Link() {
        if (_options == null || _quit == null || _entries.Any(e => e.Button == null)) return;

        Selectable previous = _options;
        foreach (var (_, _, button) in _entries) {
            button.interactable = _options.interactable;
            Set(previous, null, button);
            Set(button, previous, null);
            previous = button;
        }

        Set(previous, null, _quit);
        Set(_quit, previous, null);
    }

    private static void Set(Selectable item, Selectable? up, Selectable? down) {
        var navigation = item.navigation;
        if ((up == null || navigation.selectOnUp == up) && (down == null || navigation.selectOnDown == down)) return;

        if (up != null) navigation.selectOnUp = up;
        if (down != null) navigation.selectOnDown = down;
        item.navigation = navigation;
    }

    private void Remove() {
        if (_entries.Count == 0) return;

        var events = EventSystem.current;
        foreach (var (_, entry, button) in _entries) {
            if (entry == null) continue;

            if (button != null && events != null && events.currentSelectedGameObject == button.gameObject &&
                _options != null) {
                global::UIManager.HighlightSelectableNoSound(_options);
            }

            entry.SetActive(false);
            Object.Destroy(entry);
        }

        TestEventLog.Log("server_settings_menu", ("action", "entry_removed"));
        if (_moved != null) _moved.anchoredPosition = _movedFrom;
        if (_options != null && _quit != null) {
            var down = _options.navigation;
            down.selectOnDown = _quit;
            _options.navigation = down;
            var up = _quit.navigation;
            up.selectOnUp = _options;
            _quit.navigation = up;
        }

        _entries.Clear();
        _moved = null;
    }
}
