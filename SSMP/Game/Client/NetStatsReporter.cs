// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Networking;
using SSMP.Networking.Client;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client;

/// <summary>
/// Logs the client-side test event <c>net_stats</c> every 5 seconds (unscaled) while connected, and writes a summary
/// to the chat for the <c>/netstats</c> command.
/// </summary>
internal class NetStatsReporter {
    /// <summary>
    /// The interval between events in seconds.
    /// </summary>
    private const float IntervalSeconds = 5f;

    /// <summary>
    /// The net client.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// The entity manager, for the number of synced entities and the scene host role.
    /// </summary>
    private readonly EntityManager _entityManager;

    /// <summary>
    /// The remote players known to this client.
    /// </summary>
    private readonly Dictionary<ushort, ClientPlayerData> _playerData;

    /// <summary>
    /// Function returning whether this client also hosts the server.
    /// </summary>
    private readonly Func<bool> _isHosting;

    /// <summary>
    /// Unscaled time of the next periodic event.
    /// </summary>
    private float _nextReport;

    /// <summary>
    /// The snapshot at the previous report, for computing rates.
    /// </summary>
    private NetStats.Snapshot _previous;

    /// <summary>
    /// Unscaled time of <see cref="_previous"/>.
    /// </summary>
    private float _previousTime;

    /// <summary>
    /// Whether <see cref="_previous"/> is valid.
    /// </summary>
    private bool _hasPrevious;

    public NetStatsReporter(
        NetClient netClient,
        EntityManager entityManager,
        Dictionary<ushort, ClientPlayerData> playerData,
        Func<bool> isHosting
    ) {
        _netClient = netClient;
        _entityManager = entityManager;
        _playerData = playerData;
        _isHosting = isHosting;
    }

    /// <summary>
    /// Start the periodic events. Called when connecting.
    /// </summary>
    public void RegisterHooks() {
        _hasPrevious = false;
        _nextReport = Time.unscaledTime + IntervalSeconds;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
    }

    /// <summary>
    /// Stop the periodic events. Called when disconnecting.
    /// </summary>
    public void DeregisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
    }

    /// <summary>
    /// Report periodically while connected.
    /// </summary>
    private void OnUpdate() {
        var now = Time.unscaledTime;
        if (now < _nextReport) {
            return;
        }

        _nextReport = now + IntervalSeconds;

        if (!_netClient.IsConnected) {
            _hasPrevious = false;
            return;
        }

        Report("timer");
    }

    /// <summary>
    /// Log the <c>net_stats</c> event and, for the command, write a summary to the chat.
    /// </summary>
    /// <param name="trigger">"timer" for the periodic event, "command" for the chat command.</param>
    public void Report(string trigger) {
        if (!_netClient.IsConnected) {
            if (trigger == "command") {
                UiManager.InternalChatBox.AddMessage("Not connected to a server");
            }

            return;
        }

        var now = Time.unscaledTime;
        var updateManager = _netClient.UpdateManager;
        var snapshot = updateManager.Stats.GetSnapshot();
        var rates = _hasPrevious ? snapshot.RatesSince(_previous, now - _previousTime) : null;

        // The command does not reset the window of the periodic event, unless there is none yet
        if (trigger == "timer" || !_hasPrevious) {
            _previous = snapshot;
            _previousTime = now;
            _hasPrevious = true;
        }

        var role = _isHosting() ? "host" : "client";
        var rtt = updateManager.AverageRtt;
        var entities = _entityManager.ActiveEntities.Count;
        var players = _playerData.Count + 1;
        var scenePlayers = 1 + _playerData.Values.Count(p => p.IsInLocalScene);
        var scene = SceneManager.GetActiveScene().name;

        TestEventLog.Log(
            "net_stats",
            ("role", role),
            ("trigger", trigger),
            ("rtt", rtt),
            ("pktIn", rates?.PktIn),
            ("pktOut", rates?.PktOut),
            ("bytesIn", rates?.BytesIn),
            ("bytesOut", rates?.BytesOut),
            ("entityIn", rates?.EntityIn),
            ("entityOut", rates?.EntityOut),
            ("scene", scene),
            ("entities", entities),
            ("isSceneHost", _entityManager.IsSceneHost),
            ("players", players),
            ("scenePlayers", scenePlayers),
            ("sendRateMs", updateManager.CurrentSendRate)
        );

        if (trigger != "command") {
            return;
        }

        var chat = UiManager.InternalChatBox;
        chat.AddMessage($"Net stats ({role}): RTT {rtt} ms, send interval {updateManager.CurrentSendRate} ms");
        if (rates != null) {
            chat.AddMessage(
                $"In: {rates.PktIn:0.#} pkt/s, {rates.BytesIn / 1024:0.#} KiB/s, {rates.EntityIn:0.#} entity pkt/s"
            );
            chat.AddMessage(
                $"Out: {rates.PktOut:0.#} pkt/s, {rates.BytesOut / 1024:0.#} KiB/s, {rates.EntityOut:0.#} entity pkt/s"
            );
        } else {
            chat.AddMessage("Rates are available after the first 5 s interval");
        }

        chat.AddMessage(
            $"Scene {scene}: {entities} synced entities, scene host: {_entityManager.IsSceneHost}, " +
            $"players: {scenePlayers} here / {players} total"
        );
    }
}
