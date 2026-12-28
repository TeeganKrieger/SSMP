// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for a one-time effect of the scene host's scene that every player in the same scene at that moment
/// should see or hear: the boss title card and the music of a fight. Sent by the scene host to the server, and from
/// the server to the other players of the scene. Not stored by the server; the scene host sends the running music
/// again when a player enters.
/// </summary>
internal class SceneEffectData : IPacketData {
    /// <summary>
    /// Kind value for a boss title card (the DisplayBossTitle action).
    /// </summary>
    public const byte KindBossTitle = 0;

    /// <summary>
    /// Kind value for a music cue (the ApplyMusicCue action).
    /// </summary>
    public const byte KindMusicCue = 1;

    /// <summary>
    /// Kind value for an audio mixer snapshot (the TransitionToAudioSnapshot action).
    /// </summary>
    public const byte KindSnapshot = 2;

    /// <summary>
    /// Kind value for the title card of a running fight, sent again to a player who entered after it was shown. The
    /// key is followed by '|' and the seconds since the card was first shown.
    /// </summary>
    public const byte KindLateBossTitle = 3;

    /// <summary>
    /// Kind value for the darkness level a fight or room event gave the scene, sent to a player who entered after it.
    /// The key is the level.
    /// </summary>
    public const byte KindDarkness = 4;

    /// <summary>
    /// Kind value for /door and /flags: the server asks a player's game to act on its room. The key is a
    /// <see cref="SSMP.Game.World.RoomAdminRequest"/>, the flag says whether to answer in the chat.
    /// </summary>
    public const byte KindRoomAdmin = 5;

    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The kind of effect.
    /// </summary>
    public byte Kind { get; set; }

    /// <summary>
    /// The scene the effect belongs to (the server sets it to the scene of the sender). Receivers ignore the effect
    /// when they are not in this scene any more.
    /// </summary>
    public string Scene { get; set; } = "";

    /// <summary>
    /// For a boss title: the language key (not the translated text, every player sees their own language). For music:
    /// the asset names and the times, separated by '|'.
    /// </summary>
    public string Key { get; set; } = "";

    /// <summary>
    /// For a boss title: whether the title is displayed on the right.
    /// </summary>
    public bool Flag { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Kind);
        packet.Write(Scene);
        packet.Write(Key);
        packet.Write(Flag);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Kind = packet.ReadByte();
        Scene = packet.ReadString();
        Key = packet.ReadString();
        Flag = packet.ReadBool();
    }
}
