using System;
using System.Collections.Generic;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;

namespace SSMP.Game.Server.Room;

/// <summary>
/// Relays the room data between the players of a scene. Nothing is stored: what a later entrant needs, she asks the
/// scene host for. Contains no Unity or game code.
/// </summary>
internal class ServerRoomRelay {
    private readonly NetServer _netServer;
    private readonly Func<ushort, ServerPlayerData?> _getPlayer;
    private readonly Func<IEnumerable<ServerPlayerData>> _getPlayers;

    public ServerRoomRelay(
        NetServer netServer,
        Func<ushort, ServerPlayerData?> getPlayer,
        Func<IEnumerable<ServerPlayerData>> getPlayers
    ) {
        _netServer = netServer;
        _getPlayer = getPlayer;
        _getPlayers = getPlayers;
    }

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterServerUpdatePacketHandler<RoomData>(ServerUpdatePacketId.Room, OnRoomData);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.Room);
    }

    private void OnRoomData(ushort id, RoomData data) {
        var player = _getPlayer(id);
        if (player == null || string.IsNullOrEmpty(data.Scene) || player.CurrentScene != data.Scene) return;
        // Only the scene host says how the room is
        if (data.Kind == RoomDataKind.State && !player.IsSceneHost) return;

        foreach (var other in _getPlayers()) {
            if (other.Id == id || other.CurrentScene != data.Scene) continue;
            if (data.Kind == RoomDataKind.StateRequest && !other.IsSceneHost) continue;

            _netServer.GetUpdateManagerForClient(other.Id)?.AddRoomData(data);
        }
    }
}
