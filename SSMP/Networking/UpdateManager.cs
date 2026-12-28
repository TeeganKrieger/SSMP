// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-19: Traffic counters, bounded send thread shutdown and no timeout after a process-wide stall
// 2026-12-22: A packet that cannot be built is dropped instead of blocking all later packets
// 2026-12-22: Optional network simulator, fragments with headers, sequence numbers on all transports
// 2026-12-22 to 2026-12-23: Queue lost data for resend and apply receive ordering to drop old or repeated data
// 2026-12-23: Numbering can continue or restart when a connection is replaced
// 2026-12-27: More time without data while a connection over Steam is being set up

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using SSMP.Util;
using SSMP.Logging;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;
using SSMP.Networking.Transport.Common;

namespace SSMP.Networking;

/// <summary>
/// Class that manages sending the update packet. Has a simple congestion avoidance system to
/// avoid flooding the channel.
/// </summary>
internal abstract class UpdateManager<TOutgoing, TPacketId>
    where TOutgoing : UpdatePacket<TPacketId>, new()
    where TPacketId : Enum {
    /// <summary>
    /// The time in milliseconds to disconnect after not receiving any updates.
    /// </summary>
    private const int ConnectionTimeout = 5000;

    /// <summary>
    /// The same while a connection over Steam is being set up. Steam looks for a way between the two players when the
    /// first packet is sent, and only relays when it finds no direct one: that takes 4 seconds at best and often more
    /// than 5. Until then nothing arrives, on either end.
    /// </summary>
    public const int SteamSetupTimeout = 30000;

    /// <summary>
    /// Whether the connection is still being set up: before the server has let the player in.
    /// </summary>
    public bool IsSettingUp { get; set; }

    private int TimeoutMillis =>
        IsSettingUp && _transportSender is (IReliableTransport or IReliableTransportClient)
            ? SteamSetupTimeout
            : ConnectionTimeout;

    /// <summary>
    /// The MTU (maximum transfer unit) to use to send packets with. If the length of a packet exceeds this, we break
    /// it up into smaller packets before sending. This ensures that we control the breaking of packets in most
    /// cases and do not rely on smaller network devices for the breaking up as this could impact performance.
    /// This size is lower than the limit for DTLS packets, since there is a slight DTLS overhead for packets.
    /// </summary>
    private const int PacketMtu = 1200;

    /// <summary>
    /// Threshold for sequence number wrap-around detection.
    /// </summary>
    private const ushort SequenceWrapThreshold = 32768;

    /// <summary>
    /// The RTT tracker for measuring round-trip times.
    /// Lazily initialized only when transport requires sequencing.
    /// </summary>
    private RttTracker? _rttTracker;

    /// <summary>
    /// The reliability manager for packet loss detection and resending.
    /// Lazily initialized only when transport requires reliability.
    /// </summary>
    private ReliabilityManager<TOutgoing, TPacketId>? _reliabilityManager;

    /// <summary>
    /// The UDP congestion manager instance. Null if congestion management is disabled.
    /// Lazily initialized only when transport requires sequencing.
    /// </summary>
    private CongestionManager<TOutgoing, TPacketId>? _congestionManager;

    /// <summary>
    /// List containing sequence numbers that have been received within the ACK window.
    /// Uses linear lookups which is faster than HashSet for small collections (N=64).
    /// Lazily initialized only when transport requires sequencing.
    /// </summary>
    private List<ushort>? _receivedSequences;

    /// <summary>The order of what arrives on this connection.</summary>
    private readonly ReceiveOrder _receiveOrder = new();

    /// <summary>Data of lost packets that waits to be sent again; guarded by <see cref="Lock"/>.</summary>
    protected readonly List<UpdatePacket<TPacketId>.ResendEntry> ResendQueue = new();

    private int _fragmentedMessages;

    /// <summary>
    /// Thread for running the precise send loop.
    /// Replaces System.Timers.Timer for better consistency and reduced jitter.
    /// </summary>
    private Thread? _sendThread;

    /// <summary>
    /// Cancellation token source to stop the send loop safely.
    /// </summary>
    private CancellationTokenSource? _cancellationTokenSource;

    /// <summary>
    /// The timestamp of the last received packet.
    /// Used to check for connection timeouts.
    /// </summary>
    private DateTime _lastReceiveTime;

    /// <summary>When the last packet was handled, not only received.</summary>
    private DateTime _lastPacketTime = DateTime.UtcNow;

    /// <summary>
    /// Whether the remote end started to count anew after a pause. Without a pause, packets numbered low are only late:
    /// Steam delivers what it held back during the set-up in a burst and out of order.
    /// </summary>
    public bool StartedAnew { get; private set; }

    /// <summary>To call with the number of each packet before it is handled.</summary>
    public void NoteSequence(ushort sequence) {
        if (IsFromNewStart(sequence) && (DateTime.UtcNow - _lastPacketTime).TotalMilliseconds > 1000) {
            StartedAnew = true;
        }
    }

    /// <summary>
    /// Cached capability: whether the transport requires application-level sequencing.
    /// </summary>
    private bool _requiresSequencing = true;

    /// <summary>
    /// The last sent sequence number.
    /// </summary>
    private ushort _localSequence;

    /// <summary>
    /// The last received sequence number.
    /// </summary>
    private ushort _remoteSequence;

    /// <summary>The first packet sets the remote sequence: the other end may number on from an old
    /// connection.</summary>
    private bool _receivedAny;

    /// <summary>
    /// Whether this update manager is actually updating and sending packets.
    /// </summary>
    private bool _isUpdating;

    /// <summary>
    /// The transport sender instance to use to send packets.
    /// Can be either IEncryptedTransport (client-side) or IEncryptedTransportClient (server-side).
    /// </summary>
    private volatile object? _transportSender;

    /// <summary>
    /// The current update packet being assembled. Protected for subclass access.
    /// </summary>
    protected TOutgoing CurrentUpdatePacket { get; private set; }

    /// <summary>
    /// Lock object for synchronizing packet assembly. Protected for subclass access.
    /// </summary>
    protected object Lock { get; } = new();

    /// <summary>
    /// Lock object for serializing all transport writes to prevent concurrent/parallel socket writes.
    /// </summary>
    private readonly object _transportSendLock = new();

    /// <summary>
    /// Whether the transport requires application-level reliability. Protected for subclass access.
    /// </summary>
    protected bool RequiresReliability { get; private set; } = true;

    /// <summary>
    /// Gets or sets the transport for client-side communication.
    /// Captures transport capabilities when set.
    /// </summary>
    public IEncryptedTransport? Transport {
        set {
            _transportSender = value;
            if (value == null) return;

            _requiresSequencing = value.RequiresSequencing;
            RequiresReliability = value.RequiresReliability;
            InitializeManagersIfNeeded();
        }
    }

    /// <summary>
    /// Sets the transport client for server-side communication.
    /// Captures transport capabilities when set.
    /// </summary>
    public IEncryptedTransportClient? TransportClient {
        set {
            _transportSender = value;
            if (value == null) return;

            _requiresSequencing = value.RequiresSequencing;
            RequiresReliability = value.RequiresReliability;
            InitializeManagersIfNeeded();
        }
    }

    /// <summary>
    /// Lazily initializes managers only when the transport requires them.
    /// RttTracker is always initialized for ping display, even for Steam.
    /// </summary>
    private void InitializeManagersIfNeeded() {
        // Always initialize RTT tracker for ping display (all transports)
        _rttTracker ??= new RttTracker();

        if (_requiresSequencing) {
            _receivedSequences ??= [];
            _congestionManager ??= new CongestionManager<TOutgoing, TPacketId>(this, _rttTracker);
        }

        if (RequiresReliability) {
            _reliabilityManager ??= new ReliabilityManager<TOutgoing, TPacketId>(this, _rttTracker);
        }
    }

    /// <summary>
    /// The current send rate in milliseconds between sending packets.
    /// </summary>
    public int CurrentSendRate { get; set; } = CongestionManager<TOutgoing, TPacketId>.HighSendRate;

    /// <summary>
    /// Moving average of round trip time (RTT) between sending and receiving a packet.
    /// Works for all transports including Steam.
    /// </summary>
    public int AverageRtt => _rttTracker != null ? (int) System.Math.Round(_rttTracker.AverageRtt) : 0;

    /// <summary>
    /// Traffic counters of this connection. Sent datagrams are counted here, received data is counted by the owner
    /// of this update manager.
    /// </summary>
    public NetStats Stats { get; } = new();

    /// <summary>
    /// Mark that data from the remote end arrived, which resets the connection timeout. Called as soon as data is
    /// received, before it is processed, so a stall in processing (e.g. the server's processing thread being busy)
    /// does not time out connections that are still sending.
    /// </summary>
    public void MarkDataReceived() {
        _lastReceiveTime = DateTime.UtcNow;
    }

    /// <summary>
    /// The packet IDs of entity data in outgoing packets, for counting entity update packets in <see cref="Stats"/>.
    /// </summary>
    protected virtual TPacketId[] EntityPacketIds => [];

    /// <summary>
    /// Event that is called when the client times out.
    /// </summary>
    public event Action? TimeoutEvent;

    /// <summary>
    /// Action to enqueue a packet for chunked sending.
    /// </summary>
    public Action<Packet.Packet>? EnqueueChunkPacketAction { get; set; }

    /// <summary>
    /// Enqueues a packet to be sent reliably as a chunk to the destination.
    /// </summary>
    /// <param name="packet">The packet to send.</param>
    public void SendChunkPacket(Packet.Packet packet) => EnqueueChunkPacketAction?.Invoke(packet);

    /// <summary>
    /// Construct the update manager with a UDP socket.
    /// </summary>
    protected UpdateManager() {
        CurrentUpdatePacket = new TOutgoing();
    }

    /// <summary>
    /// Start the update manager. This will start the send thread and heartbeat timer.
    /// </summary>
    public void StartUpdates() {
        _lastReceiveTime = DateTime.UtcNow;

        _cancellationTokenSource = new CancellationTokenSource();
        _sendThread = new Thread(SendLoop) {
            IsBackground = true,
            Name = "SSMP Send Loop",
            Priority = ThreadPriority.Normal
        };
        _sendThread.Start();
        _isUpdating = true;
    }

    /// <summary>
    /// Whether a packet numbered like this is from a remote end that started to count anew: far behind what was
    /// received, and near the start.
    /// </summary>
    public bool IsFromNewStart(ushort sequence) =>
        sequence < 64 && (ushort) (_remoteSequence - sequence) is > 32 and < 65000;

    /// <summary>Number the packets on from where the given manager stopped, so that the other end takes these as
    /// newer than what that one sent.</summary>
    public void ContinueNumbering(UpdateManager<TOutgoing, TPacketId> previous) {
        lock (Lock) {
            _localSequence = previous._localSequence;
        }
    }

    /// <summary>
    /// Stop sending the periodic UDP update packets after sending the current one.
    /// </summary>
    public void StopUpdates() {
        if (!_isUpdating) {
            return;
        }

        _isUpdating = false;

        Logger.Debug("Stopping UDP updates, sending last packet");
        // TODO: Split "flush final packet" from teardown so disconnect/shutdown does not depend on a synchronous
        // TODO: transport write on the caller thread.
        CreateAndSendPacket();
        _cancellationTokenSource?.Cancel();

        lock (Lock) {
            Monitor.PulseAll(Lock);
        }

        // Wait for thread to finish before disposing shared resources
        // Bounded, so that a send blocked in the transport cannot hang a disconnect or the application quit
        if (Thread.CurrentThread != _sendThread && _sendThread != null && !_sendThread.Join(1000)) {
            Logger.Warn("Send thread did not stop within 1 s, continuing");
        }

        _sendThread = null;
        _cancellationTokenSource?.Dispose();
        _cancellationTokenSource = null;
    }

    /// <summary>
    /// Callback method for when a packet is received.
    /// </summary>
    /// <param name="packet">The received packet.</param>
    /// <typeparam name="TIncoming">The type of the incoming packet.</typeparam>
    /// <typeparam name="TOtherPacketId">The packet ID type of the incoming packet.</typeparam>
    public void OnReceivePacket<TIncoming, TOtherPacketId>(TIncoming packet)
        where TIncoming : UpdatePacket<TOtherPacketId>
        where TOtherPacketId : Enum {
        // Reset the connection timeout timer
        _lastReceiveTime = _lastPacketTime = DateTime.UtcNow;

        // Before anything reads the data: drop what arrived before or is out of date
        packet.ApplyOrder(_receiveOrder);

        // For Steam (no sequencing): Estimate RTT by completing the round-trip for last sent sequence.
        // Note: _localSequence is post-incremented after OnSendPacket, so the last sequence
        // that was tracked via OnSendPacket is (_localSequence - 1).
        if (!_requiresSequencing) {
            _rttTracker?.OnAckReceived((ushort) (_localSequence - 1));
            return;
        }

        // Transports requiring sequencing: Handle congestion, sequence tracking, and deduplication
        // Notify RTT tracker and reliability manager of received ACKs
        NotifyAckReceived(packet.Ack);

        // Process ACK field efficiently with cached reference
        var ackField = packet.AckField;
        for (ushort i = 0; i < ConnectionManager.AckSize; i++) {
            if (ackField[i]) {
                var sequenceToCheck = (ushort) (packet.Ack - i - 1);
                NotifyAckReceived(sequenceToCheck);
            }
        }

        _congestionManager?.OnReceivePacket();
        var sequence = packet.Sequence;

        // Add sequence to received set and manage window size
        AddReceivedSequence(sequence);

        if (!_receivedAny || IsSequenceGreaterThan(sequence, _remoteSequence)) {
            _receivedAny = true;
            _remoteSequence = sequence;
        }
    }

    /// <summary>
    /// Creates an update packet with current data and sends it through the transport.
    /// For UDP/HolePunch: handles sequence numbers, ACK fields, and congestion management.
    /// For Steam: bypasses reliability features and sends packet directly.
    /// Automatically fragments packets that exceed MTU size.
    /// </summary>
    private void CreateAndSendPacket() {
        var rawPacket = new Packet.Packet();
        TOutgoing packetToSend;
        ushort sequence;

        lock (Lock) {
            // Also without sequencing: the receiver orders values by it
            sequence = _localSequence++;
            CurrentUpdatePacket.Sequence = sequence;
            // The last packet of a connection takes everything that still waits
            CurrentUpdatePacket.SetWaitingResends(ResendQueue, _isUpdating);

            // Transports requiring sequencing: Configure ACK data
            if (_requiresSequencing) {
                CurrentUpdatePacket.Ack = _remoteSequence;
                // TODO: PopulateAckField is called while Lock is already held and still re-locks internally.
                // TODO: Flatten this re-entrant lock boundary in a dedicated concurrency cleanup pass.
                PopulateAckField();
            }

            try {
                CurrentUpdatePacket.CreatePacket(rawPacket);
            } catch (Exception e) {
                // Keeping the data would make every later packet fail as well, until the connection times out
                Logger.Error($"Failed to create packet, its data is lost: {e}");
                CurrentUpdatePacket = new TOutgoing();
                Monitor.PulseAll(Lock);
                return;
            }

            // Reset the packet by creating a new instance,
            // but keep the original instance for reliability data re-sending
            packetToSend = CurrentUpdatePacket;
            CurrentUpdatePacket = new TOutgoing();

            // Pulse to wake up any threads waiting to set new slice data
            Monitor.PulseAll(Lock);
        }

        // Track send time for RTT measurement (all transports)
        _rttTracker?.OnSendPacket(sequence);

        // Transports requiring sequencing: reliability and sequence increment
        if (_requiresSequencing) {
            if (RequiresReliability) {
                _reliabilityManager!.OnSendPacket(sequence, packetToSend);
            }
        }

        foreach (var entityPacketId in EntityPacketIds) {
            if (packetToSend.TryGetSendingPacketData(entityPacketId, out _)) {
                Stats.AddEntityPacketSent();
                break;
            }
        }

        SendWithFragmentation(rawPacket, packetToSend.ContainsReliableData);
    }

    /// <summary>
    /// Populates the ACK field with acknowledgment bits for recently received packets.
    /// Each bit indicates whether a packet with that sequence number was received.
    /// Only used for UDP/HolePunch transports.
    /// Uses linear search (Contains) which is efficient for small size (N=64).
    /// </summary>
    private void PopulateAckField() {
        var ackField = CurrentUpdatePacket.AckField;

        lock (Lock) {
            for (ushort i = 0; i < ConnectionManager.AckSize; i++) {
                var pastSequence = (ushort) (_remoteSequence - i - 1);
                ackField[i] = _receivedSequences!.Contains(pastSequence);
            }
        }
    }

    /// <summary>
    /// Adds a received sequence number to the tracking set and maintains window size.
    /// Removes sequences outside the ACK window to prevent unbounded growth.
    /// </summary>
    /// <param name="sequence">The sequence number to add.</param>
    private void AddReceivedSequence(ushort sequence) {
        lock (Lock) {
            _receivedSequences!.Add(sequence);

            // Prune sequences outside the ACK window to prevent unbounded growth
            // Keep sequences within (remoteSequence - AckSize) to remoteSequence
            if (_receivedSequences.Count > ConnectionManager.AckSize) {
                var threshold = (ushort) (_remoteSequence - ConnectionManager.AckSize);
                _receivedSequences.RemoveAll(seq =>
                    !IsSequenceGreaterThan(seq, threshold) && seq != _remoteSequence
                );
            }
        }
    }

    /// <summary>
    /// Sends a packet, fragmenting it into smaller chunks if it exceeds the MTU size.
    /// Fragments are sent sequentially to ensure they can be reassembled by the receiver.
    /// Uses CopyTo to avoid an extra full-buffer ToArray() allocation when fragmenting.
    /// </summary>
    /// <param name="packet">The packet to send, which may be fragmented if too large.</param>
    /// <param name="isReliable">Whether the packet data needs to be delivered reliably.</param>
    private void SendWithFragmentation(Packet.Packet packet, bool isReliable) {
        if (packet.Length <= PacketMtu) {
            SendPacket(packet, isReliable);
            return;
        }

        // Copy directly into fragment buffers, avoiding an intermediate ToArray() of the full packet
        const int payload = PacketMtu - FragmentAssembler.HeaderSize;
        var count = (packet.Length + payload - 1) / payload;
        var messageId = (ushort) Interlocked.Increment(ref _fragmentedMessages);

        for (var i = 0; i < count; i++) {
            var offset = i * payload;
            var size = System.Math.Min(packet.Length - offset, payload);
            var fragment = FragmentAssembler.CreateFragment(packet, messageId, i, count, offset, size);
            SendPacket(new Packet.Packet(fragment), isReliable);
        }
    }

    /// <summary>
    /// Notifies RTT tracker and reliability manager that an ACK was received for the given sequence.
    /// </summary>
    /// <param name="sequence">The acknowledged sequence number.</param>
    private void NotifyAckReceived(ushort sequence) {
        _rttTracker?.OnAckReceived(sequence);
        _reliabilityManager?.OnAckReceived(sequence);
    }

    /// <summary>
    /// Resets the update manager state, clearing queues and sequences.
    /// </summary>
    public void Reset() {
        StopUpdates();

        lock (Lock) {
            _receivedSequences?.Clear();
            _localSequence = 0;
            _remoteSequence = 0;
            _receivedAny = false;
            _receiveOrder.Reset();
            ResendQueue.Clear();
            CurrentUpdatePacket = new TOutgoing();

            _rttTracker?.Reset();

            if (RequiresReliability && _rttTracker != null) {
                _reliabilityManager = new ReliabilityManager<TOutgoing, TPacketId>(this, _rttTracker);
            }

            if (_requiresSequencing && _rttTracker != null) {
                _congestionManager = new CongestionManager<TOutgoing, TPacketId>(this, _rttTracker);
            }
        }
    }

    /// <summary>
    /// Precision loop running on a dedicated thread to send updates at regular intervals.
    /// Uses ManualResetEventSlim for efficient waiting with cancellation support.
    /// </summary>
    private void SendLoop() {
        var stopwatch = Stopwatch.StartNew();
        var nextSendTime = stopwatch.ElapsedMilliseconds;
        using var waitHandle = new ManualResetEventSlim(false);
        var cts = _cancellationTokenSource;
        if (cts == null) {
            return;
        }

        var token = cts.Token;

        // Safety constant: how many ms can we fall behind before giving up?
        const long maxLagMS = 500;

        // If this loop itself did not run for this long, the whole process was stalled (e.g. a long garbage
        // collection or the machine being overloaded), not the connection
        const long processStallMs = 1000;
        var lastLoopTime = stopwatch.ElapsedMilliseconds;

        while (!token.IsCancellationRequested) {
            try {
                var currentTime = stopwatch.ElapsedMilliseconds;

                // Drift correction: if we fell too far behind (e.g. system freeze), reset to now
                if (currentTime > nextSendTime + maxLagMS) {
                    nextSendTime = currentTime;
                }

                var waitTime = nextSendTime - currentTime;
                if (waitTime > 0) {
                    try {
                        waitHandle.Wait((int) waitTime, token);
                    } catch (OperationCanceledException) {
                        break;
                    }
                }

                // After a process-wide stall the receive threads have not caught up yet, so give the connection the
                // full timeout again instead of timing it out right away
                var loopGap = stopwatch.ElapsedMilliseconds - lastLoopTime;
                lastLoopTime = stopwatch.ElapsedMilliseconds;
                if (loopGap > processStallMs) {
                    _lastReceiveTime = DateTime.UtcNow;
                    TestEventLog.Log("net_loop_stall", ("durationMs", loopGap), ("side", GetType().Name));
                }

                // Check for connection timeout
                // We use DateTime.UtcNow which is consistent with _lastReceiveTime
                if ((DateTime.UtcNow - _lastReceiveTime).TotalMilliseconds > TimeoutMillis) {
                    TimeoutEvent?.Invoke();
                    // We don't break immediately, we might want to let the user decide via the event (e.g. disconnect)
                    // usually the event handler will call Disconnect() which stops updates.
                    // However, we must stop checking to avoid spamming the event in this loop.
                    break;
                }

                // Send Packet
                CreateAndSendPacket();

                // Calculate next target time
                // Add CurrentSendRate to preserve cadence and avoid drift
                nextSendTime += CurrentSendRate;
            } catch (Exception e) {
                Logger.Error($"Critical error in SendLoop: {e}");
                // If an error occurs, we still advance the target time to maintain cadence.
                nextSendTime += CurrentSendRate;
            }
        }
    }

    /// <summary>
    /// Check whether the first given sequence number is greater than the second given sequence number.
    /// Accounts for sequence number wrap-around, by inverse comparison if differences are larger than half
    /// of the sequence number space.
    /// </summary>
    /// <param name="sequence1">The first sequence number to compare.</param>
    /// <param name="sequence2">The second sequence number to compare.</param>
    /// <returns>True if the first sequence number is greater than the second sequence number.</returns>
    private static bool IsSequenceGreaterThan(ushort sequence1, ushort sequence2) {
        return (sequence1 > sequence2 && sequence1 - sequence2 <= SequenceWrapThreshold) ||
               (sequence1 < sequence2 && sequence2 - sequence1 > SequenceWrapThreshold);
    }

    /// <summary>
    /// Resend the given packet that was (supposedly) lost by adding data that needs to be reliable to the
    /// current update packet.
    /// </summary>
    /// <param name="lostPacket">The packet instance that was lost.</param>
    public abstract void ResendReliableData(TOutgoing lostPacket);

    /// <summary>
    /// Sends the given packet over the corresponding medium.
    /// </summary>
    /// <param name="packet">The raw packet instance.</param>
    /// <param name="isReliable">Whether the packet contains reliable data.</param>
    private void SendPacket(Packet.Packet packet, bool isReliable) {
        var buffer = packet.ToArray();
        var length = buffer.Length;

        Stats.AddSent(length);

        // The last packet of a connection that stops goes out directly: the transport is closed right after it
        var simulation = NetworkSimulator.Active;
        if (simulation != null && _isUpdating && Simulate(simulation, _transportSender, buffer, isReliable)) {
            return;
        }

        Write(buffer, isReliable);
    }

    /// <summary>
    /// Whether this update manager is sending.
    /// </summary>
    protected bool IsUpdating => _isUpdating;

    /// <summary>
    /// Give a datagram to the network simulator. Only the server's side does that.
    /// </summary>
    /// <returns>Whether the simulator took it.</returns>
    protected virtual bool Simulate(
        NetworkSimulator.Simulation simulation,
        object? transport,
        byte[] buffer,
        bool isReliable
    ) => false;

    /// <summary>
    /// Write a datagram to the transport.
    /// </summary>
    protected void Write(byte[] buffer, bool isReliable) {
        var length = buffer.Length;

        lock (_transportSendLock) {
            switch (_transportSender) {
                case IReliableTransport reliableTransport when isReliable:
                    reliableTransport.SendReliable(buffer, 0, length);
                    break;

                case IEncryptedTransport transport:
                    transport.Send(buffer, 0, length);
                    break;

                case IReliableTransportClient reliableTransportClient when isReliable:
                    reliableTransportClient.SendReliable(buffer, 0, length);
                    break;

                case IEncryptedTransportClient transportClient:
                    transportClient.Send(buffer, 0, length);
                    break;
            }
        }
    }

    /// <summary>
    /// Set (non-collection) addon data to be networked for the addon with the given ID.
    /// </summary>
    /// <param name="addonId">The ID of the addon.</param>
    /// <param name="packetId">The ID of the packet data.</param>
    /// <param name="packetIdSize">The size of the packet ID space.</param>
    /// <param name="packetData">The packet data to send.</param>
    public void SetAddonData(
        byte addonId,
        byte packetId,
        byte packetIdSize,
        IPacketData packetData
    ) {
        lock (Lock) {
            Packet.Packet.ValidateSize(packetData);
            var addonPacketData = GetOrCreateAddonPacketData(addonId, packetIdSize);
            addonPacketData.PacketData[packetId] = packetData;
        }
    }

    /// <summary>
    /// Set addon data as a collection to be networked for the addon with the given ID.
    /// </summary>
    /// <param name="addonId">The ID of the addon.</param>
    /// <param name="packetId">The ID of the packet data.</param>
    /// <param name="packetIdSize">The size of the packet ID space.</param>
    /// <param name="packetData">The packet data to send.</param>
    /// <typeparam name="TPacketData">The type of the packet data in the collection.</typeparam>
    /// <exception cref="InvalidOperationException">Thrown if the packet data could not be added.</exception>
    public void SetAddonDataAsCollection<TPacketData>(
        byte addonId,
        byte packetId,
        byte packetIdSize,
        TPacketData packetData
    ) where TPacketData : IPacketData, new() {
        lock (Lock) {
            var addonPacketData = GetOrCreateAddonPacketData(addonId, packetIdSize);
            var isNew = false;

            if (!addonPacketData.PacketData.TryGetValue(packetId, out var existingPacketData)) {
                existingPacketData = new PacketDataCollection<TPacketData>();
                addonPacketData.PacketData[packetId] = existingPacketData;
                isNew = true;
            }

            if (existingPacketData is not RawPacketDataCollection existingDataCollection) {
                throw new InvalidOperationException("Could not add addon data with existing non-collection data");
            }

            var previousCount = existingDataCollection.DataInstances.Count;
            if (packetData is RawPacketDataCollection packetDataAsCollection) {
                existingDataCollection.DataInstances.AddRange(packetDataAsCollection.DataInstances);
            } else {
                existingDataCollection.DataInstances.Add(packetData);
            }

            try {
                Packet.Packet.ValidateSize(existingPacketData);
            } catch {
                var addedCount = existingDataCollection.DataInstances.Count - previousCount;
                if (addedCount > 0) {
                    existingDataCollection.DataInstances.RemoveRange(previousCount, addedCount);
                }

                if (isNew) {
                    addonPacketData.PacketData.Remove(packetId);
                }

                throw;
            }
        }
    }

    /// <summary>
    /// Either get or create an AddonPacketData instance for the given addon.
    /// </summary>
    /// <param name="addonId">The ID of the addon.</param>
    /// <param name="packetIdSize">The size of the packet ID space.</param>
    /// <returns>The addon packet data instance.</returns>
    private AddonPacketData GetOrCreateAddonPacketData(byte addonId, byte packetIdSize) {
        if (CurrentUpdatePacket.TryGetSendingAddonPacketData(addonId, out var addonPacketData)) {
            return addonPacketData;
        }

        addonPacketData = new AddonPacketData(packetIdSize);
        CurrentUpdatePacket.SetSendingAddonPacketData(addonId, addonPacketData);
        return addonPacketData;
    }

    /// <summary>
    /// Sends a slice packet immediately, bypassing the gameplay send loop.
    /// </summary>
    protected void SendSlicePacket(TOutgoing slicePacket) {
        var rawPacket = new Packet.Packet();
        lock (Lock) {
            slicePacket.Sequence = _localSequence;

            if (_requiresSequencing) {
                slicePacket.Ack = _remoteSequence;

                var ackField = slicePacket.AckField;
                for (ushort i = 0; i < ConnectionManager.AckSize; i++) {
                    var pastSequence = (ushort) (_remoteSequence - i - 1);
                    ackField[i] = _receivedSequences!.Contains(pastSequence);
                }
            }

            try {
                slicePacket.CreatePacket(rawPacket);
            } catch (Exception e) {
                Logger.Error($"Failed to create slice packet: {e}");
                return;
            }

            _localSequence++;
        }

        SendPacket(rawPacket, slicePacket.ContainsReliableData);
    }
}
