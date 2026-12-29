// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Rules for single arenas and their enemies that the room's objects do not tell.
/// </summary>
internal static class ArenaFixes {
    /// <summary>
    /// The door on the right of the Craw Lake arena. It is shut by an event and has no door script, so the battle knows
    /// no door at all, and the camera areas reach past it into the room before it. Its x is between where fighters
    /// stopped at it (45.7) and where those outside did (47.8).
    /// </summary>
    private const float CrowCourtDoorX = 46.7f;

    /// <summary>The right end of an arena's area, without what lies behind a door that the battle does not know.</summary>
    public static float RightEnd(string scene, float left, float right) =>
        scene == "Room_CrowCourt" && left < CrowCourtDoorX && right > CrowCourtDoorX ? CrowCourtDoorX : right;

    /// <summary>Further than this outside its arena no enemy goes in a fight.</summary>
    private const float RunawayReach = 30f;

    /// <summary>How much further out in a second counts as still going.</summary>
    private const float RunawayStep = 0.5f;

    /// <summary>How far a position is outside an area (0 inside it). Plain numbers, for the offline checks.</summary>
    public static float Outside(float xMin, float yMin, float xMax, float yMax, float px, float py) {
        var x = System.Math.Max(System.Math.Max(xMin - px, 0f), px - xMax);
        var y = System.Math.Max(System.Math.Max(yMin - py, 0f), py - yMax);
        return (float) System.Math.Sqrt(x * x + y * y);
    }

    /// <summary>Whether an enemy this far out, and this far a second ago, is on its way out of the room.</summary>
    public static bool RunsAway(float outside, float before) =>
        outside > RunawayReach && outside > before + RunawayStep;
}
