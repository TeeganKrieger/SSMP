// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for a boss reward that the scene host received directly from a boss defeat sequence (an ability, tool,
/// crest, ...). Sent by the scene host to the server, and from the server to every other player (also as catch-up for
/// players that join later). See docs/design/boss-rewards.md.
/// </summary>
internal class BossRewardData : IPacketData {
    /// <summary>
    /// Reason value for a reward that was just granted in the session.
    /// </summary>
    public const byte ReasonLive = 0;

    /// <summary>
    /// Reason value for a stored reward that is sent to a player that joined later.
    /// </summary>
    public const byte ReasonCatchup = 1;

    /// <summary>
    /// Reason value for the notice that a boss is defeated (no rewards; to every player).
    /// </summary>
    public const byte ReasonDefeat = 2;

    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The defeat flag (PlayerData field name) of the boss that awarded the rewards.
    /// </summary>
    public string Flag { get; set; } = "";

    /// <summary>
    /// The reward IDs ("kind:name", for example "pd:hasNeedolin").
    /// </summary>
    public List<string> Rewards { get; set; } = [];

    /// <summary>
    /// <see cref="ReasonLive"/> or <see cref="ReasonCatchup"/>. Set by the server for client-bound data.
    /// </summary>
    public byte Reason { get; set; }

    /// <summary>
    /// The name of the player that received the reward first (set by the server).
    /// </summary>
    public string Player { get; set; } = "";

    /// <summary>
    /// Whether the receiving player was in the room of the boss (set by the server for client-bound data).
    /// </summary>
    public bool Present { get; set; }

    /// <summary>
    /// Defeat notice: the name of the game's journal record of the boss, empty where the server does not know one.
    /// </summary>
    public string Record { get; set; } = "";

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Flag);
        packet.Write(Reason);
        packet.Write(Player);
        packet.Write(Present);
        packet.Write(Record);
        var count = System.Math.Min(Rewards.Count, byte.MaxValue);
        packet.Write((byte) count);
        for (var i = 0; i < count; i++) {
            packet.Write(Rewards[i]);
        }
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Flag = packet.ReadString();
        Reason = packet.ReadByte();
        Player = packet.ReadString();
        Present = packet.ReadBool();
        Record = packet.ReadString();
        var count = packet.ReadByte();
        Rewards = new List<string>(count);
        for (var i = 0; i < count; i++) {
            Rewards.Add(packet.ReadString());
        }
    }
}
