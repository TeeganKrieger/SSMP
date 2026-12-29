// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The texts that players read come from texts.json

using System.Linq;
using SSMP.Api.Command;
using SSMP.Api.Client;
using SSMP.Api.Command.Client;
using SSMP.Networking.Client;
using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Command for managing client-side addons, such as enabling and disabling them.
/// </summary>
internal class AddonCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/addon";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.addon.description");

    /// <summary>
    /// The client addon manager instance.
    /// </summary>
    private readonly ClientAddonManager _addonManager;

    /// <summary>
    /// The net client instance.
    /// </summary>
    private readonly NetClient _netClient;

    public AddonCommand(ClientAddonManager addonManager, NetClient netClient) {
        _addonManager = addonManager;
        _netClient = netClient;
    }

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        if (arguments.Length < 2) {
            SendUsage();
            return;
        }

        var action = arguments[1];

        if (action == "list") {
            string message;
            var addons = _addonManager.GetLoadedAddons();
            if (addons.Count == 0) {
                message = Texts.Get("commands.addon.no_addons_loaded");
            } else {
                message = Texts.Get("commands.addon.loaded_addons");
                message += string.Join(
                    ", ",
                    addons.Select(addon => {
                        var msg = $"{addon.GetName()} {addon.GetVersion()}";
                        if (addon is TogglableClientAddon { Disabled: true }) {
                            msg += Texts.Get("commands.addon.disabled");
                        }

                        return msg;
                    })
                );
            }

            UiManager.InternalChatBox.AddMessage(message);
            return;
        }

        if ((action != "enable" && action != "disable") || arguments.Length < 3) {
            SendUsage();
            return;
        }

        if (_netClient.ConnectionStatus != ClientConnectionStatus.NotConnected) {
            UiManager.InternalChatBox.AddMessage(Texts.Get("commands.addon.cannot_toggle_addons_while_connecting"));
            return;
        }

        if (action == "enable") {
            for (var i = 2; i < arguments.Length; i++) {
                var addonName = arguments[i];

                if (_addonManager.TryEnableAddon(addonName)) {
                    UiManager.InternalChatBox.AddMessage(Texts.Get("commands.addon.successfully_enabled", ("addonName", addonName)));
                } else {
                    UiManager.InternalChatBox.AddMessage(Texts.Get("commands.addon.could_not_enable_addon", ("addonName", addonName)));
                }
            }
        } else if (action == "disable") {
            for (var i = 2; i < arguments.Length; i++) {
                var addonName = arguments[i];

                if (_addonManager.TryDisableAddon(addonName)) {
                    UiManager.InternalChatBox.AddMessage(Texts.Get("commands.addon.successfully_disabled", ("addonName", addonName)));
                } else {
                    UiManager.InternalChatBox.AddMessage(Texts.Get("commands.addon.could_not_disable_addon", ("addonName", addonName)));
                }
            }
        }
    }

    /// <summary>
    /// Sends the command usage to the chat box.
    /// </summary>
    private void SendUsage() {
        UiManager.InternalChatBox.AddMessage(Texts.Get("commands.addon.usage_addon_s", ("trigger", Trigger)));
    }
}
