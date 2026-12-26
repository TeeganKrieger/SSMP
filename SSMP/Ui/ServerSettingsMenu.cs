// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GlobalEnums;
using SSMP.Game.Settings;
using SSMP.Ui.World;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

namespace SSMP.Ui;

/// <summary>
/// The server settings pages of the pause menu, for the host and server admins: the groups of the
/// <see cref="SettingCatalog"/>, and one row per setting. In multiplayer the game goes on behind it, so it watches for
/// everything that must close it. While it is open, and after it until the buttons are let go, the pause menu behind
/// gets no input and the game cannot be unpaused by a press that was meant for this menu.
/// </summary>
internal class ServerSettingsMenu {
    private const string Title = "Server Settings";
    private const string Back = "Back";
    private const string Reset = "Reset";
    private const string ResetAll = "Reset all";
    private const string ResetQuestion = "Reset all server settings?";
    private const string NoAnswer = "No answer from the server.";

    /// <summary>A number or choice is sent this long after the last press.</summary>
    private const float SendDelay = 0.4f;
    private const float AnswerWait = 3f;
    private const float StatusTime = 6f;
    /// <summary>Holding left or right this long makes the steps larger.</summary>
    private const float FastAfter = 1.5f;
    private const int FastSteps = 5;
    private const int FreeFrames = 5;

    private class Change {
        public string Value = "";
        public float Due;
        public bool Sent;
    }

    private readonly WorldScreen _screen = new() { Dim = true };
    private readonly PauseMenuEntry _entry;
    private readonly Dictionary<string, Change> _changes = new();

    /// <summary>The real settings, set by the client manager.</summary>
    public IServerSettingsSource? Source;

    /// <summary>What the open menu shows: the real one, or a made-up one for looking at it.</summary>
    private IServerSettingsSource? _open;

    private string? _group;
    private string _drawn = "";
    private string _status = "";
    private float _statusUntil;
    private int _refusals;
    private bool _jumped;
    private float _holdSince;

    private string _scene = "";
    private bool _paused;
    private int _health;
    private bool _releasing;
    private int _freeFrames;
    private bool _wasAllowed;
    private CanvasGroup? _pauseScreen;
    private float _pauseAlpha;

    public ServerSettingsMenu() {
        _screen.TakenOver = () => Close("other_menu");
        _entry = new PauseMenuEntry(() => {
            if (Source != null) Open(Source, null);
        });
    }

    public void Initialize() {
        _entry.Initialize();
        MonoBehaviourUtil.Instance.OnUpdateEvent += Update;
    }

    public bool IsOpen => _open != null;

    /// <summary>Whether the game's menu has to ignore controller and keyboard.</summary>
    public bool Blocking => IsOpen || _releasing;

    private static bool Paused =>
        global::UIManager.instance != null && global::UIManager.instance.uiState == UIState.PAUSED;

    private static int Health => PlayerData.instance is { } data ? data.health + data.healthBlue : 0;

    #region Opening and closing

    public void Open(IServerSettingsSource source, string? group) {
        if (IsOpen) return;

        _open = source;
        _releasing = false;
        _group = group;
        _drawn = "";
        _status = "";
        _jumped = false;
        _changes.Clear();
        _refusals = source.Refusals;
        _scene = SceneManager.GetActiveScene().name;
        _paused = Paused;
        _health = Health;

        var ui = global::UIManager.instance;
        if (_paused && ui != null && ui.pauseMenuScreen != null) {
            // The page takes the place of the pause menu; the mouse cannot reach what is hidden
            _pauseScreen = ui.pauseMenuScreen.ScreenCanvasGroup;
            if (_pauseScreen != null) {
                _pauseAlpha = _pauseScreen.alpha;
                _pauseScreen.alpha = 0f;
                _pauseScreen.interactable = false;
                _pauseScreen.blocksRaycasts = false;
            }
        }

        TestEventLog.Log("server_settings_menu", ("action", "open"), ("page", group ?? "groups"));
        Hold();
        Draw();
    }

    public void Close(string reason) {
        var source = _open;
        if (source == null) return;

        // What was chosen but not sent yet still counts
        if (source.Connected && source.Allowed) {
            foreach (var pair in _changes) {
                if (!pair.Value.Sent) source.Change(pair.Key, pair.Value.Value);
            }
        }

        _changes.Clear();
        _open = null;
        _screen.Close();
        _releasing = true;
        _freeFrames = 0;

        if (_pauseScreen != null && Paused) {
            _pauseScreen.alpha = _pauseAlpha;
            _pauseScreen.interactable = true;
            _pauseScreen.blocksRaycasts = true;
        }

        _pauseScreen = null;
        TestEventLog.Log("server_settings_menu", ("action", "close"), ("reason", reason));
    }

    /// <summary>Why the menu has to go now, or null.</summary>
    private string? CloseReason(IServerSettingsSource source) {
        if (!source.Connected) return "disconnected";
        if (!source.Allowed) return "not_admin";
        if (SceneManager.GetActiveScene().name != _scene) return "room_changed";
        if (!_paused) return null;

        if (!Paused) return "unpaused";
        if (global::UIManager.instance.menuState != MainMenuState.PAUSE_MENU) return "menu_changed";
        if (HeroController.SilentInstance is { cState.dead: true }) return "died";

        var health = Health;
        if (health < _health) return "hit";
        // A hit forbids the pause as well
        if (PlayerData.instance is { disablePause: true }) return "no_pause";

        _health = health;
        return null;
    }

    /// <summary>Keep the pause and the menu behind from reacting.</summary>
    private static void Hold() {
        var input = global::InputHandler.Instance;
        if (input != null) input.PreventPause();

        var events = EventSystem.current;
        if (events == null) return;

        events.sendNavigationEvents = false;
        if (events.currentSelectedGameObject != null) events.SetSelectedGameObject(null);
    }

    private void Release() {
        var paused = Paused;
        if (paused) {
            Hold();
            _freeFrames = TitleMenuGuard.AnyHeld() ? 0 : _freeFrames + 1;
            if (_freeFrames < FreeFrames) return;
        }

        _releasing = false;
        var input = global::InputHandler.Instance;
        if (input != null) input.AllowPause();

        var events = EventSystem.current;
        if (events != null) events.sendNavigationEvents = MenuInput.GameTakesInput;

        var ui = global::UIManager.instance;
        if (!paused || ui == null || ui.menuState != MainMenuState.PAUSE_MENU) return;

        var button = _entry.Button;
        var selectable = button != null ? button.GetComponent<UnityEngine.UI.Selectable>() : null;
        if (selectable == null) selectable = ui.pauseMenuScreen.defaultHighlight;
        if (selectable == null) {
            selectable = ui.pauseMenuScreen.GetComponentInChildren<UnityEngine.UI.Selectable>();
        }

        if (selectable != null) global::UIManager.HighlightSelectableNoSound(selectable);
    }

    #endregion

    private void Update() {
        var source = Source;
        var allowed = source is { Connected: true, Allowed: true };
        if (_wasAllowed && !allowed && source is { Connected: true }) {
            UiManager.InternalChatBox.AddMessage("You are no longer a server admin.");
        }

        _wasAllowed = allowed;
        _entry.Update(allowed);

        if (_open == null) {
            if (_releasing) Release();
            return;
        }

        if (CloseReason(_open) is { } reason) {
            Close(reason);
            return;
        }

        Hold();
        ReadButtons();
        if (_open == null) return;

        SendChanges(_open);
        Draw();
    }

    private void ReadButtons() {
        var input = global::InputHandler.Instance;
        if (input == null) return;

        var actions = input.inputActions;
        if (!actions.Left.IsPressed && !actions.Right.IsPressed && !Input.GetKey(KeyCode.LeftArrow) &&
            !Input.GetKey(KeyCode.RightArrow)) {
            _holdSince = Time.unscaledTime;
        }

        if (!_screen.OnButtons) _jumped = false;

        // The pause button goes back as cancel does; Escape is both and is read by the screen already
        if (actions.Pause.WasPressed && !Input.GetKey(KeyCode.Escape)) _screen.Back();
    }

    #region Values

    private string Value(SettingInfo info) =>
        _changes.TryGetValue(info.Id, out var change) ? change.Value : info.Read(_open!.Settings);

    private bool Usable(SettingInfo info) =>
        info.Parent == null || SettingCatalog.Find(info.Parent) is not { } parent || Value(parent) != "false";

    /// <summary>Show a new value at once and send it soon.</summary>
    private void Set(SettingInfo info, string value, float delay) {
        // As the server will store it
        var copy = new ServerSettings();
        if (info.Write(copy, value) != null) return;

        _changes[info.Id] = new Change { Value = info.Read(copy), Due = Time.unscaledTime + delay };
        _status = "";
    }

    private void Step(SettingInfo info, int direction) {
        if (!Usable(info)) return;

        var value = Value(info);
        if (info.IsSwitch) {
            Set(info, value == "true" ? "false" : "true", 0f);
            return;
        }

        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return;

        if (info.Choices != null) {
            var count = info.Choices.Count;
            number = ((int) number + direction + count) % count;
        } else {
            var step = info.Step * (Time.unscaledTime - _holdSince > FastAfter ? FastSteps : 1);
            number = System.Math.Round(number + direction * step, 2);
            number = System.Math.Max(info.Min, System.Math.Min(info.Max, number));
        }

        Set(info, number.ToString("0.##", CultureInfo.InvariantCulture), SendDelay);
    }

    private void SendChanges(IServerSettingsSource source) {
        if (source.Refusals != _refusals) {
            _refusals = source.Refusals;
            _changes.Clear();
            Say(source.Refusal);
        }

        foreach (var pair in _changes.ToList()) {
            var change = pair.Value;
            if (Time.unscaledTime < change.Due) continue;

            if (!change.Sent) {
                change.Sent = true;
                change.Due = Time.unscaledTime + AnswerWait;
                source.Change(pair.Key, change.Value);
                continue;
            }

            // The time for an answer is over
            _changes.Remove(pair.Key);
            Say(NoAnswer);
        }

        // Arrived: from here on the server's value is shown, also if somebody else changes it
        foreach (var pair in _changes.Where(c => c.Value.Sent).ToList()) {
            if (SettingCatalog.Find(pair.Key)?.Read(source.Settings) == pair.Value.Value) _changes.Remove(pair.Key);
        }

        if (_status.Length > 0 && Time.unscaledTime >= _statusUntil) _status = "";
    }

    private void Say(string status) {
        _status = status;
        _statusUntil = Time.unscaledTime + StatusTime;
    }

    private void AskResetAll() => _screen.Ask(ResetQuestion, "", yes => {
        if (!yes || _open == null) return;

        foreach (var info in SettingCatalog.All) {
            if (Value(info) != info.Default) Set(info, info.Default, 0f);
        }
    });

    #endregion

    #region Pages

    /// <summary>Draw the page anew if anything on it is different, also by a change made elsewhere.</summary>
    private void Draw() {
        if (_open == null) return;

        var now = _group + "|" + _status + "|" + string.Join(",", SettingCatalog.All.Select(Value));
        if (now == _drawn) return;

        _drawn = now;
        _screen.Show(_group == null ? Groups(null) : Group(_group));
    }

    private void Go(string? group) {
        var from = _group;
        _group = group;
        _jumped = false;
        _drawn = "";
        if (_open == null) return;

        TestEventLog.Log("server_settings_menu", ("action", "page"), ("page", group ?? "groups"));
        // Back on the list, the group that was left is selected
        if (group == null) _screen.Show(Groups(from));
        Draw();
    }

    private Page Groups(string? select) => new() {
        Id = "server_settings",
        Title = Title,
        Kind = PageKind.Entries,
        Error = _status,
        Select = select,
        Rows = SettingCatalog.All.Select(s => s.Group).Distinct()
            .Select(group => new PageRow { Key = group, Title = group }).ToList(),
        Choose = row => Go(row.Key),
        Back = () => Close("back"),
        Buttons = [
            new PageButton { Label = Back },
            new PageButton {
                Label = ResetAll, Press = AskResetAll,
                Enabled = SettingCatalog.All.Any(s => Value(s) != s.Default)
            }
        ]
    };

    private Page Group(string group) => new() {
        Id = "server_settings:" + group,
        Title = group,
        Error = _status,
        Rows = SettingCatalog.All.Where(s => s.Group == group).Select(info => new PageRow {
            Key = info.Id,
            Title = info.Name,
            Right = Display(info, Value(info)),
            Marked = Value(info) != info.Default,
            Enabled = Usable(info),
            Arrows = true,
            Heading = info.Section?.Name ?? "",
            HeadingNote = info.Section?.Help ?? ""
        }).ToList(),
        Help = row => Help(SettingCatalog.Find(row.Key)!),
        TwoLineHelp = true,
        Adjust = (row, direction) => {
            Step(SettingCatalog.Find(row.Key)!, direction);
            Draw();
        },
        // Confirm flips a switch; on a changed number or choice it leads to "Reset"
        Choose = row => {
            var info = SettingCatalog.Find(row.Key)!;
            if (info.IsSwitch) {
                Step(info, 1);
                Draw();
            } else if (row.Marked && row.Enabled) {
                _jumped = true;
                _screen.FocusButton(1);
            }
        },
        Back = () => {
            // From "Reset" reached by confirm, back to the row first
            if (_jumped && _screen.OnButtons && !Input.GetMouseButtonDown(0)) {
                _jumped = false;
                _screen.FocusRows();
                return;
            }

            Go(null);
        },
        Buttons = [
            new PageButton { Label = Back },
            new PageButton {
                Label = Reset,
                For = row => row is { Marked: true, Enabled: true },
                Press = () => {
                    if (_screen.Selected is not { } row) return;

                    var info = SettingCatalog.Find(row.Key)!;
                    Set(info, info.Default, 0f);
                    _screen.FocusRows();
                    Draw();
                }
            }
        ]
    };

    private static string Display(SettingInfo info, string value) {
        if (info.IsSwitch) return value == "true" ? "On" : "Off";
        if (info.Choices == null) return value;

        return int.TryParse(value, out var index) && index >= 0 && index < info.Choices.Count
            ? info.Choices[index]
            : value;
    }

    private string Help(SettingInfo info) => Usable(info) ? DefaultHelp(info) : NeedsHelp(info);

    private static string DefaultHelp(SettingInfo info) =>
        $"{info.Help} <color=#ffffff99>Default: {Display(info, info.Default)}.</color>";

    private static string NeedsHelp(SettingInfo info) =>
        $"{info.Help} Needs \"{SettingCatalog.Find(info.Parent!)!.Name}\".";

    #endregion

    #region For looking at it from tools

    /// <summary>The page, the selected row and what it shows.</summary>
    internal string State() {
        if (_open == null) return "closed";

        var row = _screen.Selected;
        return $"page={_group ?? "groups"} row={row?.Key} value={row?.Right} buttons={_screen.OnButtons} " +
               $"asking={_screen.Asking} status={_status}";
    }

    internal string Select(string id) {
        if (_open == null) return "closed";

        var info = SettingCatalog.Find(id);
        var group = info?.Group ?? SettingCatalog.All.Select(s => s.Group).FirstOrDefault(g => g == id);
        if (group == null) return "unknown";

        Go(info == null ? null : group);
        _screen.Select(info?.Id ?? group);
        return State();
    }

    internal string SetValue(string id, string value) {
        if (_open == null) return "closed";
        if (SettingCatalog.Find(id) is not { } info) return "unknown";
        if (info.Write(new ServerSettings(), value) is { } error) return error;

        Set(info, value, 0f);
        Draw();
        return State();
    }

    /// <summary>Every name, value, help and heading text of the settings, measured in the open menu.</summary>
    internal string Measure() {
        if (_open == null) return "closed";

        var result = _screen.Measure(SettingCatalog.All.Select(s => (s.Name, false))
            .Concat(SettingCatalog.All.Select(s => s.Group).Distinct().Select(g => (g, false)))
            .Concat(SettingCatalog.All.SelectMany(s => s.Choices ?? []).Select(c => (c, true))));
        // Both endings a help line can have
        result += " | " + _screen.MeasureHelp(SettingCatalog.All.Select(s => (s.Id, DefaultHelp(s)))
            .Concat(SettingCatalog.All.Where(s => s.Parent != null).Select(s => (s.Id + " (greyed)", NeedsHelp(s)))));
        // The share of their size that name and note of a heading keep
        result += " | headings: " + string.Join("; ", SettingCatalog.All.Select(s => s.Section)
            .Where(section => section != null).Distinct()
            .Select(section => _screen.MeasureHeading(section!.Name, section.Help)));
        TestEventLog.Log("server_settings_fit", ("result", result));
        return result;
    }

    internal string AskReset() {
        if (_open == null) return "closed";

        Go(null);
        AskResetAll();
        return State();
    }

    #endregion
}
