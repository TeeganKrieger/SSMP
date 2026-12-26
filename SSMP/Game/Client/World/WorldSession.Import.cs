// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.IO;
using GlobalEnums;
using SSMP.Game.Client.Save;
using SSMP.Game.World;
using SSMP.Networking.Client;
using SSMP.Ui;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.World;

/// <summary>
/// Import of a character with its world into single player, asked for on the game's own save selection. The only way
/// anything of multiplayer gets into a single-player slot, and only into an empty one, see <see cref="EmptySlot"/>. The
/// worlds are read where they are; the game's save folder is not switched for it.
/// </summary>
internal partial class WorldSession : ISlotImport {
    private const string ImportNotNow = "This only works on the save selection, while not connected to a server.";

    /// <inheritdoc />
    public WorldStore? OpenStore() {
        try {
            return Store();
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Logger.Error($"Could not use the folder of the worlds:\n{e}");
            return null;
        }
    }

    /// <inheritdoc />
    public SlotContent Look(int slot) {
        if (!CanImport || Places(slot) is not { } places) return SlotContent.Unknown;

        try {
            if (EmptySlot.FindFile(places) is not { } found) return SlotContent.Nothing;

            Logger.Info($"No import offered for slot {slot}, which has '{Path.GetFileName(found)}'");
            TestEventLog.Log("slot_import_refused", ("slot", slot), ("file", Path.GetFileName(found)));
            return SlotContent.Files;
        } catch (Exception e) {
            Logger.Warn($"No import offered for slot {slot}, its folder cannot be read: {e.Message}");
            return SlotContent.Unknown;
        }
    }

    /// <summary>At the title, without a session, and with the single-player folder in use.</summary>
    private bool CanImport =>
        _netClient.ConnectionStatus == ClientConnectionStatus.NotConnected &&
        !MultiplayerSaveLocation.IsMultiplayerActive &&
        global::GameManager.SilentInstance is { GameState: GameState.MAIN_MENU };

    /// <summary>The slot's files in the single-player folder, or null where the game keeps its saves elsewhere.</summary>
    private static SlotPlaces? Places(int slot) {
        if (slot is < 1 or > 4 || Platform.Current is not DesktopPlatform platform ||
            platform.onlineSubsystem is { HandlesGameSaves: true } ||
            platform.desktopSaveRestoreHandler is not { } handler ||
            MultiplayerSaveLocation.DefaultSaveDirPath is not { } folder ||
            MultiplayerSaveLocation.DefaultSlotPath(slot) is not { } path) {
            return null;
        }

        // Exactly the game's own file, nothing else
        return path == Path.Combine(folder, $"user{slot}.dat")
            ? new SlotPlaces(path, handler.DATA_PATH, handler.GetDirectoryPath(slot))
            : null;
    }

    /// <inheritdoc />
    public string? Import(ImportChoice choice, int slot) {
        string? error;
        try {
            error = WriteImport(choice, slot);
        } catch (SlotUsedException e) {
            Logger.Warn($"Nothing imported: {e.Message}");
            error = $"Slot {slot} is not empty any more. Nothing was changed.";
        } catch (Exception e) {
            Logger.Error($"The import failed:\n{e}");
            error = "The import did not work, nothing was saved. The game's log says why.";
        }

        TestEventLog.Log("slot_import", ("slot", slot), ("error", error));
        return error;
    }

    private string? WriteImport(ImportChoice choice, int slot) {
        if (!CanImport || Places(slot) is not { } places) return ImportNotNow;

        var save = Store()?.Load(choice.WorldFolder, out _);
        if (save == null) return "This world cannot be read.";
        if (!save.Characters.TryGetValue(choice.CharacterId, out var character) || character.Save == null) {
            return "This character has not been saved yet.";
        }

        var data = SaveDataUtility.DeserializeSaveData<SaveGameData>(character.Save.ToString());
        if (data?.playerData == null || data.sceneData == null) return "This character cannot be read.";

        var world = EncodeUtil.ConvertToServerSaveData(save.World, out _);
        SaveManager.LayWorldOver(data.playerData, data.sceneData, world);
        data.playerData.profileID = slot;
        data.playerData.permadeathMode = PermadeathModes.Off;
        // A character that never got the changes of Act 3 gets them from the game at its next load
        if (data.playerData.blackThreadWorld) data.playerData.act3_wokeUp = Act3Personal.IsMarked(data.playerData);

        var bytes = global::GameManager.SilentInstance.GetBytesForSaveJson(SaveDataUtility.SerializeSaveData(data));
        EmptySlot.Write(places, bytes);
        Logger.Info($"Imported a character into the empty slot {slot}");
        return null;
    }
}
