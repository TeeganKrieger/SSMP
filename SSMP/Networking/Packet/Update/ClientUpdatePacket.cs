// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-18 to 2026-12-21: Read data for teleport, boss rewards, resets, scene effects, arenas and rooms
// 2026-12-21: Read data for boss fight deaths and joining boss fights
// 2026-12-23 to 2026-12-25: Read data for history, quests, settings access and picture requests
// 2026-12-25: Added the spectate packet
// 2026-12-27: Chat news

using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Packet.Update;

/// <summary>
/// Specialization of the update packet for server to client communication.
/// </summary>
internal class ClientUpdatePacket : UpdatePacket<ClientUpdatePacketId> {
    /// <inheritdoc />
    protected override IPacketData InstantiatePacketDataFromId(ClientUpdatePacketId packetId) {
        switch (packetId) {
            case ClientUpdatePacketId.Slice:
                return new SliceData();
            case ClientUpdatePacketId.SliceAck:
                return new SliceAckData();
            case ClientUpdatePacketId.ServerClientDisconnect:
                return new ServerClientDisconnect();
            case ClientUpdatePacketId.PlayerConnect:
                return new PacketDataCollection<PlayerConnect>();
            case ClientUpdatePacketId.PlayerDisconnect:
                return new PacketDataCollection<ClientPlayerDisconnect>();
            case ClientUpdatePacketId.PlayerEnterScene:
                return new PacketDataCollection<ClientPlayerEnterScene>();
            case ClientUpdatePacketId.PlayerAlreadyInScene:
                return new ClientPlayerAlreadyInScene();
            case ClientUpdatePacketId.PlayerLeaveScene:
                return new PacketDataCollection<ClientPlayerLeaveScene>();
            case ClientUpdatePacketId.PlayerUpdate:
                return new PacketDataCollection<PlayerUpdate>();
            case ClientUpdatePacketId.PlayerMapUpdate:
                return new PacketDataCollection<PlayerMapUpdate>();
            case ClientUpdatePacketId.EntitySpawn:
                return new PacketDataCollection<EntitySpawn>();
            case ClientUpdatePacketId.EntityUpdate:
                return new PacketDataCollection<EntityUpdate>();
            case ClientUpdatePacketId.ReliableEntityUpdate:
                return new PacketDataCollection<ReliableEntityUpdate>();
            case ClientUpdatePacketId.SceneHostTransfer:
                return new HostTransfer();
            case ClientUpdatePacketId.PlayerDeath:
                return new PacketDataCollection<GenericClientData>();
            case ClientUpdatePacketId.PlayerSetting:
                return new PacketDataCollection<ClientPlayerSettingUpdate>();
            case ClientUpdatePacketId.Spectate:
                return new SpectateViewData();
            case ClientUpdatePacketId.SpectateHud:
                return new SpectateHudViewData();
            case ClientUpdatePacketId.SpectateHudWanted:
                return new SpectateHudWantedData();
            case ClientUpdatePacketId.Run:
            case ClientUpdatePacketId.Hunt:
                return new PacketDataCollection<Game.World.RunData>();
            case ClientUpdatePacketId.PictureRequest:
                return new PictureRequest();
            case ClientUpdatePacketId.SettingsAccess:
                return new SettingsAccessData();
            case ClientUpdatePacketId.ServerSettingsUpdated:
                return new ServerSettingsUpdate();
            case ClientUpdatePacketId.ChatMessage:
                return new PacketDataCollection<ChatMessage>();
            case ClientUpdatePacketId.SaveUpdate:
                return new PacketDataCollection<SaveUpdate>();
            case ClientUpdatePacketId.Teleport:
                return new TeleportData();
            case ClientUpdatePacketId.QuestState:
                return new PacketDataCollection<QuestStateData>();
            case ClientUpdatePacketId.QuestRefund:
                return new PacketDataCollection<QuestRefundData>();
            case ClientUpdatePacketId.BossReward:
                return new PacketDataCollection<BossRewardData>();
            case ClientUpdatePacketId.SemiReset:
                return new PacketDataCollection<SemiResetData>();
            case ClientUpdatePacketId.Arena:
                return new PacketDataCollection<ArenaData>();
            case ClientUpdatePacketId.Room:
                return new PacketDataCollection<RoomData>();
            case ClientUpdatePacketId.BossDeath:
                return new PacketDataCollection<BossDeathData>();
            case ClientUpdatePacketId.BossJoin:
                return new PacketDataCollection<BossJoinData>();
            case ClientUpdatePacketId.History:
                return new PacketDataCollection<HistoryData>();
            case ClientUpdatePacketId.News:
                return new PacketDataCollection<NewsData>();
            case ClientUpdatePacketId.SceneEffect:
                return new PacketDataCollection<SceneEffectData>();
            default:
                return new EmptyData();
        }
    }
}
