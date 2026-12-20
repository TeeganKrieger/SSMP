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

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Flag);
        packet.Write(Reason);
        packet.Write(Player);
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
        var count = packet.ReadByte();
        Rewards = new List<string>(count);
        for (var i = 0; i < count; i++) {
            Rewards.Add(packet.ReadString());
        }
    }
}
