// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// What a <see cref="RoomData"/> instance is about.
/// </summary>
internal enum RoomDataKind : byte {
    /// <summary>A player set off a device of the room (client to server to the others of the scene).</summary>
    Pulse = 0,
    /// <summary>A player entered the room and asks what moves in it (client to server to scene host).</summary>
    StateRequest = 1,
    /// <summary>One moving or switched object as the scene host has it (scene host to server to the others).</summary>
    State = 2,
    /// <summary>A loader of the room loaded an extra scene (client to server, server to everybody).</summary>
    Loaded = 3,
    /// <summary>A room is empty, what was loaded in it does not matter anymore (server to everybody).</summary>
    Forgotten = 4,
    /// <summary>
    /// The end of the Lost Lace fight, see EndingSync (client to server to all others: the cutscenes are in other
    /// scenes than the fight).
    /// </summary>
    Ending = 5,
    /// <summary>
    /// The session's number and the rounds of rooms, from which every game derives the same chance (server to
    /// everybody, see SceneSeeds).
    /// </summary>
    Seed = 6,
    /// <summary>
    /// How the doors of a room of the Mist lead (client to server, server to everybody, see MazeSync).
    /// </summary>
    Maze = 7
}

/// <summary>
/// Packet data for the room objects that are not saved: timed devices, clocks of moving hazards and the state of room
/// objects that a boss switched. The server only relays it within the scene,
/// except for the extra scenes that are loaded.
/// </summary>
internal class RoomData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    public RoomDataKind Kind { get; set; }

    /// <summary>
    /// The scene of the object (the server only relays between players in it).
    /// </summary>
    public string Scene { get; set; } = "";

    /// <summary>
    /// The object and its value, see RoomSync.
    /// </summary>
    public string Payload { get; set; } = "";

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write((byte) Kind);
        packet.Write(Scene);
        packet.Write(Payload);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Kind = (RoomDataKind) packet.ReadByte();
        Scene = packet.ReadString();
        Payload = packet.ReadString();
    }
}
