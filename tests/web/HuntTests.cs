// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
using System.Collections.Concurrent;
using Newtonsoft.Json.Linq;
using SSMP.Game.Server;
using SSMP.Game.Server.Auth;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMPServer;
using SSMPServer.Web;

using SSMP.Util;

namespace WebTest;

/// <summary>Manhunt on the web page, with a stand-in for the server's side of the match.</summary>
internal static class HuntTests {
    public static HuntStatus Status(HuntPhase phase, string evil = "Wren") {
        var status = new HuntStatus {
            Phase = phase, Match = 2, Rules = RuleCatalog.Presets(Gamemode.Manhunt)[0].Create(),
            Clock = phase == HuntPhase.Lobby ? 0 : 754, TimeLimit = phase == HuntPhase.Lobby ? null : 7200,
            Players = [
                new HuntPlayer { Id = 0, Name = "Mira", Team = HuntTeam.Runner, Role = HuntRole.Playing },
                new HuntPlayer { Id = 1, Name = "Tobin", Team = HuntTeam.Hunter, Role = HuntRole.Playing, Order = 1 },
                new HuntPlayer { Id = 2, Name = evil, Team = HuntTeam.Hunter, Role = HuntRole.Waiting, Order = 2 },
                new HuntPlayer { Id = 3, Name = "Juniper" }
            ]
        };
        if (phase != HuntPhase.Lobby) return status;

        var events = new List<HuntEvent> {
            new() { At = 0, Kind = HuntEventKind.Started },
            new() { At = 90, Kind = HuntEventKind.HunterSpawned, Who = "Tobin" },
            new() { At = 340, Kind = HuntEventKind.BossBeaten, Who = "Mira", What = "defeatedBellBeast", Area = "BONE_FOREST" },
            new() { At = 512, Kind = HuntEventKind.AbilityGained, Who = "Mira", What = "hasDash" }
        };
        for (var i = 0; i < 14; i++) {
            events.Add(new HuntEvent { At = 600 + i * 41, Kind = HuntEventKind.Kill, Who = "Mira", By = evil, Area = "GREYMOOR" });
        }

        status.Recap = new HuntRecap {
            Match = 2, Length = 1873, End = HuntEnd.RunnersDead, Winner = HuntTeam.Hunter, Events = events,
            Highlights = ["Longest chase: Mira by Tobin, 3:12", "First blood: " + evil],
            Players = [
                new HuntRecapPlayer {
                    Name = "Mira", Team = HuntTeam.Runner,
                    Stats = new HuntStats { Survived = 1873, Deaths = 2, Bosses = 1, Abilities = 1, Rooms = 48, Chase = 260, LongestChase = 192 }
                },
                new HuntRecapPlayer { Name = "Tobin", Team = HuntTeam.Hunter, Stats = new HuntStats { Kills = 1, Deaths = 4, HitsLanded = 9 } },
                new HuntRecapPlayer { Name = evil, Team = HuntTeam.Hunter, Stats = new HuntStats { Kills = 1, Deaths = 2 } }
            ]
        };
        return status;
    }

    public static void Run(
        Action<bool, string> check,
        Func<string, string, object?, string?, string?, string, (int Status, JObject Json)> send,
        WebApp web, ConsoleServerManager manager, ServerSettings settings, string root, WorldStore store, string evil
    ) {
        (int Status, JObject Json) Get(string path) => send("GET", path, null, null, null, "application/json");
        (int Status, JObject Json) Post(string path, object? body, string? origin = null, string? csrf = null,
            string type = "application/json") => send("POST", path, body, origin, csrf, type);

        // Without a server side the page has no match, and nothing can be changed
        check(Get("/api/state").Json["hunt"]!.Type == JTokenType.Null, "no hunt in another world");
        check(Post("/api/hunt", new { id = "HuntGoal", value = "1" }).Status == 400, "hunt: no match world");

        var save = WorldSave.Create("hunt", Gamemode.Manhunt, RuleCatalog.Presets(Gamemode.Manhunt)[0].Create(), new ServerSettings());
        manager.Worlds.Open(store, store.Create(save));
        check(manager.Worlds.Gamemode == Gamemode.Manhunt, "manhunt open");

        var status = Status(HuntPhase.Lobby, evil);
        var calls = new List<(HuntAction Action, string By)>();
        string? refusal = null;
        web.Hunt = () => status;
        web.HuntChange = (action, by) => {
            calls.Add((action, by));
            return refusal;
        };

        var state = Get("/api/state").Json;
        var hunt = state["hunt"]!;
        check((string?) hunt["phase"] == "lobby" && (bool) hunt["editable"]!, "lobby");
        check(!state["gamemode"]!["rules"]!.Any() && (string?) state["gamemode"]!["mode"] == Texts.Get("gamemodes.manhunt") + ", " + Texts.Get("world_rules.presets.manhunt.standard.name"),
            "rules stand in the match section");
        check(hunt["rules"]!.Count() == RuleCatalog.Of(Gamemode.Manhunt, new WorldRules()).Count(), "every match rule");
        check(hunt["rules"]!.All(r => r["options"]!.Any(o => (string) o["value"]! == (string) r["value"]!)), "value among options");
        var revivals = hunt["rules"]!.First(r => (string) r["id"]! == "HuntRevivals");
        check((string?) revivals["options"]!.Last!["label"] == Texts.Get("world_rules.values.no_limit"), "no limit offered");
        check((string?) hunt["teams"]![0]!["players"]![0]!["name"] == "Mira" &&
              (string?) hunt["teams"]![2]!["players"]![1]!["name"] == evil, "teams");
        check((string?) hunt["recap"]!["winner"] == Texts.Get("manhunt.recap.hunters_won") &&
              (string?) hunt["recap"]!["events"]![2]!["text"] == Texts.Get("manhunt.timeline.in_area",
                  ("event", Texts.Get("manhunt.timeline.boss_beaten", ("who", "Mira"), ("boss", Texts.Get("bosses.bell_beast")))),
                  ("area", "Bone Forest")), "recap");
        var tables = hunt["recap"]!["tables"]!;
        check(tables.Count() == 2 && tables[0]!["columns"]!.Any(c => (string) c! == Texts.Get("manhunt.recap.columns.bosses")) &&
              tables[1]!["columns"]!.All(c => (string) c! != Texts.Get("manhunt.recap.columns.bosses")) &&
              tables[1]!["columns"]!.Any(c => (string) c! == Texts.Get("manhunt.recap.columns.kills")) &&
              tables.All(t => t["players"]!.All(p => p["values"]!.Count() == t["columns"]!.Count())), "recap tables");
        string LockOf(string id) => (string) state["settings"]!.First(s => (string) s["id"]! == id)["lock"]!;
        check(LockOf("IsPvpEnabled") == "fixed" && LockOf("DisplayNames") == "open", "lobby opens settings");
        check(Post("/api/setting", new { id = "IsPvpEnabled", value = false }).Status == 400, "fixed in lobby");

        check(Post("/api/hunt", new { id = "HuntGoal", value = "1" }, csrf: "").Status == 403, "hunt needs the token");
        check(Post("/api/hunt", new { id = "HuntGoal", value = "1" }, origin: "http://evil.example").Status == 403, "hunt origin");
        check(Post("/api/hunt", new { id = "HuntGoal", value = "1" }, type: "text/plain").Status == 415, "hunt type");
        check(Get("/api/hunt").Status == 404, "no hunt by GET");
        foreach (var bad in new object[] {
                     new { id = "nothing", value = "1" }, new { id = "SilkBase", value = "5" },
                     new { id = "HuntGoal", value = "9" }, new { id = "HuntGoal", value = "x" },
                     new { id = "preset", value = "nothing" }, new { id = "HuntGoal" }
                 }) {
            check(Post("/api/hunt", bad).Status == 400, "invalid " + JObject.FromObject(bad).ToString(Newtonsoft.Json.Formatting.None));
        }

        check(calls.Count == 0, "nothing reached the match");
        check(Post("/api/hunt", new { id = "HuntGoal", value = "1" }).Status == 200 &&
              calls is [{ By: "web", Action: { Kind: HuntActionKind.SetRule, Id: "HuntGoal", Value: "1" } }], "set a rule");
        calls.Clear();
        check(Post("/api/hunt", new { id = "preset", value = "clock" }).Status == 200 &&
              calls is [{ Action: { Kind: HuntActionKind.SetPreset, Id: "clock" } }], "set a preset");
        refusal = "No.";
        check((string?) Post("/api/hunt", new { id = "HuntGoal", value = "2" }).Json["message"] == "No.", "refused");
        refusal = null;

        // During a match nobody's place is shown and everything is locked
        var list = (ConcurrentDictionary<ushort, ServerPlayerData>) typeof(ServerManager)
            .GetField("_playerData", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(manager)!;
        var authorized = (AuthKeyList) typeof(ServerManager)
            .GetField("_authorizedList", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(manager)!;
        MapTests.Demo(list, manager, authorized);
        state = Get("/api/state").Json;
        check(state["players"]!.Any(p => ((string) p["scene"]!).Length > 0), "places in the lobby");
        status = Status(HuntPhase.Running);
        state = Get("/api/state").Json;
        check(state["map"]!.Type == JTokenType.Null, "no map in a match");
        check(state["players"]!.All(p => (string) p["scene"]! == "" && p["x"]!.Type == JTokenType.Null &&
                                         (string) p["area"]! == Texts.Get("web.in_a_match")), "no places in a match");
        check(!state.ToString().Contains(Texts.Get("map_areas.greymoor")), "no area anywhere");
        hunt = state["hunt"]!;
        check((string?) hunt["phase"] == "running" && !(bool) hunt["editable"]! &&
              hunt["recap"]!.Type == JTokenType.Null && (string?) hunt["clock"] == "12:34", "running");
        check(state["settings"]!.All(s => (string) s["lock"]! != "open"),
            "all settings locked in a match, the notifications too");
        check(state["settings"]!.Where(s => (string) s["group"]! == Texts.Get("server_settings.groups.notifications")).All(s => (string) s["def"]! == "false" &&
              ((string) s["help"]!).Contains(Texts.Get("server_settings.tells_hunters", ("help", "")).Trim())), "notifications are off by default in Manhunt and say what they tell");
        calls.Clear();
        check(Post("/api/hunt", new { id = "HuntGoal", value = "1" }).Status == 400 && calls.Count == 0, "rules locked");
        check(Post("/api/setting", new { id = "DisplayNames", value = false }).Status == 400, "settings locked");
        list.Clear();
    }
}
