// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using UnityEngine;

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
        string[] RoomEvents,
        // Where the scene host's starter waits, and the state it is put into when another player started
        (string Waiting, string Join)[] Joins,
        // A state that waits for something the boss does, which only the scene host sees, and the event it then sends
        (string State, string Event) Landing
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

    /// <summary>
    /// A room whose boss is called out by a talk that every game has of its own, on an NPC that is no part of the boss.
    /// Once the fight runs, the room of everybody else goes past the talk, see <see cref="BossStarterGuard"/>.
    /// </summary>
    /// <param name="Object">The room object with the FSM that runs the intro.</param>
    /// <param name="Before">Its states before the NPC leaves, once it has looked up its objects.</param>
    /// <param name="Leave">The state in which the NPC leaves, which goes on to the fight.</param>
    /// <param name="Npc">The child that talks, with <paramref name="NpcFsm"/>.</param>
    /// <param name="Quiet">The states of the NPC in which it holds no player.</param>
    /// <param name="Prompt">The child that offers to challenge instead of listening.</param>
    /// <param name="Sounds">Children whose sound belongs to the wait.</param>
    /// <param name="StopEvent">The register event that ends the music of the wait.</param>
    internal record RoomTalk(
        string Scene,
        string Object,
        string[] Before,
        string Leave,
        string Npc,
        string NpcFsm,
        string[] Quiet,
        string Prompt,
        string[] Sounds,
        string StopEvent
    );

    /// <summary>
    /// A talk on a child of a synced boss that ends with the NPC telling its boss to fight, see
    /// <see cref="IntroTalkSync"/>. The talk runs for whoever set it off; only the boss of the scene host fights.
    /// </summary>
    /// <param name="Boss">The name of the boss object.</param>
    /// <param name="Npc">The child of the boss that talks, with its FSM.</param>
    /// <param name="Talking">The states in which the talk holds the player.</param>
    /// <param name="Waits">Talking states that only wait for an animation of the boss.</param>
    /// <param name="Started">The state in which the NPC sends <paramref name="Event"/> to its boss. It may switch
    /// itself off in that same state.</param>
    /// <param name="On">Objects next to the boss that are on once the fight runs.</param>
    /// <param name="Off">Objects next to the boss that block the way until the fight runs.</param>
    /// <param name="OffAfterRoar">Camera locks of the intro, which go once the boss has roared.</param>
    internal record TalkIntro(
        string Scene,
        string Boss,
        string Npc,
        string Fsm,
        string[] Talking,
        string[] Waits,
        string Started,
        string Event,
        string[] On,
        string[] Off,
        string[] OffAfterRoar,
        Arrival? Arrive = null,
        Duel? Duel = null,
        Repeatable? Repeat = null
    ) {
        /// <summary>The name of the fight's record on the server.</summary>
        public string Key => $"{Scene}/{Boss}/{Npc}";
    }

    /// <summary>
    /// A boss that only comes to talk once a room FSM next to it (on its parent) has seen a player walk up. That FSM
    /// runs for each player, but only the boss of the scene host can come.
    /// </summary>
    /// <param name="Fsm">The room FSM on the parent of the boss.</param>
    /// <param name="Arrived">Its states once a player has walked up.</param>
    /// <param name="Waiting">Its state while it waits for that.</param>
    /// <param name="Event">What the walk up sends it.</param>
    /// <param name="Met">Its state once it knows that the player has met the boss before.</param>
    internal record Arrival(string Fsm, string[] Arrived, string Waiting, string Event, Again? Met = null);

    /// <summary>
    /// The room FSM of a boss met before puts it where it is talked to as the room loads, once: it sets a bool of the
    /// boss's FSM and sends it an event.
    /// </summary>
    /// <param name="Unmet">The state of the boss that has heard neither.</param>
    internal record Again(string State, string Bool, string Event, string Unmet, float X);

    /// <summary>
    /// A fight that ends without a winner leaves its boss waiting for the talk again, and the game's own script keeps
    /// the talk NPC of each player where it stands: once the boss has waited a while, the record of the fight ends.
    /// </summary>
    /// <param name="Cancel">What the talk NPC hears if it still waits for the end of that fight.</param>
    /// <param name="Props">Children of the boss that show it while it rests, off once it fights.</param>
    internal record Repeatable(string Cancel, string[] Props);

    /// <summary>A fight that can be lost or walked away from, after which the boss can be asked again.</summary>
    /// <param name="LostState">The boss's state once it has beaten the player; the game leaves it there.</param>
    /// <param name="LostBool">What sent it there.</param>
    /// <param name="LeftState">The state in which it gives up and goes back to talking.</param>
    /// <param name="FightState">The state it fights on from when somebody else has not lost.</param>
    /// <param name="GoneStates">The states of a boss that no running fight can be in.</param>
    /// <param name="Range">The range that the fighting players are in.</param>
    /// <param name="Name">What the players call it.</param>
    /// <param name="Home">Where it stands to be talked to.</param>
    internal record Duel(
        string LostState, string LostBool, string LeftState, string FightState, string[] GoneStates, string Range,
        string Name, Home Home
    );

    /// <summary>Where the boss of a duel belongs once the duel is over.</summary>
    /// <param name="Spot">Where it stands to be talked to; <paramref name="MinX"/> and <paramref name="MaxX"/> are
    /// the ends of the floor it walks on there.</param>
    /// <param name="Cleanup">The first state of its way back, which ends everything of the fight.</param>
    /// <param name="Appear">The state that shows it and goes on to <paramref name="Resting"/>.</param>
    /// <param name="Resting">The state in which it can be talked to.</param>
    /// <param name="Underway">States on the way to or from there, which get longer.</param>
    /// <param name="Dead">How the names of the states of a beaten boss begin.</param>
    internal record Home(
        Vector2 Spot, float MinX, float MaxX, string Cleanup, string Appear, string Resting, string[] Underway,
        string[] Dead
    );

    /// <summary>The <see cref="TalkIntro.Key"/> of the duel with Pinstress.</summary>
    public const string PinstressDuelKey = "Peak_07/Pinstress Boss/NPC";

    public static readonly TalkIntro[] TalkIntros = [
        new(
            "Bay_Treasure_Island", "Bay Pirate Boss", "Final Intro NPC", "Control",
            [
                "Catch Hero", "Convo", "Hornet Replies", "Pirate Looks Back", "Boss Turn", "Encountered",
                "Encountered 2"
            ],
            ["Boss Turn", "Encountered", "Encountered 2"],
            "Battle Start", "BATTLE START",
            ["CamLocks"], ["Intro Blocker", "Refight Intro Blocker"], ["CamLock BossIntro", "CamLock RefightRoar"]
        ),
        new(
            "Library_09", "Garmond Fighter", "Citadel Library NPC", "Dialogue",
            [
                "Check", "Meet", "Offer", "Reoffer", "Ask", "Accept", "Refuse", "Refuse Hornet Defeated", "Purpose",
                "Respawned Convo", "Dialogue End"
            ],
            [],
            "Battle Start", "BATTLE START", [], [], [],
            new Arrival(
                "Control", ["Start Garmond", "Seen"], "Idle", "ENTER",
                new Again(
                    "Seen", "Citadel Remeet", "CITADEL REMEET", "Dormant", 75f
                )
            ),
            new Duel(
                "Hornet Defeated", "Hornet Defeated", "Citadel Unalart Idle", "Idle", ["Init", "Dormant"],
                "Spar Unalert Range", "Garmond",
                new Home(
                    new Vector2(75f, 16.74f), 54f, 94f, "Citadel Unalart Idle", "Citadel Remeet", "Cit NPC",
                    [
                        "Citadel Unalart Idle", "Citadel P", "Cit WalkTo", "Setup 1", "Setup 2", "Enemy Roar", "Music",
                        "Roar End 2", "Player Regain Control"
                    ],
                    ["Death", "Keep Bouncing?", "Bounce", "Set PD"]
                )
            )
        ),
        // Pinstress: accepted by a yes in her talk, which sends START BATTLE to the copy of the boss next to it
        new(
            "Peak_07", "Pinstress Boss", "NPC", "NPC Control",
            [
                "To Talk", "Wake To Talk", "Enable Talk", "Check Quest", "Battle Meet", "Remeet", "Offer", "Decline",
                "Accept"
            ],
            // Waits for her to get up, which a copy of her body never does: it plays the scene host's animations only
            ["Accept"],
            "Battle Start", "START BATTLE", [], [], [],
            Repeat: new Repeatable("BATTLE CANCELLED", ["Sit Sprite", "Sleep Sprite"])
        )
    ];

    public static readonly RoomIntro[] RoomIntros = [
        new(
            "Coral_Judge_Arena", "Boss Scene", "Battle",
            // Not "Needolin Lock" before it: the others join at "Intro Flare" and would be 3.5 s ahead
            ["Intro Flare", "Judge Leap", "Lept", "End Needolin Scene", "Start Fall", "Start Refight"],
            [("Out of Range", "Intro Flare"), ("In Range", "Intro Flare"), ("Encountered", "Start Refight")]
        ),
        // Phantom: the organ plays and the gates shut where somebody walks in
        new(
            "Organ_01", "Boss Scene", "Start Battle",
            ["Enter", "Organ Hit", "Organ Note", "BG Fog", "FG Antic", "FG Column", "Start Battle"],
            [("Init", "Enter")]
        )
    ];

    public static readonly RoomTalk[] RoomTalks = [
        // Widow
        new(
            "Belltown_Shrine", "Boss Scene",
            ["Unencountered", "Encountered", "Speak Pause", "Speak Ready", "Spinner Look"], "Spinner Tele Out",
            "Speak Region", "Dialogue", ["Init", "Idle", "End"], "Challenge Region",
            ["Audio Loop Strum", "Audio Loop Voice"], "TENSION STOP"
        )
    ];

    public static readonly Starter[] Starters = [
        new(
            "Slab_10b", "Shrine First Weaver", "defeatedFirstWeaver",
            ["Break Out", "Shoot Down", "Intro Land", "Set Respawn", "Refight"], "Break Out", ["MEMORY ACTIVATE"],
            [("Idle", "Break Out"), ("Encountered", "Refight")], ("Shoot Down", "LAND")
        )
    ];

    public static readonly RewardSource[] RewardSources = [
        new("Slab_10b", "Shrine First Weaver NPC", "Idle RB", "hasSilkBomb", "Boss Scene")
    ];
}
