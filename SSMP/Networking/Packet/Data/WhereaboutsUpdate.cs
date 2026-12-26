// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Math;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Server-bound packet data: where the player is on the map of the game, for whoever manages the server. It is not
/// passed on to other players and does not depend on the settings for map icons.
/// </summary>
internal class WhereaboutsUpdate : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    /// <summary>
    /// The scene the player is in.
    /// </summary>
    public string Scene { get; set; } = "";

    /// <summary>
    /// The room the game's map shows the player in: mostly the scene, a part of it, or where a vessel is moored.
    /// </summary>
    public string MapRoom { get; set; } = "";

    /// <summary>
    /// The name of the scene's own map zone.
    /// </summary>
    public string Zone { get; set; } = "";

    /// <summary>
    /// The name of the zone of the map that has the room; "NONE" if none has it.
    /// </summary>
    public string MapZone { get; set; } = "";

    /// <summary>
    /// Whether the room is on the map; without that there is no place.
    /// </summary>
    public bool HasPlace { get; set; }

    /// <summary>
    /// The place in units of the game's map, seen from the middle of <see cref="ReferenceRoom"/>.
    /// </summary>
    public Vector2 Place { get; set; } = Vector2.Zero;

    /// <summary>
    /// The room of the map that places are measured from.
    /// </summary>
    public const string ReferenceRoom = "Bonetown";

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Scene);
        packet.Write(MapRoom);
        packet.Write(Zone);
        packet.Write(MapZone);
        packet.Write(HasPlace);
        if (HasPlace) packet.Write(Place);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Scene = packet.ReadString();
        MapRoom = packet.ReadString();
        Zone = packet.ReadString();
        MapZone = packet.ReadString();
        HasPlace = packet.ReadBool();
        if (HasPlace) Place = packet.ReadVector2();
    }
}
