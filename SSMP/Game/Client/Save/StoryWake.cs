using SSMP.Util;

namespace SSMP.Game.Client.Save;

/// <summary>
/// Waking up at the start of Act 3 is something every player does in their own save, although its flag
/// (<c>act3_wokeUp</c>) is world state. A joining player whose save still waits for it keeps the flag until the game
/// wakes them; anybody else must never be pushed into it by the host's value. Without this the cutscene of
/// Song_Tower_Destroyed skips itself and leaves a black screen without HUD.
/// </summary>
internal static class StoryWake {
    public const string WokeUp = "act3_wokeUp";
    public const string ActFlag = "blackThreadWorld";

    internal const string IntroScene = "Song_Tower_Destroyed";
    private const string IntroMarker = "Death Respawn Marker Init";

    /// <summary>The respawn marker of that room that the wake-up sets when it is over.</summary>
    public const string AwakeMarker = "Death Respawn Marker";

    /// <summary>
    /// Whether a player whose session goes into Act 3 without them gets the opening after their next bench rest
    /// (decided by the owner of the mod on 2026-12-23). Off: they are only told, and are marked awake like a player who
    /// joins an Act 3 world.
    /// </summary>
    public static readonly bool OpeningAtBench = true;

    /// <summary>The opening is still to come for this player: others' wake-ups are not theirs.</summary>
    public static bool KeepOwnWakeUp { get; set; }

    /// <summary>Whether the joined save still has to wake up.</summary>
    public static bool Pending { get; private set; }

    /// <summary>A joining player's own save was loaded; call before the host's world is applied.</summary>
    public static void Begin(PlayerData? playerData, bool newGame) {
        KeepOwnWakeUp = false;
        Pending = !newGame && playerData is { blackThreadWorld: true, act3_wokeUp: false };
        TestEventLog.Log("story_wake_join", ("pending", Pending));
    }

    /// <summary>
    /// The value of <c>act3_wokeUp</c> for this player, given the world's. Null to keep the own value.
    /// </summary>
    public static bool? Filter(bool world, bool worldAct3) {
        if (Pending) return null;

        // The host has not woken up yet: that is not a wake-up this player has to do
        return world || worldAct3;
    }

    /// <summary>
    /// Whether the respawn point is the wake-up room of Act 3 although this player will not wake up there (the game
    /// only fades in from that marker during the cutscene).
    /// </summary>
    public static bool IsDeadIntroRespawn(string? scene, string? marker, bool worldAct3) =>
        scene == IntroScene && marker == IntroMarker && !(Pending && worldAct3);
}
