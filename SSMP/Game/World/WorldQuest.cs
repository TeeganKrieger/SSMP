using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace SSMP.Game.World;

/// <summary>
/// The state of one quest in a world (<see cref="WorldSave.Quests"/>). Flags only ever go up.
/// </summary>
internal class WorldQuest {
    [JsonProperty("seen")]
    public bool Seen { get; set; }

    [JsonProperty("accepted")]
    public bool Accepted { get; set; }

    [JsonProperty("completed")]
    public bool Completed { get; set; }

    [JsonProperty("everCompleted")]
    public bool EverCompleted { get; set; }

    /// <summary>The game's counter of the quest; for a donation quest what is in the pool.</summary>
    [JsonProperty("count")]
    public int Count { get; set; }

    /// <summary>Mixed quests: somebody turned it in. The quest itself stays personal.</summary>
    [JsonProperty("worldDone")]
    public bool WorldDone { get; set; }

    /// <summary>The name of the player that completed it, or turned it in first.</summary>
    [JsonProperty("by")]
    public string By { get; set; } = "";

    /// <summary>Donation quests: who gave what, in order, as long as the pool is not full.</summary>
    [JsonProperty("gifts")]
    public List<Gift> Gifts { get; set; } = [];

    /// <summary>Donations that go back to players who have not been here since.</summary>
    [JsonProperty("owed")]
    public Dictionary<string, int> Owed { get; set; } = new();

    public class Gift {
        [JsonProperty("player")]
        public string Player { get; set; } = "";

        [JsonProperty("amount")]
        public int Amount { get; set; }
    }

    public WorldQuest Clone() => new() {
        Seen = Seen, Accepted = Accepted, Completed = Completed, EverCompleted = EverCompleted, Count = Count,
        WorldDone = WorldDone, By = By,
        Gifts = Gifts.Select(g => new Gift { Player = g.Player, Amount = g.Amount }).ToList(),
        Owed = new Dictionary<string, int>(Owed)
    };
}
