// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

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
        // Clocks. The sprout only counts the rests
        "playTime", "date", "splinterQueenSproutTimer", "FisherWalkerTimer", "FisherWalkerDirection", "FisherWalkerIdleTimeLeft",
        // Set anew by the game when it loads the save (health: always full, HeroController.Start) or enters a room
        "profileID", "health", "hazardRespawnLocation", "environmentType", "previousDarkness", "hazardRespawnFacing", "prevHealth",
        // Rolled anew with every rest (GameManager.TimePasses), whatever was rolled before: who is where. Not the rolls
        // that only happen once or that something else is built on
        "TavernDiceGameBank", "enemyGroupAnt04", "halfwayCrowEnemyGroup", "halfwayCrowd", "pilgrimGroupBonegrave",
        "pilgrimGroupShellgrave", "pilgrimGroupGreymoorField", "pilgrimRestCrowd", "bonetownCrowd", "belltownCrowd",
        "shermaWoundedPilgrim", "mapperAway", "pinstressInsideSitting", "skullKingWillInvade"
    ];

    /// <summary>
    /// Where the Second Sentinel is. Before its quest is done that is part of the story, after it in Act 3 every rest
    /// clears all of these and rolls one.
    /// </summary>
    private static readonly string[] SentinelRooms = ["Song_25", "Song_27", "Song_02", "Song_24", "Song_07", "Hang_02"];

    public static bool IsPassing(string name) => Passing.Contains(name);

    /// <summary>Whether two saves of a character, as the game writes them, have the same progress.</summary>
    public static bool Same(string save, string other) {
        if (save == other) return true;

        try {
            return JToken.DeepEquals(WithoutPassing(Read(save)), WithoutPassing(Read(other)));
        } catch (JsonException) {
            return false;
        }
    }

    /// <summary>Whether the world part of two saves has the same progress.</summary>
    public static bool SameWorld(WorldSave save, WorldSave other) {
        var own = WorldOf(save);
        var theirs = WorldOf(other);
        // A world from before the settings belonged to it says nothing about them
        if (save.Settings == null || other.Settings == null) {
            own.Remove("settings");
            theirs.Remove("settings");
        }

        return JToken.DeepEquals(own, theirs);
    }

    /// <summary>Whether two versions of a character have the same progress.</summary>
    public static bool SameCharacter(WorldCharacter character, WorldCharacter other) =>
        character.Name == other.Name && RunPart(character) == RunPart(other) &&
        (character.Save == null) == (other.Save == null) &&
        (character.Save == null || Same(character.Save.ToString(), other.Save!.ToString()));

    /// <summary>What a character has beside its save: difficulty and Steel Soul state.</summary>
    private static string RunPart(WorldCharacter character) => JsonConvert.SerializeObject(new object?[] {
        character.Difficulty, character.Life, character.Deaths, character.Revivals, character.LostMasks,
        character.Counts, character.Wake, character.DifficultyLog, character.LeftFight != null
    });

    /// <summary>All of a world that counts as progress, by its parts.</summary>
    public static Parts Of(WorldSave save) => new(
        WorldOf(save),
        save.Characters.ToDictionary(
            c => c.Key, c => (c.Value.Name + RunPart(c.Value), c.Value.CreatedBy, c.Value.SavedAt, c.Value.SavedBy, c.Value.OwnSince)
        ),
        string.Join("\n", new[] { save.Meta.Name, save.Meta.HostName }.Concat(
            save.Characters.Select(c => $"{c.Key} {c.Value.LastPlayedBy}")
        ))
    );

    /// <param name="world">The values, boss rewards and quests of the world.</param>
    /// <param name="characters">
    /// Of the save of a character only its SavedAt, which only a save with progress changes.
    /// </param>
    /// <param name="labels">What only the lists show.</param>
    internal class Parts(
        JToken world,
        Dictionary<string, (string, string, long, string, long)> characters,
        string labels
    ) {
        private readonly JToken _world = world;
        private readonly Dictionary<string, (string, string, long, string, long)> _characters = characters;
        private readonly string _labels = labels;

        public bool SameWorld(Parts other) => JToken.DeepEquals(_world, other._world);

        public bool SameCharacter(Parts other, string id) =>
            _characters.TryGetValue(id, out var own) && other._characters.TryGetValue(id, out var theirs) && own == theirs;

        public bool Same(Parts other) =>
            _labels == other._labels && _characters.Count == other._characters.Count &&
            _characters.Keys.All(id => SameCharacter(other, id)) && SameWorld(other);
    }

    private static JObject WorldOf(WorldSave save) {
        var world = WithoutPassing(JObject.FromObject(save.World));
        // Killed enemies and the like, which are back after the next rest of anybody
        foreach (var item in world["sceneData"]!.Children<JProperty>().SelectMany(list => list.Value)
                     .Where(item => (bool?) item["semi"] == true).ToList()) {
            item.Remove();
        }

        return new JObject {
            ["values"] = world,
            ["bossRewards"] = JObject.FromObject(save.BossRewards),
            ["quests"] = JObject.FromObject(save.Quests),
            ["rules"] = save.Rules == null ? null : JObject.FromObject(save.Rules),
            ["settings"] = save.Settings == null ? null : JObject.FromObject(save.Settings),
            ["cocoons"] = save.Cocoons is not { Count: > 0 } ? null : JObject.FromObject(save.Cocoons),
            ["runOver"] = save.Meta.RunOver
        };
    }

    private static JObject Read(string save) {
        using var reader = new JsonTextReader(new StringReader(save)) { DateParseHandling = DateParseHandling.None };
        return JObject.Load(reader);
    }

    private static bool IsQuestDone(JObject playerData, string quest) =>
        playerData["QuestCompletionData"] is JObject quests && quests["savedData"] is JArray saved && saved.Any(
            q => q is JObject && (string?) q["Name"] == quest && q["Data"] is JObject data &&
                 (bool?) data["IsCompleted"] == true
        );

    private static JObject WithoutPassing(JObject save) {
        if (save["playerData"] is JObject playerData) {
            foreach (var name in Passing) playerData.Remove(name);

            if ((bool?) playerData["blackThreadWorld"] == true && IsQuestDone(playerData, "Song Knight")) {
                foreach (var room in SentinelRooms) {
                    playerData.Remove("songChevalierActiveIn" + room);
                    playerData.Remove("songChevalierSeenIn" + room);
                }
            }
        }

        return save;
    }
}
