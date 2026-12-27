// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changed 2026-12-27: who watches in a boss fight gets the watched player's display too.

using System.Collections.Generic;
using System.Linq;
using SSMP.Math;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Util;

namespace SSMP.Game.Server;

/// <summary>
/// Players who watch others anywhere in the world. For everything that counts players they are in no room: they are
/// never scene host and keep no room, fight or arena going.
/// </summary>
internal abstract partial class ServerManager {
    private void OnSpectate(ushort id, SpectateData data) {
        if (!_playerData.TryGetValue(id, out var playerData)) return;

        // Not active with a target: only the display, for who watches in a boss fight
        WatchDisplay(playerData, !data.Active && data.HasTarget && data.Target != id ? data.Target : null);
        if (!data.Active) {
            if (!playerData.IsSpectating) return;

            playerData.IsSpectating = false;
            playerData.SpectateTarget = null;
            playerData.WatchedScene = "";
            UpdateHudWanted();
            TestEventLog.Log("spectator", ("player", playerData.Username), ("watching", false));
            return;
        }

        if (!playerData.IsSpectating) {
            StartSpectating(playerData);
        }

        var target = data.HasTarget && data.Target != id && SeesOnMap(id, data.Target) ? data.Target : (ushort?) null;
        var newTarget = target != playerData.SpectateTarget;
        playerData.SpectateTarget = target;
        if (newTarget && target is { } watched) {
            TellSpectator(playerData, watched);
            if (_playerData.TryGetValue(watched, out var other) && other.Hud is { } hud) {
                SendHud(id, watched, hud);
            }
        }

        if (newTarget) UpdateHudWanted();

        // In a match only the rooms of the own team are shown, and the room where the own cocoon lies
        var loaded = !Worlds.InMatch || (target is { } shown
            ? _playerData.TryGetValue(shown, out var seen) && seen.CurrentScene == data.Loaded
            : !data.HasTarget && Worlds.IsOwnCocoonIn(id, data.Loaded))
            ? data.Loaded
            : "";
        var newLoad = data.Load != playerData.SpectateLoad || loaded != playerData.WatchedScene;
        playerData.SpectateLoad = data.Load;
        playerData.WatchedScene = loaded;
        if (newLoad && loaded.Length > 0 && data.NeedsRoom) SendWatchedRoom(playerData);
    }

    private void WatchDisplay(ServerPlayerData watcher, ushort? target) {
        if (target is { } asked && !SeesOnMap(watcher.Id, asked)) target = null;
        if (watcher.DisplayTarget == target) return;

        watcher.DisplayTarget = target;
        TestEventLog.Log("watch_display", ("player", watcher.Username), ("target", target ?? 0));
        if (target is { } watched && _playerData.TryGetValue(watched, out var other) && other.Hud is { } hud) {
            SendHud(watcher.Id, watched, hud);
        }

        UpdateHudWanted();
    }

    private static bool Watches(ServerPlayerData watcher, ushort id) =>
        watcher.IsSpectating && watcher.SpectateTarget == id || watcher.DisplayTarget == id;

    /// <summary>The player leaves their room as on a way out of it.</summary>
    private void StartSpectating(ServerPlayerData playerData) {
        var scene = playerData.CurrentScene;
        var wasSceneHost = playerData.IsSceneHost;
        playerData.IsSpectating = true;
        playerData.SpectateTarget = null;
        playerData.WatchedScene = "";
        playerData.SpectateLoad = 0;
        TestEventLog.Log("spectator", ("player", playerData.Username), ("watching", true), ("scene", scene));
        if (scene.Length == 0) return;

        // Unlike a player who walks out, this one is still standing in the room with its enemies
        if (FullSynchronisation && wasSceneHost) {
            NetServer.GetUpdateManagerForClient(playerData.Id)
                ?.SetSceneHostTransfer(scene, GetNextSceneHostEpoch(scene), demote: true);
        }

        HandlePlayerLeaveScene(playerData.Id, false, false, scene);
        playerData.IsSceneHost = false;

        try {
            PlayerLeaveSceneEvent?.Invoke(playerData);
        } catch (System.Exception e) {
            Logging.Logger.Error($"Exception thrown while invoking PlayerLeaveScene event:\n{e}");
        }
    }

    /// <summary>Stop whoever watches somebody they may not see any more (the sides of a match).</summary>
    private void CheckWatched() {
        foreach (var spectator in _playerData.Values) {
            if (spectator.SpectateTarget is not { } target || SeesOnMap(spectator.Id, target)) continue;

            spectator.SpectateTarget = null;
            spectator.WatchedScene = "";
        }

        UpdateHudWanted();
    }

    /// <summary>
    /// Ask those who are watched for their display, and tell those who are not any more to stop.
    /// </summary>
    private void UpdateHudWanted() {
        foreach (var (id, playerData) in _playerData) {
            var wanted = _playerData.Values.Any(p => Watches(p, id));
            if (wanted == playerData.IsHudWanted) continue;

            playerData.IsHudWanted = wanted;
            playerData.Hud = null;
            NetServer.GetUpdateManagerForClient(id)?.SetPacketData(
                ClientUpdatePacketId.SpectateHudWanted, new SpectateHudWantedData { Wanted = wanted }
            );
        }
    }

    /// <summary>The display of a watched player goes to those who watch them, and nobody else.</summary>
    private void OnSpectateHud(ushort id, SpectateHudData data) {
        if (!_playerData.TryGetValue(id, out var playerData) || !playerData.IsHudWanted) return;

        playerData.Hud = data.Values;
        foreach (var (key, spectator) in _playerData) {
            if (Watches(spectator, id)) SendHud(key, id, data.Values);
        }
    }

    private void SendHud(ushort spectator, ushort target, HudValues values) =>
        NetServer.GetUpdateManagerForClient(spectator)?.SetPacketData(
            ClientUpdatePacketId.SpectateHud, new SpectateHudViewData { Target = target, Values = values }
        );

    /// <summary>Who and what is in the room that a spectator has just loaded.</summary>
    private void SendWatchedRoom(ServerPlayerData spectator) {
        var scene = spectator.WatchedScene;
        var players = _playerData.Values
            .Where(p => p.Id != spectator.Id && p.CurrentScene == scene)
            .Select(p => new ClientPlayerEnterScene {
                Id = p.Id,
                Position = p.Position ?? Vector2.Zero,
                Scale = p.Scale,
                AnimationClipId = p.AnimationId
            })
            .ToList();
        var spawns = new List<EntitySpawn>();
        var updates = new List<EntityUpdate>();
        var reliableUpdates = new List<ReliableEntityUpdate>();
        if (FullSynchronisation) {
            CollectSceneEntities(scene, spectator.Id, spawns, updates, reliableUpdates);
        }

        NetServer.GetUpdateManagerForClient(spectator.Id)?.AddPlayerAlreadyInSceneData(
            players, spawns, updates, reliableUpdates, false, _sceneHostEpochs.GetOrAdd(scene, 0u), scene
        );

        if (FullSynchronisation) {
            ArenaManager.OnPlayerEnterScene(spectator);
        }
    }

    /// <summary>The players who watch the given room without being in it.</summary>
    private IEnumerable<KeyValuePair<ushort, ServerPlayerData>> GetSpectatorsOf(ushort except, string scene) =>
        _playerData.Where(p => p.Key != except && p.Value.IsSpectating && scene.Length > 0 &&
                               p.Value.WatchedScene == scene);

    private void SendEnterToSpectators(ServerPlayerData playerData) {
        foreach (var (key, _) in GetSpectatorsOf(playerData.Id, playerData.CurrentScene)) {
            NetServer.GetUpdateManagerForClient(key)?.AddPlayerEnterSceneData(
                playerData.Id, playerData.Position ?? Vector2.Zero, playerData.Scale, playerData.AnimationId
            );
        }
    }

    /// <summary>A player changed rooms or left: tell those who watch them.</summary>
    private void TellSpectators(ushort target) {
        foreach (var spectator in _playerData.Values) {
            if (spectator.IsSpectating && spectator.SpectateTarget == target) TellSpectator(spectator, target);
        }
    }

    private void TellSpectator(ServerPlayerData spectator, ushort target) {
        var found = _playerData.TryGetValue(target, out var watched);
        NetServer.GetUpdateManagerForClient(spectator.Id)?.SetPacketData(
            ClientUpdatePacketId.Spectate,
            new SpectateViewData {
                Target = target,
                Scene = found ? watched!.CurrentScene : "",
                Visit = found ? watched!.SceneVisit : (ushort) 0
            }
        );
    }
}
