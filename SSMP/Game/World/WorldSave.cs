// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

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
    public const int CurrentFormat = 1;

    [JsonProperty("meta")]
    public WorldMeta Meta { get; set; } = new();

    /// <summary>The world values that differ from a new game.</summary>
    [JsonProperty("world")]
    public ModSaveFile.SaveData World { get; set; } = new();

    /// <summary>The direct boss rewards granted in this world (defeat flag to reward IDs).</summary>
    [JsonProperty("bossRewards")]
    public Dictionary<string, List<string>> BossRewards { get; set; } = new();

    /// <summary>The characters by their ID.</summary>
    /// <summary>The state of the shared and mixed quests, by the name of the quest asset.</summary>
    [JsonProperty("quests")]
    public Dictionary<string, WorldQuest> Quests { get; set; } = new();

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
    public int FormatVersion { get; set; } = WorldSave.CurrentFormat;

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
