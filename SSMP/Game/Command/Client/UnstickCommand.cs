// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-27: also frees a hero stranded in a room entry, by sending her to her bench

using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Game.Client.Teleport;
using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Client command that recovers from a scene transition that never finishes (game stuck in EXITING_LEVEL), see
/// <see cref="TeleportRecovery"/>. Logs <c>transition_recovered</c> (or a chat message if nothing is stuck).
/// </summary>
internal class UnstickCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/unstick";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.unstick.description");

    private readonly ClientReturnManager _returnManager;

    public UnstickCommand(ClientReturnManager returnManager) {
        _returnManager = returnManager;
    }

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        // Where a stranded hero hangs is no place to leave her: she goes to her bench, allowed or not
        if (TeleportRecovery.IsStranded()) {
            _returnManager.Execute(force: true, bySystem: true);
            return;
        }

        UiManager.InternalChatBox.AddMessage(
            TeleportRecovery.Recover("command", "command")
                ? Texts.Get("commands.unstick.scene_transition_reset")
                : Texts.Get("commands.unstick.no_stuck_scene_transition")
        );
    }
}
