// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Game.Client.Teleport;
using SSMP.Ui;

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
    public string Description => "Recover from a scene transition that never finishes.";

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        UiManager.InternalChatBox.AddMessage(
            TeleportRecovery.Recover("command", "command")
                ? "Scene transition reset"
                : "No stuck scene transition"
        );
    }
}
