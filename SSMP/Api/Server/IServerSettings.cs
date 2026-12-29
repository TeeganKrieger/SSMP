// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-18: Added settings for teleporting and for enemy and boss health scaling by player count
// 2026-12-20: Added settings for return, enemy aggro, shared boss rewards and version enforcement
// 2026-12-21 to 2026-12-24: Added settings for death in boss fights (downed by default) and joining them
// 2026-12-27: Added the setting for reviving downed players
// 2026-12-27: Setting for shared traps and platforms
// 2026-12-29: Added the setting for going down outside boss fights
// 2026-12-29: Added the falloff of the extra health per player

using System;

namespace SSMP.Api.Server;

/// <summary>
/// Settings related to gameplay that is shared between server and clients.
/// </summary>
public interface IServerSettings {
    /// <summary>
    /// Event triggered whenever any of the server settings are changed.
    /// </summary>
    event Action<string>? ChangeEvent;

    /// <summary>
    /// Whether player vs. player damage is enabled.
    /// </summary>
    bool IsPvpEnabled { get; }

    /// <summary>
    /// Whether to always show map icons.
    /// </summary>
    bool AlwaysShowMapIcons { get; }

    /// <summary>
    /// Whether to only broadcast the map icon of a player if they have wayward compass equipped.
    /// </summary>
    bool OnlyBroadcastMapIconWithCompass { get; }

    /// <summary>
    /// Whether to display player names above the player objects.
    /// </summary>
    bool DisplayNames { get; }

    /// <summary>
    /// Whether teams are enabled.
    /// </summary>
    bool TeamsEnabled { get; }

    /// <summary>
    /// Whether skins are allowed.
    /// </summary>
    bool AllowSkins { get; }

    /// <summary>
    /// The number of masks of damage that a player's needle swing deals.
    /// </summary>
    byte NeedleDamage { get; }

    /// <summary>
    /// The number of masks of damage that Needle Strikes deal.
    /// </summary>
    byte NeedleStrikeDamage { get; }

    /// <summary>
    /// The number of extra half-masks of damage that silk skills with volt filament should deal.
    /// </summary>
    byte VoltFilamentDamage { get; }

    /// <summary>
    /// The number of extra half-masks of damage that silk skills on shaman crest should deal.
    /// </summary>
    byte ShamanDamage { get; }

    /// <summary>
    /// The number of masks of damage that Cross Stitch deals.
    /// </summary>
    byte CrossStitchDamage { get; }

    /// <summary>
    /// The number of masks of damage that Pale Nails deals.
    /// </summary>
    byte PaleNailsDamage { get; }

    /// <summary>
    /// The number of masks of damage that Rune Rage deals.
    /// </summary>
    byte RuneRageDamage { get; }

    /// <summary>
    /// The number of masks of damage that Sharpdart deals.
    /// </summary>
    byte SharpDartDamage { get; }

    /// <summary>
    /// The number of masks of damage that Silk Spear deals.
    /// </summary>
    byte SilkSpearDamage { get; }

    /// <summary>
    /// The number of masks of damage that Thread Storm deals.
    /// </summary>
    byte ThreadStormDamage { get; }

    /// <summary>
    /// The number of masks of damage that the Warding Bell deals.
    /// </summary>
    byte WardingBellDamage { get; }

    /// <summary>
    /// The number of masks of damage that the base Claw Mirror deals.
    /// </summary>
    byte ClawMirrorDamage { get; }

    /// <summary>
    /// The number of masks of damage that the upgraded Claw Mirror deals.
    /// </summary>
    byte ClawMirrorUpgradedDamage { get; }

    /// <summary>
    /// The number of masks of damage that Sawtooth Circlet deals.
    /// </summary>
    byte SawtoothCircletDamage { get; }

    /// <summary>
    /// The number of masks of damage that a cloud from the poisoned Flea Brew deals.
    /// </summary>
    byte PoisonBrewDamage { get; }

    /// <summary>
    /// The number of masks of damage that a Straight Pin deals.
    /// </summary>
    byte StraightPinDamage { get; }

    /// <summary>
    /// The number of masks of damage that a Threefold Pin deals.
    /// </summary>
    byte ThreefoldPinDamage { get; }

    /// <summary>
    /// The number of masks of damage that a Longpin deals.
    /// </summary>
    byte LongpinDamage { get; }
    
    /// <summary>
    /// The number of masks of damage that Tacks deal.
    /// </summary>
    byte TacksDamage { get; }

    /// <summary>
    /// Whether all players may teleport to other players. Authorized players can always teleport.
    /// </summary>
    bool AllowTeleport { get; }

    /// <summary>
    /// Whether all players may use <c>/return</c> to go back to their last bench. The host can always use it.
    /// </summary>
    bool AllowReturn { get; }

    /// <summary>
    /// Whether a trap or crumbling platform that one player sets off goes off for everyone in the room.
    /// </summary>
    bool SharedTraps { get; }

    /// <summary>
    /// Whether enemy health is scaled by the number of players in the scene.
    /// </summary>
    bool EnemyHealthScaling { get; }

    /// <summary>
    /// The percentage of extra health that normal enemies get per additional player in the scene (0-1000).
    /// </summary>
    ushort EnemyHealthScalingPercent { get; }

    /// <summary>
    /// The percentage of extra health that bosses get per additional player in the scene (0-1000).
    /// </summary>
    ushort BossHealthScalingPercent { get; }

    /// <summary>
    /// How much less health each additional player adds than the one before, in percent (0-100). 0 adds the same for all.
    /// </summary>
    byte HealthScalingFalloffPercent { get; }

    /// <summary>
    /// The maximum number of players that is taken into account for enemy health scaling. 0 means no cap.
    /// </summary>
    byte EnemyHealthScalingMaxPlayers { get; }

    /// <summary>
    /// Whether enemy health is scaled down again (preserving the current/max ratio) when players leave the scene.
    /// </summary>
    bool EnemyHealthScaleDown { get; }

    /// <summary>
    /// How enemies choose which player to target (see <c>SSMP.Game.Settings.AggroMode</c>): 0 = Hybrid (default),
    /// 1 = Closest, 2 = LastAttacker, 3 = Vanilla.
    /// </summary>
    byte EnemyAggroMode { get; }

    /// <summary>
    /// What happens to a player who dies in a boss fight (see <c>SSMP.Game.Settings.BossDeathMode</c>): 0 = Normal
    /// 1 = Downed (default), 2 = RespawnOutside, 3 = Spectate.
    /// </summary>
    byte BossDeathMode { get; }

    /// <summary>
    /// Whether players in the scene of a running boss fight are offered to join it (see
    /// <c>SSMP.Game.Settings.BossJoinMode</c>): 0 = Off, 1 = Ask (default), 2 = Auto.
    /// </summary>
    byte BossJoinMode { get; }

    /// <summary>
    /// In Hybrid aggro mode, the number of seconds after a hit during which an enemy keeps targeting the last
    /// player that hit it.
    /// </summary>
    byte AggroLastHitSeconds { get; }

    /// <summary>
    /// Whether rewards that a boss defeat gives directly (abilities, tools, crests, bound by the defeat or bind
    /// sequence) are given to all players, also those that are not in the arena or join later. Default on.
    /// See docs/design/boss-rewards.md.
    /// </summary>
    bool ShareBossRewards { get; }

    /// <summary>Whether a Bind next to a downed player in a boss fight gets them up.</summary>
    bool ReviveInBossFights { get; }

    /// <summary>The masks that a player who is revived in a boss fight gets up with.</summary>
    byte ReviveMasks { get; }

    /// <summary>
    /// Whether a deadly hit outside boss fights and gauntlets puts a player down too, while another is up
    /// (docs/design/downed.md).
    /// </summary>
    bool GoDownEverywhere { get; }

    /// <summary>Notification "Bosses Beaten": say who defeated a boss. What you receive from it is always said.</summary>
    bool NotifyBosses { get; }

    /// <summary>Notification "Gauntlets Won": say who won a gauntlet.</summary>
    bool NotifyGauntlets { get; }

    /// <summary>Notification "Fleas Rescued": say who rescued a flea, and how many are saved.</summary>
    bool NotifyFleas { get; }

    /// <summary>Notification "Wishes Completed": say who completed a wish.</summary>
    bool NotifyWishes { get; }

    /// <summary>Notification "Stations Opened": say who opened a station or another way.</summary>
    bool NotifyStations { get; }

    /// <summary>Notification "New Act": say that a new act has begun.</summary>
    bool NotifyActs { get; }

    /// <summary>Notification "Abilities and Crests": say who got an ability or a crest.</summary>
    bool NotifyAbilities { get; }

    /// <summary>Notification "Upgrades": say who got more masks or silk, a Silk Heart or a better needle.</summary>
    bool NotifyUpgrades { get; }

    /// <summary>Notification "Tools": say who got a new tool or silk skill.</summary>
    bool NotifyTools { get; }

    /// <summary>
    /// Whether players that run a different SSMP version (assembly version plus git commit) than the server are
    /// refused when they join. Default on.
    /// </summary>
    bool EnforceVersion { get; }
}
