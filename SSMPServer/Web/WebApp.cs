// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Game.Server.World;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Logging;
using SSMP.Util;
using SSMPServer.Command;

namespace SSMPServer.Web;

/// <summary>
/// The web page to manage the server: what is asked for and what may be done. Requests arrive on threads of the web
/// server; whatever touches the server's state holds <see cref="ConsoleServerManager.ControlLock"/>, like a command
/// typed into the console.
/// </summary>
internal sealed partial class WebApp : IDisposable {
    private const string PasswordFileName = "webpassword.json";
    private const string JsonType = "application/json; charset=utf-8";

    private static readonly JsonSerializerSettings Json = new() {
        StringEscapeHandling = StringEscapeHandling.EscapeHtml
    };

    /// <summary>The only files there are, all inside the program.</summary>
    private static readonly Dictionary<string, (string Type, byte[] Content)> Files = new() {
        ["/"] = ("text/html; charset=utf-8", Resource("index.html")),
        ["/app.css"] = ("text/css; charset=utf-8", Resource("app.css")),
        ["/app.js"] = ("text/javascript; charset=utf-8", Resource("app.js")),
        ["/map.css"] = ("text/css; charset=utf-8", Resource("map.css")),
        ["/map.js"] = ("text/javascript; charset=utf-8", Resource("map.js")),
        ["/pad.js"] = ("text/javascript; charset=utf-8", Resource("pad.js")),
        ["/icon.svg"] = ("image/svg+xml", Resource("icon.svg")),
        ["/ink.svg"] = ("image/svg+xml", Resource("ink.svg")),
        ["/garamond.woff2"] = ("font/woff2", Resource("garamond.woff2")),
        ["/garamond-ext.woff2"] = ("font/woff2", Resource("garamond-ext.woff2")),
        ["/cinzel.woff2"] = ("font/woff2", Resource("cinzel.woff2")),
        ["/fonts-licence.txt"] = ("text/plain; charset=utf-8", Resource("fonts-licence.txt"))
    };

    private readonly ConsoleServerManager _server;
    private readonly HashSet<string> _proxyNames;
    /// <summary>The names, with any port of ours, under which the page is reached directly.</summary>
    private readonly HashSet<string> _ownNames = new(StringComparer.OrdinalIgnoreCase) { "localhost" };
    /// <summary>Listening on every address: each of them is a name of this server.</summary>
    private bool _anyAddress;
    private readonly string _worldName;
    /// <summary>Null if the map is switched off.</summary>
    private readonly SketchMap? _map;
    private readonly object _worldCacheLock = new();
    private (DateTime At, List<WorldEntry> Worlds, List<string> Unreadable)? _worldCache;
    private HttpServer? _http;

    public WebAuth Auth { get; }

    public int Port => _http?.Port ?? 0;

    internal HttpServer? Http => _http;

    public WebApp(ConsoleServerManager server, ConsoleSettings settings, WebAuth auth) {
        _server = server;
        Auth = auth;
        Characters = () => _server.Worlds.Characters();
        SetDifficulty = (id, profile, by) => new WorldAdmin(_server.Worlds).SetDifficulty(id, profile, by);
        Hunt = () => HuntAdmin?.AdminHuntStatus();
        HuntChange = (action, by) => HuntAdmin == null
            ? Texts.Get("web.this_server_cannot_run_a")
            : HuntAdmin.AdminHuntAction(action, by);
        _worldName = settings.World;
        if (settings.WebPageMap) {
            _map = new SketchMap(settings.WebPageMapSource);
            server.Picture.Check = PngPicture.Clean;
        }
        _proxyNames = new HashSet<string>(
            (settings.WebPageHostNames ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries |
                                                          StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase
        );
    }

    public static WebAuth CreateAuth() => new(Path.Combine(FileUtil.GetCurrentPath(), PasswordFileName));

    /// <summary>
    /// Start the web page if the settings ask for it. Never throws: the game server runs on without it.
    /// </summary>
    /// <param name="server">The server to manage.</param>
    /// <param name="settings">The console settings.</param>
    /// <param name="auth">The password and sessions.</param>
    /// <param name="console">Writes to the console only, not to the log file: for the password.</param>
    public static WebApp? TryStart(
        ConsoleServerManager server, ConsoleSettings settings, WebAuth auth, Action<string> console
    ) {
        if (!settings.WebPage) {
            Logger.Info("The web page is switched off (\"WebPage\" in consolesettings.json)");
            return null;
        }

        try {
            var text = (settings.WebPageAddress ?? "").Trim();
            IPAddress? address;
            if (text.Length == 0 || text.Equals("localhost", StringComparison.OrdinalIgnoreCase)) {
                address = IPAddress.Loopback;
            } else if (!IPAddress.TryParse(text, out address)) {
                Logger.Error($"Web page not started: \"WebPageAddress\" is no IP address: {text}");
                return null;
            }

            var port = settings.WebPagePort;
            if (port is < 1 or > 65535 || port == settings.Port) {
                Logger.Error(
                    $"Web page not started: \"WebPagePort\" is {port}, it must be a port from 1 to 65535 other than the " +
                    "port of the game server. The game server runs without it."
                );
                return null;
            }

            if (!auth.HasFile) {
                var password = WebAuth.Generate();
                if (!auth.SetPassword(password)) return null;

                console($"Web page password (shown only now, note it down): {password}");
                console("Set another one with the command: webpassword");
            } else if (!auth.Load()) {
                Logger.Error($"Web page not started: {PasswordFileName} cannot be read. Type: webpassword");
                return null;
            }

            var app = new WebApp(server, settings, auth);
            try {
                app.Start(address, port);
            } catch (SocketException e) {
                Logger.Error(
                    $"Web page not started: port {port} cannot be used ({e.Message}). Change \"WebPagePort\" in " +
                    "consolesettings.json. The game server runs without it."
                );
                return null;
            }

            var local = IPAddress.IsLoopback(address);
            var shown = address.Equals(IPAddress.Loopback) || address.Equals(IPAddress.IPv6Loopback) ||
                        address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
                ? "localhost"
                : address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();
            Logger.Info($"Manage the server in a browser on this computer: http://{shown}:{app.Port}/");
            if (!local) {
                Logger.Warn(
                    "The web page is reachable from other computers and is NOT encrypted: password and session can be " +
                    "read on the way. Use an SSH tunnel or an HTTPS reverse proxy instead (see the README)."
                );
            }

            return app;
        } catch (Exception e) {
            Logger.Error($"Web page not started: {e.Message}");
            return null;
        }
    }

    /// <summary>Listen. This computer is reached by both of its loopback addresses, "localhost" may mean either.</summary>
    internal void Start(IPAddress address, int port) {
        _anyAddress = address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
        IReadOnlyList<IPAddress> addresses = [address];
        if (address.Equals(IPAddress.Loopback)) {
            addresses = [IPAddress.Loopback, IPAddress.IPv6Loopback];
            _ownNames.Add("127.0.0.1");
        } else if (!_anyAddress) {
            _ownNames.Add(address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString());
        }

        _http = new HttpServer(addresses, port, Handle);
    }

    public void Dispose() => _http?.Dispose();

    private static byte[] Resource(string name) {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SSMPServer.Web." + name)
                           ?? throw new InvalidOperationException($"Missing resource {name}");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    #region Texts

    private const string PagePrefix = "web_page.";

    /// <summary>
    /// The texts of the page from texts.json, their keys without "web_page.". The page puts them in as text, never as
    /// HTML.
    /// </summary>
    private static HttpResponse PageTexts(bool loggedIn) => Object(200, new {
        all = loggedIn,
        texts = Texts.Section(loggedIn ? PagePrefix : "web_page.login.")
            .ToDictionary(entry => entry.Key[PagePrefix.Length..], entry => entry.Value)
    });

    /// <summary>The two texts that must be there without JavaScript, written into the HTML as text.</summary>
    private static byte[] FrontPage(byte[] page) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(page)
        .Replace("{{title}}", WebUtility.HtmlEncode(Texts.Get("web_page.login.title")))
        .Replace("{{no_script}}", WebUtility.HtmlEncode(Texts.Get("web_page.login.no_script"))));

    #endregion

    #region Requests

    /// <summary>
    /// A name of this server: "localhost" or the address it listens on, with its port; or a configured name of a proxy.
    /// A page of another site whose name was bent to point here (DNS rebinding) sends its own name.
    /// </summary>
    private bool IsOwnHost(string host) {
        if (!Uri.TryCreate("http://" + host, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0 ||
            uri.PathAndQuery != "/") {
            return false;
        }

        if (_proxyNames.Contains(uri.Host)) return true;

        return uri.Port == Port && (_ownNames.Contains(uri.Host) ||
                                    _anyAddress && uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6);
    }

    /// <summary>Whether the request was sent by our own page.</summary>
    private static bool IsOwnOrigin(string origin, string host) =>
        origin.Equals("http://" + host, StringComparison.OrdinalIgnoreCase) ||
        origin.Equals("https://" + host, StringComparison.OrdinalIgnoreCase);

    internal HttpResponse Handle(HttpRequest request) {
        var host = request.Header("Host");
        if (!IsOwnHost(host)) {
            return Answer(403, Texts.Get("web.this_name_is_not_known"));
        }

        if (request.Method is "GET" or "HEAD") {
            // Before the login only what the login screen says, nothing about the server
            if (request.Path == "/api/texts") return PageTexts(Auth.Find(Token(request)) != null);

            if (Files.TryGetValue(request.Path, out var file)) {
                return new HttpResponse(200, file.Type, request.Path == "/" ? FrontPage(file.Content) : file.Content) {
                    PictureHost = request.Path == "/" ? _map?.Host : null
                };
            }

            if (request.Path is not ("/api/state" or "/api/worlds" or "/api/picture")) return Answer(404, Texts.Get("web.nothing_here"));
            if (Auth.Find(Token(request)) is not { } reader) return Answer(401, Texts.Get("web.please_log_in"));

            if (request.Path == "/api/picture") {
                return _server.Picture.Picture is { } picture
                    ? new HttpResponse(200, "image/png", picture.Bytes)
                    : Answer(404, Texts.Get("web.there_is_no_picture_yet"));
            }

            return request.Path == "/api/state" ? State(reader) : Worlds();
        }

        var origin = request.Header("Origin");
        if (!IsOwnOrigin(origin, host)) return Answer(403, Texts.Get("web.refused_the_request_did_not"));

        if (!request.Header("Content-Type").Split(';')[0].Trim()
                .Equals("application/json", StringComparison.OrdinalIgnoreCase)) {
            return Answer(415, Texts.Get("web.json_expected"));
        }

        if (Parse(request.Body) is not { } body) return Answer(400, Texts.Get("web.that_is_no_valid_request"));

        if (request.Path == "/api/login") return Login(request, body, origin.StartsWith("https:"));

        var token = Token(request);
        if (Auth.Find(token) is not { } session) return Answer(401, Texts.Get("web.please_log_in"));
        if (!WebAuth.Same(request.Header("X-CSRF-Token"), session.Csrf)) {
            return Answer(403, Texts.Get("web.please_reload_the_page_and"));
        }

        if (request.Path == "/api/logout") {
            Auth.Logout(token);
            var response = Answer(200, Texts.Get("web.logged_out"));
            response.Headers.Add(("Set-Cookie", Cookie("", 0, origin.StartsWith("https:"))));
            return response;
        }

        Func<HttpResponse>? change = request.Path switch {
            "/api/setting" => () => ChangeSetting(body, false),
            "/api/setting/reset" => () => ChangeSetting(body, true),
            "/api/settings/reset" => ResetSettings,
            "/api/player" => () => EditPlayer(body),
            "/api/world" => () => EditWorld(body),
            "/api/character" => () => EditCharacter(body),
            "/api/difficulty" => () => ChangeDifficulty(body),
            "/api/hunt" => () => ChangeHuntRule(body),
            _ => null
        };
        if (change == null) return Answer(404, Texts.Get("web.nothing_here"));

        return Locked(change);
    }

    private HttpResponse Locked(Func<HttpResponse> action) {
        if (!Monitor.TryEnter(_server.ControlLock, TimeSpan.FromSeconds(5))) {
            return Answer(503, Texts.Get("web.the_server_is_busy_try"));
        }

        try {
            return action();
        } finally {
            Monitor.Exit(_server.ControlLock);
        }
    }

    private static JObject? Parse(byte[] body) {
        try {
            using var reader = new JsonTextReader(new StringReader(Encoding.UTF8.GetString(body))) {
                DateParseHandling = DateParseHandling.None, MaxDepth = 4
            };
            var result = JObject.Load(reader);
            return reader.Read() ? null : result;
        } catch (JsonException) {
            return null;
        }
    }

    /// <summary>A text, number or switch of the request as text; empty if it is none.</summary>
    private static string Text(JObject body, string name) => body[name] is JValue { Value: { } value }
        ? value is bool on ? on ? "true" : "false" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
        : "";

    private static HttpResponse Object(int status, object content) =>
        new(status, JsonType, Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(content, Json)));

    private static HttpResponse Answer(int status, string message) =>
        Object(status, new { ok = status == 200, message });

    /// <summary>Cookies are shared by all ports of a computer, so the name has the port.</summary>
    private string CookieName => $"ssmp_{Port}";

    private string Cookie(string token, int seconds, bool secure) =>
        $"{CookieName}={token}; Path=/; Max-Age={seconds}; HttpOnly; SameSite=Strict{(secure ? "; Secure" : "")}";

    private string Token(HttpRequest request) {
        foreach (var part in request.Header("Cookie").Split(';', StringSplitOptions.TrimEntries)) {
            if (part.StartsWith(CookieName + "=", StringComparison.Ordinal)) return part[(CookieName.Length + 1)..];
        }

        return "";
    }

    private HttpResponse Login(HttpRequest request, JObject body, bool secure) {
        var result = Auth.Login(Text(body, "password"), request.Remote.ToString(), out var token);
        switch (result) {
            case LoginResult.Ok:
                Logger.Info($"Web page: login from {request.Remote}");
                var response = Answer(200, Texts.Get("web.welcome"));
                response.Headers.Add((
                    "Set-Cookie", Cookie(token, (int) WebAuth.SessionLifetime.TotalSeconds, secure)
                ));
                return response;
            case LoginResult.Wrong:
                Logger.Warn($"Web page: wrong password from {request.Remote}");
                return Answer(401, Texts.Get("web.wrong_password"));
            case LoginResult.TooMany:
                return Answer(429, Texts.Get("web.too_many_attempts_please_wait"));
            default:
                return Answer(503, Texts.Get("web.the_server_is_busy_try"));
        }
    }

    #endregion

    #region State and settings

    private HttpResponse State(WebSession session) => Locked(() => {
        var settings = _server.InternalServerSettings;
        var online = _server.Players.Cast<ServerPlayerData>().OrderBy(p => p.Id).ToList();
        var hunt = Hunt();
        // Nobody is told where anybody is while a match runs
        var hidden = hunt is { Phase: not HuntPhase.Lobby };
        var players = online.Select(p => Describe(p, hidden)).ToList();
        _server.Picture.Want(online);

        return Object(200, new {
            csrf = session.Csrf,
            version = VersionInfo.Current,
            world = _server.Worlds.IsOpen ? _worldName : null,
            diskError = _server.Worlds.DiskError,
            map = hidden ? null : _map?.Picture,
            // The number of Hornet's picture, null as long as there is none
            picture = _server.Picture.Picture?.Version,
            gamemode = WorldRulesOfPage(hunt != null),
            hunt = HuntOfPage(hunt),
            settings = SettingCatalog.All.Select(s => new {
                id = s.Id, group = SettingCatalog.GroupTitle(s.Group), name = s.Name, help = s.HelpFor(Gamemode), min = s.Min, max = s.Max, step = s.Step,
                section = s.Section?.Name, sectionHelp = s.Section?.Help,
                isSwitch = s.IsSwitch, choices = s.Choices, parent = s.Parent, def = s.DefaultFor(Gamemode),
                value = s.Read(settings),
                // "open", "locked" or "fixed": only an open one can be changed now
                @lock = LockOf(s, hunt?.Phase == HuntPhase.Lobby).ToString().ToLowerInvariant()
            }),
            players
        });
    });

    private object Describe(ServerPlayerData player, bool hidden) {
        if (hidden) {
            return new {
                id = player.Id, name = player.Username, team = player.Team.ToString(), admin = player.IsAuthorized,
                area = Texts.Get("web.in_a_match"), scene = "", seconds = 0, x = (double?) null, y = (double?) null, at = "undrawn"
            };
        }

        var drawn = true;
        var place = _map?.Place(player, out drawn);
        return new {
            id = player.Id, name = player.Username, team = player.Team.ToString(), admin = player.IsAuthorized,
            // The room's own name is for reports of faults, the page has it in a tooltip only
            area = SketchMap.Area(player), scene = player.Room.Name,
            seconds = (int) System.Math.Max(0, (DateTime.UtcNow - player.Room.Since).TotalSeconds),
            // "here": the place is where the player is; "last": where they were last; "undrawn": not on the picture
            x = place?.X, y = place?.Y, at = !drawn ? "undrawn" : place is { Current: true } ? "here" : "last"
        };
    }

    private HttpResponse ChangeSetting(JObject body, bool reset) {
        if (SettingCatalog.Find(Text(body, "id")) is not { } info) return Answer(400, Texts.Get("web.no_such_setting"));

        if (LockOf(info, InLobby) != SettingLock.Open) return Answer(400, LockedMessage);

        var settings = _server.InternalServerSettings;
        var before = info.Read(settings);
        if (info.Write(settings, reset ? info.DefaultFor(Gamemode) : Text(body, "value")) is { } error) {
            return Answer(400, error + ".");
        }

        var after = info.Read(settings);
        if (after != before) {
            Logger.Info($"Web page: changed setting '{info.Id}' to: {after}");
            _server.OnUpdateServerSettings();
        }

        return Object(200, new { ok = true, message = Texts.Get("web.saved"), value = after });
    }

    private HttpResponse ResetSettings() {
        var settings = _server.InternalServerSettings;
        var changed = 0;
        var lobby = InLobby;
        foreach (var info in SettingCatalog.All) {
            if (LockOf(info, lobby) != SettingLock.Open || info.Read(settings) == info.DefaultFor(Gamemode)) continue;
            if (info.Write(settings, info.DefaultFor(Gamemode)) == null) changed++;
        }

        if (changed > 0) {
            Logger.Info($"Web page: reset all settings ({changed} changed)");
            _server.OnUpdateServerSettings();
        }

        return Answer(200, Gamemode == Gamemode.Standard
            ? Texts.Get("web.all_settings_are_back_to")
            : Texts.Get("web.all_settings_that_can_change"));
    }

    #endregion

    #region Players

    private HttpResponse EditPlayer(JObject body) {
        var id = Text(body, "id");
        var name = Text(body, "name");
        // The name too: the number of a player who left may belong to somebody else by now
        var player = _server.Players.Cast<ServerPlayerData>()
                            .FirstOrDefault(p => p.Id.ToString() == id && p.Username == name);
        if (player == null) return Answer(400, Texts.Get("web.that_player_has_left"));

        var (command, done) = Text(body, "action") switch {
            "kick" => ("/kick", Texts.Get("web.was_kicked", ("name", name))),
            "ban" => ("/ban", Texts.Get("web.was_banned", ("name", name))),
            "admin" => ("/auth", Texts.Get("web.is_now_an_admin", ("name", name))),
            "unadmin" => ("/deauth", Texts.Get("web.is_no_longer_an_admin", ("name", name))),
            _ => ("", "")
        };
        if (command.Length == 0) return Answer(400, Texts.Get("web.no_such_action"));

        // The same commands as in the console, by the key of the player, which never leaves the server
        Logger.Info($"Web page: {command[1..]} of player {player.Id} ({name})");
        if (!_server.TryProcessCommand(new Sender(), $"{command} {player.AuthKey}")) {
            return Answer(503, Texts.Get("web.the_game_server_isn_t"));
        }

        if (command is "/kick" or "/ban") _server.Picture.Distrust(player.AuthKey);
        return Answer(200, done);
    }

    /// <summary>Runs commands like the console and keeps what they say.</summary>
    private class Sender : ICommandSender {
        public string Message = "";
        public CommandSenderType Type => CommandSenderType.Console;
        public bool IsAuthorized => true;
        public void SendMessage(string message) => Message = message;
    }

    #endregion

    #region Worlds

    /// <summary>Reading the worlds reads every file of them: not more than every few seconds.</summary>
    private HttpResponse Worlds() {
        if (_server.Worlds.Store is not { } store) {
            return Object(200, new { playing = false });
        }

        List<WorldEntry> worlds;
        List<string> unreadable;
        lock (_worldCacheLock) {
            if (_worldCache is not { } cache || DateTime.UtcNow - cache.At > TimeSpan.FromSeconds(3)) {
                _worldCache = cache = (DateTime.UtcNow, store.List(), store.Unreadable());
            }

            (_, worlds, unreadable) = cache;
        }

        var open = _server.Worlds.Folder;
        return Object(200, new {
            playing = true,
            diskError = _server.Worlds.DiskError,
            worlds = worlds.Select(w => new {
                folder = w.Folder, name = w.Meta.Name, act = w.Meta.Act, lastPlayed = w.Meta.LastPlayed,
                characters = w.Characters.Select(c => c.Name), open = w.Folder == open,
                mode = ModeLine(w.Meta.Gamemode, w.Meta.Preset),
                // The page cannot tell by the name of the gamemode, which may be worded anew
                standard = w.Meta.Gamemode == Gamemode.Standard, runOver = w.Meta.RunOver,
                inUse = w.Folder == open || store.IsHeld(w.Folder), damaged = w.FromBackup
            }),
            unreadable,
            characters = (Characters() ?? []).Select(CharacterOfPage),
            difficulty = DifficultyChoices()
        });
    }

    private HttpResponse EditWorld(JObject body) {
        var folder = Text(body, "folder");
        var world = _server.Worlds.Store?.List().FirstOrDefault(w => w.Folder == folder);
        if (world == null) return Answer(400, Texts.Get("web.no_such_world"));

        return Edit(body, world.Meta.Name, "World", newName =>
            new WorldAdmin(_server.Worlds).EditWorld(folder, newName, "web"));
    }

    private HttpResponse EditCharacter(JObject body) {
        var id = Text(body, "id");
        var character = _server.Worlds.Characters()?.FirstOrDefault(c => c.Id == id);
        if (character == null) return Answer(400, Texts.Get("web.no_such_character"));

        return Edit(body, character.Name, "Character", newName =>
            new WorldAdmin(_server.Worlds).EditCharacterById(id, newName, "web"));
    }

    private HttpResponse Edit(JObject body, string name, string what, Func<string?, AdminResult> edit) {
        string? newName;
        switch (Text(body, "action")) {
            case "rename":
                newName = Text(body, "name");
                break;
            case "delete":
                if (Text(body, "confirm") != name) {
                    return Answer(400, Texts.Get("web.that_s_not_the_same"));
                }

                newName = null;
                break;
            default:
                return Answer(400, Texts.Get("web.no_such_action"));
        }

        var result = edit(newName);
        lock (_worldCacheLock) _worldCache = null;

        Logger.Info($"Web page: {(newName == null ? "delete" : "rename")} of a {what.ToLowerInvariant()}: {result}");
        var sender = new Sender();
        CharactersCommand.Answer(sender, result, what == "World"
            ? Texts.Get(newName == null ? "web.world_deleted" : "web.world_renamed")
            : Texts.Get(newName == null ? "web.character_deleted" : "web.character_renamed"));
        return Answer(result == AdminResult.Ok ? 200 : 400, sender.Message);
    }

    #endregion
}
