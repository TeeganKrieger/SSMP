// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Server-bound packet data with gameplay status flags of the sending player that the server cannot derive itself.
/// </summary>
internal class PlayerStatusUpdate : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    /// <summary>
    /// Whether the player is in a scene with a living boss (an active boss arena).
    /// </summary>
    public bool InBossFight { get; set; }

    /// <summary>
    /// The scene name that the status applies to.
    /// </summary>
    public string SceneName { get; set; } = "";

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(InBossFight);
        packet.Write(SceneName);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        InBossFight = packet.ReadBool();
        SceneName = packet.ReadString();
    }
}
