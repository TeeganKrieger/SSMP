using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SSMP.Game.World;

/// <summary>
/// Tells a save that has something new from one in which only time went by. The game saves on quitting even if the player
/// just got up from a bench. Such a save must not make a copy of the world count as newer than the others.
/// </summary>
internal static class SaveProgress {
    /// <summary>
    /// The PlayerData that says nothing about progress. Everything that is not in here counts, also if it is not known
    /// what it is for.
    /// </summary>
    private static readonly HashSet<string> Passing = [
        // Clocks
        "playTime", "date", "FisherWalkerTimer", "FisherWalkerDirection", "FisherWalkerIdleTimeLeft",
        // Set anew by the game when it loads the save or enters a room
        "profileID", "environmentType", "previousDarkness", "hazardRespawnFacing", "prevHealth",
        // Rolled anew with every rest (GameManager.TimePasses): who stands around. Not the rolls that start something
        "TavernDiceGameBank", "enemyGroupAnt04", "halfwayCrowEnemyGroup", "halfwayCrowd", "pilgrimGroupBonegrave",
        "pilgrimGroupShellgrave", "pilgrimGroupGreymoorField", "pilgrimRestCrowd", "bonetownCrowd", "belltownCrowd",
        "shermaWoundedPilgrim", "mapperAway"
    ];

    /// <summary>Whether two saves of a character, as the game writes them, have the same progress.</summary>
    public static bool Same(string save, string other) {
        if (save == other) return true;

        try {
            return JToken.DeepEquals(WithoutPassing(Read(save)), WithoutPassing(Read(other)));
        } catch (JsonException) {
            return false;
        }
    }

    /// <summary>
    /// All of a world that counts as progress, to compare with <see cref="JToken.DeepEquals"/>. Of the save of a character
    /// that is <see cref="WorldCharacter.SavedAt"/>, which only a save with progress changes.
    /// </summary>
    public static JToken Of(WorldSave save) => new JObject {
        ["name"] = save.Meta.Name,
        ["hostName"] = save.Meta.HostName,
        ["act"] = save.Meta.Act,
        ["world"] = WithoutPassing(JObject.FromObject(save.World)),
        ["bossRewards"] = JObject.FromObject(save.BossRewards),
        ["quests"] = JObject.FromObject(save.Quests),
        ["characters"] = new JObject(save.Characters.Select(c => new JProperty(c.Key, new JArray(
            c.Value.Name, c.Value.CreatedBy, c.Value.LastPlayedBy, c.Value.SavedAt, c.Value.SavedBy, c.Value.OwnSince
        ))))
    };

    private static JObject Read(string save) {
        using var reader = new JsonTextReader(new StringReader(save)) { DateParseHandling = DateParseHandling.None };
        return JObject.Load(reader);
    }

    private static JObject WithoutPassing(JObject save) {
        if (save["playerData"] is JObject playerData) {
            foreach (var name in Passing) playerData.Remove(name);
        }

        return save;
    }
}
