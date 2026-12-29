// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Game.Client.Save;
using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Client command for inspecting the separate multiplayer save folder and importing single-player saves into it.
/// <para>
/// Syntax: <c>/mpsaves</c> shows the active save folder (also logged as test event <c>save_location</c>),
/// <c>/mpsaves import</c> copies all single-player save slots into the multiplayer folder without overwriting.
/// </para>
/// </summary>
internal class MultiplayerSavesCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/mpsaves";

    /// <inheritdoc />
    public string[] Aliases => ["/mpsave"];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.multiplayer_saves.description");

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        if (arguments.Length >= 2 && arguments[1].ToLowerInvariant() == "import") {
            var ok = MultiplayerSaveLocation.ImportDefaultSaves("command", out var copied, out var skipped);
            Reply(Texts.Get(
                ok ? "commands.multiplayer_saves.imported" : "commands.multiplayer_saves.imported_with_errors",
                ("copied", copied.Count), ("skipped", skipped.Count)
            ));
            return;
        }

        if (arguments.Length >= 2) {
            Reply(Texts.Get("commands.multiplayer_saves.usage_import", ("trigger", Trigger)));
            return;
        }

        var active = MultiplayerSaveLocation.IsMultiplayerActive ? "multiplayer" : "default";
        var activePath = MultiplayerSaveLocation.ActiveSaveDirPath ?? Texts.Get("commands.multiplayer_saves.unknown");

        Reply(Texts.Get("commands.multiplayer_saves.active_save_folder", ("active", active), ("activePath", activePath)));
        Reply(Texts.Get(
            "commands.multiplayer_saves.folder",
            ("path", MultiplayerSaveLocation.MultiplayerSaveDirPath ?? Texts.Get("commands.multiplayer_saves.unsupported"))
        ));
        Reply(Texts.Get("commands.multiplayer_saves.ssmp_instance_slot_settings", ("slot", InstanceSlot.Slot), ("settingsFileName", InstanceSlot.SettingsFileName)));

        TestEventLog.Log(
            "save_location",
            ("active", active),
            ("path", activePath),
            ("multiplayerPath", MultiplayerSaveLocation.MultiplayerSaveDirPath),
            ("instanceSlot", InstanceSlot.Slot)
        );
    }

    /// <summary>
    /// Write a message to the local chat box.
    /// </summary>
    private static void Reply(string message) {
        UiManager.InternalChatBox.AddMessage(message);
    }
}
