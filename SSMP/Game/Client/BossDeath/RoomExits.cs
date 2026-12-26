// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// Whether a place is in or right beside a way out of the room: who gets up there is carried into the next room without
/// asking for it.
/// </summary>
internal static class RoomExits {
    /// <summary>Units kept free beside a transition and above or below it.</summary>
    private const float Beside = 2f;

    private const float Above = 1f;

    /// <summary>Units kept free from the left and right end of the room, where the ways out are.</summary>
    private const float Edge = 3f;

    /// <param name="body">The area the hero would fill, as left, bottom, right, top.</param>
    /// <param name="exits">The triggers of the room's transitions, the same way.</param>
    /// <param name="roomWidth">The width of the room, 0 if unknown.</param>
    public static bool IsAt(
        (float Left, float Bottom, float Right, float Top) body,
        IEnumerable<(float Left, float Bottom, float Right, float Top)> exits,
        float roomWidth
    ) {
        if (roomWidth > 2f * Edge && (body.Left < Edge || body.Right > roomWidth - Edge)) return true;

        foreach (var exit in exits) {
            if (body.Left < exit.Right + Beside && body.Right > exit.Left - Beside &&
                body.Bottom < exit.Top + Above && body.Top > exit.Bottom - Above) return true;
        }

        return false;
    }
}
