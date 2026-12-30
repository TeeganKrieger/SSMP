// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Server;
using SSMP.Networking.Matchmaking.Protocol;
using SSMP.Ui.World;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Ui;

/// <summary>
/// The pages of the multiplayer menu, which take the place of the title menu. First what to do (host, join, own
/// settings), then with whom: Steam friends or an address, and with a matchmaking server also a lobby code or the public
/// lobbies. What the pages do is up to the <see cref="IMultiplayerSource"/>.
/// </summary>
internal class MultiplayerMenu {
    internal enum PageOf {
        Main, Host, HostSteam, HostLobby, HostAddress, Join, JoinLobby, JoinPublic, JoinAddress, Settings
    }

    private static string Hidden => Texts.Get("main_menu.name_hidden");
    private static string NotSet => Texts.Get("main_menu.name_not_set");
    private static string Back => Texts.Get("main_menu.buttons.back");
    private static string Host => Texts.Get("host_game.button_host");
    private static string Connect => Texts.Get("join_game.button_connect");
    private static string Connecting => Texts.Get("join_game.connecting");
    private static string WhoCanJoin => Texts.Get("host_game.who_can_join");
    private static string NameTitle => Texts.Get("host_game.name_title");
    private static string AddressTitle => Texts.Get("enter.address_title");
    private static string PortTitle => Texts.Get("enter.port_title");
    private static string CodeTitle => Texts.Get("host_game.code_row");
    private static string NameMissing => Texts.Get("enter.name_missing");
    private static string Checking => Texts.Get("matchmaking.checking");
    private static string Unavailable => Texts.Get("matchmaking.unavailable");
    private static string Outdated => Texts.Get("matchmaking.outdated");

    private const int DefaultPort = 26960;
    private const int CodeLimit = 12;
    private const int AddressLimit = 100;
    /// <summary>Seconds that a message stays while the menu is open. An error stays until the player goes on.</summary>
    private const float MessageTime = 10f;
    /// <summary>A message for a menu that was not open is not shown any more after this.</summary>
    private const float MessageAge = 60f;
    /// <summary>A second press on "Host" is ignored this long, while the first one is still at work.</summary>
    private const float HostWait = 8f;

    private readonly WorldScreen _screen = new();
    private readonly TitleNotice _notice;
    private readonly OwnSettingsPage _settings;

    /// <summary>The entry that was selected on each page, for the way back.</summary>
    private readonly Dictionary<PageOf, string> _selected = new();

    private IMultiplayerSource _source;
    private PageOf _page = PageOf.Main;
    private LobbyVisibility _steamVisibility = LobbyVisibility.FriendsOnly;
    private LobbyVisibility _lobbyVisibility = LobbyVisibility.Private;
    private string _code = "";
    private string _drawn = "";
    private bool _hadRows;

    private bool _isError;
    private float _messageLeft;
    private float _messageSince;
    private float _hostUntil;

    /// <summary>The message on show, or empty.</summary>
    public string Message { get; private set; } = "";

    public MultiplayerMenu(IMultiplayerSource source, TitleNotice notice) {
        _source = source;
        _notice = notice;
        _settings = new OwnSettingsPage(() => _source, () => AskName(null), () => Draw(), () => Go(PageOf.Main));
        MonoBehaviourUtil.Instance.OnUpdateEvent += Update;
    }

    public bool IsOpen => _screen.IsOpen;

    public void Open() {
        if (IsOpen) return;

        // What went well before says nothing here; an error is why the menu is open again
        if (!_isError || Time.unscaledTime - _messageSince > MessageAge) Clear();
        _hostUntil = 0f;
        Enter();
    }

    public void Close() {
        if (!IsOpen) return;

        Remember();
        _screen.Close();
        _drawn = "";
    }

    /// <summary>The next time, start with the first page.</summary>
    public void Reset() {
        _page = PageOf.Main;
        _selected.Clear();
    }

    /// <summary>Something else to show and do, for looking at the pages.</summary>
    internal void Use(IMultiplayerSource source) {
        _source = source;
        Clear();
        Reset();
        if (IsOpen) Go(PageOf.Main);
    }

    public void Say(string message, bool error = false) {
        Message = message;
        _isError = error;
        _messageLeft = MessageTime;
        _messageSince = Time.unscaledTime;
        // An attempt to host that failed can be repeated at once
        if (error) _hostUntil = 0f;
        TestEventLog.Log("multiplayer_menu_message", ("message", message), ("error", error), ("open", IsOpen));
        Draw();
    }

    public void Clear() {
        Message = "";
        _isError = false;
    }

    private void Update() {
        if (!IsOpen) return;

        TakeNotice();
        if (Message.Length > 0 && !_isError) {
            _messageLeft -= Time.unscaledDeltaTime;
            if (_messageLeft <= 0f) Clear();
        }

        ReadPause();
        if (IsOpen) Draw();
    }

    /// <summary>Why one is back on the title: here the message has its place, and stays.</summary>
    private void TakeNotice() {
        if (_notice.Message.Length == 0) return;

        Say(_notice.Message, true);
        _notice.Clear();
    }

    /// <summary>The player goes on after an error.</summary>
    private void Proceed() {
        if (_isError) Clear();
    }

    /// <summary>Start on a controller goes back as cancel does. Escape is both and is read by the screen already.</summary>
    private void ReadPause() {
        var input = global::InputHandler.Instance;
        if (input == null || !_screen.Listening || !input.inputActions.Pause.WasPressed ||
            Input.GetKey(KeyCode.Escape)) return;

        // A letter that is typed may be bound to it
        if (_screen.Asking && Platform.Current.WasLastInputKeyboard) return;

        _screen.Back();
    }

    #region Pages

    private void Remember() {
        if (_screen.Selected is { } row && _screen.PageId == Id(_page)) _selected[_page] = row.Key;
    }

    private void Go(PageOf page) {
        Remember();
        Proceed();
        _page = page;
        Enter();
    }

    private void Enter() {
        TestEventLog.Log("multiplayer_menu", ("page", _page.ToString()));
        _drawn = "";
        if (_page is PageOf.HostLobby or PageOf.JoinLobby or PageOf.JoinPublic) _source.CheckMatchmaking();
        if (_page == PageOf.JoinPublic) _source.FetchLobbies();
        Draw(true);
    }

    private static string Id(PageOf page) => "multiplayer:" + page;

    /// <summary>Draw the page anew if anything on it is different.</summary>
    private void Draw(bool open = false) {
        if (!IsOpen && !open) return;

        var page = Build();
        page.Id = Id(_page);
        page.Select = _selected.TryGetValue(_page, out var selected) ? selected : page.Select;
        SetStatus(page);

        var now = string.Join("|", page.Rows.Select(r => $"{r.Title}={r.Right},{r.Enabled}")
            .Concat(page.Buttons.Select(b => $"{b.Label},{b.Enabled}"))
            .Concat([page.Id, page.Error, page.Status, page.Empty]));
        if (now == _drawn) return;

        _drawn = now;
        // The lobbies have arrived: from "Refresh" to the first of them
        var arrived = _screen.PageId == page.Id && !_hadRows && page.Rows.Count > 0;
        _hadRows = page.Rows.Count > 0;
        _screen.Show(page);
        if (arrived && !_screen.Asking) _screen.FocusRows();
    }

    private void SetStatus(Page page) {
        if (Message.Length > 0) {
            if (_isError) page.Error = Message;
            else page.Status = Message;
            return;
        }

        // It can take longer than the message before it stays
        if (_source.Connecting) {
            page.Status = Connecting;
            return;
        }

        if (_page is not (PageOf.HostLobby or PageOf.JoinLobby or PageOf.JoinPublic)) return;

        switch (_source.Matchmaking) {
            case MatchmakingState.Checking:
                page.Status = Checking;
                break;
            case MatchmakingState.Unavailable:
                page.Error = Unavailable;
                break;
            case MatchmakingState.Outdated:
                page.Error = Outdated;
                break;
        }
    }

    private Page Build() => _page switch {
        PageOf.Host => HostPage(),
        PageOf.HostSteam => VisibilityPage(
            Texts.Get("host_game.steam_title"), "steam", true,
            // Without the list of public lobbies nobody could find a public one
            _source.LobbyService
                ? [LobbyVisibility.FriendsOnly, LobbyVisibility.Public, LobbyVisibility.Private]
                : [LobbyVisibility.FriendsOnly, LobbyVisibility.Private],
            () => _steamVisibility, value => _steamVisibility = value, _source.HostSteam
        ),
        PageOf.HostLobby => VisibilityPage(
            Texts.Get("host_game.code_title"), "code", _source.Matchmaking == MatchmakingState.Ready,
            [LobbyVisibility.Private, LobbyVisibility.Public],
            () => _lobbyVisibility, value => _lobbyVisibility = value, _source.HostLobby
        ),
        PageOf.HostAddress => HostAddressPage(),
        PageOf.Join => JoinPage(),
        PageOf.JoinLobby => JoinLobbyPage(),
        PageOf.JoinPublic => PublicPage(),
        PageOf.JoinAddress => JoinAddressPage(),
        PageOf.Settings => _settings.Build(),
        _ => MainPage()
    };

    private static PageRow Entry(string key, string title) => new() { Key = key, Title = title };

    private static Page Entries(string title, List<PageRow> rows, Action<string> choose, Action back,
        Func<string, string> help) => new() {
        Kind = PageKind.Entries,
        Title = title,
        Rows = rows,
        Choose = row => choose(row.Key),
        Help = row => help(row.Key),
        Back = back,
        Buttons = [new PageButton { Label = Back }]
    };

    private Page MainPage() => Entries(
        Texts.Get("main_menu.title"),
        [
            Entry("host", Texts.Get("main_menu.host")), Entry("join", Texts.Get("main_menu.join")), Entry("settings", Texts.Get("main_menu.settings"))
        ],
        key => {
            switch (key) {
                case "host":
                    Go(PageOf.Host);
                    break;
                case "join":
                    Go(PageOf.Join);
                    break;
                case "settings":
                    Go(PageOf.Settings);
                    break;
            }
        },
        () => _source.Leave(),
        key => key switch {
            "host" => Texts.Get("main_menu.host_help"),
            "join" => Texts.Get("main_menu.join_help"),
            _ => _source.Name.Length > 0 ? Texts.Get("main_menu.settings_help_named", ("player", _source.Name)) : Texts.Get("main_menu.settings_help")
        }
    );

    private Page HostPage() {
        var rows = new List<PageRow>();
        if (_source.Steam) rows.Add(Entry("steam", Texts.Get("host_game.steam")));
        if (_source.LobbyService) rows.Add(Entry("code", CodeTitle));
        rows.Add(Entry("address", Texts.Get("host_game.address_row")));
        return Entries(Texts.Get("host_game.title"), rows, key => Go(key switch {
            "steam" => PageOf.HostSteam,
            "code" => PageOf.HostLobby,
            _ => PageOf.HostAddress
        }), () => Go(PageOf.Main), key => key switch {
            "steam" => Texts.Get("host_game.steam_help"),
            "code" => Texts.Get("host_game.code_row_help"),
            _ => Texts.Get("host_game.address_row_help")
        });
    }

    private Page JoinPage() {
        var rows = new List<PageRow>();
        if (_source.Steam) rows.Add(Entry("steam", Texts.Get("join_game.steam")));
        if (_source.LobbyService) {
            rows.Add(Entry("code", CodeTitle));
            rows.Add(Entry("public", Texts.Get("join_game.lobbies")));
        }

        rows.Add(Entry("address", Texts.Get("join_game.address_row")));
        return Entries(Texts.Get("join_game.title"), rows, key => {
            switch (key) {
                case "steam":
                    _source.OpenSteamFriends();
                    break;
                case "code":
                    Go(PageOf.JoinLobby);
                    break;
                case "public":
                    Go(PageOf.JoinPublic);
                    break;
                default:
                    Go(PageOf.JoinAddress);
                    break;
            }
        }, () => Go(PageOf.Main), key => key switch {
            "steam" => Texts.Get("join_game.steam_help"),
            "code" => Texts.Get("join_game.code_help"),
            "public" => Texts.Get("join_game.lobbies_help"),
            _ => Texts.Get("join_game.address_row_help")
        });
    }

    private Page VisibilityPage(
        string title, string kind, bool ready, LobbyVisibility[] choices, Func<LobbyVisibility> get,
        Action<LobbyVisibility> set, Action<LobbyVisibility> host
    ) {
        return new Page {
            Title = title,
            Short = true,
            OneClick = true,
            Rows = [new PageRow { Key = "who", Title = WhoCanJoin, Right = Name(get()), Arrows = true }],
            Help = _ => (kind, get()) switch {
                (_, LobbyVisibility.Public) => Texts.Get("host_game.public_help"),
                (_, LobbyVisibility.FriendsOnly) => Texts.Get("host_game.friends_help"),
                ("steam", _) => Texts.Get("host_game.invite_help"),
                _ => Texts.Get("host_game.code_help")
            },
            Adjust = (_, direction) => Step(direction),
            Choose = _ => Step(1),
            Back = () => Go(PageOf.Host),
            Focus = 1,
            Buttons = [
                new PageButton { Label = Back },
                new PageButton { Label = Host, Enabled = ready, Press = () => WithName(() => StartHost(() => host(get()))) }
            ]
        };

        void Step(int direction) {
            var index = Array.IndexOf(choices, get());
            Proceed();
            set(choices[(index + direction + choices.Length) % choices.Length]);
            Draw();
        }

        static string Name(LobbyVisibility visibility) => visibility switch {
            LobbyVisibility.Public => Texts.Get("host_game.public"),
            LobbyVisibility.FriendsOnly => Texts.Get("host_game.friends_only"),
            _ => Texts.Get("host_game.private")
        };
    }

    private Page HostAddressPage() => new() {
        Title = Texts.Get("host_game.address_title"),
        Short = true,
        OneClick = true,
        Rows = [PortRow()],
        Help = _ => Texts.Get("host_game.address_help"),
        Choose = _ => AskPort(),
        Back = () => Go(PageOf.Host),
        Focus = 1,
        Buttons = [
            new PageButton { Label = Back },
            new PageButton {
                Label = Host, Press = () => WithName(() => StartHost(() => _source.HostAddress(Port)))
            }
        ]
    };

    private Page JoinLobbyPage() {
        return new Page {
            Title = Texts.Get("join_game.code_title"),
            Short = true,
            OneClick = true,
            Rows = [new PageRow { Key = "code", Title = CodeTitle, Right = _code.Length > 0 ? _code : NotSet }],
            Help = _ => Texts.Get("join_game.code_title_help"),
            Choose = _ => AskCode(),
            Back = () => Go(PageOf.Join),
            Focus = _code.Length > 0 ? 1 : null,
            Buttons = [
                new PageButton { Label = Back },
                new PageButton {
                    Label = _source.Connecting ? Connecting : Connect,
                    Enabled = !_source.Connecting && _source.Matchmaking == MatchmakingState.Ready,
                    // Without a code it is asked for, as is the address of a server
                    Press = () => {
                        if (_code.Length == 0) AskCode(Join);
                        else Join();
                    }
                }
            ]
        };

        void Join() => WithName(() => _source.JoinLobby(_code));
    }

    private Page PublicPage() {
        var lobbies = _source.Lobbies;
        var rows = (lobbies ?? []).Select((lobby, i) => new PageRow {
            Key = $"{lobby.LobbyType}:{lobby.ConnectionData}:{lobby.LobbyCode}:{i}",
            Title = Spaced(lobby.Name),
            Right = lobby.LobbyType == PublicLobbyType.Steam ? Texts.Get("join_game.steam_heading") : lobby.LobbyCode
        }).ToList();
        return new Page {
            Title = Texts.Get("join_game.lobbies_title"),
            OneClick = true,
            Empty = lobbies == null ? "" : Texts.Get("join_game.no_lobbies"),
            Rows = rows,
            Choose = row => {
                if (_source.Connecting) return;

                var lobby = lobbies![rows.IndexOf(row)];
                // As if the code had been entered: it is there for the next time
                if (lobby.LobbyType != PublicLobbyType.Steam) _code = lobby.LobbyCode;
                WithName(() => _source.JoinPublic(lobby));
            },
            Back = () => Go(PageOf.Join),
            Buttons = [
                new PageButton { Label = Back },
                new PageButton { Label = Texts.Get("main_menu.buttons.refresh"), Press = _source.FetchLobbies }
            ]
        };
    }

    /// <summary>The names of lobbies are words without spaces between them.</summary>
    private static string Spaced(string name) => string.Concat(name.Select((letter, i) =>
        i > 0 && char.IsUpper(letter) && char.IsLower(name[i - 1]) ? " " + letter : letter.ToString()));

    private Page JoinAddressPage() {
        return new Page {
            Title = Texts.Get("join_game.address_title"),
            Short = true,
            OneClick = true,
            Rows = [
                // Not readable for whoever watches a stream
                new PageRow { Key = "address", Title = AddressTitle, Right = _source.Address.Length > 0 ? Hidden : NotSet },
                PortRow()
            ],
            Help = row => row.Key == "address" ? Texts.Get("join_game.address_help") : Texts.Get("join_game.port_help"),
            Choose = row => {
                if (row.Key == "port") AskPort();
                else AskAddress();
            },
            Back = () => Go(PageOf.Join),
            Focus = _source.Address.Length > 0 ? 1 : null,
            Buttons = [
                new PageButton { Label = Back },
                new PageButton {
                    Label = _source.Connecting ? Connecting : Connect,
                    Enabled = !_source.Connecting,
                    Press = () => {
                        if (_source.Address.Length == 0) AskAddress(Join);
                        else Join();
                    }
                }
            ]
        };

        void Join() => WithName(() => _source.JoinAddress(_source.Address, Port));
    }

    #endregion

    #region Entering text

    private int Port => _source.Port is > 0 and <= 65535 ? _source.Port : DefaultPort;

    private PageRow PortRow() => new() { Key = "port", Title = PortTitle, Right = Port.ToString() };

    private void AskText(
        string title, string proposal, int limit, Func<string, char, bool> allowed, Action<string> done,
        Action? cancelled = null, bool hidden = false, bool allowEmpty = false
    ) {
        Proceed();
        TestEventLog.Log("menu_text_entry", ("field", title));
        _screen.AskName(title, proposal, text => {
            done(text);
            Draw();
        }, cancelled, allowed, limit, allowEmpty, hidden);
    }

    private void AskName(Action? then) => AskText(
        NameTitle, _source.Name, ServerManager.MaxUsernameLength, (_, letter) => char.IsLetterOrDigit(letter),
        name => {
            _source.Name = name;
            then?.Invoke();
        },
        () => {
            if (then != null) Say(NameMissing, true);
        }
    );

    private void AskAddress(Action? then = null) => AskText(
        AddressTitle, _source.Address, AddressLimit, (_, letter) => !char.IsWhiteSpace(letter),
        address => {
            _source.Address = address;
            if (address.Length == 0) return;

            _screen.FocusButton(1);
            then?.Invoke();
        }, null, true, true
    );

    private void AskPort() => AskText(
        PortTitle, Port.ToString(), 5, (_, letter) => letter is >= '0' and <= '9',
        text => {
            if (int.TryParse(text, out var port) && port is > 0 and <= 65535) _source.Port = port;
            else Say(Texts.Get("enter.bad_port", ("port", text)), true);
        }
    );

    private void AskCode(Action? then = null) => AskText(
        CodeTitle, _code, CodeLimit, (_, letter) => !char.IsWhiteSpace(letter),
        code => {
            _code = code;
            Draw();
            if (code.Length == 0) return;

            _screen.FocusButton(1);
            then?.Invoke();
        }, null, false, true
    );

    /// <summary>Others see the name, so there has to be one: asked for only when it is missing.</summary>
    private void WithName(Action then) {
        if (_source.Name.Length == 0) AskName(then);
        else then();
    }

    private void StartHost(Action host) {
        if (Time.unscaledTime < _hostUntil) return;

        _hostUntil = Time.unscaledTime + HostWait;
        Proceed();
        host();
    }

    #endregion

    #region For looking at it from tools

    internal string Show(PageOf page) {
        if (!IsOpen) return "closed";

        Go(page);
        return State();
    }

    internal string Select(string key) {
        if (!IsOpen) return "closed";

        _screen.Select(key);
        return State();
    }

    internal string Choose() {
        if (_screen.Selected is not { } row || !IsOpen) return "nothing selected";

        _screen.Press();
        return State();
    }

    internal void SetCode(string code) => _code = code;

    internal string State() => !IsOpen
        ? "closed"
        : $"page={_page} row={_screen.Selected?.Key} value={_screen.Selected?.Right} buttons={_screen.OnButtons} " +
          $"asking={_screen.Asking} message={Message}";

    /// <summary>Every fixed text of all pages, measured with the room it has: which ones are drawn smaller.</summary>
    internal string Measure() {
        if (!IsOpen) return "closed";

        var texts = new List<(string, int, float)>();
        var before = (_page, _steamVisibility, _lobbyVisibility);
        foreach (PageOf page in Enum.GetValues(typeof(PageOf))) {
            _page = page;
            foreach (LobbyVisibility visibility in Enum.GetValues(typeof(LobbyVisibility))) {
                _steamVisibility = _lobbyVisibility = visibility;
                var built = Build();
                texts.AddRange(_screen.Texts(built));
            }
        }

        (_page, _steamVisibility, _lobbyVisibility) = before;
        texts.AddRange(_screen.StatusTexts(Checking, Unavailable, Outdated, NameMissing));
        texts.AddRange(_screen.StatusTexts(ConnectInterface.Messages));
        var result = _screen.Measure(texts.Distinct());
        TestEventLog.Log("multiplayer_menu_fit", ("result", result));
        return result;
    }

    #endregion
}
