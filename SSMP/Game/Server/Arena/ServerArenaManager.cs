// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;
using SSMP.Util;

namespace SSMP.Game.Server.Arena;

/// <summary>
/// Server side of the arena synchronisation: keeps the state of the arenas of each scene as the scene host reports it
/// (given to every player who enters the scene, so also after a respawn and to a new scene host), relays start
/// requests to the scene host and keeps which players are inside a running fight. A scene that empties is forgotten,
/// because the game resets it. Contains no Unity or game code.
/// </summary>
internal class ServerArenaManager {
    private readonly ServerManager _serverManager;
    private readonly NetServer _netServer;
    private readonly Func<ushort, ServerPlayerData?> _getPlayer;
    private readonly Func<IEnumerable<ServerPlayerData>> _getPlayers;

    private readonly object _lock = new();

    /// <summary>Scene to (kind, key) to the latest state.</summary>
    private readonly Dictionary<string, Dictionary<(ArenaDataKind, string), ArenaData>> _states = new();

    /// <summary>Scene to (player, arena key) to membership.</summary>
    private readonly Dictionary<string, Dictionary<(ushort, string), ArenaMemberState>> _members = new();

    private uint _sequence;

    /// <summary>Manhunt: who is inside which boss area, and what that shuts for the hunters.</summary>
    public ServerHuntArenas Hunt { get; } = new();

    /// <summary>
    /// Raised (with the scene name) when the membership of a scene changed. For server code such as the death modes.
    /// </summary>
    public event Action<string>? MembershipChanged;

    public ServerArenaManager(
        ServerManager serverManager,
        NetServer netServer,
        Func<ushort, ServerPlayerData?> getPlayer,
        Func<IEnumerable<ServerPlayerData>> getPlayers
    ) {
        _serverManager = serverManager;
        _netServer = netServer;
        _getPlayer = getPlayer;
        _getPlayers = getPlayers;

        _serverManager.ServerShutdownEvent += Reset;
    }

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterServerUpdatePacketHandler<ArenaData>(ServerUpdatePacketId.Arena, OnArenaData);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.Arena);
    }

    /// <summary>
    /// The membership of the players in the running fights of a scene (per player and arena).
    /// </summary>
    public IReadOnlyList<(ushort PlayerId, string Arena, ArenaMemberState State)> GetMembership(string scene) {
        var result = new List<(ushort, string, ArenaMemberState)>();
        lock (_lock) {
            if (_members.TryGetValue(scene, out var members)) {
                foreach (var pair in members) {
                    result.Add((pair.Key.Item1, pair.Key.Item2, pair.Value));
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Whether the scene host reported a running battle or a closed arena gate in the scene.
    /// </summary>
    public bool IsRunning(string scene) {
        lock (_lock) {
            if (!_states.TryGetValue(scene, out var states)) return false;

            foreach (var state in states.Values) {
                if (state.Kind == ArenaDataKind.Gate
                        ? (ArenaGateState) state.State == ArenaGateState.Closed
                        : state.Kind == ArenaDataKind.Battle &&
                          (ArenaPhase) state.State is ArenaPhase.Locked or ArenaPhase.Started) {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Whether the battle with the given key was reported as completed.
    /// </summary>
    public bool IsCompleted(string scene, string key) {
        lock (_lock) {
            return _states.TryGetValue(scene, out var states) &&
                   states.TryGetValue((ArenaDataKind.Battle, key), out var state) &&
                   (ArenaPhase) state.State == ArenaPhase.Completed;
        }
    }

    /// <summary>
    /// Forget the arenas of an occupied scene (states may go back afterwards) and tell its players to forget them.
    /// They report nothing until they load the scene again, which is up to the caller.
    /// </summary>
    public void ResetScene(string scene) {
        lock (_lock) {
            _states.Remove(scene);
            _members.Remove(scene);

            var reset = new ArenaData { Kind = ArenaDataKind.Reset, Scene = scene, Sequence = ++_sequence };
            foreach (var player in _getPlayers()) {
                if (player.ViewedScene == scene) {
                    _netServer.GetUpdateManagerForClient(player.Id)?.AddArenaData(reset);
                }
            }

            TestEventLog.Log("arena_scene_reset", ("scene", scene), ("seq", reset.Sequence));
        }

        MembershipChanged?.Invoke(scene);
    }

    /// <summary>
    /// Send the stored arena states of a scene to a player who entered it.
    /// </summary>
    public void OnPlayerEnterScene(ServerPlayerData player) {
        lock (_lock) {
            if (!_states.TryGetValue(player.ViewedScene, out var states)) {
                return;
            }

            var updateManager = _netServer.GetUpdateManagerForClient(player.Id);
            foreach (var state in states.Values) {
                updateManager?.AddArenaData(state);
                TestEventLog.Log(
                    "arena_state_stored_sent",
                    ("player", player.Username), ("scene", state.Scene), ("kind", state.Kind.ToString()),
                    ("key", state.Key), ("state", state.State), ("wave", state.Wave), ("seq", state.Sequence)
                );
            }
        }
    }

    /// <summary>
    /// A player left a scene (transition, death respawn elsewhere, disconnect).
    /// </summary>
    public void OnPlayerLeaveScene(ushort id, string scene, bool sceneEmpty) {
        Hunt.Leave(id, scene);
        var changed = false;
        lock (_lock) {
            if (sceneEmpty) {
                if (_states.Remove(scene)) {
                    TestEventLog.Log("arena_scene_cleared", ("scene", scene));
                }

                changed = _members.Remove(scene);
            } else if (_members.TryGetValue(scene, out var members)) {
                var keys = new List<(ushort, string)>();
                foreach (var key in members.Keys) {
                    if (key.Item1 == id) {
                        keys.Add(key);
                    }
                }

                foreach (var key in keys) {
                    members.Remove(key);
                    changed = true;
                }
            }
        }

        if (changed) {
            MembershipChanged?.Invoke(scene);
        }
    }

    internal void Reset() {
        lock (_lock) {
            _states.Clear();
            _members.Clear();
            Hunt.Reset();
        }
    }

    private void OnArenaData(ushort id, ArenaData data) {
        var player = _getPlayer(id);
        if (player == null || string.IsNullOrEmpty(player.CurrentScene) || player.CurrentScene != data.Scene) {
            // Sent for a scene the player has left meanwhile
            return;
        }

        // Manhunt: a hunter starts no fight and is no fighter of one
        if (data.Kind is ArenaDataKind.StartRequest or ArenaDataKind.Membership && Hunt.IsHunter(id)) return;

        switch (data.Kind) {
            case ArenaDataKind.HuntPresence:
                if (data.State == 2) Hunt.NoteUnknownArea(player.CurrentScene);
                else Hunt.Report(id, player.CurrentScene, data.State != 0);
                break;
            case ArenaDataKind.Battle:
            case ArenaDataKind.Gate:
            case ArenaDataKind.Broken:
            case ArenaDataKind.DeadBossGate:
            case ArenaDataKind.FightStarted:
                if (player.IsSceneHost) {
                    StoreAndRelay(player, data);
                }

                break;
            case ArenaDataKind.FinalParry:
                // The question goes from the scene host to the room, the answer back to them
                foreach (var other in _getPlayers()) {
                    if (other.Id != id && other.CurrentScene == player.CurrentScene &&
                        (player.IsSceneHost || other.IsSceneHost)) {
                        _netServer.GetUpdateManagerForClient(other.Id)?.AddArenaData(data);
                    }
                }

                break;
            case ArenaDataKind.StartRequest:
                foreach (var other in _getPlayers()) {
                    if (other.Id != id && other.IsSceneHost && other.CurrentScene == player.CurrentScene) {
                        _netServer.GetUpdateManagerForClient(other.Id)?.AddArenaData(data);
                        TestEventLog.Log(
                            "arena_start_relayed",
                            ("from", player.Username), ("to", other.Username), ("scene", data.Scene), ("key", data.Key)
                        );
                    }
                }

                break;
            case ArenaDataKind.Membership:
                lock (_lock) {
                    if (!_members.TryGetValue(player.CurrentScene, out var members)) {
                        _members[player.CurrentScene] = members = new();
                    }

                    if ((ArenaMemberState) data.State == ArenaMemberState.None) {
                        members.Remove((id, data.Key));
                    } else {
                        members[(id, data.Key)] = (ArenaMemberState) data.State;
                    }
                }

                TestEventLog.Log(
                    "arena_member",
                    ("player", player.Username), ("scene", data.Scene), ("key", data.Key),
                    ("state", ((ArenaMemberState) data.State).ToString())
                );
                MembershipChanged?.Invoke(player.CurrentScene);
                break;
        }
    }

    private void StoreAndRelay(ServerPlayerData host, ArenaData data) {
        lock (_lock) {
            if (!_states.TryGetValue(data.Scene, out var states)) {
                _states[data.Scene] = states = new();
            }

            var key = (data.Kind, data.Key);
            // A battle only moves forward while the scene lives (a fresh scene host starts below the stored state)
            if (data.Kind == ArenaDataKind.Battle && states.TryGetValue(key, out var stored) &&
                (data.State < stored.State || data.State == stored.State && data.Wave < stored.Wave)) {
                return;
            }

            var state = data.Clone();
            state.Sequence = ++_sequence;
            states[key] = state;

            TestEventLog.Log(
                "arena_server_state",
                ("scene", state.Scene), ("kind", state.Kind.ToString()), ("key", state.Key), ("state", state.State),
                ("wave", state.Wave), ("seq", state.Sequence), ("from", host.Username)
            );

            foreach (var other in _getPlayers()) {
                if (other.Id != host.Id && other.ViewedScene == host.CurrentScene) {
                    _netServer.GetUpdateManagerForClient(other.Id)?.AddArenaData(state);
                }
            }
        }
    }
}
