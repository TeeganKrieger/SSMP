// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-19: Count received traffic and report a rejected duplicate username
// 2026-12-20: Report a version mismatch rejection with the server's version
// 2026-12-22 to 2026-12-23: Reassemble fragments safely and hold early reliable data until handlers are ready
// 2026-12-23: A connection attempt that gets no answer fails after 20 seconds
// 2026-12-27: Steam gets 30 seconds to set a connection up
// 2026-12-24: Added sending and receiving of world and character messages

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Tls;
using SSMP.Api.Client;
using SSMP.Api.Client.Networking;
using SSMP.Logging;
using SSMP.Networking.Chunk;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Transport.Common;
using SSMP.Util;

namespace SSMP.Networking.Client;

/// <summary>
/// The networking client that manages the UDP client for sending and receiving data. This only
/// manages client side networking, e.g. sending to and receiving from the server.
/// </summary>
internal class NetClient : INetClient {
    /// <summary>
    /// The packet manager instance.
    /// </summary>
    private readonly PacketManager _packetManager;

    /// <summary>
    /// The client update manager for this net client.
    /// </summary>
    public ClientUpdateManager UpdateManager { get; }

    /// <summary>
    /// Event that is called when the client connects to a server.
    /// </summary>
    public event Action<ServerInfo>? ConnectEvent;

    /// <summary>
    /// Event that is called when the client fails to connect to a server.
    /// </summary>
    public event Action<ConnectionFailedResult>? ConnectFailedEvent;

    /// <summary>
    /// Event that is called when the client disconnects from a server.
    /// </summary>
    public event Action? DisconnectEvent;

    /// <summary>
    /// Event that is called when the client times out from a connection.
    /// </summary>
    public event Action? TimeoutEvent;

    /// <summary>
    /// The connection status of the client.
    /// </summary>
    public ClientConnectionStatus ConnectionStatus { get; private set; } = ClientConnectionStatus.NotConnected;

    /// <inheritdoc />
    public bool IsConnected => ConnectionStatus == ClientConnectionStatus.Connected;

    /// <summary>
    /// The encrypted transport instance for handling encrypted connections.
    /// </summary>
    private IEncryptedTransport? _transport;

    /// <summary>
    /// Chunk sender instance for sending large amounts of data.
    /// </summary>
    private readonly ChunkSender _chunkSender;

    /// <summary>
    /// Chunk receiver instance for receiving large amounts of data.
    /// </summary>
    private readonly ChunkReceiver _chunkReceiver;

    /// <summary>
    /// The client connection manager responsible for handling sending and receiving connection data.
    /// </summary>
    private readonly ClientConnectionManager _connectionManager;

    /// <summary>
    /// Byte array containing received data that was not included in a packet object yet.
    /// </summary>
    private readonly FragmentAssembler _fragments = new();

    /// <summary>
    /// Packets with reliable data that arrived before the connection was accepted. They are acknowledged already, so
    /// they are handled once it is.
    /// </summary>
    private readonly Queue<ClientUpdatePacket> _early = new();

    /// <summary>
    /// Whether the connect event has run, which registers the packet handlers. It runs on the main thread, some time
    /// after the connection is accepted on the receiving one, and data that finds no handler is gone for good, as it is
    /// acknowledged already (the map icons of the others, for a player who joins). Until then it is held back.
    /// </summary>
    private bool _handlersRegistered;

    private const int MaxEarlyPackets = 256;

    /// <summary>Guards the fragments and the early packets: they are used by the receiving thread and cleared by
    /// whoever connects or disconnects.</summary>
    private readonly object _receiveLock = new();

    /// <summary>
    /// Lock object for synchronizing connection state changes.
    /// </summary>
    private readonly object _connectionLock = new();

    /// <summary>
    /// Construct the net client with the given packet manager.
    /// </summary>
    /// <param name="packetManager">The packet manager instance.</param>
    public NetClient(PacketManager packetManager) {
        _packetManager = packetManager;

        // Create initial update manager with default settings (will be recreated if needed in Connect)
        UpdateManager = new ClientUpdateManager();

        // Create chunk sender/receiver with delegates to the update manager
        _chunkSender = new ChunkSender(UpdateManager.SetSliceData);
        _chunkReceiver = new ChunkReceiver(UpdateManager.SetSliceAckData);
        UpdateManager.EnqueueChunkPacketAction = _chunkSender.EnqueuePacket;
        _connectionManager = new ClientConnectionManager(_packetManager, _chunkSender, _chunkReceiver);
        EnterPreAuthChunkMode();

        _connectionManager.ServerInfoReceivedEvent += OnServerInfoReceived;
    }

    /// <summary>
    /// Starts establishing a connection with the given host on the given port.
    /// </summary>
    /// <param name="address">The address to connect to.</param>
    /// <param name="port">The port to connect to.</param>
    /// <param name="username">The username to connect with.</param>
    /// <param name="authKey">The authentication key to use.</param>
    /// <param name="addonData">A list of addon data that the client has.</param>
    /// <param name="transport">The transport to use.</param>
    public void Connect(
        string address,
        int port,
        string username,
        string authKey,
        List<AddonData> addonData,
        IEncryptedTransport transport
    ) {
        var disconnectExisting = false;

        // Prevent multiple simultaneous connection attempts
        lock (_connectionLock) {
            switch (ConnectionStatus) {
                case ClientConnectionStatus.Connecting:
                    Logger.Warn("Connection attempt already in progress, ignoring duplicate request");
                    return;
                case ClientConnectionStatus.Connected:
                    disconnectExisting = true;
                    break;
                case ClientConnectionStatus.NotConnected:
                default:
                    ConnectionStatus = ClientConnectionStatus.Connecting;
                    break;
            }
        }

        if (disconnectExisting) {
            Logger.Warn("Already connected, disconnecting first");
            InternalDisconnect(shouldFireEvent: false);

            lock (_connectionLock) {
                if (ConnectionStatus == ClientConnectionStatus.Connecting) {
                    Logger.Warn("Connection attempt already in progress, ignoring duplicate request");
                    return;
                }

                ConnectionStatus = ClientConnectionStatus.Connecting;
            }
        }

        // Start a new thread for establishing the connection, otherwise Unity will hang
        new Thread(() => {
                try {
                    ClearReceived();
                    _transport = transport;
                    _transport.DataReceivedEvent += OnReceiveData;
                    _transport.Connect(address, port);

                    lock (_connectionLock) {
                        if (ConnectionStatus != ClientConnectionStatus.Connecting) {
                            // Connection attempt was aborted (disconnected or disposed)
                            _transport.DataReceivedEvent -= OnReceiveData;
                            _transport.Disconnect();
                            return;
                        }

                        UpdateManager.Transport = _transport;
                        UpdateManager.Reset();
                        UpdateManager.IsSettingUp = true;
                        UpdateManager.StartUpdates();
                        _chunkSender.Start();
                        EnterPreAuthChunkMode();

                        // Subscribes all connection methods to timeout events
                        UpdateManager.TimeoutEvent += OnConnectTimedOut;

                        _connectionManager.StartConnection(username, authKey, addonData);
                        GiveUpUnanswered(
                            _transport is IReliableTransport
                                ? ClientUpdateManager.SteamSetupTimeout + AnswerTimeoutMillis
                                : AnswerTimeoutMillis
                        );
                    }
                } catch (TlsTimeoutException) {
                    Logger.Info("DTLS connection timed out");
                    HandleConnectFailed(new ConnectionFailedResult { Reason = ConnectionFailedReason.TimedOut });
                } catch (SocketException e) {
                    Logger.Error($"Failed to connect due to SocketException:\n{e}");
                    HandleConnectFailed(new ConnectionFailedResult { Reason = ConnectionFailedReason.SocketException });
                } catch (Exception e) when (e is IOException) {
                    Logger.Error($"Failed to connect due to IOException:\n{e}");
                    HandleConnectFailed(new ConnectionFailedResult { Reason = ConnectionFailedReason.IOException });
                } catch (Exception e) {
                    Logger.Error($"Unexpected error during connection:\n{e}");
                    HandleConnectFailed(new ConnectionFailedResult { Reason = ConnectionFailedReason.IOException });
                }
            }
        ) { IsBackground = true }.Start();
    }


    /// <summary>Called on the main thread for every message about worlds and characters.</summary>
    public event Action<SSMP.Game.World.WorldMessage>? WorldMessageEvent {
        add => _connectionManager.WorldMessageEvent += value;
        remove => _connectionManager.WorldMessageEvent -= value;
    }

    /// <summary>Send a message about worlds and characters to the server.</summary>
    public void SendWorldMessage(SSMP.Game.World.WorldMessage message) => _connectionManager.SendWorldMessage(message);

    /// <summary>
    /// Disconnect from the current server.
    /// </summary>
    public void Disconnect() => InternalDisconnect();

    /// <summary>
    /// Dispose of the network client and its owned disposable resources.
    /// </summary>
    public void Dispose() {
        InternalDisconnect(shouldFireEvent: false);
        _chunkSender.Dispose();
    }

    /// <summary>
    /// Internal disconnect implementation that transitions the connection state first and performs blocking teardown
    /// outside the connection lock.
    /// </summary>
    /// <param name="shouldFireEvent">Whether to fire DisconnectEvent. Set to false when cleaning up an old connection
    /// before immediately starting a new one.</param>
    private void InternalDisconnect(bool shouldFireEvent = true) {
        IEncryptedTransport? transportToDisconnect;

        lock (_connectionLock) {
            if (ConnectionStatus == ClientConnectionStatus.NotConnected) {
                return;
            }

            ConnectionStatus = ClientConnectionStatus.NotConnected;
            transportToDisconnect = _transport;
            _transport = null;
        }

        ClearReceived();

        try {
            UpdateManager.StopUpdates();
            UpdateManager.TimeoutEvent -= OnConnectTimedOut;
            UpdateManager.TimeoutEvent -= OnUpdateTimedOut;
            _chunkSender.Stop();
            _chunkReceiver.Reset();
            EnterPreAuthChunkMode();

            if (transportToDisconnect != null) {
                transportToDisconnect.DataReceivedEvent -= OnReceiveData;
                transportToDisconnect.Disconnect();
            }
        } catch (Exception e) {
            Logger.Error($"Error in NetClient.InternalDisconnect: {e}");
        }

        // Clear all client addon packet handlers, because their IDs become invalid
        _packetManager.ClearClientAddonUpdatePacketHandlers();

        // Fire DisconnectEvent on main thread for all disconnects (internal or explicit)
        // This provides a consistent notification for observers to clean up resources
        if (shouldFireEvent) {
            ThreadUtil.RunActionOnMainThread(() => {
                    try {
                        DisconnectEvent?.Invoke();
                    } catch (Exception e) {
                        Logger.Error($"Error in DisconnectEvent: {e}");
                    }
                }
            );
        }
    }

    private void ClearReceived() {
        lock (_receiveLock) {
            _fragments.Reset();
            _early.Clear();
            _handlersRegistered = false;
        }
    }

    /// <summary>
    /// Callback method for when the DTLS client receives data. This will update the update manager that we have
    /// received data, handle packet creation from raw data, handle login responses, and forward received packets to
    /// the packet manager.
    /// </summary>
    /// <param name="buffer">Byte array containing the received bytes.</param>
    /// <param name="length">The number of bytes in the <paramref name="buffer"/>.</param>
    private void OnReceiveData(byte[] buffer, int length) {
        lock (_receiveLock) {
            HandleReceivedData(buffer, length);
        }
    }

    private void HandleReceivedData(byte[] buffer, int length) {
        if (ConnectionStatus == ClientConnectionStatus.NotConnected) {
            Logger.Error("Client is not connected to a server, but received data, ignoring");
            return;
        }

        UpdateManager.Stats.AddReceivedBytes(length);

        var packets = PacketManager.HandleReceivedData(buffer, length, _fragments);

        foreach (var packet in packets) {
            try {
                var clientUpdatePacket = new ClientUpdatePacket();
                if (!clientUpdatePacket.ReadPacket(packet)) {
                    // If ReadPacket returns false, we received a malformed packet, which we simply ignore for now
                    continue;
                }

                UpdateManager.Stats.AddReceivedPacket(
                    clientUpdatePacket.TryGetSendingPacketData(ClientUpdatePacketId.EntitySpawn, out _) ||
                    clientUpdatePacket.TryGetSendingPacketData(ClientUpdatePacketId.EntityUpdate, out _) ||
                    clientUpdatePacket.TryGetSendingPacketData(ClientUpdatePacketId.ReliableEntityUpdate, out _)
                );

                // Route all transports through UpdateManager for sequence/ACK tracking
                // UpdateManager will skip UDP-specific logic for Steam transports
                // A packet that could not be kept until the connection is accepted is not acknowledged either
                if (!IsReadyForData && _early.Count >= MaxEarlyPackets &&
                    clientUpdatePacket.HasReliableData()) {
                    continue;
                }

                UpdateManager.OnReceivePacket<ClientUpdatePacket, ClientUpdatePacketId>(clientUpdatePacket);

                // First check for slice or slice ack data and handle it separately by passing it onto either the chunk 
                // sender or chunk receiver
                var packetData = clientUpdatePacket.GetPacketData();

                if (packetData.Remove(ClientUpdatePacketId.Slice, out var sliceData)) {
                    _chunkReceiver.ProcessReceivedData((SliceData) sliceData);
                }

                if (packetData.Remove(ClientUpdatePacketId.SliceAck, out var sliceAckData)) {
                    _chunkSender.ProcessReceivedData((SliceAckData) sliceAckData);
                }

                // Then, if the handlers are there, we let the packet manager handle the rest of the packet data
                if (IsReadyForData) {
                    while (_early.Count > 0) {
                        TestEventLog.Log("net_early_applied", ("side", "client"), ("left", _early.Count));
                        _packetManager.HandleClientUpdatePacket(_early.Dequeue());
                    }

                    _packetManager.HandleClientUpdatePacket(clientUpdatePacket);
                } else if (clientUpdatePacket.HasReliableData()) {
                    _early.Enqueue(clientUpdatePacket);
                }
            } catch (Exception e) {
                Logger.Error($"Error processing incoming packet: {e}");
            }
        }
    }

    private bool IsReadyForData => ConnectionStatus == ClientConnectionStatus.Connected && _handlersRegistered;

    private void OnServerInfoReceived(ServerInfo serverInfo) {
        if (serverInfo.ConnectionResult == ServerConnectionResult.Accepted) {
            Logger.Debug("Connection to server accepted");

            // De-register the "connect failed" and register the actual timeout handler if we time out
            UpdateManager.TimeoutEvent -= OnConnectTimedOut;
            UpdateManager.TimeoutEvent += OnUpdateTimedOut;
            UpdateManager.IsSettingUp = false;

            lock (_connectionLock) {
                ConnectionStatus = ClientConnectionStatus.Connected;
            }

            EnterPostAuthChunkMode();

            ThreadUtil.RunActionOnMainThread(() => {
                    try {
                        ConnectEvent?.Invoke(serverInfo);
                    } catch (Exception e) {
                        Logger.Error($"Error in ConnectEvent: {e}");
                    }

                    // Also after a failure in it: what has no handler then is logged, nothing piles up for good
                    lock (_receiveLock) {
                        _handlersRegistered = true;
                    }
                }
            );
            return;
        }

        // Connection rejected
        if (serverInfo.ConnectionResult == ServerConnectionResult.UsernameTaken) {
            TestEventLog.Log("connect_rejected", ("reason", "username_taken"), ("side", "client"));
            HandleConnectFailed(new ConnectionFailedResult { Reason = ConnectionFailedReason.UsernameTaken });
            return;
        }

        if (serverInfo.ConnectionResult == ServerConnectionResult.InvalidVersion) {
            Logger.Warn($"Version mismatch: server runs SSMP {serverInfo.ServerVersion}, client runs {VersionInfo.Current}");
            TestEventLog.Log(
                "login_version_mismatch",
                ("side", "client"),
                ("serverVersion", serverInfo.ServerVersion),
                ("clientVersion", VersionInfo.Current)
            );
            HandleConnectFailed(
                new ConnectionVersionMismatchResult {
                    Reason = ConnectionFailedReason.InvalidVersion,
                    ServerVersion = serverInfo.ServerVersion
                }
            );
            return;
        }

        ConnectionFailedResult result = serverInfo.ConnectionResult == ServerConnectionResult.InvalidAddons
            ? new ConnectionInvalidAddonsResult {
                Reason = ConnectionFailedReason.InvalidAddons,
                AddonData = serverInfo.AddonData
            }
            : new ConnectionFailedMessageResult {
                Reason = ConnectionFailedReason.Other,
                Message = serverInfo.ConnectionRejectedMessage
            };

        HandleConnectFailed(result);
    }

    /// <summary>
    /// Callback method for when the client connection fails.
    /// </summary>
    private void OnConnectTimedOut() => HandleConnectFailed(
        new ConnectionFailedResult {
            Reason = ConnectionFailedReason.TimedOut
        }
    );

    /// <summary>
    /// Callback method for when the client times out while connected.
    /// </summary>
    private void OnUpdateTimedOut() {
        ThreadUtil.RunActionOnMainThread(() => { TimeoutEvent?.Invoke(); });
    }

    /// <summary>
    /// Handles a failed connection with the given result.
    /// </summary>
    /// <param name="result">The connection failed result containing failure details.</param>
    private void HandleConnectFailed(ConnectionFailedResult result) {
        lock (_connectionLock) {
            if (ConnectionStatus != ClientConnectionStatus.Connecting) {
                return;
            }
        }

        InternalDisconnect();
        ThreadUtil.RunActionOnMainThread(() => { ConnectFailedEvent?.Invoke(result); });
    }

    /// <summary>How long the server has to answer a connection attempt.</summary>
    private const int AnswerTimeoutMillis = 20000;

    private int _attempt;

    /// <summary>
    /// A server that sends but never answers the handshake keeps the connection from timing out: give up after a
    /// while, so that nobody waits on the join screen for good.
    /// </summary>
    private void GiveUpUnanswered(int millis) {
        var attempt = ++_attempt;
        Task.Delay(millis).ContinueWith(_ => {
            lock (_connectionLock) {
                if (attempt != _attempt || ConnectionStatus != ClientConnectionStatus.Connecting) return;
            }

            TestEventLog.Log("connect_unanswered");
            OnConnectTimedOut();
        });
    }

    /// <summary>
    /// Configures chunk handling for the pre-authentication phase.
    /// </summary>
    /// <remarks>
    /// Before the server accepts the connection, the client only allows small chunks
    /// required for the connection handshake. Addon chunk traffic is disabled because
    /// addon packet IDs are not valid until authentication succeeds.
    /// </remarks>
    private void EnterPreAuthChunkMode() {
        _chunkReceiver.MaxAllowedChunkSize = ConnectionManager.MaxPreAuthChunkSize;
        _connectionManager.AllowAddonChunks = false;
    }

    /// <summary>
    /// Configures chunk handling for the post-authentication phase.
    /// </summary>
    /// <remarks>
    /// After the server accepts the connection, normal chunk limits are restored and
    /// addon chunk traffic is enabled because addon packet IDs have been assigned.
    /// </remarks>
    private void EnterPostAuthChunkMode() {
        _chunkReceiver.MaxAllowedChunkSize = ConnectionManager.MaxChunkSize;
        _connectionManager.AllowAddonChunks = true;
    }

    /// <inheritdoc />
    public IClientAddonNetworkSender<TPacketId> GetNetworkSender<TPacketId>(
        ClientAddon addon
    ) where TPacketId : Enum {
        ValidateAddon(addon);

        // Check whether there already is a network sender for the given addon
        if (addon.NetworkSender != null) {
            if (addon.NetworkSender is not IClientAddonNetworkSender<TPacketId> addonNetworkSender) {
                throw new InvalidOperationException(
                    "Cannot request network senders with differing generic parameters"
                );
            }

            return addonNetworkSender;
        }

        // Otherwise create one, store it and return it
        var newAddonNetworkSender = new ClientAddonNetworkSender<TPacketId>(this, addon);
        addon.NetworkSender = newAddonNetworkSender;

        return newAddonNetworkSender;
    }

    /// <summary>
    /// Validates that an addon is non-null and has requested network access.
    /// </summary>
    private static void ValidateAddon(ClientAddon addon) {
        if (addon == null) {
            throw new ArgumentNullException(nameof(addon));
        }

        if (!addon.NeedsNetwork) {
            throw new InvalidOperationException("Addon has not requested network access through property");
        }
    }

    /// <inheritdoc />
    public IClientAddonNetworkReceiver<TPacketId> GetNetworkReceiver<TPacketId>(
        ClientAddon addon,
        Func<TPacketId, IPacketData> packetInstantiator
    ) where TPacketId : Enum {
        ValidateAddon(addon);

        if (packetInstantiator == null) {
            throw new ArgumentNullException(nameof(packetInstantiator));
        }

        ClientAddonNetworkReceiver<TPacketId>? networkReceiver = null;

        // Check whether an existing network receiver exists
        if (addon.NetworkReceiver == null) {
            networkReceiver = new ClientAddonNetworkReceiver<TPacketId>(addon, _packetManager);
            addon.NetworkReceiver = networkReceiver;
        } else if (addon.NetworkReceiver is not IClientAddonNetworkReceiver<TPacketId>) {
            throw new InvalidOperationException(
                "Cannot request network receivers with differing generic parameters"
            );
        }

        networkReceiver?.AssignAddonPacketInfo(packetInstantiator);

        return (addon.NetworkReceiver as IClientAddonNetworkReceiver<TPacketId>)!;
    }
}
