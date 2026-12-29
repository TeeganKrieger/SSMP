// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Game.Settings;
using SSMP.Ui;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Client command (works offline, e.g. from the main menu) that sets the save slot a joining client uses.
/// <para>
/// Syntax: <c>/joinslot</c> shows the setting, <c>/joinslot &lt;1-4&gt;</c> joins with that slot without the slot
/// screen, <c>/joinslot ask</c> shows the slot screen again. Stored in this instance's mod settings; the launch
/// argument <c>--ssmp-join-slot</c> still wins. Slot 0 is invalid. Logs test event <c>join_slot_set</c>.
/// </para>
/// </summary>
internal class JoinSlotCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/joinslot";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.join_slot.description");

    private readonly ModSettings _modSettings;

    public JoinSlotCommand(ModSettings modSettings) {
        _modSettings = modSettings;
    }

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        if (arguments.Length >= 2) {
            var value = arguments[1].Trim().ToLowerInvariant();
            if (value == "ask") {
                _modSettings.JoinSlot = null;
            } else if (int.TryParse(value, out var slot) && slot is >= 1 and <= 4) {
                _modSettings.JoinSlot = slot;
            } else {
                Reply(Texts.Get("commands.join_slot.usage", ("trigger", Trigger)));
                return;
            }

            _modSettings.Save();
        } else if (arguments.Length != 1) {
            return;
        }

        var (effective, source) = _modSettings.EffectiveJoinSlot;
        Reply(effective == null
            ? Texts.Get("commands.join_slot.join_slot_ask_the_slot")
            : Texts.Get("commands.join_slot.join_slot", ("effective", effective), ("source", source)));
        TestEventLog.Log(
            "join_slot_set",
            ("slot", effective),
            ("source", source),
            ("setting", _modSettings.JoinSlot),
            ("changed", arguments.Length >= 2)
        );
    }

    private static void Reply(string message) {
        UiManager.InternalChatBox.AddMessage(message);
    }
}
