// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: Matches start with shared traps

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSMP.Game.Server.Save;

namespace SSMP.Game.World;

/// <summary>
/// One multiplayer world as it is stored in <c>save.json</c>: the shared world and every character of it. See
/// docs/design/world-bound-saves.md. Used by the game and by the standalone server.
/// </summary>
internal class WorldSave {
    /// <summary>The newest format this version reads. 2 has a gamemode with rules.</summary>
    public const int CurrentFormat = 2;

    /// <summary>What a Standard world is written with, so that older versions still open it.</summary>
    public const int StandardFormat = 1;

    [JsonProperty("meta")]
    public WorldMeta Meta { get; set; } = new();

    /// <summary>The world values that differ from a new game.</summary>
    [JsonProperty("world")]
    public ModSaveFile.SaveData World { get; set; } = new();

    /// <summary>The direct boss rewards granted in this world (defeat flag to reward IDs).</summary>
    [JsonProperty("bossRewards")]
    public Dictionary<string, List<string>> BossRewards { get; set; } = new();

    /// <summary>The rules, null in a Standard world.</summary>
    [JsonProperty("rules", NullValueHandling = NullValueHandling.Ignore)]
    public WorldRules? Rules { get; set; }

    /// <summary>
    /// All server settings by their ID (see <see cref="RuleCatalog.Store"/>). Null in a world from before they belonged
    /// to it: it takes those the server has at that moment.
    /// </summary>
    [JsonProperty("settings", NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, string>? Settings { get; set; }

    /// <summary>The cocoons of the Bound characters, by the ID of the character.</summary>
    [JsonProperty("cocoons", NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, CocoonState>? Cocoons { get; set; }

    /// <summary>The lobby and the match of a Manhunt world, null in any other.</summary>
    [JsonProperty("hunt", NullValueHandling = NullValueHandling.Ignore)]
    public HuntState? Hunt { get; set; }

    /// <summary>The state of the shared and mixed quests, by the name of the quest asset.</summary>
    [JsonProperty("quests")]
    public Dictionary<string, WorldQuest> Quests { get; set; } = new();

    /// <summary>The characters by their ID.</summary>
    [JsonProperty("characters")]
    public Dictionary<string, WorldCharacter> Characters { get; set; } = new();

    public static WorldSave Create(string name) => new() {
        Meta = new WorldMeta {
            WorldId = Guid.NewGuid().ToString("N"),
            Name = name,
            Created = DateTime.UtcNow,
            LastPlayed = DateTime.UtcNow
        }
    };

    /// <summary>A new world of a gamemode.</summary>
    /// <param name="rules">Its rules, null for a Standard world.</param>
    /// <param name="settings">Its server settings.</param>
    public static WorldSave Create(string name, Gamemode mode, WorldRules? rules, Settings.ServerSettings settings) {
        var save = Create(name);
        var own = settings.GetCopy();
        // A match starts with shared traps, the lobby can switch them off
        if (mode == Gamemode.Manhunt) own.SharedTraps = true;
        RuleCatalog.ApplyFixed(mode, own);
        save.Settings = RuleCatalog.Store(own);
        if (mode == Gamemode.Standard) return save;

        save.Rules = rules?.Clone() ?? new WorldRules();
        RuleCatalog.Sanitize(save.Rules);
        save.Meta.Gamemode = mode;
        save.Meta.Preset = RuleCatalog.PresetOf(mode, save.Rules);
        save.Meta.FormatVersion = CurrentFormat;
        if (mode == Gamemode.Manhunt) save.Hunt = new HuntState();
        return save;
    }
}

/// <summary>The save that last changed a part of a world: which line of copies made it, and its counter there.</summary>
internal class SaveVersion {
    [JsonProperty("host")]
    public string Host { get; set; } = "";

    [JsonProperty("counter")]
    public long Counter { get; set; }
}

internal class WorldMeta {
    /// <summary>The same for every copy of the world.</summary>
    [JsonProperty("worldId")]
    public string WorldId { get; set; } = "";

    [JsonProperty("name")]
    public string Name { get; set; } = "";

    /// <summary>Goes up with every save. Never the clock.</summary>
    [JsonProperty("saveCounter")]
    public long SaveCounter { get; set; }

    /// <summary>
    /// For every line of copies that was hosted, the counter of its last save. A line is one folder on one computer (see
    /// WorldStore.LineOf); in older versions it was the computer. Tells a copy that is merely older from one that was
    /// played on elsewhere: the counter alone cannot, two people may each host their own copy.
    /// </summary>
    [JsonProperty("hosts")]
    public Dictionary<string, long> Hosts { get; set; } = new();

    /// <summary>The player whose game served the world last, for the labels of copies. Empty for a standalone server.</summary>
    [JsonProperty("hostName")]
    public string HostName { get; set; } = "";

    /// <summary>Whether this copy has everything the other one has.</summary>
    public bool Includes(WorldMeta other) =>
        other.Hosts.All(h => Hosts.TryGetValue(h.Key, out var counter) && counter >= h.Value);

    /// <summary>The save that last changed the world part: values, boss rewards or quests.</summary>
    [JsonProperty("worldVersion", NullValueHandling = NullValueHandling.Ignore)]
    public SaveVersion? WorldVersion { get; set; }

    /// <summary>
    /// Whether this copy has gone through that save, so what was changed there is in it or was changed again. The older
    /// lines are of a whole computer, which may have hosted two copies: there only the very same save is certain.
    /// </summary>
    public bool Knows(SaveVersion? version) =>
        version == null || Hosts.TryGetValue(version.Host, out var counter) &&
        (IsLine(version.Host) ? counter >= version.Counter : counter == version.Counter);

    private static bool IsLine(string host) => host.Contains(".");

    [JsonProperty("formatVersion")]
    public int FormatVersion { get; set; } = WorldSave.StandardFormat;

    [JsonProperty("gamemode"), JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
    public Gamemode Gamemode { get; set; }

    /// <summary>The ID of the preset of the rules, or "custom". Null without rules.</summary>
    [JsonProperty("preset", NullValueHandling = NullValueHandling.Ignore)]
    public string? Preset { get; set; }

    /// <summary>The world this one was made from by "New world with these characters".</summary>
    [JsonProperty("copiedFrom", NullValueHandling = NullValueHandling.Ignore)]
    public string? CopiedFrom { get; set; }

    /// <summary>Steel Soul: nobody is left alive.</summary>
    [JsonProperty("runOver", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool RunOver { get; set; }

    [JsonProperty("created")]
    public DateTime Created { get; set; }

    [JsonProperty("lastPlayed")]
    public DateTime LastPlayed { get; set; }

    [JsonProperty("act")]
    public int Act { get; set; } = 1;
}

internal class WorldCharacter {
    [JsonProperty("name")]
    public string Name { get; set; } = "";

    [JsonProperty("createdBy")]
    public string CreatedBy { get; set; } = "";

    /// <summary>A hash of who created it, as <see cref="SavedBy"/>. Empty for a character from before.</summary>
    [JsonProperty("creatorKey", NullValueHandling = NullValueHandling.Ignore)]
    public string? CreatorKey { get; set; }

    [JsonProperty("lastPlayedBy")]
    public string LastPlayedBy { get; set; } = "";

    [JsonProperty("lastPlayed")]
    public DateTime LastPlayed { get; set; }

    [JsonProperty("summary")]
    public CharacterSummary Summary { get; set; } = new();

    /// <summary>
    /// The complete save as the game serialises it (its SaveGameData). Null: created, but never saved, so it starts as
    /// a new game.
    /// </summary>
    [JsonProperty("save", NullValueHandling = NullValueHandling.Ignore)]
    public JRaw? Save { get; set; }

    /// <summary>Null for a character from before it belonged to them: asked for at the next pick.</summary>
    [JsonProperty("difficulty", NullValueHandling = NullValueHandling.Ignore)]
    public Settings.DifficultyProfile? Difficulty { get; set; }

    /// <summary>Who changed the difficulty when, and from what to what, newest last. At most 20.</summary>
    [JsonProperty("difficultyLog", NullValueHandling = NullValueHandling.Ignore)]
    public List<string>? DifficultyLog { get; set; }

    [JsonProperty("life", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public LifeState Life { get; set; }

    [JsonProperty("deaths", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public int Deaths { get; set; }

    [JsonProperty("revivals", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public int Revivals { get; set; }

    [JsonProperty("lostMasks", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public int LostMasks { get; set; }

    /// <summary>Took part in a boss win: only then does it keep a run going (Steel Soul).</summary>
    [JsonProperty("counts", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool Counts { get; set; }

    /// <summary>Revived, but not awake yet.</summary>
    [JsonProperty("wake", NullValueHandling = NullValueHandling.Ignore)]
    public WakePlace? Wake { get; set; }

    /// <summary>Set while its player is away after leaving in a boss fight (Steel Soul).</summary>
    [JsonProperty("leftFight", NullValueHandling = NullValueHandling.Ignore)]
    public LeftFight? LeftFight { get; set; }

    /// <summary>The save that last changed this character, to put copies of the world together.</summary>
    [JsonProperty("version", NullValueHandling = NullValueHandling.Ignore)]
    public SaveVersion? Version { get; set; }

    /// <summary>
    /// The <see cref="WorldMeta.SaveCounter"/> of the world write that took the current <see cref="Save"/>: which version
    /// of the character this is.
    /// </summary>
    [JsonProperty("savedAt")]
    public long SavedAt { get; set; }

    /// <summary>A hash that tells whether the next upload is from the same computer. Not the key itself.</summary>
    [JsonProperty("savedBy")]
    public string SavedBy { get; set; } = "";

    /// <summary>Every version after this one was saved by <see cref="SavedBy"/>.</summary>
    [JsonProperty("ownSince")]
    public long OwnSince { get; set; }
}

/// <summary>Where somebody left a boss fight, and how long they have to come back before it counts as a death.</summary>
internal class LeftFight {
    [JsonProperty("scene")]
    public string Scene { get; set; } = "";
    [JsonProperty("x")]
    public float X { get; set; }
    [JsonProperty("y")]
    public float Y { get; set; }
    [JsonProperty("area")]
    public string Area { get; set; } = "";
    /// <summary>What is left of the time, counted only while the world is played.</summary>
    [JsonProperty("seconds")]
    public int Seconds { get; set; }

    /// <summary>
    /// They lie down in the fight, and are still in the game. Only read when the server ended without a word: then it
    /// is a death, as leaving while down always is.
    /// </summary>
    [JsonProperty("down", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool Down { get; set; }
}

/// <summary>What the lists show of a character. Filled in by the game of its player with every save.</summary>
internal class CharacterSummary {
    [JsonProperty("health")]
    public int Health { get; set; }

    [JsonProperty("silk")]
    public int Silk { get; set; }

    [JsonProperty("playTime")]
    public float PlayTime { get; set; }

    [JsonProperty("completion")]
    public float Completion { get; set; }

    /// <summary>The map zone of the bench, as the game names it.</summary>
    [JsonProperty("area")]
    public string Area { get; set; } = "";

    /// <summary>The place in that zone which has a picture of its own, as the game names it.</summary>
    [JsonProperty("rest", NullValueHandling = NullValueHandling.Ignore)]
    public string? Rest { get; set; }

    [JsonProperty("act3", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool Act3 { get; set; }

    /// <summary>The equipped crest, whose shape the health is shown on.</summary>
    [JsonProperty("crest", NullValueHandling = NullValueHandling.Ignore)]
    public string? Crest { get; set; }

    [JsonProperty("brokenSpool", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool BrokenSpool { get; set; }

    /// <summary>Null if last saved with an older version, as the shards.</summary>
    [JsonProperty("rosaries", NullValueHandling = NullValueHandling.Ignore)]
    public int? Rosaries { get; set; }

    [JsonProperty("shards", NullValueHandling = NullValueHandling.Ignore)]
    public int? Shards { get; set; }
}
