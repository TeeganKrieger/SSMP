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

    public Keybinds() {
        JoinBossFight = CreatePlayerAction("JoinBossFight");
        JoinBossFight.AddDefaultBinding(Key.G);
        JoinBossFightButton = CreatePlayerAction("JoinBossFightButton");
        JoinBossFightButton.AddDefaultBinding(InputControlType.LeftStickButton);

        OpenChat = CreatePlayerAction("OpenChat");
        OpenChat.AddDefaultBinding(Key.Y);
    }
}
