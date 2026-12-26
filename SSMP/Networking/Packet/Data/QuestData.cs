// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// The flags of a quest as sent in <see cref="QuestChangeData"/> and <see cref="QuestStateData"/>.
/// </summary>
internal static class QuestFlags {
    public const byte Seen = 1;
    public const byte Accepted = 2;
    public const byte Completed = 4;
    public const byte EverCompleted = 8;

    /// <summary>Only from the server: a mixed quest that somebody turned in.</summary>
    public const byte WorldDone = 16;
}

/// <summary>
/// To the server: what the own game knows about a shared (or mixed) quest, and what was added to it.
/// </summary>
internal class QuestChangeData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>The name of the quest asset.</summary>
    public string Name { get; set; } = "";

    /// <summary>Bits of <see cref="QuestFlags"/>.</summary>
    public byte Flags { get; set; }

    /// <summary>
    /// What was added to the counter since the last message (never the total). For a donation quest the currency
    /// that was taken from the player.
    /// </summary>
    public int CountAdded { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Name);
        packet.Write(Flags);
        packet.Write(CountAdded);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Name = packet.ReadString();
        Flags = packet.ReadByte();
        CountAdded = packet.ReadInt();
    }
}

/// <summary>
/// From the server: the state of one quest in the world.
/// </summary>
internal class QuestStateData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <inheritdoc cref="QuestChangeData.Name" />
    public string Name { get; set; } = "";

    /// <inheritdoc cref="QuestChangeData.Flags" />
    public byte Flags { get; set; }

    /// <summary>The counter of the quest; for a donation quest what is in the pool.</summary>
    public int Count { get; set; }

    /// <summary>The name of the player that completed it or turned it in, empty if nobody did.</summary>
    public string By { get; set; } = "";

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Name);
        packet.Write(Flags);
        packet.Write(Count);
        packet.Write(By);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Name = packet.ReadString();
        Flags = packet.ReadByte();
        Count = packet.ReadInt();
        By = packet.ReadString();
    }
}

/// <summary>
/// From the server: a donation (or part of it) that the pool did not take, to be added to the player's currency.
/// Sent again at every joining until <see cref="QuestRefundAckData"/> answers it, so one id is credited only once.
/// </summary>
internal class QuestRefundData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>Identifies this refund.</summary>
    public string Id { get; set; } = "";

    /// <summary>The name of the quest asset.</summary>
    public string Name { get; set; } = "";

    /// <summary>"Money" or "Shard".</summary>
    public string Currency { get; set; } = "";

    public int Amount { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Id);
        packet.Write(Name);
        packet.Write(Currency);
        packet.Write(Amount);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Id = packet.ReadString();
        Name = packet.ReadString();
        Currency = packet.ReadString();
        Amount = packet.ReadInt();
    }
}

/// <summary>
/// To the server: the refund is in a save of the character.
/// </summary>
internal class QuestRefundAckData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <inheritdoc cref="QuestRefundData.Id" />
    public string Id { get; set; } = "";

    /// <inheritdoc />
    public void WriteData(IPacket packet) => packet.Write(Id);

    /// <inheritdoc />
    public void ReadData(IPacket packet) => Id = packet.ReadString();
}
