// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Math;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Client-bound packet data instructing the receiving player to teleport to the given scene and position.
/// </summary>
internal class TeleportData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    /// <summary>
    /// Server-assigned identifier of this teleport request, used to ignore duplicate deliveries.
    /// </summary>
    public ushort RequestId { get; set; }

    /// <summary>
    /// The username of the player that is teleported to.
    /// </summary>
    public string TargetUsername { get; set; } = "";

    /// <summary>
    /// The name of the scene to teleport to.
    /// </summary>
    public string SceneName { get; set; } = "";

    /// <summary>
    /// The position in the scene to teleport to.
    /// </summary>
    public Vector2 Position { get; set; } = Vector2.Zero;

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(RequestId);
        packet.Write(TargetUsername);
        packet.Write(SceneName);
        packet.Write(Position);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        RequestId = packet.ReadUShort();
        TargetUsername = packet.ReadString();
        SceneName = packet.ReadString();
        Position = packet.ReadVector2();
    }
}
