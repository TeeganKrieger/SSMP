using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Game.Settings;
using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Client command (works offline) for the "adopt host's story progress" setting.
/// Syntax: <c>/adoptstory</c> shows it, <c>/adoptstory on|off</c> changes it (logs <c>adopt_story_set</c> with
/// <c>source: "command"</c>).
/// </summary>
internal class AdoptStoryCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/adoptstory";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => "Show or set adopting the host's story progress (on/off).";

    private readonly ModSettings _modSettings;

    public AdoptStoryCommand(ModSettings modSettings) {
        _modSettings = modSettings;
    }

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        var changed = arguments.Length >= 2;
        if (changed) {
            switch (arguments[1].Trim().ToLowerInvariant()) {
                case "on" or "true" or "1":
                    _modSettings.AdoptStoryProgress = true;
                    break;
                case "off" or "false" or "0":
                    _modSettings.AdoptStoryProgress = false;
                    break;
                default:
                    UiManager.InternalChatBox.AddMessage($"Usage: {Trigger} <on|off>");
                    return;
            }

            _modSettings.Save();
            TestEventLog.Log(
                "adopt_story_set",
                ("player", _modSettings.Username),
                ("adoptStory", _modSettings.AdoptStoryProgress),
                ("source", "command")
            );
        }

        UiManager.InternalChatBox.AddMessage(
            $"Adopt host's story progress: {(_modSettings.EffectiveAdoptStory ? "on" : "off")}" +
            (changed ? " (counts from the next time you join)" : ""));
    }
}
