// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.Settings;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Server-bound packet data containing the difficulty (assist) profile that the sending player chose for themselves.
/// The server trusts this profile; it only stores it for the session so others can view it.
/// </summary>
internal class DifficultyProfileUpdate : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    /// <summary>
    /// The difficulty profile of the sending player.
    /// </summary>
    public DifficultyProfile Profile { get; set; } = new();

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        Profile.WriteData(packet);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Profile = new DifficultyProfile();
        Profile.ReadData(packet);
    }
}
