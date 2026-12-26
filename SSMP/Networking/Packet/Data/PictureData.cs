// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// From the server to one player: send the next part of Hornet's face from the game's map, for the web page.
/// </summary>
internal class PictureRequest : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    /// <summary>How many bytes the server has already.</summary>
    public int Offset { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) => packet.Write(Offset);

    /// <inheritdoc />
    public void ReadData(IPacket packet) => Offset = packet.ReadInt();
}

/// <summary>
/// The answer to a <see cref="PictureRequest"/>: one part of the picture, a PNG.
/// </summary>
internal class PicturePart : IPacketData {
    /// <summary>The most bytes of one part: it has to fit into one datagram with everything else.</summary>
    public const int MaxLength = 800;

    /// <summary>The most bytes of a picture.</summary>
    public const int MaxTotal = 64 * 1024;

    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    /// <summary>The length of the whole picture; 0 if there is none.</summary>
    public int Total { get; set; }

    public int Offset { get; set; }
    public byte[] Data { get; set; } = [];

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Total);
        packet.Write(Offset);
        packet.Write((ushort) Data.Length);
        packet.Write(Data);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Total = packet.ReadInt();
        Offset = packet.ReadInt();
        // Not more than the packet holds: reading past its end throws
        Data = packet.ReadBytes(packet.ReadUShort());
    }
}
