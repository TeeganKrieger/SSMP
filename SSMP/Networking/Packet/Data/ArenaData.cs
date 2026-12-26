// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// What an <see cref="ArenaData"/> instance is about.
/// </summary>
internal enum ArenaDataKind : byte {
    /// <summary>State of a BattleScene (scene host to server to the others of the scene).</summary>
    Battle = 0,
    /// <summary>State of an arena gate that no BattleScene owns (same direction).</summary>
    Gate = 1,
    /// <summary>A player walked into a battle trigger (client to server to scene host).</summary>
    StartRequest = 2,
    /// <summary>Whether the sending player is inside a running fight (client to server).</summary>
    Membership = 3,
    /// <summary>The server forgot the arenas of the scene (server to client).</summary>
    Reset = 4,
    /// <summary>A batch of scene objects was broken, e.g. by a boss (scene host to server to the others).</summary>
    Broken = 5,
    /// <summary>A gate of a room whose boss died, as the scene host has it (same direction as Gate).</summary>
    DeadBossGate = 6,
    /// <summary>A room object started a boss fight (same direction).</summary>
    FightStarted = 7,
    /// <summary>
    /// The parry that ends a boss, <see cref="ArenaParryState"/> (scene host to the others, and back). Not stored.
    /// </summary>
    FinalParry = 8,
    /// <summary>
    /// Manhunt, client to server: whether the sending player is inside the boss area of the scene (state 1 or 0), or
    /// that their game cannot tell where that is (2).
    /// </summary>
    HuntPresence = 9
}

/// <summary>
/// The state of a <see cref="ArenaDataKind.FinalParry"/>.
/// </summary>
internal enum ArenaParryState : byte {
    Over = 0,
    Asked = 1,
    Parried = 2
}

/// <summary>
/// The phase of a BattleScene. The order matters: a fight only moves forward.
/// </summary>
internal enum ArenaPhase : byte {
    Idle = 0,
    /// <summary>Started, the doors lock, the first wave is not out yet.</summary>
    Locked = 1,
    Started = 2,
    Completed = 3
}

/// <summary>
/// The state of a gate, as last commanded by its battle gate events.
/// </summary>
internal enum ArenaGateState : byte {
    Open = 0,
    Closed = 1
}

/// <summary>
/// Where a player is relative to a running fight.
/// </summary>
internal enum ArenaMemberState : byte {
    /// <summary>No fight runs.</summary>
    None = 0,
    Outside = 1,
    Inside = 2,
    Dead = 3
}

/// <summary>
/// Packet data for the arena synchronisation, in both directions.
/// </summary>
internal class ArenaData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    public ArenaDataKind Kind { get; set; }

    /// <summary>
    /// The scene of the arena (the server sets it to the scene of the sender).
    /// </summary>
    public string Scene { get; set; } = "";

    /// <summary>
    /// The hierarchy path of the BattleScene or gate.
    /// </summary>
    public string Key { get; set; } = "";

    /// <summary>
    /// <see cref="ArenaPhase"/>, <see cref="ArenaGateState"/> or <see cref="ArenaMemberState"/>, by kind.
    /// </summary>
    public byte State { get; set; }

    /// <summary>
    /// The current wave of a battle.
    /// </summary>
    public byte Wave { get; set; }

    /// <summary>
    /// Set by the server: a later state has a higher number, so resent packets cannot go back in time.
    /// </summary>
    public uint Sequence { get; set; }

    /// <summary>
    /// A copy, for queueing in the packets of several players.
    /// </summary>
    public ArenaData Clone() => (ArenaData) MemberwiseClone();

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write((byte) Kind);
        packet.Write(Scene);
        packet.Write(Key);
        packet.Write(State);
        packet.Write(Wave);
        packet.Write(Sequence);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Kind = (ArenaDataKind) packet.ReadByte();
        Scene = packet.ReadString();
        Key = packet.ReadString();
        State = packet.ReadByte();
        Wave = packet.ReadByte();
        Sequence = packet.ReadUInt();
    }
}
