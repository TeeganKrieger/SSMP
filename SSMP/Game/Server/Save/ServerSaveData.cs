// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-11-15: Removed the Godseeker save overrides
// 2026-12-19: The join snapshot holds world values only, no per-player data
// 2026-12-20: Added semi-persistent item tracking with removal, and the granted boss rewards
// 2026-12-24: Added shared quests, a lock for changes and a version number for saving

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SSMP.Game.Client.Save;
using SSMP.Game.World;
using SSMP.Logging;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Server.Save;

/// <summary>
/// Class that holds save data from a server. This consists of global data relating to the world and individual
/// data specific to each player. This class is only used for storing the save data while the server is running;
/// serialization of this data to the save file is done with <see cref="ModSaveFile"/>.
/// </summary>
internal class ServerSaveData {
    /// <summary>
    /// Name of the variable in PlayerData that denotes a Steel Soul save file.
    /// </summary>
    private const string SteelSoulVarName = "permadeathMode";

    /// <summary>
    /// The index that corresponds with the Steel Soul variable.
    /// </summary>
    private static readonly ushort SteelSoulIndex;

    /// <summary>
    /// The global save data for the server. E.g. broken walls, open doors, etc.
    /// </summary>
    public Dictionary<ushort, byte[]> GlobalSaveData { get; set; } = new();

    /// <summary>
    /// The player specific save data mapped to player's auth keys.
    /// </summary>
    public Dictionary<string, Dictionary<ushort, byte[]>> PlayerSaveData { get; set; } = new();

    /// <summary>
    /// The indices of <see cref="GlobalSaveData"/> that are semi-persistent scene items (respawning enemies, cages,
    /// breakables). They stay in the shared world until a player rests at a bench, which removes them for everyone
    /// (<see cref="RemoveSemiPersistent"/>).
    /// </summary>
    public HashSet<ushort> SemiPersistentIndices { get; set; } = [];

    /// <summary>
    /// The direct boss rewards granted in this world (defeat flag -> reward IDs), sent to players that join later. Saved
    /// with the world (see docs/design/boss-rewards.md). Locked on itself.
    /// </summary>
    public Dictionary<string, List<string>> BossRewards { get; } = new();

    /// <summary>
    /// Held for every change of <see cref="GlobalSaveData"/> and <see cref="SemiPersistentIndices"/> and while they are
    /// copied: the world is written to disk on another thread than the one that changes it.
    /// </summary>
    /// <summary>The shared and mixed quests of the world. Lock on the dictionary itself.</summary>
    public Dictionary<string, WorldQuest> Quests { get; } = new();

    public readonly object Lock = new();

    private long _version;

    /// <summary>Goes up with every change of the world.</summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>The world changed and has to be saved.</summary>
    public void Touch() => Interlocked.Increment(ref _version);

    /// <summary>
    /// Static constructor for initializing the indices for the Steel Soul variable.
    /// </summary>
    static ServerSaveData() {
        if (!SaveDataMapping.Instance.PlayerDataIndices.TryGetValue(SteelSoulVarName, out SteelSoulIndex)) {
            Logger.Warn("Could not find index for steel soul variable");
        }
    }

    /// <summary>
    /// Get the world snapshot for a joining player: the global save data restricted to world values. Personal values
    /// are never sent, the player has them in their own save. <see cref="CurrentSave.NewForPlayer"/> is not used any
    /// more (it stays in the packet for protocol stability).
    /// </summary>
    /// <param name="personalExcluded">The number of stored values that were left out because they are not world
    /// values (0 unless the server holds personal data).</param>
    /// <returns>A snapshot with mapped indices and byte encoded values.</returns>
    public CurrentSave GetCurrentSaveData(out int personalExcluded) {
        var mapping = SaveDataMapping.Instance;
        var saveData = new Dictionary<ushort, byte[]>();
        personalExcluded = 0;
        HashSet<ushort> semi;
        lock (Lock) {
            foreach (var data in GlobalSaveData) {
                if (mapping.IsWorldIndex(data.Key)) {
                    saveData[data.Key] = data.Value;
                } else {
                    personalExcluded++;
                }
            }

            semi = new HashSet<ushort>(SemiPersistentIndices.Where(saveData.ContainsKey));
        }

        return new CurrentSave { SaveData = saveData, SemiPersistentIndices = semi };
    }

    /// <summary>
    /// Remove all semi-persistent scene items from the stored world (a player rested at a bench).
    /// </summary>
    /// <returns>The number of values that were removed.</returns>
    public int RemoveSemiPersistent() {
        lock (Lock) {
            var removed = 0;
            foreach (var index in SemiPersistentIndices) {
                if (GlobalSaveData.Remove(index)) {
                    removed++;
                }
            }

            SemiPersistentIndices.Clear();
            if (removed > 0) Touch();
            return removed;
        }
    }

    /// <summary>
    /// Whether the global save data in this instance is for Steel Soul mode.
    /// </summary>
    /// <returns>True if the save data is for Steel Soul mode, false otherwise.</returns>
    public bool IsSteelSoul() {
        if (!GlobalSaveData.TryGetValue(SteelSoulIndex, out var value)) {
            return false;
        }

        return value.Length > 0 && value[0] != 0;
    }
}
