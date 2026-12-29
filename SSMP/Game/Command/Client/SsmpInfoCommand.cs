// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.IO;
using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Game.Client.Save;
using SSMP.Game.Settings;
using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Client command that shows information about this SSMP instance: the instance slot, the settings file, the
/// username and the active save folder. Also logs the test event <c>ssmp_info</c>.
/// </summary>
internal class SsmpInfoCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/ssmpinfo";

    /// <inheritdoc />
    public string[] Aliases => ["/instance"];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.ssmp_info.description");

    /// <summary>
    /// The mod settings.
    /// </summary>
    private readonly ModSettings _modSettings;

    public SsmpInfoCommand(ModSettings modSettings) {
        _modSettings = modSettings;
    }

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        var settingsFile = Path.Combine(FileUtil.GetConfigPath(), InstanceSlot.SettingsFileName);
        var active = MultiplayerSaveLocation.IsMultiplayerActive ? "multiplayer" : "default";

        Reply(Texts.Get("commands.ssmp_info.ssmp_instance_slot", ("slot", InstanceSlot.Slot), ("source", InstanceSlot.Source)));
        Reply(Texts.Get("commands.ssmp_info.settings_file", ("settingsFile", settingsFile)));
        Reply(Texts.Get("commands.ssmp_info.username", ("username", _modSettings.Username)));
        Reply(Texts.Get(
            "commands.multiplayer_saves.active_save_folder", ("active", active),
            ("activePath", MultiplayerSaveLocation.ActiveSaveDirPath ?? Texts.Get("commands.multiplayer_saves.unknown"))
        ));

        TestEventLog.Log(
            "ssmp_info",
            ("slot", InstanceSlot.Slot),
            ("source", InstanceSlot.Source),
            ("settingsFile", settingsFile),
            ("username", _modSettings.Username),
            ("saveFolder", active),
            ("profileID", global::GameManager.SilentInstance?.profileID)
        );
    }

    /// <summary>
    /// Write a message to the local chat box.
    /// </summary>
    private static void Reply(string message) {
        UiManager.InternalChatBox.AddMessage(message);
    }
}
