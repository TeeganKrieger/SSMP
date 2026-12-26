// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;

namespace SSMP.Game.World;

/// <summary>
/// Story items that NPCs hand out. They go the way of the boss rewards under a flag of their own: whoever has one
/// reports it, the world keeps it, everybody else gets it (now or at joining). They are the entries of
/// <c>boss-rewards.json</c> whose flag starts with <see cref="FlagPrefix"/>.
/// </summary>
internal static class StoryItems {
    public const string FlagPrefix = "story:";

    public static bool IsStory(string flag) => flag.StartsWith(FlagPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Whether these rewards are given whatever the server says about boss rewards: story items and the rewards of
    /// shared quests.
    /// </summary>
    public static bool AlwaysShared(string flag) =>
        IsStory(flag) || flag.StartsWith(QuestTable.RewardFlagPrefix, StringComparison.Ordinal);
}
