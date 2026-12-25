namespace SSMP.Networking.Packet.Update;

/// <summary>
/// Enumeration of packet IDs for the update packet for server to client communication.
/// </summary>
internal enum ClientUpdatePacketId {
    /// <summary>
    /// Indicates slice data from a chunk for large data transfer.
    /// </summary>
    Slice = 0,

    /// <summary>
    /// Indicates the acknowledgement for a slice from a chunk for large data transfer.
    /// </summary>
    SliceAck = 1,

    /// <summary>
    /// Indicating that a client has connected.
    /// </summary>
    PlayerConnect = 2,

    /// <summary>
    /// Indicating that a client is disconnecting.
    /// </summary>
    PlayerDisconnect = 3,

    /// <summary>
    /// Indicating the client is (forcefully) disconnected from the server.
    /// </summary>
    ServerClientDisconnect = 4,

    /// <summary>
    /// Notify that a player has entered the current scene.
    /// </summary>
    PlayerEnterScene = 5,

    /// <summary>
    /// Notify that a player is already in the scene we just entered.
    /// </summary>
    PlayerAlreadyInScene = 6,

    /// <summary>
    /// Notify that a player has left the current scene.
    /// </summary>
    PlayerLeaveScene = 7,

    /// <summary>
    /// Update of realtime player values.
    /// </summary>
    PlayerUpdate = 8,

    /// <summary>
    /// Update of player map position.
    /// </summary>
    PlayerMapUpdate = 9,
    
    /// <summary>
    /// Notify that an entity has spawned.
    /// </summary>
    EntitySpawn = 10,

    /// <summary>
    /// Update of realtime entity values.
    /// </summary>
    EntityUpdate = 11,
    
    /// <summary>
    /// Update of realtime reliable entity values.
    /// </summary>
    ReliableEntityUpdate = 12,

    /// <summary>
    /// Notify that the player becomes scene host of their current scene.
    /// </summary>
    SceneHostTransfer = 13,

    /// <summary>
    /// Notify that a player has died.
    /// </summary>
    PlayerDeath = 14,

    /// <summary>
    /// Notify that a player has changed settings (such as team or skin).
    /// </summary>
    PlayerSetting = 15,

    /// <summary>
    /// Notify that the gameplay settings have updated.
    /// </summary>
    ServerSettingsUpdated = 16,

    /// <summary>
    /// Player sent chat message.
    /// </summary>
    ChatMessage = 17,
    
    /// <summary>
    /// Value in the save file has updated.
    /// </summary>
    SaveUpdate = 18,

    /// <summary>
    /// The local player should teleport to a given scene and position.
    /// </summary>
    Teleport = 19,

    /// <summary>
    /// A direct boss reward that every player gets (live or as catch-up).
    /// </summary>
    BossReward = 20,

    /// <summary>
    /// A player rested at a bench: reset the semi-persistent scene items.
    /// </summary>
    SemiReset = 21,

    /// <summary>
    /// A one-time effect of the scene host's scene (boss title card).
    /// </summary>
    SceneEffect = 22,

    /// <summary>
    /// Arena state and start requests.
    /// </summary>
    Arena = 23,

    /// <summary>
    /// State of a boss fight for the death modes, and the reload after a reset.
    /// </summary>
    BossDeath = 24,

    /// <summary>
    /// Whether a boss fight runs in a scene, and the answer to a request to join it.
    /// </summary>
    BossJoin = 25,

    /// <summary>
    /// Devices and moving objects of the room.
    /// </summary>
    Room = 26,

    /// <summary>
    /// Entries of the shared history (the History page of the inventory).
    /// </summary>
    History = 27,

    /// <summary>
    /// The state of a shared quest in the world.
    /// </summary>
    QuestState = 28,

    /// <summary>
    /// A donation that the pool did not take.
    /// </summary>
    QuestRefund = 29,

    /// <summary>
    /// Whether the player may change the server settings.
    /// </summary>
    SettingsAccess = 30,

    /// <summary>
    /// The server wants a part of the picture for its web page.
    /// </summary>
    PictureRequest = 31,
}
