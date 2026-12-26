// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Ui.World;

namespace SSMP.Ui;

/// <summary>
/// The page of the multiplayer menu for what is the player's own: the name. The difficulty belongs to each character and
/// is chosen when one is made.
/// </summary>
internal class OwnSettingsPage(Func<IMultiplayerSource> source, Action askName, Action back) {
    private const string NameKey = "name";

    public Page Build() {
        var name = source().Name;
        return new Page {
            Title = "Multiplayer Settings",
            Short = true,
            OneClick = true,
            Rows = [new PageRow { Key = NameKey, Title = "Your name", Right = name.Length > 0 ? name : "Not set" }],
            Help = _ => "The others see this name.",
            Choose = _ => askName(),
            Back = back,
            Buttons = [new PageButton { Label = "Back" }]
        };
    }
}
