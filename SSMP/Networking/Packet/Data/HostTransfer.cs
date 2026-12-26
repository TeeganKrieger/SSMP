// Part of SSMP. Modified from the original by Extremelyd1 and contributors on their entity-sync branch,
// which this fork includes; not edited further in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-08-01: Added a demote flag and the scene host epoch to the packet

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for a host transfer.
/// </summary>
internal class HostTransfer : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    /// <summary>
    /// The name of the scene in which the player becomes the scene host.
    /// </summary>
    public string SceneName { get; set; } = null!;

    /// <summary>
    /// If true, the player should stop being the scene host and become a client instead.
    /// </summary>
    public bool Demote { get; set; }

    /// <summary>
    /// The current scene-host epoch assigned by the server.
    /// </summary>
    public uint SceneHostEpoch { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(SceneName);
        packet.Write(Demote);
        packet.Write(SceneHostEpoch);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        SceneName = packet.ReadString();
        Demote = packet.ReadBool();
        SceneHostEpoch = packet.ReadUInt();
    }
}
