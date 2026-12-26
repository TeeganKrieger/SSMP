// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-21: Added key and controller bindings to join a boss fight
// 2026-12-25: Added key and controller bindings for the lifeline of a Manhunt hunter

using InControl;

namespace SSMP.Ui.Menu;

/// <summary>
/// Class that stores keybinds for HKMP, to allow them to be (de)serialized to the settings file.
/// </summary>
internal class Keybinds : PlayerActionSet {
    /// <summary>
    /// Keybind to open the chat.
    /// </summary>
    public PlayerAction OpenChat { get; }

    /// <summary>
    /// Key that, held, joins a running boss fight. A double tap of the game's Needolin button does the same.
    /// </summary>
    public PlayerAction JoinBossFight { get; }

    /// <summary>
    /// Controller button of <see cref="JoinBossFight"/>. An action of its own, because the settings file keeps one
    /// binding per action.
    /// </summary>
    public PlayerAction JoinBossFightButton { get; }

    /// <summary>A hunter of a Manhunt match looks for the runners on the map.</summary>
    public PlayerAction HuntLifeline { get; }

    /// <summary>Controller button of <see cref="HuntLifeline"/>.</summary>
    public PlayerAction HuntLifelineButton { get; }

    public Keybinds() {
        JoinBossFight = CreatePlayerAction("JoinBossFight");
        JoinBossFight.AddDefaultBinding(Key.G);
        JoinBossFightButton = CreatePlayerAction("JoinBossFightButton");
        JoinBossFightButton.AddDefaultBinding(InputControlType.LeftStickButton);

        HuntLifeline = CreatePlayerAction("HuntLifeline");
        HuntLifeline.AddDefaultBinding(Key.H);
        HuntLifelineButton = CreatePlayerAction("HuntLifelineButton");
        HuntLifelineButton.AddDefaultBinding(InputControlType.RightStickButton);

        OpenChat = CreatePlayerAction("OpenChat");
        OpenChat.AddDefaultBinding(Key.Y);
    }
}
