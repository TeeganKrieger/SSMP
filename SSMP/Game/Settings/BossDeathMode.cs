namespace SSMP.Game.Settings;

/// <summary>
/// What happens to a player who dies in a boss fight while others are still in it. See
/// <see cref="ServerSettings.BossDeathMode"/>.
/// </summary>
public enum BossDeathMode : byte {
    /// <summary>Respawn at the bench as in the unmodded game.</summary>
    Normal = 0,
    /// <summary>Watch the living players until the fight is over, then respawn.</summary>
    Spectate = 1,
    /// <summary>Respawn at once, but stay out of the fight until it is over.</summary>
    RespawnOutside = 2
}
