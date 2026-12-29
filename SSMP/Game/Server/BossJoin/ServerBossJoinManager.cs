// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;
using SSMP.Util;

namespace SSMP.Game.Server.BossJoin;

/// <summary>
/// Server side of joining a running boss fight: tells the players of a scene that a fight runs there and checks a
/// request to join it. Separate from <c>/tp</c>, which stays as it is. Contains no Unity or game code.
/// </summary>
internal class ServerBossJoinManager {
    private readonly NetServer _netServer;
    private readonly ServerSettings _settings;
    private readonly ServerFightTracker _tracker;
    private readonly Func<IEnumerable<ServerPlayerData>> _getPlayers;
    private readonly Func<ushort, string, bool> _isLockedOut;
    private readonly Func<ushort, bool> _isOut;

    private uint _sequence;

    /// <summary>Whether a player carries a cocoon (Steel Soul): no way to skip the walk.</summary>
    public Func<ushort, bool> IsCarrying = _ => false;

    public ServerBossJoinManager(
        NetServer netServer,
        ServerSettings settings,
        ServerFightTracker tracker,
        Func<IEnumerable<ServerPlayerData>> getPlayers,
        Func<ushort, string, bool> isLockedOut,
        Func<ushort, bool> isOut
    ) {
        _netServer = netServer;
        _settings = settings;
        _tracker = tracker;
        _getPlayers = getPlayers;
        _isLockedOut = isLockedOut;
        _isOut = isOut;

        _tracker.FightChanged += Broadcast;
        _tracker.Heard += Refresh;
    }

    /// <summary>What each player was last told: the scene, whether a fight runs and whether they are alone in it.</summary>
    private readonly ConcurrentDictionary<ushort, (string Scene, bool Running, bool Alone)> _told = new();

    /// <summary>Tell those for whom there is now somebody to join, or nobody any more.</summary>
    private void Refresh(string scene) {
        foreach (var player in _getPlayers()) {
            if (player.CurrentScene != scene || !_told.TryGetValue(player.Id, out var told) || told.Scene != scene ||
                !told.Running || !_tracker.IsFightRunning(scene)) continue;

            if (told.Alone != IsAlone(scene, player.Id)) SendState(player, scene);
        }
    }

    private bool IsAlone(string scene, ushort id) => !_tracker.HasOtherFighter(scene, id);

    /// <summary>Whether nobody is brought into a fight now, whatever the setting says (a match).</summary>
    public Func<bool>? IsOff;

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterServerUpdatePacketHandler<BossJoinData>(ServerUpdatePacketId.BossJoin, OnData);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.BossJoin);
    }

    public void OnPlayerEnterScene(ServerPlayerData player) {
        if (_tracker.IsFightRunning(player.CurrentScene)) {
            SendState(player, player.CurrentScene);
        }
    }

    private void OnData(ushort id, BossJoinData data) {
        var player = _getPlayers().FirstOrDefault(p => p.Id == id);
        if (player == null || string.IsNullOrEmpty(player.CurrentScene) || player.CurrentScene != data.Scene) {
            // Sent for a scene the player has left meanwhile
            if (player != null && data.Kind == BossJoinKind.Request) {
                Refuse(player, data.Scene, Texts.Get("join_fight.refusals.not_in_room"));
            }

            return;
        }

        switch (data.Kind) {
            case BossJoinKind.Report:
                _tracker.OnReport(id, data);
                break;
            case BossJoinKind.Hit:
                _tracker.OnHit(id, data);
                break;
            case BossJoinKind.Busy:
                _tracker.OnBusy(id, data.Scene);
                break;
            case BossJoinKind.Acting:
                if (player.IsSceneHost) _tracker.OnActing(data.Scene);
                break;
            case BossJoinKind.Request:
                OnRequest(player);
                break;
            case BossJoinKind.Boss:
                if (player.IsSceneHost) _tracker.OnBoss(id, data);
                break;
            case BossJoinKind.Awake:
                if (player.IsSceneHost) _tracker.OnAwake(data.Scene);
                break;
            case BossJoinKind.Over:
                if (player.IsSceneHost) _tracker.OnOver(data.Scene);
                break;
        }
    }

    private void OnRequest(ServerPlayerData player) {
        var scene = player.CurrentScene;

        string? reason = null;
        if (_settings.BossJoinMode == (byte) BossJoinMode.Off || IsOff?.Invoke() == true) reason = Texts.Get("join_fight.refusals.turned_off");
        else if (!_tracker.IsFightRunning(scene)) reason = Texts.Get("join_fight.refusals.no_fight");
        else if (IsCarrying(player.Id)) reason = Texts.Get("join_fight.refusals.carrying");
        else if (_isLockedOut(player.Id, scene)) reason = Texts.Get("join_fight.refusals.fell");
        else if (_isOut(player.Id) || _tracker.IsFallen(scene, player.Id)) reason = Texts.Get("join_fight.refusals.already_in");

        if (reason != null) {
            Refuse(player, scene, reason);
            return;
        }

        var players = _getPlayers().ToDictionary(p => p.Id);
        foreach (var id in _tracker.JoinTargets(scene, player.Id)) {
            if (_isOut(id) || !players.TryGetValue(id, out var target)) {
                continue;
            }

            var position = _tracker.GroundedPosition(scene, id) ?? target.Position;
            if (position == null) {
                continue;
            }

            Send(player, new BossJoinData {
                Kind = BossJoinKind.Answer, Scene = scene, Granted = true, HasPosition = true, Position = position,
                Text = target.Username
            });
            TestEventLog.Log(
                "boss_join_granted", ("scene", scene), ("player", player.Username), ("target", target.Username),
                ("to", TestEventLog.Position(scene, position.X, position.Y))
            );
            return;
        }

        Refuse(
            player, scene,
            IsAlone(scene, player.Id)
                ? Texts.Get("join_fight.refusals.nobody_alive")
                : Texts.Get("join_fight.refusals.nobody_at_boss")
        );
    }

    private void Refuse(ServerPlayerData player, string scene, string reason) {
        Send(player, new BossJoinData { Kind = BossJoinKind.Answer, Scene = scene, Text = reason });
        TestEventLog.Log("boss_join_refused", ("scene", scene), ("player", player.Username), ("reason", reason));
    }

    private void Broadcast(string scene) {
        foreach (var player in _getPlayers()) {
            if (player.CurrentScene == scene) {
                SendState(player, scene);
            }
        }
    }

    private void SendState(ServerPlayerData player, string scene) {
        var running = _tracker.IsFightRunning(scene);
        var alone = running && IsAlone(scene, player.Id);
        _told[player.Id] = (scene, running, alone);
        Send(player, new BossJoinData {
            Kind = BossJoinKind.State, Scene = scene,
            Running = running, Open = _tracker.IsOpen(scene),
            Died = _tracker.HasDied(scene, player.Id), Alone = alone
        });
    }

    private void Send(ServerPlayerData player, BossJoinData data) {
        data.Sequence = ++_sequence;
        _netServer.GetUpdateManagerForClient(player.Id)?.AddBossJoinData(data);
    }
}
