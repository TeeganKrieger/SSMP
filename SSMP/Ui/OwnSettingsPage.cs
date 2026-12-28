// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Ui.World;

namespace SSMP.Ui;

/// <summary>
/// The page for what is the player's own: the name, how solid the others are shown in boss fights and the news in the
/// chat. It is in the multiplayer menu and, while playing, in the pause menu. The difficulty belongs to each character
/// and is chosen when one is made.
/// </summary>
internal class OwnSettingsPage(Func<IOwnSettingsSource> source, Action askName, Action redraw, Action back) {
    private const string NameKey = "name";
    private const string OpacityKey = "opacity";
    private const string NewsKey = "news";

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
                    Key = OpacityKey, Title = "Others in boss fights",
                    Right = $"{source().BossFightOpacity}%", Arrows = true
                },
                new PageRow {
                    Key = NewsKey, Title = "News in the chat", Right = source().NewsInChat ? "On" : "Off", Arrows = true
                }
            ],
            Help = row => row.Key switch {
                NameKey => "The others see this name.",
                NewsKey => "Tells in the chat what players have done.",
                _ => "How solid you see the others and their attacks during a boss fight."
            },
            Adjust = (row, direction) => {
                if (row.Key == OpacityKey) Step(direction, false);
                else if (row.Key == NewsKey) SetNews(direction > 0);
            },
            Choose = row => {
                if (row.Key == NameKey) askName();
                else if (row.Key == NewsKey) SetNews(!source().NewsInChat);
                else Step(1, true);
            },
            Back = back,
            Buttons = [new PageButton { Label = "Back" }]
        };
    }

    private void SetNews(bool on) {
        if (source().NewsInChat == on) return;

        source().NewsInChat = on;
        redraw();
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
