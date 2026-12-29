// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// What a <see cref="BossDeathData"/> instance is about.
/// </summary>
internal enum BossDeathKind : byte {
    /// <summary>State of the boss fight of a scene (server to client).</summary>
    Fight = 0,
    /// <summary>The sender started or stopped spectating (client to server).</summary>
    Spectate = 1,
    /// <summary>The fight was reset: load the scene again (server to client).</summary>
    Reload = 2,
    /// <summary>The sender went down, or got up (client to server).</summary>
    Down = 3,
    /// <summary>Nobody is left in the fight: the receiver dies (server to client).</summary>
    Refused = 4,
    /// <summary>
    /// The boss of the sender's scene is past the point where the fight can be lost, its flag not written yet (scene
    /// host to server).
    /// </summary>
    Decided = 5,
    /// <summary>
    /// Whether an enemy of a running wave lives in the sender's scene, sent while somebody lies there (scene host to
    /// server).
    /// </summary>
    Wave = 6,
    /// <summary>
    /// A Bind next to a downed player is through: get <see cref="BossDeathData.Target"/> up (client to server). Or:
    /// somebody got the receiver up with <see cref="BossDeathData.Health"/> masks (server to client).
    /// </summary>
    Revive = 7,
    /// <summary>Whether the receiver's revive was taken, see <see cref="BossDeathData.Spectating"/>.</summary>
    ReviveAnswer = 8,
    /// <summary>
    /// Going down outside boss fights. Server to client: <see cref="BossDeathData.Target"/> lies there now
    /// (<see cref="BossDeathData.Spectating"/>) or no more, then <see cref="BossDeathData.Health"/> is 1 for up and 0
    /// for dead or gone; <see cref="BossDeathData.Down"/> says that the receiver is meant. Client to server: the sender
    /// died for good, with nobody left to help them.
    /// </summary>
    Everywhere = 9
}

/// <summary>
/// Phase of a boss fight as the death modes see it.
/// </summary>
internal enum BossFightPhase : byte {
    /// <summary>No fight (also: the death modes were turned off).</summary>
    None = 0,
    Running = 1,
    Won = 2,
    Wiped = 3,
    Ended = 4
}

/// <summary>
/// Packet data of the boss fight death modes, in both directions.
/// </summary>
internal class BossDeathData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    public BossDeathKind Kind { get; set; }
    public string Scene { get; set; } = "";
    public BossFightPhase Phase { get; set; }

    /// <summary>Kind Spectate and Down: whether the sender spectates or lies down now. Kind Wave: an enemy lives.</summary>
    public bool Spectating { get; set; }

    /// <summary>Whether the receiver has been inside this fight.</summary>
    public bool Participant { get; set; }

    /// <summary>Whether the receiver may not get back into this fight.</summary>
    public bool LockedOut { get; set; }

    /// <summary>The living members of the fight other than the receiver.</summary>
    public List<ushort> Alive { get; set; } = [];

    /// <summary>The players who are spectating.</summary>
    public List<ushort> Spectators { get; set; } = [];

    /// <summary>Kind Fight: the boss counts as beaten, also while the fight still runs.</summary>
    public bool Beaten { get; set; }

    /// <summary>Kind Fight: whether the receiver is counted as downed.</summary>
    public bool Down { get; set; }

    /// <summary>The other players who are down.</summary>
    public List<ushort> Downed { get; set; } = [];

    public uint Sequence { get; set; }

    /// <summary>Kind Revive and ReviveAnswer: who is to get up. Kind Everywhere: who lies.</summary>
    public ushort Target { get; set; }

    /// <summary>Kind Revive and ReviveAnswer: the masks of the Bind.</summary>
    public byte Health { get; set; }

    private bool HasTarget => Kind is BossDeathKind.Revive or BossDeathKind.ReviveAnswer or BossDeathKind.Everywhere;

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write((byte) Kind);
        packet.Write(Scene);
        packet.Write((byte) Phase);
        packet.Write(Spectating);
        packet.Write(Participant);
        packet.Write(LockedOut);
        WriteIds(packet, Alive);
        WriteIds(packet, Spectators);
        packet.Write(Beaten);
        packet.Write(Down);
        WriteIds(packet, Downed);
        packet.Write(Sequence);
        if (!HasTarget) return;

        packet.Write(Target);
        packet.Write(Health);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Kind = (BossDeathKind) packet.ReadByte();
        Scene = packet.ReadString();
        Phase = (BossFightPhase) packet.ReadByte();
        Spectating = packet.ReadBool();
        Participant = packet.ReadBool();
        LockedOut = packet.ReadBool();
        Alive = ReadIds(packet);
        Spectators = ReadIds(packet);
        Beaten = packet.ReadBool();
        Down = packet.ReadBool();
        Downed = ReadIds(packet);
        Sequence = packet.ReadUInt();
        if (!HasTarget) return;

        Target = packet.ReadUShort();
        Health = packet.ReadByte();
    }

    private static void WriteIds(IPacket packet, List<ushort> ids) {
        var count = (byte) System.Math.Min(ids.Count, byte.MaxValue);
        packet.Write(count);
        for (var i = 0; i < count; i++) {
            packet.Write(ids[i]);
        }
    }

    private static List<ushort> ReadIds(IPacket packet) {
        var count = packet.ReadByte();
        var ids = new List<ushort>(count);
        for (var i = 0; i < count; i++) {
            ids.Add(packet.ReadUShort());
        }

        return ids;
    }
}
