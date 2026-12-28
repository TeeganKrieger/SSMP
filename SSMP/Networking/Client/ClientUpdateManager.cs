// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01 to 2026-09-17: host FSM data copied into pooled objects; entity updates found through an index
// 2026-12-18 to 2026-12-20: entity IDs for net stats, full spawn data, boss reward, semi reset, rage flag
// 2026-12-21: senders for title card, arena, boss death, boss join and room data
// 2026-12-22 to 2026-12-23: resend queue passed on, scale turns combined, map zone sent with map position
// 2026-12-24: several chat messages per packet; senders for quest progress, refunds and setting changes
// 2026-12-27: Chat news
// 2026-12-27: Sends a new name of the own player

using System.Collections.Generic;
using SSMP.Animation;
using SSMP.Game;
using SSMP.Game.Client.Entity;
using SSMP.Game.Settings;
using SSMP.Internals;
using SSMP.Math;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;

namespace SSMP.Networking.Client;

/// <summary>
/// Specialization of <see cref="UpdateManager{TOutgoing,TPacketId}"/> for client to server packet sending.
/// </summary>
internal class ClientUpdateManager : UpdateManager<ServerUpdatePacket, ServerUpdatePacketId> {
    /// <summary>
    /// Entity packet IDs whose presence marks a sent packet as an entity update packet.
    /// </summary>
    private static readonly ServerUpdatePacketId[] EntityIds = [
        ServerUpdatePacketId.EntitySpawn,
        ServerUpdatePacketId.EntityUpdate,
        ServerUpdatePacketId.ReliableEntityUpdate
    ];

    /// <inheritdoc />
    protected override ServerUpdatePacketId[] EntityPacketIds => EntityIds;

    /// <summary>
    /// The outgoing packet currently indexed by <see cref="_entityUpdatesById"/>.
    /// </summary>
    private ServerUpdatePacket? _entityUpdateIndexPacket;

    /// <summary>
    /// Entity updates in the indexed packet, keyed by packet and entity identifiers.
    /// </summary>
    private readonly Dictionary<(ServerUpdatePacketId PacketId, ushort EntityId), BaseEntityUpdate>
        _entityUpdatesById = new();

    /// <inheritdoc />
    public override void ResendReliableData(ServerUpdatePacket lostPacket) {
        // Transports with built-in reliability (e.g., Steam P2P) don't need app-level resending
        if (!RequiresReliability) {
            return;
        }

        lock (Lock) {
            CurrentUpdatePacket.SetLostReliableData(lostPacket, ResendQueue);
        }
    }

    /// <summary>
    /// Find an existing or create a new PlayerUpdate instance in the current update packet.
    /// </summary>
    /// <returns>The existing or new PlayerUpdate instance.</returns>
    private PlayerUpdate FindOrCreatePlayerUpdate() {
        if (!CurrentUpdatePacket.TryGetSendingPacketData(
                ServerUpdatePacketId.PlayerUpdate,
                out var packetData
            )) {
            packetData = new PlayerUpdate();
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerUpdate, packetData);
        }

        return (PlayerUpdate) packetData;
    }

    /// <summary>
    /// Get or create a packet data collection for the specified packet ID.
    /// </summary>
    private PacketDataCollection<T> GetOrCreateCollection<T>(ServerUpdatePacketId packetId)
        where T : IPacketData, new() {
        if (CurrentUpdatePacket.TryGetSendingPacketData(packetId, out var packetData)) {
            return (PacketDataCollection<T>) packetData;
        }

        var collection = new PacketDataCollection<T>();
        CurrentUpdatePacket.SetSendingPacketData(packetId, collection);
        return collection;
    }

    /// <summary>
    /// Send a slice packet immediately, bypassing the gameplay tick loop.
    /// </summary>
    /// <param name="chunkId">The ID of the chunk the slice belongs to.</param>
    /// <param name="sliceId">The ID of the slice within the chunk.</param>
    /// <param name="numSlices">The number of slices in the chunk.</param>
    /// <param name="data">The raw data in the slice as a byte array.</param>
    public void SetSliceData(byte chunkId, ushort sliceId, ushort numSlices, byte[] data) {
        var slicePacket = new ServerUpdatePacket();
        slicePacket.SetSendingPacketData(ServerUpdatePacketId.Slice, new SliceData {
            ChunkId = chunkId,
            SliceId = sliceId,
            NumSlices = numSlices,
            Data = data
        });
        SendSlicePacket(slicePacket);
    }

    /// <summary>
    /// Set slice acknowledgement data in the current packet.
    /// </summary>
    /// <param name="chunkId">The ID of the chunk the slice belongs to.</param>
    /// <param name="numSlices">The number of slices in the chunk.</param>
    /// <param name="acked">A boolean array containing whether a certain slice in the chunk was acknowledged.</param>
    public void SetSliceAckData(byte chunkId, ushort numSlices, bool[] acked) {
        var sliceAckData = new SliceAckData {
            ChunkId = chunkId,
            NumSlices = numSlices,
            Acked = acked
        };

        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.SliceAck, sliceAckData);
        }
    }

    /// <summary>
    /// Update the player position in the current packet.
    /// </summary>
    /// <param name="position">Vector2 representing the new position.</param>
    public void UpdatePlayerPosition(Vector2 position) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.UpdateTypes.Add(PlayerUpdateType.Position);
            playerUpdate.Position = position;
        }
    }

    /// <summary>
    /// Update the player scale in the current packet.
    /// </summary>
    /// <param name="scale">The boolean scale.</param>
    public void UpdatePlayerScale(bool scale) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.UpdateTypes.Add(PlayerUpdateType.Scale);
            playerUpdate.Scale = scale;
        }
    }

    /// <summary>
    /// Update the player map position in the current packet.
    /// </summary>
    /// <param name="mapPosition">Vector2 representing the new map position.</param>
    /// <param name="mapZone">The map zone of the position.</param>
    public void UpdatePlayerMapPosition(Vector2 mapPosition, byte mapZone) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.UpdateTypes.Add(PlayerUpdateType.MapPosition);
            playerUpdate.MapPosition = mapPosition;
            playerUpdate.MapZone = mapZone;
        }
    }

    /// <summary>
    /// Update whether the player has a map icon.
    /// </summary>
    /// <param name="hasIcon">Whether the player has a map icon.</param>
    public void UpdatePlayerMapIcon(bool hasIcon) {
        lock (Lock) {
            if (!CurrentUpdatePacket.TryGetSendingPacketData(
                    ServerUpdatePacketId.PlayerMapUpdate,
                    out var packetData
                )) {
                packetData = new PlayerMapUpdate();
                CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerMapUpdate, packetData);
            }

            ((PlayerMapUpdate) packetData).HasIcon = hasIcon;
        }
    }

    /// <summary>
    /// Update the player animation in the current packet.
    /// </summary>
    /// <param name="clip">The animation clip.</param>
    /// <param name="frame">The frame of the animation.</param>
    /// <param name="effectInfo">Byte array of effect info.</param>
    public void UpdatePlayerAnimation(AnimationClip clip, int frame = 0, byte[]? effectInfo = null) {
        lock (Lock) {
            var playerUpdate = FindOrCreatePlayerUpdate();
            playerUpdate.UpdateTypes.Add(PlayerUpdateType.Animation);
            playerUpdate.AnimationInfos.Add(
                new AnimationInfo {
                    ClipId = (ushort) ((ushort) clip | (Animation.AnimationManager.IsLocalInBeastRage()
                        ? Animation.AnimationManager.BeastRageClipFlag
                        : 0)),
                    Frame = (byte) frame,
                    EffectInfo = effectInfo
                }
            );
        }
    }

    /// <summary>
    /// Set entity spawn data for an entity that spawned later in the scene.
    /// </summary>
    /// <param name="entitySpawn">The spawn data (copied).</param>
    public void SetEntitySpawn(EntitySpawn entitySpawn) {
        lock (Lock) {
            var entitySpawnCollection = GetOrCreateCollection<EntitySpawn>(ServerUpdatePacketId.EntitySpawn);
            entitySpawnCollection.DataInstances.Add(entitySpawn.Clone());
        }
    }

    /// <summary>
    /// Find an existing or create a new EntityUpdate instance in the current update packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="packetId">The packet ID for the entity update type.</param>
    /// <typeparam name="T">The type of the entity update. Either <see cref="EntityUpdate"/> or
    /// <see cref="ReliableEntityUpdate"/>.</typeparam>
    /// <returns>The existing or new EntityUpdate instance.</returns>
    private T FindOrCreateEntityUpdate<T>(ushort entityId, ServerUpdatePacketId packetId)
        where T : BaseEntityUpdate, new() {
        // Start a fresh index per packet.
        if (!ReferenceEquals(_entityUpdateIndexPacket, CurrentUpdatePacket)) {
            _entityUpdateIndexPacket = CurrentUpdatePacket;
            _entityUpdatesById.Clear();
        }

        var key = (packetId, entityId);
        // Reuse the update already queued.
        if (_entityUpdatesById.TryGetValue(key, out var existingUpdate)) {
            return (T) existingUpdate;
        }

        var entityUpdateCollection = GetOrCreateCollection<T>(packetId);

        // Create new entity update
        var entityUpdate = new T { Id = entityId };
        entityUpdateCollection.DataInstances.Add(entityUpdate);
        // Index the newly queued update.
        _entityUpdatesById.Add(key, entityUpdate);
        return entityUpdate;
    }

    /// <summary>
    /// Update an entity's position in the current packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="position">The new position of the entity.</param>
    public void UpdateEntityPosition(ushort entityId, Vector2 position) {
        lock (Lock) {
            var entityUpdate = FindOrCreateEntityUpdate<EntityUpdate>(entityId, ServerUpdatePacketId.EntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.Position);
            entityUpdate.Position = position;
        }
    }

    /// <summary>
    /// Update an entity's scale in the current packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="scale">The scale data of the entity.</param>
    public void UpdateEntityScale(ushort entityId, EntityUpdate.ScaleData scale) {
        lock (Lock) {
            var entityUpdate = FindOrCreateEntityUpdate<EntityUpdate>(entityId, ServerUpdatePacketId.EntityUpdate);
            entityUpdate.Scale = entityUpdate.UpdateTypes.Add(EntityUpdateType.Scale)
                ? scale
                : EntityUpdate.ScaleData.Combine(entityUpdate.Scale, scale);
        }
    }

    /// <summary>
    /// Update an entity's animation ID in the current packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="animationId">The new animation ID of the entity.</param>
    /// <param name="animationWrapMode">The wrap mode of the animation of the entity.</param>
    public void UpdateEntityAnimation(ushort entityId, byte animationId, byte animationWrapMode) {
        lock (Lock) {
            var entityUpdate = FindOrCreateEntityUpdate<EntityUpdate>(entityId, ServerUpdatePacketId.EntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.Animation);
            entityUpdate.AnimationId = animationId;
            entityUpdate.AnimationWrapMode = animationWrapMode;
        }
    }

    /// <summary>
    /// Update whether an entity is active or not.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="isActive">Whether the entity is active or not.</param>
    public void UpdateEntityIsActive(ushort entityId, bool isActive) {
        lock (Lock) {
            var entityUpdate =
                FindOrCreateEntityUpdate<ReliableEntityUpdate>(entityId, ServerUpdatePacketId.ReliableEntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.Active);
            entityUpdate.IsActive = isActive;
        }
    }

    /// <summary>
    /// Add data to an entity's update in the current packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="data">The entity network data to add.</param>
    public void AddEntityData(ushort entityId, EntityNetworkData data) {
        lock (Lock) {
            var entityUpdate =
                FindOrCreateEntityUpdate<ReliableEntityUpdate>(entityId, ServerUpdatePacketId.ReliableEntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.Data);
            entityUpdate.GenericData.Add(data);
        }
    }

    /// <summary>
    /// Add host entity FSM data to the current packet.
    /// </summary>
    /// <param name="entityId">The ID of the entity.</param>
    /// <param name="fsmIndex">The index of the FSM of the entity.</param>
    /// <param name="data">The host FSM data to add.</param>
    public void AddEntityHostFsmData(ushort entityId, byte fsmIndex, EntityHostFsmData data) {
        lock (Lock) {
            var entityUpdate =
                FindOrCreateEntityUpdate<ReliableEntityUpdate>(entityId, ServerUpdatePacketId.ReliableEntityUpdate);
            entityUpdate.UpdateTypes.Add(EntityUpdateType.HostFsm);

            if (entityUpdate.HostFsmData.TryGetValue(fsmIndex, out var existingData)) {
                existingData.MergeData(data);
            } else {
                var pooledData = ObjectPool<EntityHostFsmData>.Get();
                pooledData.MergeData(data);
                entityUpdate.HostFsmData.Add(fsmIndex, pooledData);
            }
        }
    }

    /// <summary>
    /// Set a single (non-collection) packet data instance for the given packet ID in the current packet, replacing
    /// any existing data for that ID.
    /// </summary>
    /// <param name="packetId">The ID of the packet data.</param>
    /// <param name="packetData">The packet data instance.</param>
    public void SetPacketData(ServerUpdatePacketId packetId, IPacketData packetData) {
        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(packetId, packetData);
        }
    }

    /// <summary>
    /// Set that the player has disconnected in the current packet.
    /// </summary>
    public void SetPlayerDisconnect() {
        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerDisconnect, new EmptyData());
        }
    }

    /// <summary>
    /// Set enter scene data in the current packet.
    /// </summary>
    /// <param name="sceneName">The name of the entered scene.</param>
    /// <param name="position">The position of the player.</param>
    /// <param name="scale">The scale of the player.</param>
    /// <param name="animationClipId">The animation clip ID of the player.</param>
    public void SetEnterSceneData(
        string sceneName,
        Vector2 position,
        bool scale,
        ushort animationClipId
    ) {
        var enterSceneData = new ServerPlayerEnterScene {
            NewSceneName = sceneName,
            Position = position,
            Scale = scale,
            AnimationClipId = animationClipId
        };

        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerEnterScene, enterSceneData);
        }
    }

    /// <summary>
    /// Set that the player has left the given scene in the current packet.
    /// </summary>
    /// <param name="sceneName">The name of the scene that the player left.</param>
    public void SetLeftScene(string sceneName) {
        var leaveSceneData = new ServerPlayerLeaveScene { SceneName = sceneName };

        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerLeaveScene, leaveSceneData);
        }
    }

    /// <summary>
    /// Set that the player has died in the current packet.
    /// </summary>
    public void SetDeath() {
        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerDeath, new ReliableEmptyData());
        }
    }

    /// <summary>
    /// Set a chat message in the current packet.
    /// </summary>
    /// <param name="message">The string message.</param>
    public void SetChatMessage(string message) {
        lock (Lock) {
            // Several in one packet: commands of a script can come faster than packets are sent
            GetOrCreateCollection<ChatMessage>(ServerUpdatePacketId.ChatMessage).DataInstances.Add(
                new ChatMessage { Message = message }
            );
        }
    }

    /// <summary>
    /// Add data about a device or moving object of the room to the current packet.
    /// </summary>
    public void AddRoomData(RoomData data) {
        lock (Lock) {
            GetOrCreateCollection<RoomData>(ServerUpdatePacketId.Room).DataInstances.Add(data);
        }
    }

    /// <summary>
    /// Add arena synchronisation data to the current packet.
    /// </summary>
    public void AddArenaData(ArenaData data) {
        lock (Lock) {
            var collection = GetOrCreateCollection<ArenaData>(ServerUpdatePacketId.Arena);
            collection.DataInstances.Add(data);
        }
    }

    private int _runActions;
    private int _huntActions;

    /// <summary>
    /// Add an action of the player in the lobby or match of a Manhunt world to the current packet.
    /// </summary>
    public void AddHuntAction(Game.World.HuntAction action) {
        lock (Lock) {
            action.Number = ++_huntActions;
            GetOrCreateCollection<Game.World.RunData>(ServerUpdatePacketId.Hunt).DataInstances
                .Add(Game.World.RunData.Of(action));
        }
    }

    /// <summary>
    /// Add a gain of the player's own that the others are told of.
    /// </summary>
    public void AddNews(NewsData data) {
        lock (Lock) {
            GetOrCreateCollection<NewsData>(ServerUpdatePacketId.News).DataInstances.Add(data);
        }
    }

    /// <summary>
    /// Add an action of the player in a Steel Soul run to the current packet.
    /// </summary>
    public void AddRunAction(Game.World.RunAction action) {
        lock (Lock) {
            action.Number = ++_runActions;
            GetOrCreateCollection<Game.World.RunData>(ServerUpdatePacketId.Run).DataInstances
                .Add(Game.World.RunData.Of(action));
        }
    }

    /// <summary>
    /// Add data about joining a boss fight to the current packet.
    /// </summary>
    public void AddBossJoinData(BossJoinData data) {
        lock (Lock) {
            GetOrCreateCollection<BossJoinData>(ServerUpdatePacketId.BossJoin).DataInstances.Add(data);
        }
    }

    /// <summary>
    /// Add boss death mode data to the current packet.
    /// </summary>
    public void AddBossDeathData(BossDeathData data) {
        lock (Lock) {
            GetOrCreateCollection<BossDeathData>(ServerUpdatePacketId.BossDeath).DataInstances.Add(data);
        }
    }

    /// <summary>
    /// Send a one-time scene effect (boss title card) of the scene host to the server.
    /// </summary>
    public void AddSceneEffect(SceneEffectData data) {
        lock (Lock) {
            var collection = GetOrCreateCollection<SceneEffectData>(ServerUpdatePacketId.SceneEffect);
            collection.DataInstances.Add(data);
        }
    }

    /// <summary>
    /// Send progress of a shared quest to the server.
    /// </summary>
    /// <param name="data">The data; it is kept, so not to be changed afterwards.</param>
    public void AddQuestChange(QuestChangeData data) {
        lock (Lock) {
            GetOrCreateCollection<QuestChangeData>(ServerUpdatePacketId.QuestChange).DataInstances.Add(data);
        }
    }

    /// <summary>
    /// Tell the server that a refund is in the save.
    /// </summary>
    /// <param name="id">The ID of the refund.</param>
    public void AddQuestRefundAck(string id) {
        lock (Lock) {
            GetOrCreateCollection<QuestRefundAckData>(ServerUpdatePacketId.QuestRefundAck).DataInstances.Add(
                new QuestRefundAckData { Id = id }
            );
        }
    }

    /// <summary>
    /// Send a direct boss reward of the scene host to the server.
    /// </summary>
    /// <param name="flag">The defeat flag of the boss.</param>
    /// <param name="rewards">The reward IDs.</param>
    public void AddBossReward(string flag, IEnumerable<string> rewards) {
        lock (Lock) {
            var collection = GetOrCreateCollection<BossRewardData>(ServerUpdatePacketId.BossReward);
            collection.DataInstances.Add(new BossRewardData { Flag = flag, Rewards = [..rewards] });
        }
    }

    /// <summary>
    /// Set save update data.
    /// </summary>
    /// <param name="index">The index of the save data entry.</param>
    /// <param name="value">The array of bytes that represents the changed value.</param>
    /// <param name="isSemiPersistent">Whether the entry is a semi-persistent scene item.</param>
    public void SetSaveUpdate(ushort index, byte[] value, bool isSemiPersistent = false) {
        lock (Lock) {
            var saveUpdateCollection = GetOrCreateCollection<SaveUpdate>(ServerUpdatePacketId.SaveUpdate);
            saveUpdateCollection.DataInstances.Add(
                new SaveUpdate {
                    SaveDataIndex = index,
                    Value = value,
                    IsSemiPersistent = isSemiPersistent
                }
            );
        }
    }

    /// <summary>
    /// Tell the server that the local player rested at a bench, so the semi-persistent items reset for everyone.
    /// </summary>
    public void SetSemiReset() {
        lock (Lock) {
            var collection = GetOrCreateCollection<SemiResetData>(ServerUpdatePacketId.SemiReset);
            collection.DataInstances.Add(new SemiResetData());
        }
    }

    /// <summary>
    /// Ask the server to change one setting; an empty ID only asks whether this player may.
    /// </summary>
    public void AddSettingChange(string id, string value) {
        lock (Lock) {
            GetOrCreateCollection<SettingChangeData>(ServerUpdatePacketId.SettingChange).DataInstances.Add(
                new SettingChangeData { Id = id, Value = value }
            );
        }
    }

    /// <summary>
    /// Set server settings update.
    /// </summary>
    /// <param name="serverSettings">The server settings instance that contains the updated values.</param>
    public void SetServerSettingsUpdate(ServerSettings serverSettings) {
        var settingsUpdate = new ServerSettingsUpdate { ServerSettings = serverSettings };

        lock (Lock) {
            CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.ServerSettings, settingsUpdate);
        }
    }

    /// <summary>
    /// Add a player setting update to the current packet.
    /// </summary>
    /// <param name="team">The team that the player would like to switch to, or null, if the team does not need to be
    /// updated.</param>
    /// <param name="skinId">The ID of the skin that the player would like to switch to, or null, if the skin does not
    /// need to be updated.</param>
    /// <param name="crestType">The type of crest that the player has switched to.</param>
    public void AddPlayerSettingUpdate(Team? team = null, byte? skinId = null, CrestType? crestType = null, string? name = null) {
        if (!team.HasValue && !skinId.HasValue && !crestType.HasValue && name == null) {
            return;
        }

        lock (Lock) {
            if (!CurrentUpdatePacket.TryGetSendingPacketData(
                    ServerUpdatePacketId.PlayerSetting,
                    out var packetData
                )) {
                packetData = new ServerPlayerSettingUpdate();
                CurrentUpdatePacket.SetSendingPacketData(ServerUpdatePacketId.PlayerSetting, packetData);
            }

            var playerSettingUpdate = (ServerPlayerSettingUpdate) packetData;

            if (team.HasValue) {
                playerSettingUpdate.UpdateTypes.Add(PlayerSettingUpdateType.Team);
                playerSettingUpdate.Team = team.Value;
            }

            if (skinId.HasValue) {
                playerSettingUpdate.UpdateTypes.Add(PlayerSettingUpdateType.Skin);
                playerSettingUpdate.SkinId = skinId.Value;
            }

            if (crestType.HasValue) {
                playerSettingUpdate.UpdateTypes.Add(PlayerSettingUpdateType.Crest);
                playerSettingUpdate.CrestType = crestType.Value;
            }

            if (name != null) {
                playerSettingUpdate.UpdateTypes.Add(PlayerSettingUpdateType.Name);
                playerSettingUpdate.Name = name;
            }
        }
    }
}
