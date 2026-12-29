// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The texts that players read come from texts.json

using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Command to open Steam's invite dialog for sending lobby invites.
/// Primarily used for private lobbies where friends can't "Join Game".
/// </summary>
internal class InviteCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/invite";

    /// <inheritdoc />
    public string[] Aliases => ["/inv"];
    
    /// <inheritdoc />
    public string Description => Texts.Get("commands.invite.description");

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        if (!SteamManager.IsInitialized) {
            UiManager.InternalChatBox.AddMessage(Texts.Get("commands.invite.steam_is_not_available"));
            return;
        }

        if (!SteamManager.IsHostingLobby) {
            UiManager.InternalChatBox.AddMessage(Texts.Get("commands.invite.you_must_be_hosting_a"));
            return;
        }

        SteamManager.OpenInviteDialog();
        UiManager.InternalChatBox.AddMessage(Texts.Get("commands.invite.opening_steam_invite_dialog"));
    }
}
