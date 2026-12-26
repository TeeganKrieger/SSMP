// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.World;

/// <summary>
/// What a talk does besides the shared wish it starts or ends, where the whole world needs it: the wish reaches every
/// player, so the game does not offer the talk to the others anymore. The server sets the flag from the state of the
/// wish, live and for a world that is in that state already.
/// </summary>
internal static class StorySteps {
    /// <summary>A world flag that is due when the wish is done, or (if <c>Accepted</c>) already when it runs.</summary>
    internal sealed record Step(string Quest, bool Accepted, string Flag);

    public static readonly Step[] All = [
        // Ballow leaves the forge for the diving bell, and then starts the next wish
        new("Diving Bell Pt2 Ballow", false, "BallowMovedToDivingBell"),
        new("Diving Bell Pt3 Descend", true, "BallowMovedToDivingBell"),
        // The talk that ends The Forgotten Sea also opens the Bay for the courier's delivery there
        new("Courier Bay Access Pt2", false, "BelltownCouriersOpenedBay")
    ];

    /// <summary>The flags the state of the shared wishes asks for.</summary>
    public static IEnumerable<string> FlagsDue(IReadOnlyDictionary<string, WorldQuest> quests) =>
        All.Where(step => quests.TryGetValue(step.Quest, out var quest) &&
                          (quest.Completed || quest.EverCompleted || step.Accepted && quest.Accepted))
            .Select(step => step.Flag)
            .Distinct();
}
