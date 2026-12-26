// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Math;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// What a <see cref="BossJoinData"/> instance is about.
/// </summary>
internal enum BossJoinKind : byte {
    /// <summary>Whether a boss fight runs in a scene (server to client).</summary>
    State = 0,
    /// <summary>What the sender sees of the boss of its scene and where it stood last (client to server).</summary>
    Report = 1,
    /// <summary>The sender hit a boss or was hit by one (client to server).</summary>
    Hit = 2,
    /// <summary>The sender wants to join (client to server).</summary>
    Request = 3,
    /// <summary>Where to, or why not (server to client).</summary>
    Answer = 4,
    /// <summary>The fight of the room ended without a winner (scene host to server).</summary>
    Over = 5,
    /// <summary>
    /// Which boss the scene host has, by the game's journal entry, and whether it was just beaten (only bosses without a
    /// defeat flag report that).
    /// </summary>
    Boss = 6,
    /// <summary>The scene host's boss showed its title: it is awake and fighting before any hit.</summary>
    Awake = 7,
    /// <summary>
    /// The sender is still at the fight without a hit on the boss: enemies around it hit or are hit, or one that came
    /// with the fight lives. Keeps a fight without doors alive and starts none (client to server).
    /// </summary>
    Busy = 8,
    /// <summary>
    /// The scene host's boss is acting with a living player near it, hit or not. Keeps a fight without doors alive and
    /// starts none.
    /// </summary>
    Acting = 9
}

/// <summary>
/// Packet data of joining a running boss fight, in both directions.
/// </summary>
internal class BossJoinData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    public BossJoinKind Kind { get; set; }
    public string Scene { get; set; } = "";

    /// <summary>State: a fight runs.</summary>
    public bool Running { get; set; }

    /// <summary>State: a fight without doors, where being near the boss counts as being in it.</summary>
    public bool Open { get; set; }

    /// <summary>State: the receiver died in this fight.</summary>
    public bool Died { get; set; }

    /// <summary>State: nobody but the receiver is alive in the fight, so there is nobody to join.</summary>
    public bool Alone { get; set; }

    /// <summary>Report: the running arena has no known bounds, so the whole room counts as inside.</summary>
    public bool BoundsUnknown { get; set; }

    /// <summary>Report: a boss is in the sender's camera view.</summary>
    public bool Near { get; set; }

    /// <summary>Report: the bosses that the sender saw alive are all dead.</summary>
    public bool BossDead { get; set; }

    /// <summary>Hit: the scene has an arena with doors that may still close.</summary>
    public bool HasDoors { get; set; }

    /// <summary>Hit: the boss's blow that killed the sender.</summary>
    public bool Fatal { get; set; }

    /// <summary>
    /// Report: the arena of the scene is shut by walls that are not gates, so membership goes by
    /// <see cref="Inside"/>. Hit: no hit, the scene host saw those walls stand.
    /// </summary>
    public bool Walled { get; set; }

    /// <summary>Report: the sender is between those walls.</summary>
    public bool Inside { get; set; }

    /// <summary>
    /// Report: a fight's doors are shut on the sender in their game, and <see cref="ShutMin"/> to
    /// <see cref="ShutMax"/> is what lies behind them.
    /// </summary>
    public bool ShutIn { get; set; }

    public Vector2 ShutMin { get; set; } = Vector2.Zero;
    public Vector2 ShutMax { get; set; } = Vector2.Zero;

    /// <summary>Answer: the request was granted.</summary>
    public bool Granted { get; set; }

    /// <summary>Report: where the sender stood on the ground in the fight. Answer: where to go.</summary>
    public bool HasPosition { get; set; }

    public Vector2 Position { get; set; } = Vector2.Zero;

    /// <summary>Answer: the name of the player joined, or why not.</summary>
    public string Text { get; set; } = "";

    public uint Sequence { get; set; }

    /// <summary>Boss: the entity type of the boss.</summary>
    public string Boss { get; set; } = "";

    /// <summary>Boss: the name of the game's journal record of it, empty where there is none.</summary>
    public string Record { get; set; } = "";

    /// <summary>Boss: it was just beaten.</summary>
    public bool Won { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write((byte) Kind);
        packet.Write(Scene);
        packet.Write(Boss);
        packet.Write(Record);
        packet.Write(Won);
        packet.Write(Running);
        packet.Write(Open);
        packet.Write(Died);
        packet.Write(Alone);
        packet.Write(BoundsUnknown);
        packet.Write(Near);
        packet.Write(BossDead);
        packet.Write(HasDoors);
        packet.Write(Fatal);
        packet.Write(Walled);
        packet.Write(Inside);
        packet.Write(ShutIn);
        if (ShutIn) {
            packet.Write(ShutMin);
            packet.Write(ShutMax);
        }

        packet.Write(Granted);
        packet.Write(HasPosition);
        if (HasPosition) {
            packet.Write(Position);
        }

        packet.Write(Text);
        packet.Write(Sequence);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Kind = (BossJoinKind) packet.ReadByte();
        Scene = packet.ReadString();
        Boss = packet.ReadString();
        Record = packet.ReadString();
        Won = packet.ReadBool();
        Running = packet.ReadBool();
        Open = packet.ReadBool();
        Died = packet.ReadBool();
        Alone = packet.ReadBool();
        BoundsUnknown = packet.ReadBool();
        Near = packet.ReadBool();
        BossDead = packet.ReadBool();
        HasDoors = packet.ReadBool();
        Fatal = packet.ReadBool();
        Walled = packet.ReadBool();
        Inside = packet.ReadBool();
        ShutIn = packet.ReadBool();
        if (ShutIn) {
            ShutMin = packet.ReadVector2();
            ShutMax = packet.ReadVector2();
        }

        Granted = packet.ReadBool();
        HasPosition = packet.ReadBool();
        if (HasPosition) {
            Position = packet.ReadVector2();
        }

        Text = packet.ReadString();
        Sequence = packet.ReadUInt();
    }
}
