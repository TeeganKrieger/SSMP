// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-18 to 2026-12-20: Added IDs for player status, difficulty, boss rewards and bench resets
// 2026-12-21: Added IDs for scene effects, arenas, boss deaths, boss joining and room devices
// 2026-12-24 to 2026-12-25: Added IDs for quests, setting changes, map position and picture parts
// 2026-12-25: Added the spectate packet
// 2026-12-27: Chat news

namespace SSMP.Networking.Packet.Update;

/// <summary>
/// Enumeration of packet IDs for the update packet for client to server communication.
/// </summary>
public enum ServerUpdatePacketId {
    /// <summary>
    /// Indicates slice data from a chunk for large data transfer.
    /// </summary>
    Slice = 0,

    /// <summary>
    /// Indicates the acknowledgement for a slice from a chunk for large data transfer.
    /// </summary>
    SliceAck = 1,

    /// <summary>
    /// Indicating that a client is disconnecting.
    /// </summary>
    PlayerDisconnect = 2,

    /// <summary>
    /// Update of realtime player values.
    /// </summary>
    PlayerUpdate = 3,

    /// <summary>
    /// Update of player map position.
    /// </summary>
    PlayerMapUpdate = 4,
    
    /// <summary>
    /// Notify that an entity has spawned.
    /// </summary>
    EntitySpawn = 5,

    /// <summary>
    /// Update of realtime entity values.
    /// </summary>
    EntityUpdate = 6,
    
    /// <summary>
    /// Update of realtime reliable entity values.
    /// </summary>
    ReliableEntityUpdate = 7,

    /// <summary>
    /// Notify that the player has entered a new scene.
    /// </summary>
    PlayerEnterScene = 8,

    /// <summary>
    /// Notify that the player has left their current scene.
    /// </summary>
    PlayerLeaveScene = 9,

    /// <summary>
    /// Notify that a player has died.
    /// </summary>
    PlayerDeath = 10,

    /// <summary>
    /// Player sent chat message.
    /// </summary>
    ChatMessage = 11,
    
    /// <summary>
    /// Value in the save file has updated.
    /// </summary>
    SaveUpdate = 12,
    
    /// <summary>
    /// Server settings are updated.
    /// </summary>
    ServerSettings = 13,
 
    /// <summary>
    /// Player settings are update for the local player.
    /// </summary>
    PlayerSetting = 14,

    /// <summary>
    /// Gameplay status flags of the player (such as being in a boss fight) have changed.
    /// </summary>
    PlayerStatus = 15,

    /// <summary>
    /// The player's self-chosen difficulty (assist) profile, sent after connecting and whenever it changes.
    /// </summary>
    DifficultyProfile = 16,

    /// <summary>
    /// A direct boss reward the scene host received (shared with all players).
    /// </summary>
    BossReward = 17,

    /// <summary>
    /// The player rested at a bench: the semi-persistent scene items reset for everyone.
    /// </summary>
    SemiReset = 18,

    /// <summary>
    /// A one-time effect of the scene host's scene (boss title card) for the other players of the scene.
    /// </summary>
    SceneEffect = 19,

    /// <summary>
    /// Arena state, start requests and membership.
    /// </summary>
    Arena = 20,

    /// <summary>
    /// The player started or stopped spectating a boss fight.
    /// </summary>
    BossDeath = 21,

    /// <summary>
    /// Joining a running boss fight: what the player sees of the boss, hits and requests.
    /// </summary>
    BossJoin = 22,

    /// <summary>
    /// Devices and moving objects of the room.
    /// </summary>
    Room = 23,

    /// <summary>
    /// Progress of a shared quest in the own game.
    /// </summary>
    QuestChange = 24,

    /// <summary>
    /// A refund of a donation is in the save.
    /// </summary>
    QuestRefundAck = 25,

    /// <summary>
    /// A change of one server setting from the settings menu.
    /// </summary>
    SettingChange = 26,

    /// <summary>
    /// Where the player is on the map, for the server only.
    /// </summary>
    Whereabouts = 27,

    /// <summary>
    /// A part of the picture for the web page, as asked for.
    /// </summary>
    PicturePart = 28,

    /// <summary>
    /// Something a player did in a Steel Soul run.
    /// </summary>
    Run = 29,

    /// <summary>
    /// The player watches others anywhere in the world, or stops.
    /// </summary>
    Spectate = 30,

    /// <summary>
    /// Something a player did in the lobby or the match of a Manhunt world.
    /// </summary>
    Hunt = 31,

    /// <summary>
    /// The display of a player who is watched.
    /// </summary>
    SpectateHud = 32,

    /// <summary>
    /// A gain of the player's own that the others are told of.
    /// </summary>
    News = 33
}
