using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using GlobalEnums;
using SSMP.Game.Client.Save;
using SSMP.Game.World;
using SSMP.Ui.World;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.World;

/// <summary>
/// Export of a character with its world to single player. The only way anything of multiplayer gets into a
/// single-player slot: after the player's choice, without a session, with the default folder active, and with a copy of
/// the slot that was there.
/// </summary>
internal partial class WorldSession {
    private const string ExportOnlyFromMenu =
        "You can only export from the main menu, while not connected to a server.";

    private bool _exporting;

    private void OnExportRequested() {
        WorldStore? store;
        try {
            store = Store();
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Logger.Error($"Could not use the folder of the worlds:\n{e}");
            Fail(FolderFailed);
            return;
        }

        if (store == null || _netClient.IsConnected) {
            Fail(ExportOnlyFromMenu);
            return;
        }

        var slots = new List<ExportSlot>();
        for (var slot = 1; slot <= 4; slot++) {
            var path = MultiplayerSaveLocation.DefaultSlotPath(slot);
            var used = path != null && File.Exists(path);
            slots.Add(new ExportSlot(slot, used, used ? $"Saved {File.GetLastWriteTime(path!):g}" : "Empty"));
        }

        Ui.PickExport(store, slots, choice => {
            if (choice != null) MonoBehaviourUtil.Instance.StartCoroutine(Export(store, choice));
        });
    }

    private IEnumerator Export(WorldStore store, ExportChoice choice) {
        if (_exporting) yield break;

        _exporting = true;
        string? error = null;
        MultiplayerSaveLocation.HoldDefault = true;
        MultiplayerSaveLocation.RequestDefault("export");
        var deadline = Time.unscaledTime + SwapTimeout;
        while (MultiplayerSaveLocation.IsMultiplayerActive && Time.unscaledTime < deadline) {
            yield return null;
        }

        try {
            error = WriteExport(store, choice);
        } catch (Exception e) {
            Logger.Error($"The export failed:\n{e}");
            error = WorldUiTexts.ExportFailed;
        } finally {
            MultiplayerSaveLocation.HoldDefault = false;
            _exporting = false;
        }

        TestEventLog.Log("world_export", ("slot", choice.Slot), ("error", error));
        Ui.ShowExportResult(error);
    }

    private string? WriteExport(WorldStore store, ExportChoice choice) {
        var gameManager = global::GameManager.SilentInstance;
        if (_netClient.IsConnected || gameManager == null || gameManager.GameState != GameState.MAIN_MENU) {
            return ExportOnlyFromMenu;
        }

        if (MultiplayerSaveLocation.IsMultiplayerActive) return "Your single player saves are not ready. Try again.";
        if (choice.Slot is < 1 or > 4) return "That is not a save slot.";

        var save = store.Load(choice.WorldFolder, out _);
        if (save == null) return "This world cannot be read.";
        if (!save.Characters.TryGetValue(choice.CharacterId, out var character) || character.Save == null) {
            return "This character has not been saved yet.";
        }

        var data = SaveDataUtility.DeserializeSaveData<SaveGameData>(character.Save.ToString());
        if (data?.playerData == null || data.sceneData == null) return "This character cannot be read.";

        var world = EncodeUtil.ConvertToServerSaveData(save.World, out _);
        SaveManager.LayWorldOver(data.playerData, data.sceneData, world);
        data.playerData.profileID = choice.Slot;
        // A character that never got the changes of Act 3 gets them from the game at its next load
        if (data.playerData.blackThreadWorld) data.playerData.act3_wokeUp = Act3Personal.IsMarked(data.playerData);

        var bytes = gameManager.GetBytesForSaveJson(SaveDataUtility.SerializeSaveData(data));
        var folder = MultiplayerSaveLocation.DefaultSaveDirPath;
        var path = MultiplayerSaveLocation.DefaultSlotPath(choice.Slot);
        if (folder == null || path == null) return "Exporting does not work on this system.";

        var backup = ExportWriter.Write(folder, path, bytes);
        Logger.Info($"Exported to slot {choice.Slot}" + (backup == null ? "" : $", the old save is kept at '{backup}'"));
        MultiplayerSaveLocation.InvalidateSlotCaches();
        return null;
    }
}
