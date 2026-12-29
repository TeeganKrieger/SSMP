// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-18: Added teleport and enemy health scaling settings, percentages up to 1000
// 2026-12-20: Added return, enemy aggro, boss reward sharing and version enforcement settings
// 2026-12-21: Added boss death mode and boss join settings
// 2026-12-23 to 2026-12-24: Downed is the default boss death mode, saved under a new key to drop old defaults
// 2026-12-24: Added donation price multiplier; health scaling is on by default
// 2026-12-24: Equality now compares setting values instead of boxed references
// 2026-12-27: Added the setting for reviving downed players in boss fights
// 2026-12-27: Setting for shared traps and platforms
// 2026-12-27: A revived player gets up with 2 masks by default
// 2026-12-29: Setting for the catch-up of players
// 2026-12-29: Added the setting for going down outside boss fights
// 2026-12-29: Setting for who gets the catch-up
// 2026-12-29: Falloff of the extra health per player, no player cap by default

using Newtonsoft.Json;
using System;
using SSMP.Api.Server;
using SSMP.Ui.Menu;

// ReSharper disable UnusedAutoPropertyAccessor.Global
// ReSharper disable AutoPropertyCanBeMadeGetOnly.Global
// ReSharper disable StringLiteralTypo

namespace SSMP.Game.Settings;

/// <inheritdoc cref="IServerSettings" />
public class ServerSettings : IServerSettings, IEquatable<ServerSettings> {
    /// <inheritdoc />
    public event Action<string>? ChangeEvent;

    /// <inheritdoc />
    [SettingAlias("pvp")]
    [ModMenuSetting("PvP", "Player versus Player damage")]
    public bool IsPvpEnabled {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(IsPvpEnabled));
        }
    }

    /// <inheritdoc />
    [SettingAlias("globalmapicons")]
    [ModMenuSetting("Global Map Icons", "Always show map icons for all players")]
    public bool AlwaysShowMapIcons {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(AlwaysShowMapIcons));
        }
    }

    /// <inheritdoc />
    [SettingAlias("compassicon", "compassicons")]
    [ModMenuSetting("Compass Map Icons", "Only show map icons when Compass is equipped")]
    public bool OnlyBroadcastMapIconWithCompass {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(OnlyBroadcastMapIconWithCompass));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("names")]
    [ModMenuSetting("Show Names", "Show names of player above their characters")]
    public bool DisplayNames {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(DisplayNames));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("teams")]
    [ModMenuSetting("Teams", "Whether players can join teams")]
    public bool TeamsEnabled {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(TeamsEnabled));
        }
    }

    /// <inheritdoc />
    [SettingAlias("skins")]
    [ModMenuSetting("Skins", "Whether players can have skins")]
    public bool AllowSkins {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(AllowSkins));
        }
    } = true;

    // /// <inheritdoc />
    // [SettingAlias("parries")]
    // [ModMenuSetting("Parries", "Whether parrying certain player attacks is possible")]
    // public bool AllowParries { get; set; } = true;
    
    /// <inheritdoc />
    [SettingAlias("needledmg")]
    [ModMenuSetting("Needle Damage", "The number of masks of damage that a player's needle swing deals")]
    public byte NeedleDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NeedleDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("needlestrikedmg", "strikedmg", "artdmg")]
    [ModMenuSetting("Needle Strike Damage", "The number of masks of damage that Needle Strikes deal")]
    public byte NeedleStrikeDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NeedleStrikeDamage));
        }
    } = 2;

    /// <inheritdoc />
    [SettingAlias("voltfilamentdmg", "voltdmg", "filamentdmg", "voltmodifier", "voltmod")]
    [ModMenuSetting("Volt Filament Damage Modifier (Half)", "The number of extra half-masks of damage that silk skills with volt filament should deal")]
    public byte VoltFilamentDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(VoltFilamentDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("shamandmg", "shamanmodifier", "shamanmod")]
    [ModMenuSetting("Shaman Crest Damage Modifier (Half)", "The number of extra half-masks of damage that silk skills on shaman crest should deal")]
    public byte ShamanDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(ShamanDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("crossstitchdmg", "stitchdmg", "parrydmg")]
    [ModMenuSetting("Cross Stitch Damage", "The number of masks of damage that Cross Stitch deals")]
    public byte CrossStitchDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(CrossStitchDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("palenailsdmg", "palenaildmg", "paledmg")]
    [ModMenuSetting("Pale Nails Damage", "The number of masks of damage that Pale Nails deals")]
    public byte PaleNailsDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(PaleNailsDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("runeragedmg")]
    [ModMenuSetting("Rune Rage Damage", "The number of masks of damage that Rune Rage deals")]
    public byte RuneRageDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(RuneRageDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("sharpdartdmg", "dartdmg")]
    [ModMenuSetting("Sharpdart Damage", "The number of masks of damage that Sharpdart deals")]
    public byte SharpDartDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(SharpDartDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("silkspeardmg", "speardmg")]
    [ModMenuSetting("Silk Spear Damage", "The number of masks of damage that Silk Spear deals")]
    public byte SilkSpearDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(SilkSpearDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("threadstormdmg", "stormdmg")]
    [ModMenuSetting("Thread Storm Damage", "The number of masks of damage that Thread Storm deals")]
    public byte ThreadStormDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(ThreadStormDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("wardingbelldmg", "bindbelldmg", "belldmg")]
    [ModMenuSetting("Warding Bell Damage", "The number of masks of damage that the Warding Bell deals")]
    public byte WardingBellDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(WardingBellDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("clawmirrordmg", "mirrordmg", "mirror1dmg")]
    [ModMenuSetting("Claw Mirror Damage", "The number of masks of damage that the base Claw Mirror deals")]
    public byte ClawMirrorDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(ClawMirrorDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("clawmirrorupgradeddmg", "mirror2dmg")]
    [ModMenuSetting("Claw Mirror Upgraded Damage", "The number of masks of damage that the upgraded Claw Mirror deals")]
    public byte ClawMirrorUpgradedDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(ClawMirrorUpgradedDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("sawtoothcircletdmg", "circletdmg", "umbrelladmg")]
    [ModMenuSetting("Sawtooth Circlet Damage", "The number of masks of damage that Sawtooth Circlet deals")]
    public byte SawtoothCircletDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(SawtoothCircletDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("poisonbrewdmg", "brewdmg", "fleabrewdmg")]
    [ModMenuSetting("Poisoned Flea Brew Damage", "The number of masks of damage that a cloud from the poisoned Flea Brew deals")]
    public byte PoisonBrewDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(PoisonBrewDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("straightpindmg", "pindmg", "pindamage")]
    [ModMenuSetting("Straight Pin Damage", "The number of masks of damage that a Straight Pin deals")]
    public byte StraightPinDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(StraightPinDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("threefoldpindmg", "threepindmg", "threepindamage")]
    [ModMenuSetting("Threefold Pin Damage", "The number of masks of damage that a Threefold Pin deals")]
    public byte ThreefoldPinDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(ThreefoldPinDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("longpindmg")]
    [ModMenuSetting("Longpin Damage", "The number of masks of damage that a Longpin deals")]
    public byte LongpinDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(LongpinDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("tackdmg", "tacksdmg", "tackdamage")]
    [ModMenuSetting("Tacks Damage", "The number of masks of damage that Tacks deal")]
    public byte TacksDamage {
        get;
        init {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(TacksDamage));
        }
    } = 1;

    /// <inheritdoc />
    [SettingAlias("teleport", "tp")]
    [ModMenuSetting("Teleport", "Whether all players may teleport to other players with /tp")]
    public bool AllowTeleport {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(AllowTeleport));
        }
    }

    /// <inheritdoc />
    [SettingAlias("return", "allowreturn")]
    [ModMenuSetting("Return", "Whether players may use /return to go back to their last bench")]
    public bool AllowReturn {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(AllowReturn));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("sharedtraps", "traps")]
    [ModMenuSetting("Shared Traps", "A trap or crumbling platform one player sets off goes off for everyone in the room")]
    public bool SharedTraps {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(SharedTraps));
        }
    }

    /// <inheritdoc />
    [SettingAlias("enemyhpscaling", "hpscaling")]
    [ModMenuSetting("Enemy Health Scaling", "Scale enemy health by the number of players in the scene")]
    public bool EnemyHealthScaling {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(EnemyHealthScaling));
        }
    } = true;

    /// <summary>
    /// The maximum value for <see cref="EnemyHealthScalingPercent"/> and <see cref="BossHealthScalingPercent"/>.
    /// </summary>
    public const ushort MaxHealthScalingPercent = 1000;

    /// <inheritdoc />
    [SettingAlias("enemyhppercent", "enemyhpscale")]
    [ModMenuSetting("Enemy Health Per Player (%)", "Extra health percentage for normal enemies per additional player")]
    public ushort EnemyHealthScalingPercent {
        get;
        set {
            value = System.Math.Min(value, MaxHealthScalingPercent);
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(EnemyHealthScalingPercent));
        }
    } = 50;

    /// <inheritdoc />
    [SettingAlias("bosshppercent", "bosshpscale")]
    [ModMenuSetting("Boss Health Per Player (%)", "Extra health percentage for bosses per additional player")]
    public ushort BossHealthScalingPercent {
        get;
        set {
            value = System.Math.Min(value, MaxHealthScalingPercent);
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(BossHealthScalingPercent));
        }
    } = 75;

    /// <inheritdoc />
    [SettingAlias("hpfalloff", "hpscalingfalloff")]
    [ModMenuSetting("Health Falloff (%)", "How much less health each extra player adds than the one before (0 = always the same)")]
    public byte HealthScalingFalloffPercent {
        get;
        set {
            value = System.Math.Min(value, (byte) 100);
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(HealthScalingFalloffPercent));
        }
    } = 20;

    /// <summary>
    /// The health factor of an enemy or boss: 1 + percent * (1 + r + r^2 + ..) with one term per extra player and
    /// r = 1 - falloff.
    /// </summary>
    internal float HealthFactor(int players, bool isBoss) {
        if (EnemyHealthScalingMaxPlayers > 0) players = System.Math.Min(players, EnemyHealthScalingMaxPlayers);
        var extra = System.Math.Max(0, players - 1);
        var ratio = 1 - HealthScalingFalloffPercent / 100.0;
        var shares = HealthScalingFalloffPercent == 0 ? extra : (1 - System.Math.Pow(ratio, extra)) / (1 - ratio);
        var percent = isBoss ? BossHealthScalingPercent : EnemyHealthScalingPercent;
        return (float) (1 + percent / 100.0 * shares);
    }

    /// <summary>The cap that was the default until the falloff came.</summary>
    internal const byte OldDefaultHealthCap = 4;

    /// <summary>The cap in files from before the falloff: only one that somebody chose is taken over.</summary>
    [JsonProperty("EnemyHealthScalingMaxPlayers")]
    private byte OldHealthCap {
        set {
            if (value != OldDefaultHealthCap) EnemyHealthScalingMaxPlayers = value;
        }
    }

    /// <inheritdoc />
    [JsonProperty("HealthScalingCap")]
    [SettingAlias("hpscalingmaxplayers", "hpscalingcap")]
    [ModMenuSetting("Health Scaling Player Cap", "Maximum number of players counted for health scaling (0 = no cap)")]
    public byte EnemyHealthScalingMaxPlayers {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(EnemyHealthScalingMaxPlayers));
        }
    }

    /// <inheritdoc />
    [SettingAlias("hpscaledown")]
    [ModMenuSetting("Health Scale Down", "Scale enemy health down again when players leave the scene")]
    public bool EnemyHealthScaleDown {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(EnemyHealthScaleDown));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("aggro", "aggromode")]
    [ModMenuSetting("Enemy Aggro Mode", "Who enemies target: 0 = Hybrid, 1 = Closest, 2 = LastAttacker, 3 = Vanilla")]
    public byte EnemyAggroMode {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(EnemyAggroMode));
        }
    } = (byte) AggroMode.Hybrid;

    /// <inheritdoc />
    /// <remarks>
    /// Saved under its own name: files from before watching became the default hold the old default, which nobody chose.
    /// </remarks>
    [JsonProperty("BossDeath")]
    [SettingAlias("bossdeath", "deathmode")]
    [ModMenuSetting("Boss Death Mode", "Dying in a boss fight with others: 0 = Normal (bench), 1 = Downed until it is over, 2 = Respawn outside, 3 = Spectate")]
    public byte BossDeathMode {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(BossDeathMode));
        }
    } = (byte) Settings.BossDeathMode.Downed;

    /// <inheritdoc />
    [SettingAlias("bossjoin", "joinboss")]
    [ModMenuSetting("Boss Join", "Offer to join a running boss fight: 0 = Off, 1 = Ask, 2 = Auto")]
    public byte BossJoinMode {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(BossJoinMode));
        }
    } = (byte) Settings.BossJoinMode.Ask;

    /// <inheritdoc />
    [SettingAlias("aggrolasthit", "aggroseconds")]
    [ModMenuSetting("Aggro Last Hit Seconds", "Hybrid mode: seconds after a hit during which the enemy keeps targeting the last attacker")]
    public byte AggroLastHitSeconds {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(AggroLastHitSeconds));
        }
    } = 4;

    /// <inheritdoc />
    [SettingAlias("bossrewards", "sharerewards")]
    [ModMenuSetting("Share Boss Rewards", "Abilities and items that a boss defeat gives directly are given to all players")]
    public bool ShareBossRewards {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(ShareBossRewards));
        }
    } = true;

    /// <summary>What a player gets who is behind the others: 0 off, 1 abilities, 2 everything.</summary>
    [SettingAlias("catchup")]
    [ModMenuSetting("Catch-up", "What players get that most others already have: 0 off, 1 abilities, 2 everything")]
    public byte CatchUpMode {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(CatchUpMode));
        }
    } = 2;

    /// <summary>Who gets the catch-up: 0 every character that is picked, 1 only one that was never played.</summary>
    [SettingAlias("catchupwho", "catchupfor")]
    [ModMenuSetting("Catch-up For", "Who gets the catch-up: 0 all players when they join, 1 new characters only")]
    public byte CatchUpWho {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(CatchUpWho));
        }
    }

    /// <inheritdoc />
    [SettingAlias("revive", "bossrevive")]
    [ModMenuSetting("Revive in Boss Fights", "A Bind next to a downed player heals them instead and gets them up")]
    public bool ReviveInBossFights {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(ReviveInBossFights));
        }
    }

    /// <inheritdoc />
    [SettingAlias("revivemasks", "revivehealth")]
    [ModMenuSetting("Revive Masks", "Masks that a player who is revived in a boss fight gets up with")]
    public byte ReviveMasks {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(ReviveMasks));
        }
    } = 2;

    /// <inheritdoc />
    [SettingAlias("downeverywhere", "godown")]
    [ModMenuSetting("Go Down Everywhere", "A deadly hit outside boss fights puts a player down instead, to be revived or to give up")]
    public bool GoDownEverywhere {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(GoDownEverywhere));
        }
    }

    /// <inheritdoc />
    [SettingAlias("enforceversion", "versioncheck")]
    [ModMenuSetting("Enforce Version", "Refuse players that run a different SSMP version than the server")]
    public bool EnforceVersion {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(EnforceVersion));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("newsbosses")]
    [ModMenuSetting("Bosses Beaten", "Say who defeated a boss. What you receive from it is always said.")]
    public bool NotifyBosses {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NotifyBosses));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("newsgauntlets")]
    [ModMenuSetting("Gauntlets Won", "Say who won a gauntlet.")]
    public bool NotifyGauntlets {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NotifyGauntlets));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("newsfleas")]
    [ModMenuSetting("Fleas Rescued", "Say who rescued a flea, and how many are saved.")]
    public bool NotifyFleas {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NotifyFleas));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("newswishes")]
    [ModMenuSetting("Wishes Completed", "Say who completed a wish.")]
    public bool NotifyWishes {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NotifyWishes));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("newsstations")]
    [ModMenuSetting("Stations Opened", "Say who opened a station or another way.")]
    public bool NotifyStations {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NotifyStations));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("newsacts")]
    [ModMenuSetting("New Act", "Say that a new act has begun.")]
    public bool NotifyActs {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NotifyActs));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("newsabilities")]
    [ModMenuSetting("Abilities and Crests", "Say who got an ability or a crest.")]
    public bool NotifyAbilities {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NotifyAbilities));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("newsupgrades")]
    [ModMenuSetting("Upgrades", "Say who got more masks or silk, a Silk Heart or a better needle.")]
    public bool NotifyUpgrades {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NotifyUpgrades));
        }
    } = true;

    /// <inheritdoc />
    [SettingAlias("newstools")]
    [ModMenuSetting("Tools", "Say who got a new tool or silk skill.")]
    public bool NotifyTools {
        get;
        set {
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(NotifyTools));
        }
    } = true;

    /// <summary>
    /// What the donation quests cost the world, as a multiple of the game's price.
    /// </summary>
    [SettingAlias("donationprice", "donations")]
    public float DonationPriceMultiplier {
        get;
        set {
            value = float.IsNaN(value) ? 1f : System.Math.Max(0.1f, System.Math.Min(value, 10f));
            if (field == value) return;
            field = value;
            ChangeEvent?.Invoke(nameof(DonationPriceMultiplier));
        }
    } = 1f;

    /// <summary>
    /// Set all properties in this <see cref="ServerSettings"/> instance to the values from the given
    /// <see cref="ServerSettings"/> instance.
    /// </summary>
    /// <param name="serverSettings">The instance to copy from.</param>
    public void SetAllProperties(ServerSettings serverSettings) {
        // Use reflection to copy over all properties into this object
        foreach (var prop in GetType().GetProperties()) {
            if (!prop.CanRead || !prop.CanWrite) {
                continue;
            }

            prop.SetValue(this, prop.GetValue(serverSettings, null), null);
        }
    }

    /// <summary>
    /// Get a copy of this instance of the server settings.
    /// </summary>
    /// <returns>A new instance of the server settings with the same values as this instance.</returns>
    public ServerSettings GetCopy() {
        var serverSettings = new ServerSettings();
        serverSettings.SetAllProperties(this);

        return serverSettings;
    }

    /// <inheritdoc />
    public bool Equals(ServerSettings other) {
        if (ReferenceEquals(null, other)) {
            return false;
        }
    
        if (ReferenceEquals(this, other)) {
            return true;
        }
    
        foreach (var prop in GetType().GetProperties()) {
            if (!prop.CanRead) {
                continue;
            }
    
            if (!object.Equals(prop.GetValue(this), prop.GetValue(other))) {
                return false;
            }
        }
    
        return true;
    }
    
    /// <inheritdoc />
    public override bool Equals(object? obj) {
        if (ReferenceEquals(null, obj)) {
            return false;
        }
    
        if (ReferenceEquals(this, obj)) {
            return true;
        }
    
        if (obj.GetType() != GetType()) {
            return false;
        }
    
        return Equals((ServerSettings) obj);
    }
    
    /// <inheritdoc />
    public override int GetHashCode() {
        unchecked {
            var hashCode = 0;
            var first = true;
            foreach (var prop in GetType().GetProperties()) {
                if (!prop.CanRead) {
                    continue;
                }
                
                var propHashCode = prop.GetValue(this).GetHashCode();
    
                if (first) {
                    hashCode = propHashCode;
                    first = false;
                    continue;
                }
    
                hashCode = (hashCode * 397) ^ propHashCode;
            }
    
            return hashCode;
        }
    }
    
    /// <summary>
    /// Indicates whether one <see cref="ServerSettings"/> is equal to another <see cref="ServerSettings"/>.
    /// </summary>
    /// <param name="left">The first <see cref="ServerSettings"/> to compare.</param>
    /// <param name="right">The second <see cref="ServerSettings"/> to compare.</param>
    /// <returns>true if <paramref name="left"/> is equal to <paramref name="right"/>; false otherwise.</returns>
    public static bool operator ==(ServerSettings? left, ServerSettings? right) {
        return Equals(left, right);
    }
    
    /// <summary>
    /// Indicates whether one <see cref="ServerSettings"/> is not equal to another <see cref="ServerSettings"/>.
    /// </summary>
    /// <param name="left">The first <see cref="ServerSettings"/> to compare.</param>
    /// <param name="right">The second <see cref="ServerSettings"/> to compare.</param>
    /// <returns>true if <paramref name="left"/> is not equal to <paramref name="right"/>; false otherwise.</returns>
    public static bool operator !=(ServerSettings? left, ServerSettings? right) {
        return !Equals(left, right);
    }
}
