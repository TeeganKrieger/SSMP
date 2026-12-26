// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SSMP.Logging;
using SSMP.Networking;
using SSMP.Networking.Server;
using SSMP.Util;

namespace SSMP.Game.Server;

/// <summary>
/// Logs the server-side test event <c>net_stats</c> every few seconds while the server runs: per connected player the
/// RTT and traffic rates of that connection. Runs on a thread pool timer and does not touch Unity types.
/// </summary>
internal class ServerNetStatsReporter {
    /// <summary>
    /// The interval between events in milliseconds.
    /// </summary>
    private const int IntervalMs = 5000;

    /// <summary>
    /// Function returning the connected players.
    /// </summary>
    private readonly Func<IEnumerable<ServerPlayerData>> _getPlayers;

    /// <summary>
    /// Function returning the update manager of a player, or null.
    /// </summary>
    private readonly Func<ushort, ServerUpdateManager?> _getUpdateManager;

    /// <summary>
    /// Function returning the number of entities the server stores for a scene.
    /// </summary>
    private readonly Func<string, int> _countSceneEntities;

    /// <summary>
    /// Lock for the timer and the previous snapshots.
    /// </summary>
    private readonly object _lock = new();

    /// <summary>
    /// The previous snapshot per update manager, for computing rates.
    /// </summary>
    private readonly Dictionary<ServerUpdateManager, (NetStats.Snapshot Snapshot, DateTime Time)> _previous = new();

    /// <summary>
    /// The timer, or null if not running.
    /// </summary>
    private Timer? _timer;

    public ServerNetStatsReporter(
        Func<IEnumerable<ServerPlayerData>> getPlayers,
        Func<ushort, ServerUpdateManager?> getUpdateManager,
        Func<string, int> countSceneEntities
    ) {
        _getPlayers = getPlayers;
        _getUpdateManager = getUpdateManager;
        _countSceneEntities = countSceneEntities;
    }

    /// <summary>
    /// Start logging periodically.
    /// </summary>
    public void Start() {
        lock (_lock) {
            _timer?.Dispose();
            _previous.Clear();
            _timer = new Timer(_ => Report(), null, IntervalMs, IntervalMs);
        }
    }

    /// <summary>
    /// Stop logging.
    /// </summary>
    public void Stop() {
        lock (_lock) {
            _timer?.Dispose();
            _timer = null;
            _previous.Clear();
        }
    }

    /// <summary>
    /// Log the <c>net_stats</c> event for the current state.
    /// </summary>
    private void Report() {
        try {
            lock (_lock) {
                if (_timer == null) {
                    return;
                }

                var now = DateTime.UtcNow;
                var seen = new HashSet<ServerUpdateManager>();
                var clients = new List<object>();

                foreach (var player in _getPlayers().OrderBy(p => p.Id)) {
                    var updateManager = _getUpdateManager(player.Id);
                    if (updateManager == null) {
                        continue;
                    }

                    seen.Add(updateManager);

                    var snapshot = updateManager.Stats.GetSnapshot();
                    var rates = _previous.TryGetValue(updateManager, out var previous)
                        ? snapshot.RatesSince(previous.Snapshot, (now - previous.Time).TotalSeconds)
                        : null;
                    _previous[updateManager] = (snapshot, now);

                    clients.Add(new {
                        id = player.Id,
                        name = player.Username,
                        scene = player.CurrentScene,
                        isSceneHost = player.IsSceneHost,
                        rtt = updateManager.AverageRtt,
                        pktIn = rates?.PktIn,
                        pktOut = rates?.PktOut,
                        bytesIn = rates?.BytesIn,
                        bytesOut = rates?.BytesOut,
                        entityIn = rates?.EntityIn,
                        entityOut = rates?.EntityOut,
                        delayed = updateManager.Stats.SimulatedDelayed,
                        dropped = updateManager.Stats.SimulatedDropped,
                        sceneEntities = string.IsNullOrEmpty(player.CurrentScene)
                            ? 0
                            : _countSceneEntities(player.CurrentScene)
                    });
                }

                foreach (var gone in _previous.Keys.Where(k => !seen.Contains(k)).ToList()) {
                    _previous.Remove(gone);
                }

                TestEventLog.Log(
                    "net_stats",
                    ("role", "server"),
                    ("players", clients.Count),
                    ("clients", clients)
                );
            }
        } catch (Exception e) {
            Logger.Debug($"Could not report server net stats: {e.Message}");
        }
    }
}
