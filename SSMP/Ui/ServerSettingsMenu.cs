// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GlobalEnums;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Game.Client.Hunt;
using SSMP.Game.Client.Run;
using SSMP.Game.Server;
using SSMP.Ui.Hunt;
using SSMP.Ui.World;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using CharacterInfo = SSMP.Game.World.CharacterInfo;

namespace SSMP.Ui;

/// <summary>
/// The server settings pages of the pause menu, for the host and server admins: the groups of the
/// <see cref="SettingCatalog"/>, and one row per setting. With a world open also its rules, to read, and its characters
/// with their difficulty. What was set when the world was created is greyed. In multiplayer the game goes on behind it, so it watches for
/// everything that must close it. While it is open, and after it until the buttons are let go, the pause menu behind
/// gets no input and the game cannot be unpaused by a press that was meant for this menu.
/// The pages "Match" and "Run", with entries of their own, are here as well, as they need the same care, and the page of
/// the player's own settings.
/// </summary>
internal class ServerSettingsMenu {
    private static string Title => Texts.Get("server_settings.title");
    private static string Back => Texts.Get("buttons.back");
    private static string Reset => Texts.Get("server_settings.reset");
    private static string ResetAll => Texts.Get("server_settings.reset_all");
    private static string ResetQuestion => Texts.Get("server_settings.reset_question");
    private static string NoAnswer => Texts.Get("server_settings.no_answer");
    private const string RulesGroup = "World Rules";
    private const string CharactersGroup = "Characters";
    private const string MatchGroup = "Match";
    private const string RunGroup = "Run";
    private const string OwnGroup = "Your Settings";
    private static string NameTitle => Texts.Get("characters.name_title");
    private static string GiveUpEntry => Texts.Get("match_menu.give_up");
    private static string GiveUpQuestion => Texts.Get("match_menu.give_up_question");
    private static string EndRunEntry => Texts.Get("match_menu.end_run");
    private static string EndRunQuestion => Texts.Get("match_menu.end_run_question");
    private static string Save => Texts.Get("server_settings.save");
    private static string Sent => Texts.Get("server_settings.sent");
    private static string ChangesInStandard => Texts.Get("characters.changes_in_standard");
    private static string OnlyShown => Texts.Get("characters.only_shown");
    private static string NoDifficulty => Texts.Get("characters.no_difficulty");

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

    /// <summary>The Manhunt match of this game, for the host's part of the pause menu.</summary>
    public HuntLink? Hunt;

    /// <summary>What a dead player of this game can do, set by the client manager.</summary>
    public IRunMenu? Run;

    /// <summary>The player's own settings, set by the client manager.</summary>
    public ISessionSettingsSource? Own;

    /// <summary>The page of the player's own settings, the rows of the title menu's page.</summary>
    private readonly OwnSettingsPage _ownPage;

    /// <summary>Where "Back" leads from that page.</summary>
    private Action _ownBack = () => { };

    /// <summary>Opened on the page of the match, which the other pages lead back to.</summary>
    private bool _fromMatch;

    private bool ManagesMatch => Hunt is { InMatch: true, Status.CanManage: true };

    private bool CanGiveUp => Run?.CanGiveUp == true;
    private bool CanEndRun => Run?.CanEndRun == true;

    /// <summary>Whether there is a "Match" entry: for who runs the match, and for a dead runner.</summary>
    private bool HasMatchPage => ManagesMatch || Hunt is { InMatch: true } && CanGiveUp;

    /// <summary>Whether there is a "Run" entry. In a match its choices are part of "Match".</summary>
    private bool HasRunPage => Hunt is not { InMatch: true } && (CanGiveUp || CanEndRun);

    /// <summary>The pages that are for everybody, not only for admins.</summary>
    private bool OnOwnPage => _group is MatchGroup or RunGroup or OwnGroup;

    /// <summary>What the open menu shows: the real one, or a made-up one for looking at it.</summary>
    private IServerSettingsSource? _open;

    private string? _group;
    /// <summary>The ID of the character whose page is open, within the characters.</summary>
    private string? _character;
    /// <summary>The difficulty on that page, and whether something was pressed on it.</summary>
    private DifficultyRows? _difficulty;
    private bool _difficultyTouched;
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
        _ownPage = new OwnSettingsPage(() => Own!, AskOwnName, Draw, () => _ownBack());
        _screen.TakenOver = () => Close("other_menu");
        _entry = new PauseMenuEntry(kind => {
            if (Source != null) {
                Open(Source, kind switch {
                    PauseMenuEntry.Kind.Match => MatchGroup,
                    PauseMenuEntry.Kind.Run => RunGroup,
                    PauseMenuEntry.Kind.Own => OwnGroup,
                    _ => null
                });
            }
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
        _fromMatch = group == MatchGroup;
        // Opened from its own entry, "Back" closes
        _ownBack = () => Close("back");
        Own?.ClearNameStatus();
        _character = null;
        if (source.Allowed) source.AskCharacters();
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
        if (!OnOwnPage && !source.Allowed) return "not_admin";
        if (_group == RunGroup && !HasRunPage || _group == MatchGroup && !HasMatchPage) return "nothing_to_do";
        if (SceneManager.GetActiveScene().name != _scene) return "room_changed";
        if (!_paused) return null;

        if (!Paused) return "unpaused";
        if (global::UIManager.instance.menuState != MainMenuState.PAUSE_MENU) return "menu_changed";
        // A dead player sees the health of who they watch, and nothing can happen to them
        if (CanGiveUp) return null;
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
            UiManager.InternalChatBox.AddMessage(Texts.Get("server_settings.no_longer_admin"));
        }

        _wasAllowed = allowed;
        var entries = new List<PauseMenuEntry.Kind>(2);
        if (HasMatchPage) {
            entries.Add(PauseMenuEntry.Kind.Match);
        } else {
            if (allowed) entries.Add(PauseMenuEntry.Kind.Settings);
            else if (Own != null && source is { Connected: true }) entries.Add(PauseMenuEntry.Kind.Own);
            if (HasRunPage && source is { Connected: true }) entries.Add(PauseMenuEntry.Kind.Run);
        }

        _entry.Update(entries);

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

    /// <summary>Whether the setting belongs to the world's creation.</summary>
    private bool Locked(SettingInfo info) => RuleCatalog.LockOf(_open!.Gamemode, info.Id) != SettingLock.Open;

    private bool HasEffect(SettingInfo info) =>
        info.Parent == null || SettingCatalog.Find(info.Parent) is not { } parent || Value(parent) != "false";

    private bool Usable(SettingInfo info) => !Locked(info) && HasEffect(info);

    private bool Changed(SettingInfo info) => !Locked(info) && Value(info) != Default(info);

    private string Default(SettingInfo info) => info.DefaultFor(_open!.Gamemode);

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
            Set(info, WorldPageRows.Stepped(info, value, direction), 0f);
            return;
        }

        var steps = info.Choices == null && Time.unscaledTime - _holdSince > FastAfter ? FastSteps : 1;
        Set(info, WorldPageRows.Stepped(info, value, direction, steps), SendDelay);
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
            if (Changed(info)) Set(info, Default(info), 0f);
        }
    });

    #endregion

    #region Pages

    /// <summary>Draw the page anew if anything on it is different, also by a change made elsewhere.</summary>
    private void Draw() {
        if (_open == null) return;

        var now = string.Join("|", _group, _character, _status, _open.Gamemode, Hunt?.Status?.Phase,
            ManagesMatch, CanGiveUp, CanEndRun,
            string.Join(",", SettingCatalog.All.Select(Value)),
            _open.Rules is { } rules ? string.Join(",", RuleCatalog.All.Select(r => r.Read(rules))) : "",
            _open.Characters is { } characters
                ? string.Join(",", characters.Select(c => $"{c.Id}:{c.Name}:{c.Life}:{Difficulty(c.Difficulty)}"))
                : "none",
            Difficulty(_difficulty?.Profile),
            Own?.Name, Own?.BossFightOpacity, Own?.NewsInChat, Own?.NameStatus);
        if (now == _drawn) return;

        _drawn = now;
        _screen.Show(Build(null));

        static string Difficulty(DifficultyProfile? profile) => profile == null
            ? ""
            : string.Join("/", profile.Preset, profile.DamageTakenMultiplier, profile.MaxDamagePerHit,
                profile.DamageDealtMultiplier, profile.HazardProtection, profile.InvulnerabilityMultiplier);
    }

    private Page Build(string? select) => _group switch {
        null => Groups(select),
        MatchGroup => MatchPage(),
        RunGroup => RunPage(),
        OwnGroup => OwnPage(),
        RulesGroup when _open!.Rules is { } rules => RulesPage(rules),
        CharactersGroup when _character != null && Find(_character) is { } character => CharacterPage(character),
        CharactersGroup when _open!.Characters != null => CharactersPage(select),
        RulesGroup or CharactersGroup => Groups(_group),
        _ => Group(_group)
    };

    private void Go(string? group) {
        var from = _group;
        _group = group;
        _character = null;
        _difficulty = null;
        _jumped = false;
        _drawn = "";
        if (_open == null) return;

        TestEventLog.Log("server_settings_menu", ("action", "page"), ("page", group ?? "groups"));
        if (group == CharactersGroup) _open.AskCharacters();
        // Back on the list, the group that was left is selected
        if (group == null) _screen.Show(Groups(from));
        Draw();
    }

    /// <summary>What a group or page is called; the code knows them by their fixed names.</summary>
    private static string GroupTitle(string group) => group switch {
        RulesGroup => WorldUiTexts.WorldRulesTitle,
        CharactersGroup => Util.Texts.Get("server_settings.pages.characters"),
        MatchGroup => Util.Texts.Get("server_settings.pages.match"),
        RunGroup => Util.Texts.Get("server_settings.pages.run"),
        OwnGroup => PauseMenuEntry.OwnText,
        _ => SettingCatalog.GroupTitle(group)
    };

    private Page Groups(string? select) {
        var names = SettingCatalog.All.Select(s => s.Group).Distinct().ToList();
        if (_open!.Rules != null) names.Add(RulesGroup);
        if (_open.Characters != null) names.Add(CharactersGroup);
        var rows = names.Select(group => new PageRow { Key = group, Title = GroupTitle(group) }).ToList();
        // The player's own come first, apart from those of the server
        if (Own != null) rows.Insert(0, new PageRow { Key = OwnGroup, Title = GroupTitle(OwnGroup), SetApart = true });
        return new Page {
            Id = "server_settings",
            Title = Title,
            Kind = PageKind.Entries,
            Error = _status,
            Select = select,
            Rows = rows,
            Choose = row => {
                if (row.Key == OwnGroup) GoToOwn(null);
                else Go(row.Key);
            },
            Back = () => {
                if (_fromMatch && ManagesMatch) Go(MatchGroup);
                else Close("back");
            },
            Buttons = [
                new PageButton { Label = Back },
                new PageButton { Label = ResetAll, Press = AskResetAll, Enabled = SettingCatalog.All.Any(Changed) }
            ]
        };
    }

    /// <summary>What the host does with a running match, and a dead runner for themselves.</summary>
    private Page MatchPage() {
        var rows = new List<PageRow>();
        if (ManagesMatch) {
            var paused = Hunt!.Status!.Phase == HuntPhase.Paused;
            rows.Add(new PageRow {
                Key = paused ? "resume" : "pause",
                Title = paused ? HuntUiTexts.ResumeMatch : HuntUiTexts.PauseMatch,
                // Nothing to pause while the games still load
                Enabled = Hunt.Status.Phase != HuntPhase.Loading
            });
            rows.Add(new PageRow { Key = "abort", Title = HuntUiTexts.EndMatch });
        }

        if (CanGiveUp) rows.Add(new PageRow { Key = "giveup", Title = GiveUpEntry });
        if (Own != null) rows.Add(new PageRow { Key = "own", Title = PauseMenuEntry.OwnText });
        if (_open!.Allowed) rows.Add(new PageRow { Key = "settings", Title = Title });
        return new Page {
            Id = "server_settings:" + MatchGroup,
            Title = GroupTitle(MatchGroup),
            Kind = PageKind.Entries,
            Rows = rows,
            Choose = row => {
                if (!row.Enabled) return;

                switch (row.Key) {
                    case "settings":
                        Go(null);
                        break;
                    case "own":
                        GoToOwn(MatchGroup);
                        break;
                    case "giveup":
                        AskGiveUp();
                        break;
                    case "abort":
                        _screen.Ask(HuntUiTexts.EndMatch, HuntUiTexts.EndQuestion, yes => {
                            if (yes) Act(HuntActionKind.Abort);
                        });
                        break;
                    default:
                        Act(row.Key == "resume" ? HuntActionKind.Resume : HuntActionKind.Pause);
                        break;
                }
            },
            Back = () => Close("back"),
            Buttons = [new PageButton { Label = Back }]
        };

        void Act(HuntActionKind kind) {
            Hunt?.Send?.Invoke(new HuntAction { Kind = kind });
            TestEventLog.Log("server_settings_menu", ("action", "match"), ("kind", kind.ToString()));
            Close("match_action");
        }
    }

    /// <summary>The page of the player's own settings, from the groups or the match page.</summary>
    private void GoToOwn(string? from) {
        _ownBack = () => Go(from);
        Own?.ClearNameStatus();
        Go(OwnGroup);
    }

    private Page OwnPage() {
        var page = _ownPage.Build();
        page.Id = "server_settings:own";
        page.Title = PauseMenuEntry.OwnText;
        page.Error = Own!.NameStatus;
        return page;
    }

    private void AskOwnName() => _screen.AskName(
        NameTitle, Own!.Name, name => {
            if (_open == null) return;

            Own!.Name = name;
            Draw();
        }, null, (_, letter) => char.IsLetterOrDigit(letter), ServerManager.MaxUsernameLength
    );

    /// <summary>What a dead player can do in a Steel Soul world, and the host with a run that waits.</summary>
    private Page RunPage() {
        var rows = new List<PageRow>();
        if (CanGiveUp) rows.Add(new PageRow { Key = "giveup", Title = GiveUpEntry });
        if (CanEndRun) rows.Add(new PageRow { Key = "endrun", Title = EndRunEntry });
        return new Page {
            Id = "server_settings:" + RunGroup,
            Title = GroupTitle(RunGroup),
            Kind = PageKind.Entries,
            Rows = rows,
            Choose = row => {
                if (row.Key == "giveup") {
                    AskGiveUp();
                    return;
                }

                _screen.Ask(EndRunEntry, EndRunQuestion, yes => {
                    if (!yes || !CanEndRun) return;

                    Run!.EndRun();
                    TestEventLog.Log("server_settings_menu", ("action", "run"), ("kind", "EndRun"));
                    Close("run_action");
                });
            },
            Back = () => Close("back"),
            Buttons = [new PageButton { Label = Back }]
        };
    }

    private void AskGiveUp() => _screen.Ask(GiveUpEntry, GiveUpQuestion, yes => {
        if (!yes || _open == null || !CanGiveUp) return;

        Run!.GiveUp();
        TestEventLog.Log("server_settings_menu", ("action", "run"), ("kind", "GiveUp"));
        Close("run_action");
    });

    private Page RulesPage(WorldRules rules) => new() {
        Id = "server_settings:" + RulesGroup,
        Title = GroupTitle(RulesGroup),
        Error = _status,
        Rows = WorldPageRows.Rules(_open!.Gamemode, rules),
        Notice = WorldPageRows.LockedHelp,
        Help = row => RuleCatalog.Find(row.Key)?.Help ?? "",
        TwoLineHelp = true,
        Back = () => Go(null),
        Buttons = [new PageButton { Label = Back }]
    };

    private CharacterInfo? Find(string id) => _open?.Characters?.FirstOrDefault(c => c.Id == id);

    private Page CharactersPage(string? select) => new() {
        Id = "server_settings:" + CharactersGroup,
        Title = GroupTitle(CharactersGroup),
        Status = _status,
        Select = select,
        OneClick = true,
        Empty = Texts.Get("characters.none_in_world"),
        Rows = _open!.Characters!.Select(c => new PageRow {
            Key = c.Id,
            Title = c.Name,
            Right = c.Difficulty is { } difficulty ? DifficultyRows.Name(difficulty) : Texts.Get("characters.not_set")
        }).ToList(),
        Help = row => Find(row.Key) is { } c ? WorldUiTexts.CharacterHelp(c) : "",
        Choose = row => ShowCharacter(row.Key),
        Back = () => Go(null),
        Buttons = [new PageButton { Label = Back }]
    };

    private void ShowCharacter(string id) {
        _character = id;
        _difficulty = null;
        _difficultyTouched = false;
        _status = "";
        _drawn = "";
        TestEventLog.Log("server_settings_menu", ("action", "page"), ("page", "character"));
        Draw();
    }

    private Page CharacterPage(CharacterInfo character) {
        var editable = _open!.Gamemode == Gamemode.Standard;
        // What nothing was pressed on follows the server
        if (_difficulty == null || !_difficultyTouched ||
            character.Difficulty != null && _difficulty.Profile.Equals(character.Difficulty)) {
            _difficulty = new DifficultyRows(character.Difficulty, _open.Rules);
            _difficultyTouched = false;
        }

        var difficulty = _difficulty;
        var page = new Page {
            Id = "server_settings:character",
            Title = character.Name,
            Short = true,
            OneClick = true,
            Status = _status,
            Rows = difficulty.Rows(editable),
            Notice = character.Difficulty == null ? NoDifficulty : editable ? "" : OnlyShown,
            Help = row => editable ? difficulty.Help(row.Key) : $"{difficulty.Help(row.Key)} {ChangesInStandard}",
            TwoLineHelp = true,
            Adjust = (row, direction) => Step(row.Key, direction),
            Choose = row => {
                if (row.Enabled) Step(row.Key, 1);
            },
            Back = () => {
                var from = _character;
                _character = null;
                _difficulty = null;
                _status = "";
                _drawn = "";
                _screen.Show(CharactersPage(from));
            },
            Buttons = [new PageButton { Label = Back }]
        };
        if (editable) {
            page.Buttons.Add(new PageButton {
                Label = Save,
                Enabled = character.Difficulty == null || !difficulty.Profile.Equals(character.Difficulty),
                Press = () => {
                    _open.SetDifficulty(character.Id, difficulty.Profile.Clone());
                    _open.AskCharacters();
                    Say(Sent);
                    _screen.FocusRows();
                    Draw();
                }
            });
        }

        return page;

        void Step(string key, int direction) {
            difficulty.Step(key, direction);
            _difficultyTouched = true;
            _status = "";
            Draw();
        }
    }

    private Page Group(string group) => new() {
        Id = "server_settings:" + group,
        Title = GroupTitle(group),
        Error = _status,
        Rows = SettingCatalog.All.Where(s => s.Group == group).Select(info => new PageRow {
            Key = info.Id,
            Title = info.Name,
            Right = WorldPageRows.Display(info, Value(info)),
            Marked = Changed(info),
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
                    Set(info, Default(info), 0f);
                    _screen.FocusRows();
                    Draw();
                }
            }
        ]
    };

    private string Help(SettingInfo info) =>
        Locked(info) ? LockedHelp(info) : HasEffect(info) ? DefaultHelp(info) : NeedsHelp(info);

    private string LockedHelp(SettingInfo info) => $"{info.HelpFor(_open!.Gamemode)} {WorldPageRows.LockedHelp}";

    private string DefaultHelp(SettingInfo info) =>
        $"{info.HelpFor(_open!.Gamemode)} <color=#ffffff99>{DefaultNote(WorldPageRows.Display(info, Default(info)))}</color>";

    private static string DefaultNote(string value) => Texts.Get("server_settings.default", ("value", value));

    private static string NeedsHelp(SettingInfo info) =>
        Texts.Get("server_settings.needs", ("help", info.Help), ("setting", SettingCatalog.Find(info.Parent!)!.Name));

    #endregion

    #region For looking at it from tools

    /// <summary>The page, the selected row and what it shows.</summary>
    internal string State() {
        if (_open == null) return "closed";

        var row = _screen.Selected;
        var page = _character != null ? "character" : _group ?? "groups";
        return $"page={page} row={row?.Key} value={row?.Right} buttons={_screen.OnButtons} " +
               $"asking={_screen.Asking} status={_status}";
    }

    /// <summary>Everything on the page as text.</summary>
    internal string Describe() => _open == null ? "closed" : _screen.Describe();

    /// <summary>
    /// A setting, a group, a character (by name or ID), or a row of the page on show, such as a rule or a value of the
    /// difficulty.
    /// </summary>
    internal string Select(string id) {
        if (_open == null) return "closed";

        var info = SettingCatalog.Find(id);
        var group = info?.Group ?? SettingCatalog.All.Select(s => s.Group)
            .Concat([RulesGroup, CharactersGroup]).FirstOrDefault(g => g == id);
        if (group == null) {
            if (_open.Characters?.FirstOrDefault(c => c.Id == id || c.Name == id) is { } character) {
                Go(CharactersGroup);
                _screen.Select(character.Id);
                return State();
            }

            _screen.Select(id);
            return _screen.Selected?.Key == id ? State() : "unknown";
        }

        // A group is selected on the list of groups, a setting on its page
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

    /// <summary>Press a key: <c>left</c>, <c>right</c>, <c>confirm</c>, <c>back</c> or <c>button</c> (the second one).</summary>
    internal string Press(string key) {
        if (_open == null) return "closed";

        switch (key) {
            case "left":
                _screen.Adjust(-1);
                break;
            case "right":
                _screen.Adjust(1);
                break;
            case "confirm":
                _screen.Press();
                break;
            case "back":
                _screen.Back();
                break;
            case "button":
                _screen.FocusButton(1);
                _screen.Press();
                break;
            default:
                return "unknown key";
        }

        return State();
    }

    /// <summary>Every name, value, help and heading text of the settings, measured in the open menu.</summary>
    internal string Measure() {
        if (_open == null) return "closed";

        var result = _screen.Measure(SettingCatalog.All.Select(s => (s.Name, false))
            .Concat(SettingCatalog.All.Select(s => s.Group).Distinct().Select(g => (g, false)))
            .Concat(SettingCatalog.All.SelectMany(s => s.Choices ?? []).Select(c => (c, true)))
            .Concat(RuleCatalog.All.Select(r => (r.Name, false))));
        // Every ending a help line can have
        result += " | " + _screen.MeasureHelp(SettingCatalog.All.Select(s => (s.Id, DefaultHelp(s)))
            .Concat(SettingCatalog.All.Where(s => s.Parent != null).Select(s => (s.Id + " (greyed)", NeedsHelp(s))))
            .Concat(SettingCatalog.All.Select(s => (s.Id + " (locked)", LockedHelp(s))))
            .Concat(RuleCatalog.All.Select(r => (r.Id, r.Help))));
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
