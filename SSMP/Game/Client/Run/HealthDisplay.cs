// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Client.Run;

/// <summary>The masks of the game's display.</summary>
internal static class HealthDisplay {
    /// <summary>
    /// Draw as many masks as there are now, also fewer than before. A mask above the maximum only goes after the word
    /// that the frame of the display has changed, which the game sends on a change of crest.
    /// </summary>
    public static void Refresh() {
        EventRegister.SendEvent(EventRegisterEvents.EquipsChangedEvent);
        EventRegister.SendEvent(EventRegisterEvents.HudFrameChanged);
    }
}
