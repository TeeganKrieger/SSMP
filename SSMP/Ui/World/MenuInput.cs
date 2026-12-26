// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using UnityEngine;

namespace SSMP.Ui.World;

/// <summary>
/// The menu buttons of this frame from keyboard and controller, read the same way for every menu of the mod.
/// </summary>
internal readonly struct MenuInput {
    public int X { get; private init; }
    public int Y { get; private init; }
    public bool Submit { get; private init; }
    public bool Cancel { get; private init; }
    public bool Any => X != 0 || Y != 0 || Submit || Cancel;

    public static MenuInput Read() {
        var handler = global::InputHandler.Instance;
        if (handler == null) return default;

        var actions = handler.inputActions;
        var up = actions.Up.WasPressed || actions.Up.WasRepeated || Input.GetKeyDown(KeyCode.UpArrow);
        var down = actions.Down.WasPressed || actions.Down.WasRepeated || Input.GetKeyDown(KeyCode.DownArrow);
        var left = actions.Left.WasPressed || actions.Left.WasRepeated || Input.GetKeyDown(KeyCode.LeftArrow);
        var right = actions.Right.WasPressed || actions.Right.WasRepeated || Input.GetKeyDown(KeyCode.RightArrow);
        // The game's own reading of its menu buttons, which depends on the kind of controller
        var menu = Platform.Current.GetMenuAction(actions);

        return new MenuInput {
            Y = up ? -1 : down ? 1 : 0,
            X = left ? -1 : right ? 1 : 0,
            Submit = menu == Platform.MenuActions.Submit || Input.GetKeyDown(KeyCode.Return) ||
                     Input.GetKeyDown(KeyCode.KeypadEnter),
            Cancel = menu == Platform.MenuActions.Cancel || Input.GetKeyDown(KeyCode.Escape)
        };
    }

    /// <summary>Whether the game takes menu input, which the game's event system should do again after a menu.</summary>
    public static bool GameTakesInput => global::InputHandler.Instance == null ||
                                         global::InputHandler.Instance.acceptingInput;
}
