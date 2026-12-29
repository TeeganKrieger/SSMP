// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-19: Count received traffic, survive processing errors, report stalls, keep fragments per client
// 2026-12-21: Register an empty handler for the client version to stop a false error on every join
// 2026-12-22: Route arriving data through an optional bad-network simulator
// 2026-12-22 to 2026-12-23: Keep packets that arrive before a client is registered and handle them afterwards
// 2026-12-23: A client that restarts its handshake on a live connection replaces the old one
// 2026-12-24: Added world messages and a client-registered event; plainer unknown-client error text
// 2026-12-27: Steam gets more time to set a connection up; late packets are not taken for a new attempt
// 2026-12-29: The texts that players read come from texts.json

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;
using SSMP.Util;
using SSMP.Game.World;
using SSMP.Api.Server;
using SSMP.Api.Server.Networking;
using SSMP.Logging;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Connection;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Transport.Common;

namespace SSMP.Networking.Server;

/// <summary>
/// Server that manages connection with clients.
/// </summary>
internal class NetServer : INetServer {
    /// <summary>
    /// The time to throttle a client after they were rejected connection in milliseconds.
    /// </summary>
    private const int ThrottleTime = 2500;

    /// <summary>
    /// The packet manager instance.
    /// </summary>
    private readonly PacketManager _packetManager;

    /// <summary>
    /// Underlying encrypted transport server instance.
    /// </summary>
    private IEncryptedTransportServer? _transportServer;

    /// <summary>
    /// Dictionary mapping client IDs to net server clients.
    /// </summary>
    private readonly ConcurrentDictionary<ushort, NetServerClient> _clientsById;

    /// <summary>
    /// Time in milliseconds after which processing a single received datagram counts as a stall.
    /// </summary>
    private const long StallThresholdMs = 1000;

    /// <summary>
    /// <see cref="Stopwatch"/> timestamp at which processing of the current datagram started, or 0 when idle.
    /// </summary>
    private long _processingStartTicks;

    /// <summary>
    /// Description of what the processing thread is handling, for stall reports.
    /// </summary>
    private volatile string _processingActivity = "";

    /// <summary>
    /// Whether the current stall has already been reported by the watchdog.
    /// </summary>
    private volatile bool _stallReported;

    /// <summary>
    /// Timer that checks whether the processing thread is stuck.
    /// </summary>
    private Timer? _stallWatchdog;

    /// <summary>
    /// Dictionary for throttling clients by their endpoint.
    /// Maps endpoint to a stopwatch tracking their last connection attempt.
    /// Steam clients (which return null ThrottleKey) are not throttled.
    /// </summary>
    private readonly ConcurrentDictionary<IPEndPoint, Stopwatch> _throttledClients;

    /// <summary>
    /// Concurrent queue that contains received data from a client ready for processing.
    /// </summary>
    private readonly ConcurrentQueue<ReceivedData> _receivedQueue;

    /// <summary>
    /// Wait handle for inter-thread signaling when new data is ready to be processed.
    /// </summary>
    private readonly AutoResetEvent _processingWaitHandle;

    /// <summary>
    /// Cancellation token source for all threads of the server.
    /// </summary>
    private CancellationTokenSource? _taskTokenSource;

    /// <summary>
    /// Processing thread for handling received data.
    /// </summary>
    private Thread? _processingThread;

    /// <summary>
    /// Event that is called when a client times out.
    /// </summary>
    public event Action<ushort>? ClientTimeoutEvent;

    /// <summary>A client has everything of its login and may send and get world messages. On a sender thread.</summary>
    public event Action<ushort>? ClientRegisteredEvent;

    /// <summary>A message about worlds and characters, on the thread that received it.</summary>
    public event Action<ushort, WorldMessage>? WorldMessageEvent;

    /// <summary>
    /// Event that is called when the server shuts down.
    /// </summary>
    public event Action? ShutdownEvent;

    /// <summary>
    /// Event that is called when a new client wants to connect.
    /// </summary>
    public event Action<NetServerClient, ClientInfo, ServerInfo>? ConnectionRequestEvent;

    /// <inheritdoc />
    public bool IsStarted { get; private set; }

    public NetServer(
        PacketManager packetManager
    ) {
        _packetManager = packetManager;

        _clientsById = new ConcurrentDictionary<ushort, NetServerClient>();
        _throttledClients = new ConcurrentDictionary<IPEndPoint, Stopwatch>();

        _receivedQueue = new ConcurrentQueue<ReceivedData>();

        _processingWaitHandle = new AutoResetEvent(false);
    }

    /// <summary>
    /// Starts the server on the given port.
    /// </summary>
    /// <param name="port">The networking port.</param>
    /// <param name="transportServer">The transport server to use.</param>
    public void Start(int port, IEncryptedTransportServer transportServer) {
        if (transportServer == null) {
            throw new ArgumentNullException(nameof(transportServer));
        }

        if (IsStarted) {
            Stop();
        }

        Logger.Info($"Starting NetServer on port {port}");

        _packetManager.RegisterServerConnectionPacketHandler<ClientInfo>(
            ServerConnectionPacketId.ClientInfo,
            OnClientInfoReceived
        );

        // The version is read from the same packet as the ClientInfo by ServerConnectionManager, which copies it into
        // the ClientInfo before this packet is dispatched. Registering a handler that does nothing prevents the
        // dispatcher from logging an error for the ClientVersion entry of every connection
        _packetManager.RegisterServerConnectionPacketHandler(ServerConnectionPacketId.ClientVersion, _ => { });

        IsStarted = true;

        _transportServer = transportServer;
        _transportServer.Start(port);

        // Create a cancellation token source for the tasks that we are creating
        _taskTokenSource = new CancellationTokenSource();

        // Start a thread for handling the processing of received data
        _processingThread = new Thread(() => StartProcessing(_taskTokenSource.Token)) { IsBackground = true };
        _processingThread.Start();

        _stallWatchdog = new Timer(_ => CheckProcessingStall(), null, 500, 500);

        _transportServer.ClientConnectedEvent += OnClientConnected;
    }

    /// <summary>
    /// Callback when a new client connects via any transport.
    /// Subscribe to the client's data event and enqueue received data.
    /// </summary>
    private void OnClientConnected(IEncryptedTransportClient transportClient) {
        transportClient.DataReceivedEvent += (buffer, length) => {
            var simulation = NetworkSimulator.Active;
            if (simulation != null && SimulateReceive(simulation, transportClient, buffer, length)) {
                return;
            }

            Receive(transportClient, buffer, length);
        };
    }

    /// <summary>
    /// Queue arrived data for processing.
    /// </summary>
    private void Receive(IEncryptedTransportClient transportClient, byte[] buffer, int length) {
        // Reset the timeout of the connection on arrival, independent of how long processing takes
        foreach (var client in _clientsById.Values) {
            if (client.TransportClient == transportClient) {
                client.UpdateManager.MarkDataReceived();
                break;
            }
        }

        _receivedQueue.Enqueue(
            new ReceivedData {
                TransportClient = transportClient,
                Buffer = buffer,
                NumReceived = length
            }
        );
        _processingWaitHandle.Set();
    }

    /// <summary>
    /// Give arrived data to the network simulator, which lets it arrive later or not at all.
    /// </summary>
    /// <returns>Whether the simulator took it.</returns>
    private bool SimulateReceive(
        NetworkSimulator.Simulation simulation,
        IEncryptedTransportClient transportClient,
        byte[] buffer,
        int length
    ) {
        var client = _clientsById.Values.FirstOrDefault(c => c.TransportClient == transportClient);
        var id = client?.Id ?? -1;
        return simulation.Take(
            transportClient, true, id, ServerUpdateManager.IsHostConnection(transportClient, id),
            !transportClient.RequiresReliability, client?.UpdateManager.Stats, buffer, length,
            data => {
                if (IsStarted) {
                    Receive(transportClient, data, data.Length);
                }
            }
        );
    }

    /// <summary>
    /// Starts processing queued network data.
    /// </summary>
    /// <param name="token">The cancellation token for checking whether this task is requested to cancel.</param>
    private void StartProcessing(CancellationToken token) {
        WaitHandle[] waitHandles = [_processingWaitHandle, token.WaitHandle];

        while (!token.IsCancellationRequested) {
            WaitHandle.WaitAny(waitHandles);

            // Process all available items in one go
            while (_receivedQueue.TryDequeue(out var receivedData)) {
                if (token.IsCancellationRequested) break;

                // An exception escaping here would end the processing thread, after which every connection times
                // out at once
                _processingStartTicks = Stopwatch.GetTimestamp();
                try {
                    ProcessReceivedData(receivedData);
                } catch (Exception e) {
                    Logger.Error($"Exception while processing received data:\n{e}");
                } finally {
                    EndProcessingStallCheck();
                }
            }
        }
    }

    /// <summary>
    /// Watchdog: log <c>server_tick_stall</c> (once per stall) while the processing thread has been busy with one
    /// datagram for longer than the threshold. While it is stuck no client data is handled.
    /// </summary>
    private void CheckProcessingStall() {
        try {
            var start = Interlocked.Read(ref _processingStartTicks);
            if (start == 0 || _stallReported) {
                return;
            }

            var elapsedMs = (Stopwatch.GetTimestamp() - start) * 1000 / Stopwatch.Frequency;
            if (elapsedMs < StallThresholdMs) {
                return;
            }

            _stallReported = true;
            TestEventLog.Log(
                "server_tick_stall",
                ("durationMs", elapsedMs),
                ("ongoing", true),
                ("activity", _processingActivity),
                ("queued", _receivedQueue.Count)
            );
        } catch (Exception e) {
            Logger.Debug($"Stall check failed: {e.Message}");
        }
    }

    /// <summary>
    /// Called when the processing of a datagram finished: log <c>server_tick_stall</c> if it took longer than the
    /// threshold and reset the stall state.
    /// </summary>
    private void EndProcessingStallCheck() {
        var start = Interlocked.Exchange(ref _processingStartTicks, 0);
        var elapsedMs = (Stopwatch.GetTimestamp() - start) * 1000 / Stopwatch.Frequency;

        if (start != 0 && elapsedMs >= StallThresholdMs) {
            TestEventLog.Log(
                "server_tick_stall",
                ("durationMs", elapsedMs),
                ("ongoing", false),
                ("activity", _processingActivity),
                ("queued", _receivedQueue.Count)
            );
        }

        _stallReported = false;
        _processingActivity = "";
    }

    /// <summary>
    /// Process a single received datagram: split it into packets, find or create the client and handle its packets.
    /// </summary>
    /// <param name="receivedData">The received data.</param>
    private void ProcessReceivedData(ReceivedData receivedData) {
        var transportClient = receivedData.TransportClient;

        // Try to find existing client by transport client reference
        var client = _clientsById.Values.FirstOrDefault(c => c.TransportClient == transportClient);

        if (client == null) {
            // Extract throttle key for throttling
            var throttleKey = transportClient.EndPoint;

            if (throttleKey != null && _throttledClients.TryGetValue(throttleKey, out var clientStopwatch)) {
                if (clientStopwatch.ElapsedMilliseconds < ThrottleTime) {
                    // Reset stopwatch and ignore packets so the client times out
                    clientStopwatch.Restart();
                    return;
                }

                // Stopwatch exceeds max throttle time so we remove the client from the dict
                _throttledClients.TryRemove(throttleKey, out _);
            }

            Logger.Info(
                $"Received packet from unknown client: {transportClient.ToDisplayString()}, creating new client"
            );

            // We didn't find a client with the given identifier, so we assume it is a new client
            // that wants to connect
            client = CreateNewClient(transportClient);
        }

        // Fragments are put together per client, so data of different clients is never joined
        var packets = PacketManager.HandleReceivedData(
            receivedData.Buffer,
            receivedData.NumReceived,
            client.Fragments
        );

        HandleClientPackets(client, packets);
    }

    /// <summary>
    /// Create a new client and start sending UDP updates and registering the timeout event.
    /// </summary>
    /// <param name="transportClient">The transport client to create the client from.</param>
    /// <returns>A new net server client instance.</returns>
    private NetServerClient CreateNewClient(IEncryptedTransportClient transportClient) {
        var netServerClient = new NetServerClient(transportClient, _packetManager);
        netServerClient.UpdateManager.ClientId = netServerClient.Id;

        netServerClient.ChunkSender.Start();

        netServerClient.ConnectionManager.ConnectionRequestEvent += OnConnectionRequest;
        netServerClient.ConnectionManager.WorldMessageEvent += (id, message) => WorldMessageEvent?.Invoke(id, message);
        netServerClient.ConnectionManager.ConnectionTimeoutEvent += () => HandleClientTimeout(netServerClient);
        netServerClient.ConnectionManager.StartAcceptingConnection();

        netServerClient.UpdateManager.TimeoutEvent += () => HandleClientTimeout(netServerClient);
        // Its answers may not reach the player yet, nor more than the first packets arrive here
        netServerClient.UpdateManager.IsSettingUp = true;
        netServerClient.UpdateManager.StartUpdates();

        // Only add to _clientsById dictionary
        _clientsById.TryAdd(netServerClient.Id, netServerClient);

        return netServerClient;
    }

    /// <summary>
    /// Handles the event when a client times out. Disconnects the UDP client and cleans up any references
    /// to the client.
    /// </summary>
    /// <param name="client">The client that timed out.</param>
    private void HandleClientTimeout(NetServerClient client) {
        var id = client.Id;

        // Only execute the client timeout callback if the client is registered and thus has an ID
        if (client.IsRegistered) {
            ClientTimeoutEvent?.Invoke(id);
        }

        client.Dispose();
        NetworkSimulator.Active?.Close(client.TransportClient);
        _transportServer?.DisconnectClient(client.TransportClient);
        _clientsById.TryRemove(id, out _);

        Logger.Info($"Client {id} timed out");
    }

    private const int MaxEarlyPackets = 256;

    /// <summary>
    /// Handle a list of packets from a registered client.
    /// </summary>
    /// <param name="client">The registered client.</param>
    /// <param name="packets">The list of packets to handle.</param>
    private void HandleClientPackets(NetServerClient client, List<Packet.Packet> packets) {
        var id = client.Id;

        foreach (var packet in packets) {
            // Connection-phase packets are handled via ChunkReceiver, not here.
            // That includes both ClientInfo and the deliberate reuse of connection packets for chunked addon payloads.
            // All packets here should therefore be ServerUpdatePackets.
            var serverUpdatePacket = new ServerUpdatePacket();
            if (!serverUpdatePacket.ReadPacket(packet)) {
                if (client.IsRegistered) {
                    continue;
                }

                Logger.Debug($"Received malformed packet from client: {client.TransportClient.ToDisplayString()}");

                var throttleKey = client.TransportClient.EndPoint;
                if (throttleKey != null) {
                    _throttledClients[throttleKey] = Stopwatch.StartNew();
                }

                continue;
            }

            client.UpdateManager.NoteSequence(serverUpdatePacket.Sequence);
            if (IsConnectingAnew(client, serverUpdatePacket)) {
                client = ReplaceClient(client);
                id = client.Id;
            }

            client.UpdateManager.Stats.AddReceivedBytes(packet.Length);
            client.UpdateManager.Stats.AddReceivedPacket(
                serverUpdatePacket.TryGetSendingPacketData(ServerUpdatePacketId.EntitySpawn, out _) ||
                serverUpdatePacket.TryGetSendingPacketData(ServerUpdatePacketId.EntityUpdate, out _) ||
                serverUpdatePacket.TryGetSendingPacketData(ServerUpdatePacketId.ReliableEntityUpdate, out _)
            );

            // Route all transports through UpdateManager for sequence/ACK tracking
            // UpdateManager will skip UDP-specific logic for Steam transports
            // A packet that could not be kept until the client is registered is not acknowledged either
            if (!client.IsRegistered && client.Early.Count >= MaxEarlyPackets && serverUpdatePacket.HasReliableData()) {
                continue;
            }

            client.UpdateManager.OnReceivePacket<ServerUpdatePacket, ServerUpdatePacketId>(serverUpdatePacket);

            var packetData = serverUpdatePacket.GetPacketData();
            _processingActivity = $"client {id}: {string.Join(",", packetData.Keys)}";
            if (packetData.Remove(ServerUpdatePacketId.Slice, out var sliceDataRaw)) {
                client.ChunkReceiver.ProcessReceivedData((SliceData) sliceDataRaw);
            }

            if (packetData.Remove(ServerUpdatePacketId.SliceAck, out var sliceAckData)) {
                client.ChunkSender.ProcessReceivedData((SliceAckData) sliceAckData);
                // The player got something from here, so the way is open in both directions
                client.UpdateManager.IsSettingUp = false;
            }

            if (client.IsRegistered) {
                while (client.Early.Count > 0) {
                    TestEventLog.Log("net_early_applied", ("side", "server"), ("left", client.Early.Count));
                    _packetManager.HandleServerUpdatePacket(id, client.Early.Dequeue());
                }

                _packetManager.HandleServerUpdatePacket(id, serverUpdatePacket);
            } else if (serverUpdatePacket.HasReliableData()) {
                client.Early.Enqueue(serverUpdatePacket);
            }
        }
    }

    /// <summary>
    /// Whether a registered client starts its handshake again. Over Steam a player who comes back before the old
    /// connection timed out arrives on it, its chunks count as received already and the player waits on the join
    /// screen for an answer that never comes. A repeat in a live connection is numbered ahead, not anew. The same goes
    /// for one whose attempt was given up before it was let in.
    /// </summary>
    private static bool IsConnectingAnew(NetServerClient client, ServerUpdatePacket packet) =>
        client.UpdateManager.StartedAnew && client.TransportClient is IReliableTransportClient &&
        client.UpdateManager.IsFromNewStart(packet.Sequence) &&
        packet.GetPacketData().TryGetValue(ServerUpdatePacketId.Slice, out var data) &&
        data is SliceData { ChunkId: 0, SliceId: 0 };

    /// <summary>
    /// Ends the old connection of a transport client and starts a fresh one on it. The transport stays open: closing
    /// it would cut off the player who is connecting.
    /// </summary>
    private NetServerClient ReplaceClient(NetServerClient old) {
        TestEventLog.Log("net_client_restarted", ("id", old.Id));
        if (old.IsRegistered) ClientTimeoutEvent?.Invoke(old.Id);
        old.Dispose();
        _clientsById.TryRemove(old.Id, out _);

        var client = CreateNewClient(old.TransportClient);
        client.UpdateManager.ContinueNumbering(old.UpdateManager);
        return client;
    }

    /// <summary>
    /// Callback method for when a connection request is received.
    /// </summary>
    /// <param name="clientId">The ID of the client.</param>
    /// <param name="clientInfo">The client info instance containing details about the client.</param>
    /// <param name="serverInfo">The server info instance that should be modified to reflect whether the client's
    /// connection is accepted or not.</param>
    private void OnConnectionRequest(ushort clientId, ClientInfo clientInfo, ServerInfo serverInfo) {
        if (!_clientsById.TryGetValue(clientId, out var client)) {
            Logger.Error($"Connection request for client without known ID: {clientId}");
            serverInfo.ConnectionResult = ServerConnectionResult.RejectedOther;
            serverInfo.ConnectionRejectedMessage = Texts.Get("errors.server.problem");

            return;
        }

        // Invoke the connection request event ourselves first, then check the result
        ConnectionRequestEvent?.Invoke(client, clientInfo, serverInfo);

        if (serverInfo.ConnectionResult == ServerConnectionResult.Accepted) {
            Logger.Debug(
                $"Connection request for client ID {clientId} was accepted, finishing connection sends, then registering client"
            );

            client.ConnectionManager.FinishConnection(() => {
                    Logger.Debug("Connection has finished sending data, registering client");

                    client.IsRegistered = true;
                    client.ChunkReceiver.MaxAllowedChunkSize = ConnectionManager.MaxChunkSize;
                    client.ConnectionManager.AllowAddonChunks = true;
                    client.ConnectionManager.StopAcceptingConnection();
                    ClientRegisteredEvent?.Invoke(clientId);
                }
            );
        } else {
            // Connection rejected - stop accepting new connection attempts immediately
            // FinishConnection and throttling will be handled in OnClientInfoReceived after
            // ServerInfo has been sent
            client.ConnectionManager.StopAcceptingConnection();
        }
    }

    /// <summary>
    /// Callback method for when client info is received in a connection packet.
    /// </summary>
    /// <param name="clientId">The ID of the client that sent the client info.</param>
    /// <param name="clientInfo">The client info instance.</param>
    private void OnClientInfoReceived(ushort clientId, ClientInfo clientInfo) {
        if (!_clientsById.TryGetValue(clientId, out var client)) {
            Logger.Error($"ClientInfo received from client without known ID: {clientId}");
            return;
        }

        // ProcessClientInfo will invoke OnConnectionRequest which populates the serverInfo,
        // and then send the ServerInfo packet to the client
        var serverInfo = client.ConnectionManager.ProcessClientInfo(clientInfo);

        // If connection was rejected, we need to finish sending the rejection message
        // and then disconnect + throttle the client
        if (serverInfo.ConnectionResult != ServerConnectionResult.Accepted) {
            // The rejection message has now been enqueued (by ProcessClientInfo -> SendServerInfo)
            // Wait for it to finish sending, then disconnect and throttle
            client.ConnectionManager.FinishConnection(() => {
                    OnClientDisconnect(clientId);
                    var throttleKey = client.TransportClient.EndPoint;
                    if (throttleKey != null) {
                        _throttledClients[throttleKey] = Stopwatch.StartNew();
                    }
                }
            );
        }
    }

    /// <summary>
    /// Stops the server and cleans up everything.
    /// </summary>
    public void Stop() {
        if (!IsStarted) {
            return;
        }

        Logger.Info("Stopping NetServer");

        IsStarted = false;

        // A restart is always clean, and nothing may be sent to the closing transport later
        NetworkSimulator.Reset(true);

        // Request cancellation for the processing thread
        _taskTokenSource?.Cancel();

        _stallWatchdog?.Dispose();
        _stallWatchdog = null;

        // Wait for processing thread to exit gracefully (with timeout)
        if (_processingThread is { IsAlive: true }) {
            if (!_processingThread.Join(1000)) {
                // TODO: Stop currently falls back to best-effort teardown after the join timeout.
                // TODO: Revisit shutdown sequencing so processing cannot observe partially torn-down state.
                Logger.Warn("Processing thread did not exit within timeout");
            }

            _processingThread = null;
        }

        // Dispose and clear task token source
        _taskTokenSource?.Dispose();
        _taskTokenSource = null;

        // Deregister the client info handler to prevent leaks when restarting the server
        _packetManager.DeregisterServerConnectionPacketHandler(ServerConnectionPacketId.ClientInfo);
        _packetManager.DeregisterServerConnectionPacketHandler(ServerConnectionPacketId.ClientVersion);

        // Clean up existing clients
        foreach (var client in _clientsById.Values) {
            client.Dispose();
        }

        _clientsById.Clear();

        // Stop transport AFTER disconnecting clients to ensure we can send disconnect packets
        if (_transportServer != null) {
            _transportServer.ClientConnectedEvent -= OnClientConnected;
            _transportServer.Stop();
        }

        // Reset client IDs so the next session starts from 0
        NetServerClient.ResetIds();

        // Clean up throttled clients
        _throttledClients.Clear();

        // Clean up received queue
        while (_receivedQueue.TryDequeue(out _)) {
        }

        // Invoke the shutdown event to notify all registered parties of the shutdown
        ShutdownEvent?.Invoke();
    }

    /// <summary>
    /// Callback method for when a client disconnects from the server.
    /// </summary>
    /// <param name="id">The ID of the client.</param>
    public void OnClientDisconnect(ushort id) {
        if (!_clientsById.TryGetValue(id, out var client)) {
            Logger.Warn($"Handling disconnect from ID {id}, but there's no matching client");
            return;
        }

        client.Dispose();
        NetworkSimulator.Active?.Close(client.TransportClient);
        _transportServer?.DisconnectClient(client.TransportClient);
        _clientsById.TryRemove(id, out _);

        Logger.Info($"Client {id} disconnected");
    }

    /// <summary>
    /// Get the update manager for the client with the given ID.
    /// </summary>
    /// <param name="id">The ID of the client.</param>
    /// <returns>The update manager for the client, or null if there does not exist a client with the
    /// given ID.</returns>
    public ServerUpdateManager? GetUpdateManagerForClient(ushort id) {
        if (!_clientsById.TryGetValue(id, out var netServerClient)) {
            return null;
        }

        return netServerClient.UpdateManager;
    }

    /// <summary>
    /// Send a world message to a client, if it is still there.
    /// </summary>
    /// <param name="sent">Called once everything waiting for this client has arrived.</param>
    public void SendWorldMessage(ushort id, WorldMessage message, Action? sent = null) {
        if (!_clientsById.TryGetValue(id, out var client)) return;

        try {
            client.ConnectionManager.SendWorldMessage(message);
            if (sent != null) client.ConnectionManager.FinishConnection(sent);
        } catch (ObjectDisposedException) {
            // It left in this moment
        }
    }

    /// <summary>
    /// Execute a given action for the update manager of all connected clients.
    /// </summary>
    /// <param name="dataAction">The action to execute with each update manager.</param>
    public void SetDataForAllClients(Action<ServerUpdateManager> dataAction) {
        foreach (var netServerClient in _clientsById.Values) {
            dataAction(netServerClient.UpdateManager);
        }
    }

    /// <inheritdoc />
    public IServerAddonNetworkSender<TPacketId> GetNetworkSender<TPacketId>(
        ServerAddon addon
    ) where TPacketId : Enum {
        if (addon == null) {
            throw new ArgumentNullException(nameof(addon));
        }

        // Check whether this addon has actually requested network access through their property
        // We check this otherwise an ID has not been assigned and it can't send network data
        if (!addon.NeedsNetwork) {
            throw new InvalidOperationException("Addon has not requested network access through property");
        }

        // Check whether there already is a network sender for the given addon
        if (addon.NetworkSender != null) {
            if (!(addon.NetworkSender is IServerAddonNetworkSender<TPacketId> addonNetworkSender)) {
                throw new InvalidOperationException(
                    "Cannot request network senders with differing generic parameters"
                );
            }

            return addonNetworkSender;
        }

        // Otherwise create one, store it and return it
        var newAddonNetworkSender = new ServerAddonNetworkSender<TPacketId>(this, addon);
        addon.NetworkSender = newAddonNetworkSender;

        return newAddonNetworkSender;
    }

    /// <inheritdoc />
    public IServerAddonNetworkReceiver<TPacketId> GetNetworkReceiver<TPacketId>(
        ServerAddon addon,
        Func<TPacketId, IPacketData> packetInstantiator
    ) where TPacketId : Enum {
        if (addon == null) {
            throw new ArgumentException("Parameter 'addon' cannot be null");
        }

        if (packetInstantiator == null) {
            throw new ArgumentNullException(nameof(packetInstantiator));
        }

        // Check whether this addon has actually requested network access through their property
        // We check this otherwise an ID has not been assigned and it can't send network data
        if (!addon.NeedsNetwork) {
            throw new InvalidOperationException("Addon has not requested network access through property");
        }

        if (!addon.Id.HasValue) {
            throw new InvalidOperationException("Addon has no ID assigned");
        }

        ServerAddonNetworkReceiver<TPacketId>? networkReceiver = null;

        // Check whether an existing network receiver exists
        if (addon.NetworkReceiver == null) {
            networkReceiver = new ServerAddonNetworkReceiver<TPacketId>(addon, _packetManager);
            addon.NetworkReceiver = networkReceiver;
        } else if (addon.NetworkReceiver is not IServerAddonNetworkReceiver<TPacketId>) {
            throw new InvalidOperationException(
                "Cannot request network receivers with differing generic parameters"
            );
        }

        // After we know that this call did not use a different generic, we can update packet info
        var addonPacketInfo = new AddonPacketInfo(
            // Transform the packet instantiator function from a TPacketId as parameter to byte
            networkReceiver?.TransformPacketInstantiator(packetInstantiator)!,
            (byte) Enum.GetValues(typeof(TPacketId)).Length
        );
        ServerUpdatePacket.AddonPacketInfoDict[addon.Id.Value] = addonPacketInfo;
        ServerConnectionPacket.AddonPacketInfoDict[addon.Id.Value] = addonPacketInfo;

        return (addon.NetworkReceiver as IServerAddonNetworkReceiver<TPacketId>)!;
    }
}

/// <summary>
/// Data class for storing received data from a given IP end-point.
/// </summary>
internal class ReceivedData {
    /// <summary>
    /// The transport client that sent this data.
    /// </summary>
    public required IEncryptedTransportClient TransportClient { get; init; }

    /// <summary>
    /// Byte array of the buffer containing received data.
    /// </summary>
    public required byte[] Buffer { get; init; }

    /// <summary>
    /// The number of bytes in the buffer that were received. The rest of the buffer is empty.
    /// </summary>
    public int NumReceived { get; init; }
}
