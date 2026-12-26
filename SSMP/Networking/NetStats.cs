// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Threading;

namespace SSMP.Networking;

/// <summary>
/// Thread safe running totals of network traffic for a single connection, used for the <c>net_stats</c> test event
/// and the <c>/netstats</c> command. Only counts, so the overhead is a few interlocked increments per datagram.
/// </summary>
internal class NetStats {
    /// <summary>
    /// Total number of datagrams sent.
    /// </summary>
    private long _packetsSent;

    /// <summary>
    /// Total number of bytes sent.
    /// </summary>
    private long _bytesSent;

    /// <summary>
    /// Total number of update packets received.
    /// </summary>
    private long _packetsReceived;

    /// <summary>
    /// Total number of bytes received.
    /// </summary>
    private long _bytesReceived;

    /// <summary>
    /// Total number of sent update packets that contained entity data.
    /// </summary>
    private long _entityPacketsSent;

    /// <summary>
    /// Total number of received update packets that contained entity data.
    /// </summary>
    private long _entityPacketsReceived;

    /// <summary>
    /// Record a sent datagram.
    /// </summary>
    /// <param name="bytes">The number of bytes sent.</param>
    private long _simulatedDelayed;

    private long _simulatedDropped;

    /// <summary>Datagrams that the network simulator held back, both directions.</summary>
    public long SimulatedDelayed => Interlocked.Read(ref _simulatedDelayed);

    /// <summary>Datagrams that the network simulator dropped, both directions.</summary>
    public long SimulatedDropped => Interlocked.Read(ref _simulatedDropped);

    public void AddSimulatedDelayed() => Interlocked.Increment(ref _simulatedDelayed);

    public void AddSimulatedDropped() => Interlocked.Increment(ref _simulatedDropped);

    public void AddSent(int bytes) {
        Interlocked.Increment(ref _packetsSent);
        Interlocked.Add(ref _bytesSent, bytes);
    }

    /// <summary>
    /// Record a sent update packet that contained entity data.
    /// </summary>
    public void AddEntityPacketSent() {
        Interlocked.Increment(ref _entityPacketsSent);
    }

    /// <summary>
    /// Record received bytes.
    /// </summary>
    /// <param name="bytes">The number of bytes received.</param>
    public void AddReceivedBytes(int bytes) {
        Interlocked.Add(ref _bytesReceived, bytes);
    }

    /// <summary>
    /// Record a received update packet.
    /// </summary>
    /// <param name="containsEntityData">Whether the packet contained entity data.</param>
    public void AddReceivedPacket(bool containsEntityData) {
        Interlocked.Increment(ref _packetsReceived);
        if (containsEntityData) {
            Interlocked.Increment(ref _entityPacketsReceived);
        }
    }

    /// <summary>
    /// Get the current totals.
    /// </summary>
    /// <returns>A snapshot of the totals.</returns>
    public Snapshot GetSnapshot() {
        return new Snapshot(
            Interlocked.Read(ref _packetsSent),
            Interlocked.Read(ref _bytesSent),
            Interlocked.Read(ref _packetsReceived),
            Interlocked.Read(ref _bytesReceived),
            Interlocked.Read(ref _entityPacketsSent),
            Interlocked.Read(ref _entityPacketsReceived)
        );
    }

    /// <summary>
    /// Immutable totals of a <see cref="NetStats"/> instance at one moment.
    /// </summary>
    internal readonly struct Snapshot {
        /// <summary>Total datagrams sent.</summary>
        public long PacketsSent { get; }

        /// <summary>Total bytes sent.</summary>
        public long BytesSent { get; }

        /// <summary>Total update packets received.</summary>
        public long PacketsReceived { get; }

        /// <summary>Total bytes received.</summary>
        public long BytesReceived { get; }

        /// <summary>Total sent update packets with entity data.</summary>
        public long EntityPacketsSent { get; }

        /// <summary>Total received update packets with entity data.</summary>
        public long EntityPacketsReceived { get; }

        /// <summary>
        /// Create a snapshot with the given totals.
        /// </summary>
        public Snapshot(
            long packetsSent,
            long bytesSent,
            long packetsReceived,
            long bytesReceived,
            long entityPacketsSent,
            long entityPacketsReceived
        ) {
            PacketsSent = packetsSent;
            BytesSent = bytesSent;
            PacketsReceived = packetsReceived;
            BytesReceived = bytesReceived;
            EntityPacketsSent = entityPacketsSent;
            EntityPacketsReceived = entityPacketsReceived;
        }

        /// <summary>
        /// Compute the per second rates between an earlier snapshot and this one as a JSON friendly object.
        /// </summary>
        /// <param name="previous">The earlier snapshot.</param>
        /// <param name="seconds">The seconds between the snapshots.</param>
        /// <returns>An object with pktIn, pktOut, bytesIn, bytesOut, entityIn and entityOut per second.</returns>
        public Rates RatesSince(Snapshot previous, double seconds) {
            if (seconds <= 0) {
                seconds = 1;
            }

            return new Rates {
                PktIn = Round((PacketsReceived - previous.PacketsReceived) / seconds),
                PktOut = Round((PacketsSent - previous.PacketsSent) / seconds),
                BytesIn = Round((BytesReceived - previous.BytesReceived) / seconds),
                BytesOut = Round((BytesSent - previous.BytesSent) / seconds),
                EntityIn = Round((EntityPacketsReceived - previous.EntityPacketsReceived) / seconds),
                EntityOut = Round((EntityPacketsSent - previous.EntityPacketsSent) / seconds)
            };
        }

        /// <summary>
        /// Round a rate to one decimal.
        /// </summary>
        private static double Round(double value) => System.Math.Round(System.Math.Max(0, value), 1);
    }

    /// <summary>
    /// Per second traffic rates. Property names are serialized as is in the test events.
    /// </summary>
    internal class Rates {
        /// <summary>Update packets received per second.</summary>
        public double PktIn { get; init; }

        /// <summary>Datagrams sent per second.</summary>
        public double PktOut { get; init; }

        /// <summary>Bytes received per second.</summary>
        public double BytesIn { get; init; }

        /// <summary>Bytes sent per second.</summary>
        public double BytesOut { get; init; }

        /// <summary>Update packets with entity data received per second.</summary>
        public double EntityIn { get; init; }

        /// <summary>Update packets with entity data sent per second.</summary>
        public double EntityOut { get; init; }
    }
}
