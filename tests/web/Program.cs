// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using SSMP.Game.Server;
using SSMP.Game.Server.Auth;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Logging;
using SSMP.Networking.Packet;
using SSMP.Networking.Server;
using SSMP.Networking.Transport.UDP;
using SSMPServer;
using SSMPServer.Command;
using SSMPServer.Logging;
using SSMPServer.Web;

using SSMP.Util;

namespace WebTest;

internal class Capture : BaseLogger {
    public readonly ConcurrentQueue<string> Lines = new();
    public override void Info(string message) => Lines.Enqueue(message);
    public override void Message(string message) => Lines.Enqueue(message);
    public override void Debug(string message) { }
    public override void Warn(string message) => Lines.Enqueue(message);
    public override void Error(string message) => Lines.Enqueue(message);
}

internal static class Program {
    private const string Evil = "<img src=x onerror=a>";
    private static int _failed, _count, _port;
    private static string _cookie = "", _csrf = "";
    private static readonly HttpClient Client = new(new SocketsHttpHandler { UseCookies = false });

    private static void Check(bool ok, string what) {
        _count++;
        if (ok) return;
        _failed++;
        Console.WriteLine("FAILED: " + what);
    }

    private static int FreePort() {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint) l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>A request as the page sends it; any header can be bent.</summary>
    private static (int Status, JObject Json, HttpResponseMessage Response) Send(
        string method, string path, object? body = null, string? origin = null, string? host = null,
        string? csrf = null, string? cookie = null, string type = "application/json"
    ) {
        var request = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{_port}{path}");
        request.Headers.Host = host ?? $"localhost:{_port}";
        var sentCookie = cookie ?? _cookie;
        if (sentCookie.Length > 0) request.Headers.TryAddWithoutValidation("Cookie", sentCookie);
        if (method == "POST") {
            origin ??= $"http://localhost:{_port}";
            if (origin.Length > 0) request.Headers.TryAddWithoutValidation("Origin", origin);
            request.Headers.TryAddWithoutValidation("X-CSRF-Token", csrf ?? _csrf);
            var text = body as string ?? JObject.FromObject(body ?? new { }).ToString();
            request.Content = new StringContent(text, Encoding.UTF8, type);
        }

        var response = Client.Send(request);
        var content = response.Content.ReadAsStringAsync().Result;
        var json = content.StartsWith('{') ? JObject.Parse(content) : new JObject();
        return ((int) response.StatusCode, json, response);
    }

    private static string Raw(string request, int wait = 8000, IPAddress? to = null) {
        to ??= IPAddress.Loopback;
        using var socket = new Socket(to.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        socket.Connect(to, _port);
        socket.ReceiveTimeout = wait;
        var answer = new MemoryStream();
        try {
            socket.Send(Encoding.ASCII.GetBytes(request));
            var buffer = new byte[4096];
            int read;
            while ((read = socket.Receive(buffer)) > 0) answer.Write(buffer, 0, read);
        } catch (SocketException) { }

        return Encoding.UTF8.GetString(answer.ToArray());
    }

    private static int Main() {
        var log = new Capture();
        Logger.AddLogger(log);
        var folder = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;

        var settings = new ServerSettings();
        var packets = new PacketManager();
        var netServer = new NetServer(packets);
        var manager = new ConsoleServerManager(netServer, packets, settings, new ConsoleLogger(new ConsoleInputManager()));
        manager.Initialize();

        // Two worlds, one of them open, with names that would be HTML
        var root = Path.Combine(folder, "worlds");
        var store = new WorldStore(root, WorldStore.ComputerId(root));
        var open = WorldSave.Create("test world");
        open.Characters["aaaa1111"] = new WorldCharacter { Name = Evil, LastPlayedBy = Evil };
        open.Characters["bbbb2222"] = new WorldCharacter { Name = "Second" };
        store.Create(open);
        var other = store.Create(WorldSave.Create("<b>other</b>"));
        manager.OpenWorld(root, "test world", new ConsoleSettings());

        var console = new List<string>();
        var auth = WebApp.CreateAuth();
        var command = new WebPasswordCommand(auth, console.Add);
        manager.AddCommand(command);
        var gamePort = FreePort();
        manager.Start(gamePort, true, new UdpEncryptedTransportServer());

        // Defaults
        var fresh = new ConsoleSettings();
        Check(fresh is { WebPage: true, WebPageAddress: "localhost", WebPagePort: 26980 }, "defaults");
        var old = Newtonsoft.Json.JsonConvert.DeserializeObject<ConsoleSettings>(
            "{\"Port\":27000,\"FullSynchronisation\":false,\"World\":\"w\"}")!;
        Check(old is { WebPage: true, WebPageAddress: "localhost", WebPagePort: 26980, Port: 27000 }, "old settings file");

        Check(WebApp.TryStart(manager, new ConsoleSettings { WebPage = false }, auth, console.Add) == null, "off");
        Check(!auth.HasFile, "no password made while off");

        _port = FreePort();
        var config = new ConsoleSettings { Port = gamePort, WebPagePort = _port, World = "test world" };
        var same = new ConsoleSettings { Port = gamePort, WebPagePort = gamePort };
        Check(WebApp.TryStart(manager, same, auth, console.Add) == null, "same port as the game refused");
        Check(log.Lines.Any(l => l.Contains("other than the port of the game")), "message for the same port");
        var blocker = new TcpListener(IPAddress.Loopback, _port);
        blocker.Start();
        Check(WebApp.TryStart(manager, config, auth, console.Add) == null, "taken port");
        Check(log.Lines.Any(l => l.Contains($"port {_port} cannot be used")), "message for a taken port");
        blocker.Stop();

        var web = WebApp.TryStart(manager, config, auth, console.Add)!;
        Check(web != null, "started");
        Check(log.Lines.Any(l => l.Contains($"http://localhost:{_port}/")), "says where to open it");

        // Password: shown once on the console only, stored as a slow hash
        var shown = console.Where(l => l.Contains("password (shown only now")).ToList();
        Check(shown.Count == 1, "password shown once");
        var password = shown[0].Split(": ")[1];
        var file = File.ReadAllText(Path.Combine(folder, "webpassword.json"));
        Check(!file.Contains(password) && file.Contains("600000"), "only a hash in the file");
        Check(!log.Lines.Any(l => l.Contains(password)), "password not logged");
        if (!OperatingSystem.IsWindows()) {
            Check(File.GetUnixFileMode(Path.Combine(folder, "webpassword.json")) ==
                  (UnixFileMode.UserRead | UnixFileMode.UserWrite), "file only for its owner");
        }

        // Both loopback addresses, and only loopback
        var ask = $"GET / HTTP/1.1\r\nHost: localhost:{_port}\r\n\r\n";
        Check(Raw(ask).StartsWith("HTTP/1.1 200"), "IPv4 loopback");
        if (Socket.OSSupportsIPv6) Check(Raw(ask, 8000, IPAddress.IPv6Loopback).StartsWith("HTTP/1.1 200"), "IPv6 loopback");
        var outside = Dns.GetHostAddresses(Dns.GetHostName())
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        if (outside != null) {
            var reached = true;
            try { Raw(ask, 1000, outside); } catch (SocketException) { reached = false; }
            Check(!reached, "not listening on " + outside);
        }

        // Headers of the page
        var page = Send("GET", "/");
        var csp = string.Join(" ", page.Response.Headers.GetValues("Content-Security-Policy"));
        Check(csp.Contains("default-src 'none'") && csp.Contains("frame-ancestors 'none'") && !csp.Contains("unsafe"), "CSP");
        Check(page.Response.Headers.Contains("X-Content-Type-Options"), "nosniff");
        foreach (var path in new[] { "/app.js", "/pad.js", "/app.css", "/icon.svg", "/ink.svg" }) Check(Send("GET", path).Status == 200, path);
        foreach (var path in new[] { "/../webpassword.json", "/webpassword.json", "/%2e%2e/x", "/api/other" }) {
            var status = Send("GET", path).Status;
            Check(status is 404 or 401, "no file " + path + " " + status);
        }

        // Without a session
        Check(Send("GET", "/api/state").Status == 401, "state needs a login");
        Check(Send("GET", "/api/worlds").Status == 401, "worlds need a login");
        Check(Send("POST", "/api/setting", new { id = "IsPvpEnabled", value = true }).Status == 401, "change needs a login");

        // Host and Origin
        foreach (var host in new[] { $"evil.example:{_port}", "localhost", $"localhost:{_port + 1}", $"[::1]:{_port}",
                     $"10.0.0.1:{_port}", $"localhost.evil.example:{_port}" }) {
            Check(Send("GET", "/", host: host).Status == 403, "Host refused: " + host);
        }

        Check(Raw($"GET / HTTP/1.1\r\nHost: x@localhost:{_port}\r\n\r\n").StartsWith("HTTP/1.1 403"), "Host with user");
        Check(Send("GET", "/", host: $"127.0.0.1:{_port}").Status == 200, "Host 127.0.0.1");
        Check(Raw("GET / HTTP/1.1\r\n\r\n").StartsWith("HTTP/1.1 403"), "no Host");
        Check(Raw($"GET / HTTP/1.1\r\nHost: localhost:{_port}\r\nHost: evil\r\n\r\n").StartsWith("HTTP/1.1 400"), "two Hosts");
        Check(Send("POST", "/api/login", new { password }, origin: "http://evil.example").Status == 403, "foreign origin");
        Check(Send("POST", "/api/login", new { password }, origin: "").Status == 403, "no origin");
        Check(Send("POST", "/api/login", new { password }, origin: "null").Status == 403, "null origin");
        Check(Send("POST", "/api/login", $"{{\"password\":\"{password}\"}}", type: "text/plain").Status == 415, "not JSON type");
        Check(Send("POST", "/api/login", "[1]").Status == 400, "not an object");
        Check(Send("POST", "/api/login", new string('[', 5000)).Status == 400, "deep JSON");

        // Login and its limit
        var now = DateTime.UtcNow;
        auth.Now = () => now;
        for (var i = 0; i < 5; i++) Check(Send("POST", "/api/login", new { password = "wrong" }).Status == 401, "wrong " + i);
        Check(Send("POST", "/api/login", new { password = "wrong" }).Status == 429, "limit");
        Check(Send("POST", "/api/login", new { password }).Status == 429, "limit holds for the right one too");
        now = now.AddMinutes(6);
        var login = Send("POST", "/api/login", new { password });
        Check(login.Status == 200, "login after the wait");
        var set = login.Response.Headers.GetValues("Set-Cookie").Single();
        Check(set.Contains("HttpOnly") && set.Contains("SameSite=Strict") && set.Contains("Max-Age="), "cookie flags");
        _cookie = set.Split(';')[0];

        var state = Send("GET", "/api/state");
        Check(state.Status == 200, "state");
        _csrf = (string) state.Json["csrf"]!;
        Check(state.Json["settings"]!.Count() == SettingCatalog.All.Count, "all settings");
        var damage = state.Json["settings"]!.Where(s => (string?) s["section"] == Texts.Get("server_settings.sections.damage_modifiers.name")).ToList();
        Check(damage.Count == 19 && damage.All(s => ((string?) s["sectionHelp"])?.Length > 0 && (string?) s["parent"] == "IsPvpEnabled"), "damage section");
        Check(state.Json["settings"]!.Where(s => (string?) s["group"] is not ("Player vs. Player" or "Notifications")).All(s => s["section"]!.Type == Newtonsoft.Json.Linq.JTokenType.Null), "no other section");
        foreach (var info in SettingCatalog.All)
            Check(info.Name.Length <= 30 && info.Help.Length is > 0 and <= 140 && (info.Choices ?? []).All(c => c.Length <= 28), "length of the texts of " + info.Id);

        // CSRF
        var change = new { id = "IsPvpEnabled", value = true };
        Check(Send("POST", "/api/setting", change, csrf: "").Status == 403, "no CSRF token");
        Check(Send("POST", "/api/setting", change, csrf: new string('0', 64)).Status == 403, "wrong CSRF token");
        Check(Send("POST", "/api/setting", change, origin: "http://evil.example").Status == 403, "CSRF origin");
        Check(Send("GET", "/api/setting").Status == 404, "no change by GET");
        Check(!settings.IsPvpEnabled, "nothing changed");

        // Settings: change, save, invalid, reset
        // They belong to the world now
        string Saved() {
            manager.Worlds.SaveNow();
            return string.Join(",", store.Load(manager.Worlds.Folder, out _)!.Settings!.Select(p => p.Key + "=" + p.Value));
        }
        Check(Send("POST", "/api/setting", change).Status == 200 && settings.IsPvpEnabled, "switch");
        Check(Saved().Contains("IsPvpEnabled=true"), "saved");
        Check(Send("POST", "/api/setting", new { id = "NeedleDamage", value = "3" }).Status == 200 && settings.NeedleDamage == 3, "number");
        Check(Send("POST", "/api/setting", new { id = "DonationPriceMultiplier", value = 0.3 }).Status == 200 &&
              System.Math.Abs(settings.DonationPriceMultiplier - 0.3f) < 0.001, "fraction");
        foreach (var (id, value) in new[] {
                     ("NeedleDamage", "256"), ("NeedleDamage", "-1"), ("NeedleDamage", "1.5"), ("NeedleDamage", "abc"),
                     ("NeedleDamage", "NaN"), ("IsPvpEnabled", "yes"), ("BossDeathMode", "4"), ("NoSuch", "1"),
                     ("ChangeEvent", "1"), ("DonationPriceMultiplier", "1e999") }) {
            Check(Send("POST", "/api/setting", new { id, value }).Status == 400, $"invalid {id}={value}");
        }

        Check(settings.NeedleDamage == 3, "invalid values changed nothing");
        Check(Send("POST", "/api/setting/reset", new { id = "NeedleDamage" }).Status == 200 && settings.NeedleDamage == 1, "reset one");
        Check(Send("POST", "/api/settings/reset").Status == 200 && SettingCatalog.All.All(s => s.Read(settings) == s.Default), "reset all");
        Check(Saved().Contains("IsPvpEnabled=false"), "reset saved");

        // A change made elsewhere shows
        manager.TryProcessCommand(new ConsoleCommandSender(), "/set pvp true");
        Check((string) Send("GET", "/api/state").Json["settings"]!.First(s => (string) s["id"]! == "IsPvpEnabled")["value"]! == "true", "live");

        // Players with HTML in their name
        var list = (ConcurrentDictionary<ushort, ServerPlayerData>) typeof(ServerManager)
            .GetField("_playerData", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(manager)!;
        var authorized = (AuthKeyList) typeof(ServerManager)
            .GetField("_authorizedList", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(manager)!;
        var key = new string('k', 56);
        list[7] = new ServerPlayerData(7, "127.0.0.1", Evil, key, authorized) { CurrentScene = "Bonetown" };
        var raw = Send("GET", "/api/state");
        var text = raw.Response.Content.ReadAsStringAsync().Result;
        Check(!text.Contains('<') && !text.Contains(key), "no raw HTML and no key in the answer");
        Check((string) raw.Json["players"]![0]!["name"]! == Evil, "name arrives as it is");
        Check(raw.Response.Content.Headers.ContentType!.MediaType == "application/json", "as JSON");
        var js = Send("GET", "/app.js").Response.Content.ReadAsStringAsync().Result;
        Check(!js.Contains("innerHTML") && !js.Contains("insertAdjacentHTML") && !js.Contains("eval("), "page never builds HTML");
        var pad = Send("GET", "/pad.js").Response.Content.ReadAsStringAsync().Result;
        Check(!pad.Contains("innerHTML") && !pad.Contains("insertAdjacentHTML") && !pad.Contains("eval("), "pad.js never builds HTML");

        object Player(string action, string name = Evil) => new { id = 7, name, action };
        Check(Send("POST", "/api/player", Player("admin", "somebody")).Status == 400, "wrong name for the number");
        Check(Send("POST", "/api/player", Player("explode")).Status == 400, "unknown action");
        Check(Send("POST", "/api/player", Player("admin")).Status == 200 && authorized.Contains(key), "admin on");
        Check(Send("POST", "/api/player", Player("unadmin")).Status == 200 && !authorized.Contains(key), "admin off");
        Check(Send("POST", "/api/player", Player("kick")).Status == 200 && !list.ContainsKey(7), "kick");
        list[8] = new ServerPlayerData(8, "127.0.0.1", "Banned", key, authorized);
        Check(Send("POST", "/api/player", new { id = 8, name = "Banned", action = "ban" }).Status == 200 &&
              !list.ContainsKey(8) && File.ReadAllText(Path.Combine(folder, "banned.json")).Contains(key), "ban");

        PictureTests.Run(Check, (path, cookie) => Send("GET", path, cookie: cookie), list, manager, authorized);
        MapTests.Run(Check, path => Send("GET", path), list, manager, authorized);

        // Worlds and characters
        var worlds = Send("GET", "/api/worlds");
        Check(worlds.Status == 200 && worlds.Json["worlds"]!.Count() == 2 && worlds.Json["characters"]!.Count() == 2, "worlds");
        Check(!worlds.Response.Content.ReadAsStringAsync().Result.Contains('<'), "names escaped");
        object World(string folderName, string action, string name = "", string confirm = "") =>
            new { folder = folderName, action, name, confirm };
        Check(Send("POST", "/api/world", World("test world", "delete", confirm: "test world")).Status == 400, "open world stays");
        Check(Send("POST", "/api/world", World("test world", "rename", "x")).Status == 400, "open world keeps its name");
        Check(Send("POST", "/api/world", World("../..", "delete", confirm: "x")).Status == 400, "no path");
        Check(Send("POST", "/api/world", World(other, "rename", "test world")).Status == 400, "name taken");
        Check(Send("POST", "/api/world", World(other, "rename", "Renamed")).Status == 200, "rename world");
        Check(Send("POST", "/api/world", World(other, "delete", confirm: "nope")).Status == 400, "delete needs the name");
        Check(Send("POST", "/api/world", World(other, "delete", confirm: "Renamed")).Status == 200 &&
              Directory.GetDirectories(Path.Combine(root, "deleted")).Length == 1, "delete world");
        object Character(string id, string action, string name = "", string confirm = "") => new { id, action, name, confirm };
        Check(Send("POST", "/api/character", Character("bbbb2222", "rename", Evil)).Status == 400, "character name taken");
        Check(Send("POST", "/api/character", Character("bbbb2222", "rename", new string('x', 99))).Status == 400, "name too long");
        Check(Send("POST", "/api/character", Character("bbbb2222", "rename", "Third")).Status == 200, "rename character");
        Check(Send("POST", "/api/character", Character("bbbb2222", "delete", confirm: "Third")).Status == 200 &&
              manager.Worlds.Characters()!.Count == 1, "delete character");

        // The password command: console only
        var hashBefore = File.ReadAllText(Path.Combine(folder, "webpassword.json"));
        manager.TryProcessCommand(new FakePlayer(), "/webpassword somethinglongenough");
        manager.TryProcessCommand(new ConsoleCommandSender(), "/webpassword short");
        Check(File.ReadAllText(Path.Combine(folder, "webpassword.json")) == hashBefore, "refused");

        // Size limits
        var head = $"POST /api/login HTTP/1.1\r\nHost: localhost:{_port}\r\n";
        Check(Raw(head + "Content-Length: 1000000\r\n\r\n").StartsWith("HTTP/1.1 413"), "body too large");
        Check(Raw(head + "Content-Length: -1\r\n\r\n").StartsWith("HTTP/1.1 400"), "negative length");
        Check(Raw(head + "Transfer-Encoding: chunked\r\n\r\n").StartsWith("HTTP/1.1 400"), "chunked");
        Check(Raw(head + "X: " + new string('a', 9000) + "\r\n\r\n").StartsWith("HTTP/1.1 431"), "headers too large");
        Check(Raw("DELETE / HTTP/1.1\r\n\r\n").StartsWith("HTTP/1.1 405"), "method");
        Check(Raw("nonsense\r\n\r\n").StartsWith("HTTP/1.1 400"), "nonsense");

        // Slow requests and many connections
        web!.Http!.Timeout = TimeSpan.FromSeconds(2);
        var watch = Stopwatch.StartNew();
        Check(Raw("GET / HTTP/1.1\r\nHost: ") == "" && watch.Elapsed.TotalSeconds is > 1.5 and < 4, "slow header cut");
        watch.Restart();
        using (var trickle = new TcpClient("127.0.0.1", _port)) {
            var stream = trickle.GetStream();
            try {
                while (watch.Elapsed.TotalSeconds < 6) {
                    stream.Write("X"u8);
                    Thread.Sleep(300);
                }
            } catch (IOException) { }

            Check(watch.Elapsed.TotalSeconds < 5, "trickle cut " + watch.Elapsed.TotalSeconds);
        }

        var idle = Enumerable.Range(0, 60).Select(_ => new TcpClient("127.0.0.1", _port)).ToList();
        Thread.Sleep(300);
        var threads = Process.GetCurrentProcess().Threads.Count;
        watch.Restart();
        manager.TryProcessCommand(new ConsoleCommandSender(), "/set pvp false");
        Check(!settings.IsPvpEnabled && watch.ElapsedMilliseconds < 500, "game server answers under load");
        Check(threads < 90, "threads stay bounded: " + threads);
        Thread.Sleep(2500);
        Check(Send("GET", "/api/state").Status == 200, "page back after the flood");
        idle.ForEach(c => c.Dispose());

        // A held control lock: the page gives up instead of piling up
        var held = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        new Thread(() => { lock (manager.ControlLock) { held.Set(); release.Wait(); } }).Start();
        held.Wait();
        Check(Send("POST", "/api/setting", change).Status == 503, "busy");
        release.Set();

        // Sessions end
        var token = _cookie;
        Check(Send("POST", "/api/logout").Status == 200 && Send("GET", "/api/state").Status == 401, "logout");
        _cookie = Send("POST", "/api/login", new { password }).Response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        Check(_cookie != token, "new token");
        now = now.AddHours(2);
        Check(Send("GET", "/api/state").Status == 401, "idle session ends");
        _cookie = Send("POST", "/api/login", new { password }).Response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        for (var i = 0; i < 14; i++) { now = now.AddMinutes(55); Send("GET", "/api/state"); }
        Check(Send("GET", "/api/state").Status == 401, "old session ends");
        _cookie = Send("POST", "/api/login", new { password }).Response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        manager.TryProcessCommand(new ConsoleCommandSender(), "/webpassword my-own-long-password");
        Check(Send("GET", "/api/state").Status == 401, "new password ends sessions");
        Check(Send("POST", "/api/login", new { password }).Status == 401, "old password gone");
        Check(Send("POST", "/api/login", new { password = "my-own-long-password" }).Status == 200, "own password");
        Check(!log.Lines.Any(l => l.Contains("my-own-long") || l.Contains(_cookie.Split('=')[1]) || l.Contains(key)), "no secrets logged");

        _cookie = Send("POST", "/api/login", new { password = "my-own-long-password" })
            .Response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        _csrf = (string) Send("GET", "/api/state").Json["csrf"]!;
        ModeTests.Run(Check, (method, path, body, origin, csrf, type) => {
            var answer = Send(method, path, body, origin: origin, csrf: csrf, type: type);
            return (answer.Status, answer.Json);
        }, web, manager, settings, root, store, Evil);
        HuntTests.Run(Check, (method, path, body, origin, csrf, type) => {
            var answer = Send(method, path, body, origin: origin, csrf: csrf, type: type);
            return (answer.Status, answer.Json);
        }, web, manager, settings, root, store, Evil);
        Check(Send("GET", "/api/state", cookie: "x=y").Status == 401, "still needs a login");

        web.Dispose();
        var gone = false;
        try { Raw(ask, 1000); } catch (SocketException) { gone = true; }
        Check(gone, "stops");
        manager.Stop();

        Console.WriteLine(_failed == 0 ? $"ALL OK ({_count} checks)" : $"{_failed} of {_count} FAILED");
        return _failed == 0 ? 0 : 1;
    }

    private class FakePlayer : SSMP.Api.Command.Server.ICommandSender {
        public bool IsAuthorized => true;
        public SSMP.Api.Command.Server.CommandSenderType Type => SSMP.Api.Command.Server.CommandSenderType.Player;
        public void SendMessage(string message) { }
    }
}
