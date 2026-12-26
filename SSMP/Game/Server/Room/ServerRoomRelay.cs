// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;

namespace SSMP.Game.Server.Room;

/// <summary>
/// Relays the room data between the players of a scene. What a later entrant needs, they ask the scene host for; only
/// the extra scenes that are loaded in a room with players and the doors of the maze are kept, as those are needed
/// before the entrant is in it. Everybody is also told the session's number and the round of each room, from which
/// every game derives the same chance (see <see cref="RoomRounds"/>).
/// Contains no Unity or game code.
/// </summary>
internal class ServerRoomRelay {
    private readonly NetServer _netServer;
    private readonly Func<ushort, ServerPlayerData?> _getPlayer;
    private readonly Func<IEnumerable<ServerPlayerData>> _getPlayers;

    /// <summary>The loaded extra scenes: room and loader to loader path and loaded scene.</summary>
    private readonly Dictionary<(string Scene, string Loader), RoomData> _loaded = new();

    private readonly RoomRounds _rounds = new();
    private int _session;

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
        _loaded.Clear();
        _rounds.Clear();
        _session = new Random().Next();
        packetManager.RegisterServerUpdatePacketHandler<RoomData>(ServerUpdatePacketId.Room, OnRoomData);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.Room);
    }

    /// <summary>Tell a player who connects what is loaded where.</summary>
    public void OnPlayerConnect(ServerUpdateManager updateManager) {
        foreach (var data in _loaded.Values) updateManager.AddRoomData(data);
        foreach (var message in _rounds.Messages(_session)) {
            updateManager.AddRoomData(new RoomData { Kind = RoomDataKind.Seed, Payload = message });
        }
    }

    public void OnEnterScene(ushort id, string scene) => Tell(_rounds.Enter(id, scene));

    public void OnDisconnect(ushort id) => Tell(_rounds.Leave(id));

    private void Tell(IReadOnlyList<string> scenes) {
        if (scenes.Count == 0) return;

        foreach (var message in _rounds.Messages(_session, scenes)) {
            var data = new RoomData { Kind = RoomDataKind.Seed, Payload = message };
            foreach (var player in _getPlayers()) {
                _netServer.GetUpdateManagerForClient(player.Id)?.AddRoomData(data);
            }
        }
    }

    public void OnSceneEmpty(string scene) {
        var keys = _loaded.Keys.Where(k => k.Scene == scene).ToList();
        if (keys.Count == 0) return;

        foreach (var key in keys) _loaded.Remove(key);

        var forgotten = new RoomData { Kind = RoomDataKind.Forgotten, Scene = scene };
        foreach (var player in _getPlayers()) {
            _netServer.GetUpdateManagerForClient(player.Id)?.AddRoomData(forgotten);
        }
    }

    private void OnLoaded(ServerPlayerData player, RoomData data) {
        var separator = data.Payload.IndexOf('|');
        if (separator <= 0) return;

        var key = (data.Scene, data.Payload.Substring(0, separator));
        // The first word counts until the scene host says another
        if (_loaded.TryGetValue(key, out var old) && (!player.IsSceneHost || old.Payload == data.Payload)) return;

        _loaded[key] = data;
        var loaded = data.Payload.Substring(separator + 1);
        if (loaded.Length > 0) _rounds.Loaded(data.Scene, loaded);
        foreach (var other in _getPlayers()) {
            if (other.Id != player.Id) _netServer.GetUpdateManagerForClient(other.Id)?.AddRoomData(data);
        }
    }

    /// <summary>
    /// The doors of the first one in a room of the Mist count while anybody is in it, but doors without a right one
    /// (a player without the needolin) give way to doors with one.
    /// </summary>
    private void OnMaze(ServerPlayerData player, RoomData data) {
        var offer = MazeRoom.Parse(data.Payload);
        if (offer == null) return;

        var key = (data.Scene, "maze");
        if (_loaded.TryGetValue(key, out var first) &&
            (!offer.HasCorrect || MazeRoom.Parse(first.Payload)?.HasCorrect == true)) {
            if (first.Payload != data.Payload) {
                _netServer.GetUpdateManagerForClient(player.Id)?.AddRoomData(first);
            }

            return;
        }

        // Also back to who said it: it follows its own doors when it comes back while others are still there
        _loaded[key] = data;
        foreach (var other in _getPlayers()) _netServer.GetUpdateManagerForClient(other.Id)?.AddRoomData(data);
    }

    private void OnRoomData(ushort id, RoomData data) {
        var player = _getPlayer(id);
        if (player == null || string.IsNullOrEmpty(data.Scene)) return;

        // The players of the ending are in no scene during its cutscenes, the receivers sort it out
        if (data.Kind == RoomDataKind.Ending) {
            foreach (var other in _getPlayers()) {
                if (other.Id != id) _netServer.GetUpdateManagerForClient(other.Id)?.AddRoomData(data);
            }

            return;
        }

        if (player.ViewedScene != data.Scene) return;
        // A spectator only asks how the room is, and says nothing about it
        if (player.IsSpectating && data.Kind != RoomDataKind.StateRequest) return;
        if (data.Kind == RoomDataKind.Loaded) {
            OnLoaded(player, data);
            return;
        }

        if (data.Kind == RoomDataKind.Maze) {
            OnMaze(player, data);
            return;
        }

        // Only the server says these
        if (data.Kind is RoomDataKind.Forgotten or RoomDataKind.Seed) return;
        // Only the scene host says how the room is
        if (data.Kind == RoomDataKind.State && !player.IsSceneHost) return;

        foreach (var other in _getPlayers()) {
            if (other.Id == id || other.ViewedScene != data.Scene) continue;
            if (data.Kind == RoomDataKind.StateRequest && !other.IsSceneHost) continue;

            _netServer.GetUpdateManagerForClient(other.Id)?.AddRoomData(data);
        }
    }
}
