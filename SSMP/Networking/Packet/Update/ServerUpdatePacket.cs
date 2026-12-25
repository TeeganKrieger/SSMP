using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Packet.Update;

/// <summary>
/// Specialization of the update packet for client to server communication.
/// </summary>
internal class ServerUpdatePacket : UpdatePacket<ServerUpdatePacketId> {
    /// <inheritdoc />
    protected override IPacketData InstantiatePacketDataFromId(ServerUpdatePacketId packetId) {
        switch (packetId) {
            case ServerUpdatePacketId.Slice:
                return new SliceData();
            case ServerUpdatePacketId.SliceAck:
                return new SliceAckData();
            case ServerUpdatePacketId.PlayerUpdate:
                return new PlayerUpdate();
            case ServerUpdatePacketId.PlayerMapUpdate:
                return new PlayerMapUpdate();
            case ServerUpdatePacketId.EntitySpawn:
                return new PacketDataCollection<EntitySpawn>();
            case ServerUpdatePacketId.EntityUpdate:
                return new PacketDataCollection<EntityUpdate>();
            case ServerUpdatePacketId.ReliableEntityUpdate:
                return new PacketDataCollection<ReliableEntityUpdate>();
            case ServerUpdatePacketId.PlayerEnterScene:
                return new ServerPlayerEnterScene();
            case ServerUpdatePacketId.PlayerLeaveScene:
                return new ServerPlayerLeaveScene();
            case ServerUpdatePacketId.ChatMessage:
                return new PacketDataCollection<ChatMessage>();
            case ServerUpdatePacketId.SaveUpdate:
                return new PacketDataCollection<SaveUpdate>();
            case ServerUpdatePacketId.SettingChange:
                return new PacketDataCollection<SettingChangeData>();
            case ServerUpdatePacketId.PicturePart:
                return new PicturePart();
            case ServerUpdatePacketId.Whereabouts:
                return new WhereaboutsUpdate();
            case ServerUpdatePacketId.ServerSettings:
                return new ServerSettingsUpdate();
            case ServerUpdatePacketId.PlayerSetting:
                return new ServerPlayerSettingUpdate();
            case ServerUpdatePacketId.PlayerStatus:
                return new PlayerStatusUpdate();
            case ServerUpdatePacketId.DifficultyProfile:
                return new DifficultyProfileUpdate();
            case ServerUpdatePacketId.QuestChange:
                return new PacketDataCollection<QuestChangeData>();
            case ServerUpdatePacketId.QuestRefundAck:
                return new PacketDataCollection<QuestRefundAckData>();
            case ServerUpdatePacketId.BossReward:
                return new PacketDataCollection<BossRewardData>();
            case ServerUpdatePacketId.SemiReset:
                return new PacketDataCollection<SemiResetData>();
            case ServerUpdatePacketId.Arena:
                return new PacketDataCollection<ArenaData>();
            case ServerUpdatePacketId.Room:
                return new PacketDataCollection<RoomData>();
            case ServerUpdatePacketId.BossDeath:
                return new PacketDataCollection<BossDeathData>();
            case ServerUpdatePacketId.BossJoin:
                return new PacketDataCollection<BossJoinData>();
            case ServerUpdatePacketId.SceneEffect:
                return new PacketDataCollection<SceneEffectData>();
            default:
                return new EmptyData();
        }
    }
}
