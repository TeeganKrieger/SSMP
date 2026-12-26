// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.World;

namespace SSMP.Game.Client.Hunt;

/// <summary>The arithmetic of a match on the side of the player. Nothing of the game in here.</summary>
internal static class HuntRules {
    /// <summary>The movement abilities that hunters get when a runner gains them: fields of the game's PlayerData.</summary>
    public static readonly IReadOnlyList<string> Abilities = [
        "hasDash", "hasBrolly", "hasWalljump", "hasDoubleJump", "hasSuperJump", "hasHarpoonDash", "hasChargeSlash",
        "hasNeedolin"
    ];

    /// <summary>The larger steps, each worth a mask shard. Told as "field:value", such as "nailUpgrades:2".</summary>
    public const string NeedleStep = "nailUpgrades";

    public const string MaskStep = "maxHealthBase";

    /// <summary>The masks of a new character of the game.</summary>
    public const int NewGameMasks = 5;

    private const int ShardsPerMask = 4;

    /// <summary>What a runner has, as it is told to the server.</summary>
    public static IEnumerable<string> Gained(Func<string, bool> has, int needleUpgrades, int masks) =>
        Abilities.Where(has)
                 .Concat(Enumerable.Range(1, System.Math.Max(0, needleUpgrades)).Select(i => $"{NeedleStep}:{i}"))
                 .Concat(Enumerable.Range(
                     NewGameMasks + 1, System.Math.Max(0, masks - NewGameMasks)
                 ).Select(i => $"{MaskStep}:{i}"));

    /// <summary>The maximum masks of a hunter with what the runners have gained.</summary>
    public static int HunterMasks(WorldRules rules, IEnumerable<string> gained) =>
        System.Math.Max(1, rules.HuntHunterMasks) + gained.Where(g => g.Contains(':')).Distinct().Count() / ShardsPerMask;

    /// <summary>Whether a hit of one player counts for another.</summary>
    public static bool CanHurt(HuntTeam from, HuntTeam to, bool friendlyFire) =>
        from != HuntTeam.None && to != HuntTeam.None && (from != to || from == HuntTeam.Hunter && friendlyFire);

    /// <summary>The most damage of one hit between players; -1 is no limit.</summary>
    public static int Damage(WorldRules rules, int amount) =>
        rules.HuntMostDamage > 0 ? System.Math.Min(amount, rules.HuntMostDamage) : amount;

    /// <summary>Whether a bench heals this team.</summary>
    public static bool BenchHeals(WorldRules rules, HuntTeam team) =>
        rules.HuntBenchesHeal == 0 || rules.HuntBenchesHeal == 1 && team == HuntTeam.Runner;

    /// <summary>Whether the runners of this match play by the rules of Steel Soul (cocoons, lost for good).</summary>
    public static bool SteelRunners(WorldRules rules) => rules.HuntLoseBy == 0;
}
