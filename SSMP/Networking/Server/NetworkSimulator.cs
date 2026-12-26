// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using SSMP.Logging;
using SSMP.Util;

namespace SSMP.Networking.Server;

/// <summary>
/// A bad connection on purpose, for testing with high ping (see docs/network-simulator.md): delay, jitter, loss,
/// duplicates and reordering on the datagrams between the server and its clients, below everything that SSMP does
/// itself. Off unless switched on at runtime and never saved: <see cref="Active"/> is null then, and the network code
/// does nothing else than check that.
/// </summary>
internal static class NetworkSimulator {
    /// <summary>The most a datagram is held back, in milliseconds.</summary>
    public const int MaxDelay = 2000;

    /// <summary>The most datagrams that wait at a time.</summary>
    public const int MaxQueued = 8192;

    /// <summary>How long a reordered datagram is held back beyond its delay, so that later ones overtake it.</summary>
    private const int ReorderHold = 40;

    public const string Usage =
        "/netsim <delay ms> [jitter ms] [loss %] [duplicate %] [reorder %] [in|out|both] [client <id>] [local], " +
        "/netsim off, /netsim status";

    private static readonly object Lock = new();

    private static volatile Simulation? _active;

    /// <summary>
    /// Whether the client with the given ID is the player who hosts in this game. Null on a dedicated server.
    /// </summary>
    public static Func<ushort, bool>? IsHostPlayer { get; set; }

    /// <summary>The running simulation, or null when it is off.</summary>
    public static Simulation? Active => _active;

    /// <summary>Raised when it is switched on, changed or off by a command, with a line for the players.</summary>
    public static event Action<string>? Changed;

    /// <summary>
    /// Run what follows <c>/netsim</c>, for the command and for test tools. Returns the answer.
    /// </summary>
    /// <param name="arguments">For example "80 20 2", "100 0 5 out client 1", "off" or "status".</param>
    public static string Run(string arguments) {
        var args = (arguments ?? "").Split([' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(a => a.ToLowerInvariant()).ToArray();
        if (args.Length == 0 || args[0] == "status") return Status();

        if (args[0] == "off") {
            if (!Reset()) return "Network simulation is off";

            Announce("off", "Network simulation switched off");
            return "Network simulation off";
        }

        var numbers = new double[5];
        var count = 0;
        while (count < args.Length && count < numbers.Length &&
               double.TryParse(args[count], NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) {
            // Also false for NaN
            if (!(number >= 0)) return $"Usage: {Usage}";

            numbers[count++] = number;
        }

        if (count == 0) return $"Usage: {Usage}";

        bool inbound = true, outbound = true, local = false;
        var client = -1;
        for (var i = count; i < args.Length; i++) {
            switch (args[i]) {
                case "in":
                    outbound = false;
                    break;
                case "out":
                    inbound = false;
                    break;
                case "both":
                    break;
                case "local":
                    local = true;
                    break;
                case "client" when i + 1 < args.Length && ushort.TryParse(args[i + 1], out var id):
                    client = id;
                    i++;
                    break;
                default:
                    return $"Usage: {Usage}";
            }
        }

        var rule = new Rule {
            Delay = (int) System.Math.Min(numbers[0], MaxDelay),
            Jitter = (int) System.Math.Min(numbers[1], MaxDelay),
            Loss = System.Math.Min(numbers[2], 100),
            Duplicate = System.Math.Min(numbers[3], 100),
            Reorder = System.Math.Min(numbers[4], 100),
            IncludeLocal = local
        };
        if (numbers[0] > MaxDelay || numbers[1] > MaxDelay) {
            Logger.Warn($"Network simulation: delay and jitter are limited to {MaxDelay} ms");
        }

        lock (Lock) {
            var simulation = _active ?? new Simulation();
            if (inbound) simulation.SetRule(true, client, rule);
            if (outbound) simulation.SetRule(false, client, rule);
            _active = simulation;
        }

        var target = client < 0 ? local ? "all players and the host" : "all players but the host" : $"client {client}";
        var direction = inbound && outbound ? "both ways" : inbound ? "to the server" : "from the server";
        var text = $"{rule} {direction} for {target}";
        Announce(text, $"Network simulation on: {text}");
        return $"Network simulation on: {text}";
    }

    public static string Status() {
        var simulation = _active;
        return simulation == null ? "Network simulation is off" : $"Network simulation: {simulation.Describe()}";
    }

    /// <summary>
    /// Switch off without telling anybody (the server stops). What waits is sent at once, or thrown away.
    /// </summary>
    /// <returns>Whether it was on.</returns>
    public static bool Reset(bool discard = false) {
        Simulation? simulation;
        lock (Lock) {
            simulation = _active;
            _active = null;
        }

        simulation?.Stop(discard);
        return simulation != null;
    }

    private static void Announce(string state, string message) {
        TestEventLog.Log("netsim_changed", ("on", state != "off"), ("settings", state));
        try {
            Changed?.Invoke(message);
        } catch (Exception e) {
            Logger.Warn($"Could not announce the network simulation: {e.Message}");
        }
    }

    internal struct Rule {
        public int Delay;
        public int Jitter;
        public double Loss;
        public double Duplicate;
        public double Reorder;
        public bool IncludeLocal;

        public bool IsClean => Delay == 0 && Jitter == 0 && Loss <= 0 && Duplicate <= 0 && Reorder <= 0;

        public override string ToString() => string.Format(
            CultureInfo.InvariantCulture, "delay {0} ms, jitter {1} ms, loss {2}%, duplicates {3}%, reordered {4}%",
            Delay, Jitter, Loss, Duplicate, Reorder
        );
    }

    /// <summary>One connection of the server.</summary>
    private class Link {
        public bool Closed;

        /// <summary>When the last datagram of each direction (in, out) is due, to keep their order.</summary>
        public long LastIn;

        public long LastOut;
    }

    private class Item {
        public long Due;
        public long Order;
        public Link Link = null!;
        public Action<byte[]> Deliver = null!;
        public byte[] Data = null!;
    }

    internal class Simulation {
        private readonly object _lock = new();

        private readonly SortedSet<Item> _queue = new(Comparer<Item>.Create(
            (a, b) => a.Due != b.Due ? a.Due.CompareTo(b.Due) : a.Order.CompareTo(b.Order)
        ));

        private readonly ConditionalWeakTable<object, Link> _links = new();

        /// <summary>Rules by direction (inbound or not) and client ID, -1 for all.</summary>
        private readonly Dictionary<(bool Inbound, int Client), Rule> _rules = new();

        private readonly Random _random = new();

        private readonly Stopwatch _time = Stopwatch.StartNew();

        private readonly Thread _thread;

        private long _order;

        private bool _stopped;

        private long _nextFullLog;

        public Simulation() {
            _thread = new Thread(Loop) { IsBackground = true, Name = "SSMP Network Simulator" };
            _thread.Start();
        }

        public void SetRule(bool inbound, int client, Rule rule) {
            lock (_lock) _rules[(inbound, client)] = rule;
        }

        public string Describe() {
            lock (_lock) {
                var rules = _rules.OrderBy(r => r.Key.Client).ThenBy(r => !r.Key.Inbound).Select(r =>
                    $"{(r.Key.Inbound ? "in" : "out")} " +
                    $"{(r.Key.Client < 0 ? r.Value.IncludeLocal ? "all+host" : "all" : $"client {r.Key.Client}")}: " +
                    r.Value
                );
                return $"{string.Join("; ", rules)}; {_queue.Count} waiting";
            }
        }

        /// <summary>
        /// Take over a datagram. The data is copied.
        /// </summary>
        /// <param name="connection">What identifies the connection.</param>
        /// <param name="inbound">Whether it was received by the server.</param>
        /// <param name="client">The ID of the client, or -1 while it has none.</param>
        /// <param name="local">Whether it is the connection of the hosting player.</param>
        /// <param name="guaranteed">Whether the transport promised to deliver it, so that it may only be late.</param>
        /// <param name="stats">The counters of the connection, if it has any yet.</param>
        /// <param name="buffer">The datagram, of which <paramref name="length"/> bytes count.</param>
        /// <param name="length">The length of the datagram.</param>
        /// <param name="deliver">What gets it on its way, on another thread.</param>
        /// <returns>False if the simulation does not touch it, so the caller goes on as usual.</returns>
        public bool Take(
            object connection,
            bool inbound,
            int client,
            bool local,
            bool guaranteed,
            NetStats? stats,
            byte[] buffer,
            int length,
            Action<byte[]> deliver
        ) {
            var link = _links.GetValue(connection, _ => new Link());

            lock (_lock) {
                if (_stopped) return false;
                if (link.Closed) return true;

                // A rule for this client counts also if it is the host's
                if (!(client >= 0 && _rules.TryGetValue((inbound, client), out var rule)) &&
                    !(_rules.TryGetValue((inbound, -1), out rule) && (!local || rule.IncludeLocal))) {
                    rule = default;
                }

                var now = _time.ElapsedMilliseconds;
                var last = inbound ? link.LastIn : link.LastOut;
                // Nothing to do, and nothing of before that this one could overtake
                if (rule.IsClean && last <= now) return false;

                if (!guaranteed && Chance(rule.Loss)) {
                    stats?.AddSimulatedDropped();
                    return true;
                }

                var copies = !guaranteed && Chance(rule.Duplicate) ? 2 : 1;
                for (var i = 0; i < copies; i++) {
                    if (_queue.Count >= MaxQueued) {
                        LogFull(now);
                        // What has to arrive goes past the queue
                        if (guaranteed) return false;

                        stats?.AddSimulatedDropped();
                        continue;
                    }

                    var delay = rule.Delay + _random.Next(-rule.Jitter, rule.Jitter + 1);
                    delay = System.Math.Max(0, System.Math.Min(delay, MaxDelay));
                    var reorder = !guaranteed && Chance(rule.Reorder);
                    var due = now + delay + (reorder ? ReorderHold : 0);
                    if (!reorder) {
                        // Jitter alone does not change the order
                        due = System.Math.Max(due, inbound ? link.LastIn : link.LastOut);
                        if (inbound) link.LastIn = due;
                        else link.LastOut = due;
                    }

                    if (due > now) stats?.AddSimulatedDelayed();

                    var data = new byte[length];
                    Array.Copy(buffer, 0, data, 0, length);
                    _queue.Add(new Item { Due = due, Order = _order++, Link = link, Data = data, Deliver = deliver });
                }

                Monitor.PulseAll(_lock);
            }

            return true;
        }

        /// <summary>The connection is gone: what waits for it, or still arrives for it, is dropped.</summary>
        public void Close(object connection) {
            var link = _links.GetValue(connection, _ => new Link());
            lock (_lock) {
                link.Closed = true;
                _queue.RemoveWhere(item => item.Link == link);
            }
        }

        public void Stop(bool discard) {
            lock (_lock) {
                _stopped = true;
                if (discard) _queue.Clear();
                Monitor.PulseAll(_lock);
            }

            if (Thread.CurrentThread != _thread && !_thread.Join(1000)) {
                Logger.Warn("Network simulator thread did not stop within 1 s");
            }
        }

        private bool Chance(double percent) => percent > 0 && _random.NextDouble() * 100 < percent;

        private void LogFull(long now) {
            if (now < _nextFullLog) return;

            _nextFullLog = now + 5000;
            Logger.Warn($"Network simulation: {MaxQueued} datagrams are waiting, the rest is dropped");
        }

        private void Loop() {
            while (true) {
                Item item;
                lock (_lock) {
                    while (true) {
                        if (_queue.Count == 0) {
                            if (_stopped) return;

                            Monitor.Wait(_lock);
                            continue;
                        }

                        item = _queue.Min!;
                        var wait = item.Due - _time.ElapsedMilliseconds;
                        // Switched off: the rest goes out now, in order
                        if (wait <= 0 || _stopped) break;

                        Monitor.Wait(_lock, (int) wait);
                    }

                    _queue.Remove(item);
                }

                try {
                    item.Deliver(item.Data);
                } catch (Exception e) {
                    Logger.Debug($"Network simulation: could not deliver a datagram: {e.Message}");
                }
            }
        }
    }
}
