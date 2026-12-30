// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSMP.Game.Server;
using SSMP.Game.Server.Auth;
using SSMP.Math;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMPServer;
using SSMPServer.Web;

using SSMP.Util;

namespace WebTest;

internal static class MapTests {
    public static WhereaboutsUpdate At(string scene, string zone, string mapZone, float? x = null, float y = 0, string? room = null) =>
        new() { Scene = scene, MapRoom = room ?? scene, Zone = zone, MapZone = mapZone, HasPlace = x != null, Place = new Vector2(x ?? 0, y) };

    private static void Tell(ServerManager manager, ushort id, WhereaboutsUpdate update) => typeof(ServerManager)
        .GetMethod("OnWhereabouts", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(manager, [id, update]);

    /// <summary>Invented players for pictures of the map.</summary>
    public static void Demo(ConcurrentDictionary<ushort, ServerPlayerData> list, ServerManager manager, AuthKeyList authorized) {
        (string Name, int Minutes, WhereaboutsUpdate[] At)[] players = [
            ("Mira", 4, [At("Bone_05", "PATH_OF_BONE", "PATH_OF_BONE", 4.72f, 1.5f)]),
            ("Tobin", 12, [At("Belltown", "BELLTOWN", "BELLTOWN", 12.3f, 4.5f)]),
            ("Juniper", 0, [At("Dock_02", "DOCKS", "DOCKS", 20.65f, -2.4f)]),
            ("Wren", 27, [At("Greymoor_03", "GREYMOOR", "GREYMOOR", 21.1f, 6.6f)]),
            ("Hazel", 26, [At("Greymoor_03", "GREYMOOR", "GREYMOOR", 21.2f, 6.6f)]),
            ("Old Thistle", 26, [At("Greymoor_03", "GREYMOOR", "GREYMOOR", 21.15f, 6.5f)]),
            ("Bram", 75, [At("Slab_17", "THE_SLAB", "THE_SLAB", 5f, 19.2f), At("Memory_Red", "MEMORY", "NONE")]),
            ("Fenn", 8, [At("Bay_Fort_01", "BAY_FORT", "BAY_FORT", 45.8f, 11.6f)]),
            ("Isolde", 2, [At("Abandoned_town", "SURFACE", "SURFACE", 16.4f, 27.6f)])
        ];
        for (ushort i = 0; i < players.Length; i++) {
            var data = new ServerPlayerData(i, "127.0.0.1", players[i].Name, i == 0 ? "demo-admin" : "demo" + i, authorized);
            list[i] = data;
            foreach (var at in players[i].At) {
                data.CurrentScene = at.Scene;
                data.EnterRoom(at.Scene);
                Tell(manager, i, at);
            }

            typeof(ServerPlayerData).GetProperty("Room")!.SetValue(data, (data.Room.Name, DateTime.UtcNow.AddMinutes(-players[i].Minutes)));
        }
    }

    public static void Run(
        Action<bool, string> check, Func<string, (int, JObject, HttpResponseMessage)> get,
        ConcurrentDictionary<ushort, ServerPlayerData> list, ServerManager manager, AuthKeyList authorized
    ) {
        // The packet
        var sent = new ServerUpdatePacket { Sequence = 5 };
        sent.SetSendingPacketData(ServerUpdatePacketId.Whereabouts, At("Bone_05", "A", "B", 1.5f, -2.25f, "Bone_05b"));
        var raw = new Packet();
        sent.CreatePacket(raw);
        var got = new ServerUpdatePacket();
        check(got.ReadPacket(new Packet(raw.ToArray()[2..])), "packet read");
        var data = (WhereaboutsUpdate) got.GetPacketData()[ServerUpdatePacketId.Whereabouts];
        check(data is { Scene: "Bone_05", MapRoom: "Bone_05b", Zone: "A", MapZone: "B", HasPlace: true } &&
              data.Place.X == 1.5f && data.Place.Y == -2.25f, "packet content");

        var player = list[7] = new ServerPlayerData(7, "127.0.0.1", "Walker", "walker", authorized) { CurrentScene = "Bone_05" };
        JToken Now() => get("/api/state").Item2["players"]!.Single(p => (int) p["id"]! == 7);
        JToken Told(WhereaboutsUpdate update) {
            player.EnterRoom(update.Scene);
            Tell(manager, 7, update);
            return Now();
        }

        bool Near(JToken p, double x, double y) => (double?) p["x"] is { } px && (double?) p["y"] is { } py &&
                                                   System.Math.Abs(px - x) < .2 && System.Math.Abs(py - y) < .2;
        check((string) Now()["area"]! == "" && Now()["x"]!.Type == JTokenType.Null, "nothing known yet");
        player.EnterRoom("Bone_05");
        check((string) Now()["area"]! == Texts.Get("map_areas.unknown"), "in a room, nothing told: no raw name");

        var here = Told(At("Bonetown", "BONETOWN", "BONETOWN", 0));
        check((string) here["area"]! == Texts.Get("map_areas.bone_bottom") && Near(here, 197.9, 673.9) && (string) here["at"]! == "here", "reference room");
        here = Told(At("Bone_05", "PATH_OF_BONE", "PATH_OF_BONE", 10, 5));
        check((string) here["area"]! == Texts.Get("map_areas.marrow") && Near(here, 389.9, 577.9) && (string) here["scene"]! == "Bone_05", "up is up");
        here = Told(At("Memory_Red", "MEMORY", "NONE"));
        check((string) here["area"]! == Texts.Get("map_areas.memory") && Near(here, 389.9, 577.9) && (string) here["at"]! == "last", "memory: last place");
        here = Told(At("Bay_Fort_01", "BAY_FORT", "BAY_FORT", 45.8f, 11.6f));
        check((string) here["area"]! == Texts.Get("map_areas.scourers_fort") && Near(here, 1388.7, 608.9), "island beside the map");
        here = Told(At("Bay_Island_Clam", "UNDERSEA", "UNDERSEA", 47, 13));
        check((string) here["area"]! == Texts.Get("map_areas.clambite_cove") && Near(here, 1135.1, 434.6), "island by the longer name");
        here = Told(At("Bay_Submersible", "UNDERSEA", "UNDERSEA", 47, 11, "Bay_Island_Twins_sub"));
        check((string) here["area"]! == Texts.Get("map_areas.twin_isles") && (double) here["x"]! > 1000, "vessel where it is moored");
        here = Told(At("Bay_01", "PHARLOOM_BAY", "PHARLOOM_BAY", 37, 11));
        check((string) here["area"]! == Texts.Get("map_areas.pharloom_bay") && Near(here, 908.3, 462.7), "the bay itself is on the map");
        here = Told(At("Abandoned_town", "SURFACE", "SURFACE", 16, 27));
        check((string) here["area"]! == Texts.Get("map_areas.surface") && here["x"]!.Type == JTokenType.Null && (string) here["at"]! == "undrawn", "not drawn: no dot");
        check((string) Told(At("Song_01", "CITY_OF_SONG", "HANG", 1))["area"]! == Texts.Get("map_areas.high_halls"), "part of the Citadel");
        check((string) Told(At("Halfway_01", "HALFWAY_HOUSE", "GREYMOOR", 1))["area"]! == Texts.Get("map_areas.halfway_home"), "own name before the map's");
        check((string) Told(At("X_01", "CORAL_CAVERNS", "NONE"))["area"]! == "Coral Caverns", "readable without a name");
        check((string) Told(At("X_02", "NONE", "NONE"))["area"]! == Texts.Get("map_areas.unknown"), "no zone");
        Told(At("Bonetown", "BONETOWN", "BONETOWN", 0));
        check((string) Told(At("X_03", "GLOOM", "NONE", float.NaN))["at"]! == "last", "no number");
        check((string) Told(At("X_04", "GLOOM", "NONE", 5000))["at"]! == "last", "far off");
        check((string) Told(At("X_05", "GLOOM", "NONE", 500))["at"]! == "undrawn", "beside the picture");
        var text = get("/api/state").Item3;
        Tell(manager, 7, At("<img>", "<IMG SRC=X>", "NONE"));
        check(!get("/api/state").Item3.Content.ReadAsStringAsync().Result.Contains('<'), "escaped");
        check((int) Now()["seconds"]! is >= 0 and < 60, "time in the room");

        // Every zone of the game has a name that is not its own code
        foreach (var zone in new[] { "PATH_OF_BONE", "GREYMOOR", "UNDERSEA", "WARD", "CRADLE" }) {
            check(!((string) Told(At("Z_" + zone, zone, "NONE"))["area"]!).Contains('_'), zone);
        }

        // The content policy lets in one host, for the page only
        string Policy(string path) => string.Join(" ", get(path).Item3.Headers.GetValues("Content-Security-Policy"));
        check(Policy("/").Contains("img-src 'self' https://scripterswarmap.b-cdn.net; font-src"), "policy of the page");
        check(Policy("/").Split("https:").Length == 2, "nothing else");
        check(!Policy("/app.js").Contains("https:") && !Policy("/api/state").Contains("https:"), "policy of the rest");
        check(get("/map.js").Item1 == 200 && get("/map.css").Item1 == 200, "files");

        // Settings
        SketchMapSource Source(string json) => JsonConvert.DeserializeObject<ConsoleSettings>("{\"WebPageMapSource\":" + json + "}")!.WebPageMapSource!;
        check(new ConsoleSettings { }.WebPageMap && JsonConvert.DeserializeObject<ConsoleSettings>("{}") is { WebPageMap: true, WebPageMapSource: null }, "on by default");
        foreach (var bad in new[] { "http://evil.example/{z}{x}{y}", "https://a.b;script-src/{z}{x}{y}", "https://a.b/{z}{x}", "nonsense",
                     "javascript:{z}{x}{y}", "https://u:p@a.b/{z}{x}{y}", "https://{x}.b/{z}{y}", "https://a.b *//{z}{x}{y}", "" }) {
            check(new SketchMap(new SketchMapSource { Tiles = bad }).Host == "https://scripterswarmap.b-cdn.net", "bad address: " + bad);
        }

        var other = new SketchMap(Source("{\"Tiles\":\"https://maps.example:8443/v4/{z}/{x}/{y}.png\",\"Scale\":20,\"X\":100,\"Areas\":{\"Bay_Fort\":{\"Scale\":10,\"X\":1,\"Y\":500},\"Nope\":{}}}"));
        check(other.Host == "https://maps.example:8443", "other host");
        player.SetWhereabouts(At("Bone_05", "", "", 10, 5));
        check(other.Place(player, out _) == (300, 573.9, true), "other scale, rest as built in");
        player.SetWhereabouts(At("Bay_Fort_01", "", "", 10, 5));
        check(other.Place(player, out _) == (101, 450, true), "other place of an area");
        list.TryRemove(7, out _);

        // Switched off: no foreign host, nothing about a map
        var off = new WebApp((ConsoleServerManager) manager, new ConsoleSettings { WebPageMap = false }, WebApp.CreateAuth());
        off.Start(IPAddress.Loopback, 0);
        using var client = new HttpClient();
        var policy = client.GetAsync($"http://localhost:{off.Port}/").Result.Headers.GetValues("Content-Security-Policy").Single();
        check(!policy.Contains("http") && policy.Contains("img-src 'self';"), "off: own pictures only");
        off.Dispose();
    }
}
