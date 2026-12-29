// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Ui.World;
using SSMP.Util;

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
            Title = Texts.Get("own_settings.title"),
            Short = true,
            OneClick = true,
            Rows = [
                new PageRow { Key = NameKey, Title = Texts.Get("own_settings.name_row"), Right = name.Length > 0 ? name : Texts.Get("own_settings.name_not_set") },
                new PageRow {
                    Key = OpacityKey, Title = Texts.Get("own_settings.opacity_row"),
                    Right = $"{source().BossFightOpacity}%", Arrows = true
                },
                new PageRow {
                    Key = NewsKey, Title = Texts.Get("own_settings.news_row"), Right = source().NewsInChat ? Texts.Get("buttons.on") : Texts.Get("buttons.off"), Arrows = true
                }
            ],
            Help = row => row.Key switch {
                NameKey => Texts.Get("own_settings.name_help"),
                NewsKey => Texts.Get("own_settings.news_help"),
                _ => Texts.Get("own_settings.opacity_help")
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
            Buttons = [new PageButton { Label = Texts.Get("buttons.back") }]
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
