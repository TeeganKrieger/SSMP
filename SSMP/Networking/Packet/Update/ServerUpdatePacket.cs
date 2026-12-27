// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-18 to 2026-12-20: Reads player status, difficulty, boss reward and semi reset packets
// 2026-12-21: Reads scene effect, arena, boss death, boss join and room packets
// 2026-12-24: Chat messages are read as a collection so several in one packet all arrive
// 2026-12-24 to 2026-12-25: Reads setting change, quest, whereabouts and picture part packets
// 2026-12-25: Added the spectate packet
// 2026-12-27: Chat news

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
            case ServerUpdatePacketId.Spectate:
                return new SpectateData();
            case ServerUpdatePacketId.SpectateHud:
                return new SpectateHudData();
            case ServerUpdatePacketId.News:
                return new PacketDataCollection<NewsData>();
            case ServerUpdatePacketId.Run:
            case ServerUpdatePacketId.Hunt:
                return new PacketDataCollection<Game.World.RunData>();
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
