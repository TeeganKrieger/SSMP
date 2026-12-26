// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// From a player to the server: change one server setting. An empty ID only asks whether the player may.
/// </summary>
internal class SettingChangeData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>The ID of the setting in the catalogue.</summary>
    public string Id { get; set; } = "";

    public string Value { get; set; } = "";

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Id);
        packet.Write(Value);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Id = packet.ReadString();
        Value = packet.ReadString();
    }
}

/// <summary>
/// From the server to one player: whether they may change the server settings, and why a change was refused.
/// </summary>
internal class SettingsAccessData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    public bool Allowed { get; set; }

    /// <summary>Empty if nothing was refused.</summary>
    public string Refusal { get; set; } = "";

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Allowed);
        packet.Write(Refusal);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Allowed = packet.ReadBool();
        Refusal = packet.ReadString();
    }
}
