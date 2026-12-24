using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GlobalEnums;
using Newtonsoft.Json.Linq;
using SSMP.Game.Client.Reward;
using SSMP.Game.Client.Save;
using SSMP.Game.World;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.World;

/// <summary>
/// For the developers: makes a world out of the save slots of the old multiplayer folder (step 6 of
/// docs/design/world-bound-saves.md). No player sees this; the harness calls it by reflection at the main menu. The
/// slot files are only read.
/// </summary>
internal static class WorldConvert {
    private const string ErrorPrefix = "error: ";

    /// <summary>Whether a session is running, set by the world session.</summary>
    public static Func<bool> IsSessionRunning = () => false;

    private sealed class Slot {
        public string Json = "";

        /// <summary>A copy that was brought up to date the way the game does when it loads a save.</summary>
        public SaveGameData Upgraded = null!;

        public DateTime Written;
    }

    /// <summary>
    /// Make a world from the host's slot (its world values and its character) and the guest's slot (its character only).
    /// </summary>
    /// <param name="guestSlot">0 for no guest.</param>
    /// <param name="replace">Whether a world of this name is moved to "deleted" and made anew.</param>
    /// <returns>The folder of the new world, or a text starting with "error: ".</returns>
    public static string Run(
        string worldName, int hostSlot, string hostCharacter, int guestSlot, string guestCharacter, bool replace = false
    ) {
        try {
            return Convert(worldName, hostSlot, hostCharacter, guestSlot, guestCharacter, replace);
        } catch (Exception e) {
            Logger.Error($"Could not convert the saves:\n{e}");
            TestEventLog.Log("world_convert_failed", ("message", e.Message));
            return ErrorPrefix + e.Message;
        }
    }

    private static string Convert(
        string worldName, int hostSlot, string hostCharacter, int guestSlot, string guestCharacter, bool replace
    ) {
        var gameManager = global::GameManager.SilentInstance;
        if (IsSessionRunning() || gameManager == null || gameManager.GameState != GameState.MAIN_MENU) {
            return ErrorPrefix + "only at the main menu, without a session";
        }

        worldName = (worldName ?? "").Trim();
        hostCharacter = (hostCharacter ?? "").Trim();
        guestCharacter = (guestCharacter ?? "").Trim();
        if (worldName.Length == 0 || hostCharacter.Length == 0 || guestSlot != 0 && guestCharacter.Length == 0) {
            return ErrorPrefix + "a name is missing";
        }

        if (guestSlot != 0 && (guestSlot == hostSlot ||
                               guestCharacter.Equals(hostCharacter, StringComparison.OrdinalIgnoreCase))) {
            return ErrorPrefix + "host and guest need their own slot and name";
        }

        if (MultiplayerSaveLocation.DefaultSaveDirPath is not { } saves) return ErrorPrefix + "not supported here";

        var folder = Path.Combine(saves, MultiplayerSaveLocation.FolderName);
        var host = Read(gameManager, folder, hostSlot);
        var guest = guestSlot == 0 ? null : Read(gameManager, folder, guestSlot);

        var root = WorldSession.StoreRoot(saves);
        var store = new WorldStore(root, WorldStore.ComputerId(root));
        var existing = store.List()
            .Where(w => w.Meta.Name.Equals(worldName, StringComparison.OrdinalIgnoreCase) ||
                        w.Folder.Equals(worldName, StringComparison.OrdinalIgnoreCase))
            .Select(w => w.Folder)
            .Concat(store.Unreadable().Where(f => f.Equals(worldName, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (existing.Count > 0 && !replace) {
            return ErrorPrefix + $"a world '{worldName}' exists ({string.Join(", ", existing)})";
        }

        // The world: the host's values only
        var hostData = host.Upgraded;
        var values = SaveManager.GetWorldOf(hostData.playerData, hostData.sceneData, out var semi);
        var world = WorldSave.Create(worldName);
        world.World = EncodeUtil.ConvertFromServerSaveData(values, semi);
        world.Meta.Act = hostData.playerData.blackThreadWorld ? 3 : hostData.playerData.act2Started ? 2 : 1;
        world.BossRewards = RewardsOf(hostData.playerData);
        world.Quests = QuestsOf(hostData.playerData);

        Add(world, hostCharacter, host);
        if (guest != null) Add(world, guestCharacter, guest);

        // Only now that everything could be read
        foreach (var old in existing) store.Delete(old);
        var created = store.Create(world);
        // Gives the world its first counter and this computer as host
        foreach (var character in world.Characters.Values) character.SavedAt = world.Meta.SaveCounter + 1;
        store.Save(created, world);

        LogMissingRewards(world, hostCharacter, hostData.playerData);
        if (guest != null) LogMissingRewards(world, guestCharacter, guest.Upgraded.playerData);

        TestEventLog.Log(
            "world_converted",
            ("folder", created), ("name", worldName), ("act", world.Meta.Act), ("values", values.Count),
            ("semi", semi.Count), ("bossRewards", world.BossRewards.Sum(r => r.Value.Count)),
            ("characters", world.Characters.Count), ("replaced", existing.Count), ("quests", world.Quests.Count),
            ("hostVersion", hostData.playerData.version), ("guestVersion", guest?.Upgraded.playerData.version)
        );
        return created;
    }

    private static Slot Read(global::GameManager gameManager, string folder, int slot) {
        var path = Path.Combine(folder, $"user{slot}.dat");
        if (slot < 1 || !File.Exists(path)) throw new InvalidDataException($"there is no save in '{path}'");

        var json = gameManager.GetJsonForSaveBytes(File.ReadAllBytes(path));
        var data = Deserialize(json, path);
        // As the game does on loading: fill what is missing, then the changes of newer game versions
        data.playerData.SetupExistingPlayerData();
        SaveDataUpgradeHandler.UpgradeSaveData(data.sceneData, data.playerData);
        return new Slot { Json = json, Upgraded = data, Written = File.GetLastWriteTimeUtc(path) };
    }

    private static SaveGameData Deserialize(string json, string what) {
        var data = SaveDataUtility.DeserializeSaveData<SaveGameData>(json);
        if (data?.playerData == null || data.sceneData == null) {
            throw new InvalidDataException($"'{what}' cannot be read");
        }

        return data;
    }

    private static void Add(WorldSave world, string name, Slot slot) {
        var json = slot.Json;
        var pd = slot.Upgraded.playerData;
        // Has played through the start of Act 3 already: it must not get it again. The character keeps the save as it
        // is otherwise; the game brings it up to date when it is loaded
        if (pd is { blackThreadWorld: true, act3_wokeUp: true }) {
            var marked = Deserialize(slot.Json, name);
            Act3Personal.Mark(marked.playerData);
            json = SaveDataUtility.SerializeSaveData(marked);
        }

        world.Characters[Guid.NewGuid().ToString("N")] = new WorldCharacter {
            Name = name,
            CreatedBy = name,
            LastPlayed = slot.Written,
            Save = new JRaw(json),
            Summary = new CharacterSummary {
                Health = pd.maxHealth,
                Silk = pd.silkMax,
                PlayTime = pd.playTime,
                Completion = pd.completionPercentage,
                Area = pd.mapZone.ToString()
            }
        };
    }

    /// <summary>
    /// What the server would have stored for the bosses that are beaten in this world: the rewards of the table.
    /// </summary>
    private static Dictionary<string, List<string>> RewardsOf(PlayerData world) {
        var result = new Dictionary<string, List<string>>();
        foreach (var boss in BossRewardTable.ByFlag.Values) {
            var rewards = boss.Rewards.Where(r => r.Enabled).Select(r => r.Id).ToList();
            // A story item has no flag of the world: the host's having it is the proof
            var proof = boss.Flag;
            if (StoryItems.IsStory(boss.Flag) && rewards.Count > 0) {
                var owned = boss.Rewards.First(r => r.Enabled).OwnedFlag;
                proof = owned.Length > 0 ? owned : rewards[0].Substring("pd:".Length);
            }

            if (rewards.Count > 0 && IsTrue(world, proof)) result[boss.Flag] = rewards;
        }

        return result;
    }

    /// <summary>
    /// The state of the shared quests as the host's save has it, and which mixed quests the host turned in.
    /// </summary>
    private static Dictionary<string, WorldQuest> QuestsOf(PlayerData host) {
        var result = new Dictionary<string, WorldQuest>();
        foreach (var quest in QuestTable.ByName.Values) {
            var has = host.QuestCompletionData.GetData(quest.Name);
            var done = has.IsCompleted || has.WasEverCompleted;
            if (quest.IsMixed) {
                if (done) result[quest.Name] = new WorldQuest { WorldDone = true };
                continue;
            }

            if (!quest.IsShared || !(has.HasBeenSeen || has.IsAccepted || done || has.CompletedCount > 0)) continue;

            // A donation quest that is paid: a full pool, completed. The game takes the whole price at once, so there is
            // no half paid one, and an unpaid pool is empty
            var paid = quest.Pooled != null && done;
            result[quest.Name] = new WorldQuest {
                Seen = has.HasBeenSeen || paid,
                Accepted = has.IsAccepted || paid,
                Completed = has.IsCompleted || paid,
                EverCompleted = has.WasEverCompleted || paid,
                Count = quest.Pooled == null ? has.CompletedCount : paid ? quest.Pooled.Price : 0
            };
        }

        return result;
    }

    private static bool IsTrue(PlayerData pd, string field) =>
        typeof(PlayerData).GetField(field)?.GetValue(pd) is true;

    /// <summary>
    /// The client grants a reward of the table only to who does not have it (the bool, the tool, the item or that it was
    /// picked up, the number of hearts), so nobody gets one twice. What each character will still be given is logged
    /// (<c>world_convert_reward</c>), to be looked over after the conversion.
    /// </summary>
    private static void LogMissingRewards(WorldSave world, string name, PlayerData pd) {
        var hearts = 0;
        foreach (var (flag, rewards) in world.BossRewards) {
            foreach (var id in rewards) {
                if (id == SilkHearts.RewardId) {
                    // One heart for each of these bosses, counted as a whole
                    hearts++;
                    continue;
                }

                if (Has(pd, flag, id)) continue;

                TestEventLog.Log("world_convert_reward", ("character", name), ("flag", flag), ("reward", id));
            }
        }

        if (hearts > pd.silkRegenMax) {
            TestEventLog.Log(
                "world_convert_reward", ("character", name), ("flag", "hearts"), ("reward", SilkHearts.RewardId),
                ("has", pd.silkRegenMax), ("beaten", hearts)
            );
        }
    }

    private static bool Has(PlayerData pd, string flag, string id) {
        var split = id.IndexOf(':');
        var kind = split < 0 ? id : id.Substring(0, split);
        var item = split < 0 ? "" : id.Substring(split + 1);
        if (BossRewardTable.TryGet(flag, id, out _, out var reward) && reward.OwnedFlag.Length > 0 &&
            IsTrue(pd, reward.OwnedFlag)) {
            return true;
        }

        return kind switch {
            "pd" => IsTrue(pd, item),
            "tool" => pd.Tools.GetData(item).IsUnlocked,
            "crest" => pd.ToolEquips.GetData(item).IsUnlocked,
            "item" => pd.Collectables.GetData(item).Amount > 0,
            _ => false
        };
    }
}
