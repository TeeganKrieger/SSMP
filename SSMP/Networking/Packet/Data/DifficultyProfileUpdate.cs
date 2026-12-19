using SSMP.Game.Settings;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Client-bound packet data containing the difficulty (assist) profile for the receiving player.
/// </summary>
internal class DifficultyProfileUpdate : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    /// <summary>
    /// The difficulty profile for the receiving player.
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
