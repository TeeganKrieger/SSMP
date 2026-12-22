namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// Room objects a player interacts with to start a boss fight or to take what a boss gives, see
/// <see cref="BossStarterGuard"/>. They are plain scene FSMs that only run for the player who uses them. Names and
/// states are from FSM dumps of the rooms; add a line per boss that has such an object.
/// </summary>
internal static class BossStarterTable {
    /// <summary>A shrine or NPC whose interaction starts the fight.</summary>
    internal record Starter(
        string Scene,
        string Object,
        string DefeatFlag,
        // States after the interaction: the fight is on
        string[] IntroStates,
        // The state that rebuilds the room, repeated for everybody else
        string RoomState,
        // Events of the room that the room state sends
        string[] RoomEvents
    );

    /// <summary>
    /// An NPC that gives a boss reward; dead for a player who has it. <paramref name="State"/> tells its FSM apart
    /// from the other FSMs of the object. It can still appear or be used while <paramref name="Holder"/> is active.
    /// </summary>
    internal record RewardSource(string Scene, string Object, string State, string RewardFlag, string Holder);

    /// <summary>
    /// A room FSM that plays the intro of a fight for the player who started it (by playing the needolin, or by walking
    /// in for a rematch). Everybody else is moved into the same intro, or the room never reaches its fight state.
    /// </summary>
    internal record RoomIntro(
        string Scene,
        string Object,
        // A state that tells the FSM apart, also the one in which the fight is on
        string FightState,
        // States from the start of the intro to the fight
        string[] IntroStates,
        // Where a waiting player is, and the state they are moved to from there
        (string Waiting, string Intro)[] Joins
    );

    public static readonly RoomIntro[] RoomIntros = [
        new(
            "Coral_Judge_Arena", "Boss Scene", "Battle",
            ["Needolin Lock", "Intro Flare", "Judge Leap", "Lept", "End Needolin Scene", "Start Fall", "Start Refight"],
            [("Out of Range", "Intro Flare"), ("In Range", "Intro Flare"), ("Encountered", "Start Refight")]
        )
    ];

    public static readonly Starter[] Starters = [
        new(
            "Slab_10b", "Shrine First Weaver", "defeatedFirstWeaver",
            ["Break Out", "Shoot Down", "Intro Land", "Set Respawn", "Refight"], "Break Out", ["MEMORY ACTIVATE"]
        )
    ];

    public static readonly RewardSource[] RewardSources = [
        new("Slab_10b", "Shrine First Weaver NPC", "Idle RB", "hasSilkBomb", "Boss Scene")
    ];
}
