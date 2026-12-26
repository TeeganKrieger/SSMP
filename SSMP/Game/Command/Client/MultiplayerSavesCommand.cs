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
    public string Description => "Show the multiplayer save folder or import single-player saves into it.";

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        if (arguments.Length >= 2 && arguments[1].ToLowerInvariant() == "import") {
            var ok = MultiplayerSaveLocation.ImportDefaultSaves("command", out var copied, out var skipped);
            Reply($"Imported saves: {copied.Count} file(s) copied, {skipped.Count} already present{(ok ? "" : ", with errors (see log)")}");
            return;
        }

        if (arguments.Length >= 2) {
            Reply($"Usage: {Trigger} [import]");
            return;
        }

        var active = MultiplayerSaveLocation.IsMultiplayerActive ? "multiplayer" : "default";
        var activePath = MultiplayerSaveLocation.ActiveSaveDirPath ?? "unknown";

        Reply($"Active save folder ({active}): {activePath}");
        Reply($"Multiplayer save folder: {MultiplayerSaveLocation.MultiplayerSaveDirPath ?? "unsupported platform"}");
        Reply($"SSMP instance slot: {InstanceSlot.Slot} (settings: {InstanceSlot.SettingsFileName})");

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
