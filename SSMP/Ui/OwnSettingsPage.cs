// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Ui.World;

namespace SSMP.Ui;

/// <summary>
/// The page of the multiplayer menu for what is the player's own: the name, and how solid the others are shown in boss
/// fights. The difficulty belongs to each character and is chosen when one is made.
/// </summary>
internal class OwnSettingsPage(Func<IMultiplayerSource> source, Action askName, Action redraw, Action back) {
    private const string NameKey = "name";
    private const string OpacityKey = "opacity";

    private static readonly int[] Opacities = [20, 40, 60, 80, 100];

    public Page Build() {
        var name = source().Name;
        return new Page {
            Title = "Multiplayer Settings",
            Short = true,
            OneClick = true,
            Rows = [
                new PageRow { Key = NameKey, Title = "Your name", Right = name.Length > 0 ? name : "Not set" },
                new PageRow {
                    Key = OpacityKey, Title = "Other players in boss fights",
                    Right = $"{source().BossFightOpacity}%", Arrows = true
                }
            ],
            Help = row => row.Key == NameKey
                ? "The others see this name."
                : "How solid you see the others and their attacks during a boss fight.",
            Adjust = (row, direction) => {
                if (row.Key == OpacityKey) Step(direction, false);
            },
            Choose = row => {
                if (row.Key == NameKey) askName();
                else Step(1, true);
            },
            Back = back,
            Buttons = [new PageButton { Label = "Back" }]
        };
    }

    /// <summary>The next value: a click goes round, the arrows stop at the ends.</summary>
    private void Step(int direction, bool wrap) {
        var index = Array.IndexOf(Opacities, source().BossFightOpacity);
        // A value typed into the settings file
        if (index < 0) index = Opacities.Length - 1;

        var next = wrap
            ? (index + direction + Opacities.Length) % Opacities.Length
            : System.Math.Clamp(index + direction, 0, Opacities.Length - 1);
        if (next == index) return;

        source().BossFightOpacity = Opacities[next];
        redraw();
    }
}
