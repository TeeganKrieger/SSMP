// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
using Newtonsoft.Json.Linq;
using SSMP.Game.Server.World;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMPServer;
using SSMPServer.Web;

using SSMP.Util;

namespace WebTest;

/// <summary>Gamemodes on the web page: locks, rules and the difficulty of characters (with a stand-in for part A).</summary>
internal static class ModeTests {
    private static CharacterInfo Character(string id, string name, string? preset, LifeState life = LifeState.Alive) {
        DifficultyProfile? profile = null;
        if (preset != null) DifficultyProfile.TryCreateFromPreset(preset, out profile);
        return new CharacterInfo {
            Id = id, Name = name, Difficulty = profile, Life = life, LastPlayedBy = name,
            LastPlayed = DateTime.UtcNow, Summary = new CharacterSummary { PlayTime = 7200, Completion = 12 }
        };
    }

    public static void Run(
        Action<bool, string> check,
        Func<string, string, object?, string?, string?, string, (int Status, JObject Json)> send,
        WebApp web, ConsoleServerManager manager, ServerSettings settings, string root, WorldStore store, string evil
    ) {
        (int Status, JObject Json) Get(string path) => send("GET", path, null, null, null, "application/json");
        (int Status, JObject Json) Post(string path, object? body, string? origin = null, string? csrf = null,
            string type = "application/json") => send("POST", path, body, origin, csrf, type);

        var characters = new List<CharacterInfo> { Character("c1", evil, "normal"), Character("c2", "Two", null) };
        var calls = new List<(string Id, DifficultyProfile Profile, string By)>();
        var result = AdminResult.Ok;
        web.Characters = () => characters;
        web.SetDifficulty = (id, profile, by) => {
            calls.Add((id, profile, by));
            return result;
        };

        var state = Get("/api/state").Json;
        check((string?) state["gamemode"]?["mode"] == Texts.Get("gamemodes.standard"), "standard gamemode");
        check(!state["gamemode"]!["rules"]!.Any(), "standard has no rules");
        check(state["settings"]!.All(s => (string?) s["lock"] == "open"), "standard locks nothing");

        var worlds = Get("/api/worlds").Json;
        var difficulty = worlds["difficulty"]!;
        check((bool) difficulty["editable"]! && difficulty["presets"]!.Count() == 4 && difficulty["settings"]!.Count() == 5,
            "difficulty choices");
        check(worlds["characters"]!.Count() == 2 && (string?) worlds["characters"]![0]!["preset"] == Texts.Get("difficulty.presets.normal") &&
              worlds["characters"]![1]!["difficulty"]!.Type == JTokenType.Null, "difficulty of characters");
        check((string?) worlds["characters"]![0]!["name"] == evil, "a name arrives as it is");

        object Body(object id, string taken = "0.5", string most = "1", string dealt = "1.5", string hazard = "true",
            string invulnerability = "2") => new {
            id, damageTaken = taken, maxHit = most, damageDealt = dealt, hazard, invulnerability
        };
        check(Post("/api/difficulty", Body("c2"), csrf: "").Status == 403, "difficulty needs the token");
        check(Post("/api/difficulty", Body("c2"), csrf: new string('0', 64)).Status == 403, "difficulty wrong token");
        check(Post("/api/difficulty", Body("c2"), origin: "http://evil.example").Status == 403, "difficulty origin");
        check(Post("/api/difficulty", Body("c2"), type: "text/plain").Status == 415, "difficulty type");
        check(Get("/api/difficulty").Status == 404, "no difficulty by GET");
        check(calls.Count == 0, "nothing reached the server");

        check(Post("/api/difficulty", Body("c2")).Status == 200, "set difficulty");
        check(calls is [{ Id: "c2", By: "web" }] && calls[0].Profile is {
            DamageTakenMultiplier: 0.5f, MaxDamagePerHit: 1, DamageDealtMultiplier: 1.5f, HazardProtection: true,
            InvulnerabilityMultiplier: 2f, Preset: "assist"
        }, "the values arrive");
        calls.Clear();

        foreach (var bad in new[] {
                     Body("c2", taken: "0"), Body("c2", taken: "5"), Body("c2", taken: "NaN"), Body("c2", taken: "1e999"),
                     Body("c2", taken: ""), Body("c2", most: "11"), Body("c2", most: "1.5"), Body("c2", most: "-1"),
                     Body("c2", dealt: "11"), Body("c2", hazard: "yes"), Body("c2", invulnerability: "0.1"),
                     Body("nobody"), new { id = "c2" }
                 }) {
            check(Post("/api/difficulty", bad).Status == 400, "invalid " + JObject.FromObject(bad).ToString(Newtonsoft.Json.Formatting.None));
        }

        check(calls.Count == 0, "invalid values reach nothing");
        result = AdminResult.NotAllowed;
        check(Post("/api/difficulty", Body("c2")).Status == 400, "refused by the server");
        result = AdminResult.NotSaved;
        var answer = Post("/api/difficulty", Body("c2"));
        check(answer.Status == 400 && ((string) answer.Json["message"]!).Contains(Texts.Get("web.changed_but_the_world_could")), "not saved");
        result = AdminResult.Ok;
        calls.Clear();

        // A Steel Soul world
        var rules = RuleCatalog.Presets(Gamemode.SteelSoul).First(p => p.Id == "brutal").Create();
        var folder = store.Create(WorldSave.Create("steel", Gamemode.SteelSoul, rules, new ServerSettings { IsPvpEnabled = true }));
        manager.Worlds.Open(store, folder);
        check(manager.Worlds.Gamemode == Gamemode.SteelSoul, "steel soul open");

        state = Get("/api/state").Json;
        check((string?) state["gamemode"]!["mode"] == Texts.Get("gamemodes.steel_soul") + ", " + Texts.Get("world_rules.presets.steel_soul.brutal.name"), "gamemode and preset");
        check(state["gamemode"]!["rules"]!.Count() == RuleCatalog.Of(Gamemode.SteelSoul, new WorldRules()).Count(), "every rule");
        string LockOf(string id) => (string) state["settings"]!.First(s => (string) s["id"]! == id)["lock"]!;
        check(LockOf("BossDeathMode") == "fixed" && LockOf("IsPvpEnabled") == "locked" && LockOf("DisplayNames") == "open",
            "locks");

        var pvp = settings.IsPvpEnabled;
        var mode = settings.BossDeathMode;
        var refused = Post("/api/setting", new { id = "IsPvpEnabled", value = !pvp });
        check(refused.Status == 400 && (string?) refused.Json["message"] == Texts.Get("web.set_when_the_world_was"), "locked refused");
        check(Post("/api/setting", new { id = "BossDeathMode", value = 0 }).Status == 400, "fixed refused");
        check(Post("/api/setting/reset", new { id = "IsPvpEnabled" }).Status == 400, "locked reset refused");
        check(settings.IsPvpEnabled == pvp && settings.BossDeathMode == mode, "locked unchanged");
        check(Post("/api/setting", new { id = "DisplayNames", value = false }).Status == 200 && !settings.DisplayNames,
            "open one changes");
        check(Post("/api/settings/reset", null).Status == 200 && settings.IsPvpEnabled && settings.DisplayNames,
            "reset all leaves locked ones");

        worlds = Get("/api/worlds").Json;
        check(!(bool) worlds["difficulty"]!["editable"]!, "steel: not editable");
        check(worlds["worlds"]!.Any(w => (string?) w["mode"] == Texts.Get("gamemodes.steel_soul") + ", " + Texts.Get("world_rules.presets.steel_soul.brutal.name")), "gamemode in the list of worlds");
        check(Post("/api/difficulty", Body("c2")).Status == 400 && calls.Count == 0, "steel: no difficulty change");
    }
}
