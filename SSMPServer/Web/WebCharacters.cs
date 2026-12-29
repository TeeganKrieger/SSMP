// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Globalization;
using Newtonsoft.Json.Linq;
using SSMP.Game.Server.World;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Logging;

namespace SSMPServer.Web;

/// <summary>
/// What the web page shows of the world's gamemode and rules, and of the difficulty of the characters, which an admin
/// can change in a Standard world.
/// </summary>
internal sealed partial class WebApp {
    private const string LockedMessage = "Set when the world was created.";

    /// <summary>The characters of the open world. A field, so that a test can stand in for the server.</summary>
    internal Func<List<CharacterInfo>?> Characters;

    /// <summary>See <see cref="WorldAdmin.SetDifficulty"/>: ID, difficulty, who asked.</summary>
    internal Func<string, DifficultyProfile, string, AdminResult> SetDifficulty;

    private Gamemode Gamemode => _server.Worlds.IsOpen ? _server.Worlds.Gamemode : Gamemode.Standard;

    private bool InLobby => Hunt() is { Phase: HuntPhase.Lobby };

    private SettingLock LockOf(SettingInfo info, bool inLobby) => RuleCatalog.LockOf(Gamemode, info.Id, inLobby);

    private static string ModeName(Gamemode mode) => mode switch {
        Gamemode.SteelSoul => "Steel Soul",
        Gamemode.Manhunt => "Manhunt",
        _ => "Standard"
    };

    /// <summary>"Steel Soul, Brutal", or only the gamemode where it has no rules.</summary>
    private static string ModeLine(Gamemode mode, string? preset) {
        var presets = RuleCatalog.Presets(mode);
        return presets.Count == 0
            ? ModeName(mode)
            : $"{ModeName(mode)}, {presets.FirstOrDefault(p => p.Id == preset)?.Name ?? "Custom"}";
    }

    /// <summary>The gamemode and every rule of the open world, null without one.</summary>
    /// <param name="hunt">A match's rules have a section of their own.</param>
    private object? WorldRulesOfPage(bool hunt) {
        if (!_server.Worlds.IsOpen) return null;

        var mode = Gamemode;
        var rules = _server.Worlds.Rules;
        return new {
            mode = ModeLine(mode, rules == null ? null : RuleCatalog.PresetOf(mode, rules)),
            rules = rules == null || hunt
                ? []
                : RuleCatalog.Of(mode, rules).Select(r => (object) new {
                    group = r.GroupTitle, name = r.Name, help = r.Help, value = r.Describe(rules)
                }).ToArray()
        };
    }

    private static string Number(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    private static Dictionary<string, string> Values(DifficultyProfile profile) => new() {
        ["damageTaken"] = Number(profile.DamageTakenMultiplier),
        ["maxHit"] = profile.MaxDamagePerHit.ToString(CultureInfo.InvariantCulture),
        ["damageDealt"] = Number(profile.DamageDealtMultiplier),
        ["hazard"] = profile.HazardProtection ? "true" : "false",
        ["invulnerability"] = Number(profile.InvulnerabilityMultiplier)
    };

    private object CharacterOfPage(CharacterInfo c) => new {
        id = c.Id, name = c.Name, lastPlayedBy = c.LastPlayedBy, lastPlayed = c.LastPlayed, inUse = c.InUse,
        playTime = c.Summary.PlayTime, completion = c.Summary.Completion,
        life = c.Life.ToString().ToLowerInvariant(),
        preset = c.Difficulty == null ? null : Capitalize(c.Difficulty.Preset),
        difficulty = c.Difficulty == null ? null : Values(c.Difficulty)
    };

    /// <summary>What there is to choose for a difficulty, the same as in the game.</summary>
    private object DifficultyChoices() {
        object Setting(string id, string name, string help, float[] steps, Func<float, string> label) => new {
            id, name, help, options = steps.Select(s => new { value = Number(s), label = label(s) }).ToArray()
        };

        string Percent(float value) => Number(value * 100f) + "%";

        return new {
            editable = Gamemode == Gamemode.Standard,
            presets = DifficultyProfile.PresetNames.Select(name => {
                DifficultyProfile.TryCreateFromPreset(name, out var profile);
                return new { id = name, name = Capitalize(name), values = Values(profile) };
            }).ToArray(),
            settings = new[] {
                Setting("damageTaken", "Damage taken", "How much damage each hit does.",
                    DifficultyProfile.DamageTakenSteps, Percent),
                Setting("maxHit", "Max damage per hit", "The most masks that one hit can take.",
                    DifficultyProfile.MaxDamagePerHitSteps,
                    v => v == 0f ? "No limit" : v == 1f ? "1 mask" : Number(v) + " masks"),
                Setting("damageDealt", "Damage dealt", "How much damage is done to enemies.",
                    DifficultyProfile.DamageDealtSteps, Percent),
                new { id = "hazard", name = "Hazard protection", help = "Spikes, thorns and the like do no damage.",
                    options = new[] { new { value = "false", label = "Off" }, new { value = "true", label = "On" } } },
                Setting("invulnerability", "Invulnerability time", "How long nothing can hit after a hit.",
                    DifficultyProfile.InvulnerabilitySteps, Percent)
            }
        };
    }

    /// <summary>A profile from the values of the page, or null if one of them is missing or out of range.</summary>
    private static DifficultyProfile? ReadDifficulty(JObject body) {
        bool Read(string name, out float value) =>
            float.TryParse(Text(body, name), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            float.IsFinite(value);

        var profile = new DifficultyProfile();
        if (!Read("damageTaken", out var taken) || !Read("maxHit", out var most) ||
            !Read("damageDealt", out var dealt) || !Read("invulnerability", out var invulnerability) ||
            !bool.TryParse(Text(body, "hazard"), out var hazard) || most != MathF.Floor(most) ||
            most is < 0 or > 255) return null;

        profile.SetDamageTaken(taken);
        profile.SetMaxDamagePerHit((int) most);
        profile.SetDamageDealt(dealt);
        profile.SetHazardProtection(hazard);
        profile.SetInvulnerability(invulnerability);
        // The setters keep a value in its range: anything they changed was not allowed
        var same = MathF.Abs(profile.DamageTakenMultiplier - taken) < 0.0001f && profile.MaxDamagePerHit == (int) most &&
                   MathF.Abs(profile.DamageDealtMultiplier - dealt) < 0.0001f &&
                   MathF.Abs(profile.InvulnerabilityMultiplier - invulnerability) < 0.0001f;
        return same ? profile : null;
    }

    private HttpResponse ChangeDifficulty(JObject body) {
        if (Gamemode != Gamemode.Standard) return Answer(400, "Only a Standard world allows this.");

        var id = Text(body, "id");
        var character = Characters()?.FirstOrDefault(c => c.Id == id);
        if (character == null) return Answer(400, "No such character.");
        if (ReadDifficulty(body) is not { } profile) return Answer(400, "Those values are not possible.");

        var result = SetDifficulty(id, profile, "web");
        lock (_worldCacheLock) _worldCache = null;

        Logger.Info($"Web page: difficulty of a character: {result}");
        return result switch {
            AdminResult.Ok => Answer(200, "Saved."),
            AdminResult.NotSaved => Answer(400, "Changed, but the world could NOT be written to disk. See the log."),
            AdminResult.NoWorld => Answer(400, "This server plays no world."),
            AdminResult.NotFound => Answer(400, "No such character."),
            AdminResult.NotAllowed => Answer(400, "This world does not allow that."),
            _ => Answer(400, "That did not work, see the log.")
        };
    }
}
