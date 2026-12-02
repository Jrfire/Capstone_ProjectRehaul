using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using Mirror;
using Unity.Collections;
using Unity.Networking.Transport;
using Unity.Networking.Transport.Error;
using Unity.Networking.Transport.Relay;
using Unity.Networking.Transport.Utilities;
using UnityEngine;
using NetworkConnection = Unity.Networking.Transport.NetworkConnection;

/// <summary>
/// Mirror transport on Unity Transport (UTP). With <see cref="UseRelay"/> data (set by <see cref="RelaySession"/> from a
/// Unity Relay allocation) every peer connects through Unity's relay servers, so nobody needs port forwarding; without
/// it the server listens on plain UDP <see cref="Port"/> and clients connect to <c>networkAddress</c> (Editor/LAN
/// debugging with the NetworkManagerHUD).
/// Reliable messages are split into single-packet chunks (1-byte "more follows" header) on UTP's reliable sequenced
/// pipeline; chunks that do not fit the reliable window are kept per connection and retried in order.
/// </summary>
[DisallowMultipleComponent]
public sealed class RelayTransport : Transport
{
    private const byte FinalChunk = 0;
    private const byte MoreChunks = 1;

    [SerializeField, Tooltip("UDP port for direct (non-relay) hosting and joining.")]
    private ushort port = 7777;
    [SerializeField, Min(1), Tooltip("Seconds without traffic before a connection is dropped.")]
    private int timeoutSeconds = 30;
    [SerializeField, Min(1), Tooltip("Seconds a client keeps trying to reach the host.")]
    private int connectSeconds = 15;
    [SerializeField, Range(64, 1024), Tooltip("Reliable packets in flight per connection (multiple of 8).")]
    private int reliableWindow = 256;
    [SerializeField, Min(1024), Tooltip("Largest single reliable Mirror message in bytes.")]
    private int maxReliableMessageSize = 512 * 1024;
    [SerializeField, Range(256, 1200), Tooltip("Largest unreliable message and the batch size in bytes (kept below the relay MTU).")]
    private int unreliablePacketSize = 1100;
    [SerializeField, Min(16), Tooltip("Reliable messages a connection may have waiting for window space before it is dropped.")]
    private int maxBacklogMessages = 8192;

    private sealed class Peer
    {
        public NetworkConnection Connection;
        public int Id;
        public readonly Queue<PendingSend> Backlog = new Queue<PendingSend>();
        public byte[] Assembly = new byte[2048];
        public int AssemblyLength;
        public bool Failed;
    }

    private sealed class PendingSend
    {
        public byte[] Data;
        public int Length;
        public int Offset;
    }

    private NetworkDriver serverDriver;
    private NetworkPipeline serverReliable;
    private NetworkPipeline serverUnreliable;
    private readonly Dictionary<int, Peer> serverPeers = new Dictionary<int, Peer>();
    private readonly Dictionary<NetworkConnection, Peer> serverPeersByConnection = new Dictionary<NetworkConnection, Peer>();
    private int nextConnectionId = 1;

    private NetworkDriver clientDriver;
    private NetworkPipeline clientReliable;
    private NetworkPipeline clientUnreliable;
    private Peer clientPeer;
    private bool clientConnected;

    private RelayServerData relayData;
    private bool hasRelayData;
    private string relayJoinCode;
    private byte[] receiveBuffer = new byte[2048];

    public ushort Port
    {
        get => port;
        set => port = value;
    }

    /// <summary>True when the next host/join goes through Unity Relay.</summary>
    public bool UsingRelay => hasRelayData;

    /// <summary>Relay join code of the current session (host or guest); null for direct UDP or when stopped.</summary>
    public string JoinCode => hasRelayData ? relayJoinCode : null;

    /// <summary>Routes the next server start or client connect through this Unity Relay allocation.</summary>
    public void UseRelay(RelayServerData data, string joinCode = null)
    {
        relayData = data;
        hasRelayData = true;
        relayJoinCode = joinCode;
    }

    /// <summary>Back to direct UDP (address:port) for the next start.</summary>
    public void UseDirect()
    {
        relayData = default;
        hasRelayData = false;
        relayJoinCode = null;
    }

    public override bool Available() => Application.platform != RuntimePlatform.WebGLPlayer;

    public override int GetMaxPacketSize(int channelId = Channels.Reliable) =>
        channelId == Channels.Reliable ? maxReliableMessageSize : unreliablePacketSize;

    public override int GetBatchThreshold(int channelId = Channels.Reliable) => unreliablePacketSize;

    private NetworkDriver CreateDriver(out NetworkPipeline reliable, out NetworkPipeline unreliable)
    {
        var settings = new NetworkSettings();
        int timeoutMs = timeoutSeconds * 1000;
        settings.WithNetworkConfigParameters(
            connectTimeoutMS: 1000,
            maxConnectAttempts: Mathf.Max(1, connectSeconds),
            disconnectTimeoutMS: timeoutMs,
            receiveQueueCapacity: 2048,
            sendQueueCapacity: 2048);
        settings.WithReliableStageParameters(windowSize: reliableWindow <= 64 ? reliableWindow : reliableWindow / 8 * 8);
        if (hasRelayData)
            settings.WithRelayParameters(ref relayData);
        NetworkDriver driver = NetworkDriver.Create(settings);
        reliable = driver.CreatePipeline(typeof(ReliableSequencedPipelineStage));
        unreliable = NetworkPipeline.Null;
        return driver;
    }

    // ---------------------------------------------------------------- client

    public override bool ClientConnected() => clientConnected;

    public override void ClientConnect(string address)
    {
        if (clientDriver.IsCreated)
        {
            OnClientError?.Invoke(TransportError.Unexpected, "Client is already connecting or connected.");
            return;
        }

        NetworkEndpoint endpoint;
        if (hasRelayData)
        {
            endpoint = relayData.Endpoint;
        }
        else if (!TryResolve(address, port, out endpoint))
        {
            OnClientError?.Invoke(TransportError.DnsResolve, $"Could not resolve host address '{address}'.");
            OnClientDisconnected?.Invoke();
            return;
        }

        clientDriver = CreateDriver(out clientReliable, out clientUnreliable);
        clientPeer = new Peer { Connection = clientDriver.Connect(endpoint), Id = 0 };
        clientConnected = false;
    }

    public override void ClientSend(ArraySegment<byte> segment, int channelId = Channels.Reliable)
    {
        if (!clientConnected || clientPeer == null)
            return;
        Send(clientDriver, clientReliable, clientUnreliable, clientPeer, segment, channelId, false);
    }

    public override void ClientDisconnect()
    {
        if (!clientDriver.IsCreated)
            return;
        bool wasActive = clientPeer != null;
        if (clientPeer != null && clientPeer.Connection.IsCreated)
        {
            clientDriver.Disconnect(clientPeer.Connection);
            // UTP sends queued disconnect packets during the driver update, not on a plain flush.
            clientDriver.ScheduleUpdate().Complete();
        }
        DisposeClient();
        if (wasActive)
            OnClientDisconnected?.Invoke();
    }

    public override void ClientEarlyUpdate()
    {
        if (!clientDriver.IsCreated)
            return;
        clientDriver.ScheduleUpdate().Complete();
        NetworkEvent.Type type;
        while (clientDriver.IsCreated &&
               (type = clientDriver.PopEvent(out NetworkConnection connection, out DataStreamReader reader, out NetworkPipeline pipe)) != NetworkEvent.Type.Empty)
        {
            if (clientPeer == null || connection != clientPeer.Connection)
                continue;
            switch (type)
            {
                case NetworkEvent.Type.Connect:
                    clientConnected = true;
                    OnClientConnected?.Invoke();
                    break;
                case NetworkEvent.Type.Data:
                    Receive(clientPeer, ref reader, pipe == clientReliable, false);
                    break;
                case NetworkEvent.Type.Disconnect:
                    string reason = DescribeDisconnect(ref reader, out TransportError error);
                    if (error != TransportError.ConnectionClosed || !clientConnected)
                        OnClientError?.Invoke(clientConnected ? error : TransportError.Refused, reason);
                    DisposeClient();
                    OnClientDisconnected?.Invoke();
                    return;
            }
        }
    }

    public override void ClientLateUpdate()
    {
        if (!clientDriver.IsCreated || clientPeer == null)
            return;
        if (clientConnected && !FlushBacklog(clientDriver, clientReliable, clientPeer))
        {
            ClientDisconnect();
            return;
        }
        clientDriver.ScheduleFlushSend(default).Complete();
    }

    private void DisposeClient()
    {
        if (clientDriver.IsCreated)
            clientDriver.Dispose();
        clientDriver = default;
        clientPeer = null;
        clientConnected = false;
        // A relay allocation is used once; the next join needs a fresh one.
        if (!serverDriver.IsCreated)
            UseDirect();
    }

    // ---------------------------------------------------------------- server

    public override bool ServerActive() => serverDriver.IsCreated;

    public override Uri ServerUri()
    {
        if (hasRelayData)
            return new Uri($"relay://{(string.IsNullOrEmpty(relayJoinCode) ? "host" : relayJoinCode)}");
        var builder = new UriBuilder { Scheme = "udp", Host = Dns.GetHostName(), Port = port };
        return builder.Uri;
    }

    public override void ServerStart()
    {
        if (serverDriver.IsCreated)
        {
            OnServerError?.Invoke(0, TransportError.Unexpected, "Server is already running.");
            return;
        }
        serverDriver = CreateDriver(out serverReliable, out serverUnreliable);
        NetworkEndpoint endpoint = hasRelayData ? NetworkEndpoint.AnyIpv4 : NetworkEndpoint.AnyIpv4.WithPort(port);
        if (serverDriver.Bind(endpoint) != 0 || serverDriver.Listen() != 0)
        {
            string message = hasRelayData ? "Could not bind to the Unity Relay allocation." : $"Could not listen on UDP port {port}.";
            Debug.LogError(message, this);
            serverDriver.Dispose();
            serverDriver = default;
            OnServerError?.Invoke(0, TransportError.Unexpected, message);
            return;
        }
        nextConnectionId = 1;
    }

    public override void ServerSend(int connectionId, ArraySegment<byte> segment, int channelId = Channels.Reliable)
    {
        if (!serverDriver.IsCreated || !serverPeers.TryGetValue(connectionId, out Peer peer))
            return;
        Send(serverDriver, serverReliable, serverUnreliable, peer, segment, channelId, true);
    }

    public override void ServerDisconnect(int connectionId)
    {
        if (!serverDriver.IsCreated || !serverPeers.TryGetValue(connectionId, out Peer peer))
            return;
        serverDriver.Disconnect(peer.Connection);
        RemovePeer(peer);
        OnServerDisconnected?.Invoke(connectionId);
    }

    public override string ServerGetClientAddress(int connectionId)
    {
        if (!serverDriver.IsCreated || !serverPeers.TryGetValue(connectionId, out Peer peer))
            return string.Empty;
        return hasRelayData
            ? $"relay:{connectionId}"
            : serverDriver.GetRemoteEndpoint(peer.Connection).ToFixedString().ToString();
    }

    public override void ServerEarlyUpdate()
    {
        if (!serverDriver.IsCreated)
            return;
        serverDriver.ScheduleUpdate().Complete();

        NetworkConnection accepted;
        while ((accepted = serverDriver.Accept()) != default)
        {
            var peer = new Peer { Connection = accepted, Id = nextConnectionId++ };
            serverPeers[peer.Id] = peer;
            serverPeersByConnection[accepted] = peer;
            OnServerConnectedWithAddress?.Invoke(peer.Id, ServerGetClientAddress(peer.Id));
        }

        NetworkEvent.Type type;
        while (serverDriver.IsCreated &&
               (type = serverDriver.PopEvent(out NetworkConnection connection, out DataStreamReader reader, out NetworkPipeline pipe)) != NetworkEvent.Type.Empty)
        {
            if (!serverPeersByConnection.TryGetValue(connection, out Peer peer))
                continue;
            switch (type)
            {
                case NetworkEvent.Type.Data:
                    Receive(peer, ref reader, pipe == serverReliable, true);
                    break;
                case NetworkEvent.Type.Disconnect:
                    string reason = DescribeDisconnect(ref reader, out TransportError error);
                    if (error != TransportError.ConnectionClosed)
                        OnServerError?.Invoke(peer.Id, error, reason);
                    RemovePeer(peer);
                    OnServerDisconnected?.Invoke(peer.Id);
                    break;
            }
        }
    }

    public override void ServerLateUpdate()
    {
        if (!serverDriver.IsCreated)
            return;
        if (serverPeers.Count > 0)
        {
            foreach (Peer peer in new List<Peer>(serverPeers.Values))
            {
                if (serverPeers.ContainsKey(peer.Id) && !FlushBacklog(serverDriver, serverReliable, peer))
                    ServerDisconnect(peer.Id);
            }
        }
        serverDriver.ScheduleFlushSend(default).Complete();
    }

    public override void ServerStop()
    {
        if (!serverDriver.IsCreated)
            return;
        foreach (Peer peer in serverPeers.Values)
            serverDriver.Disconnect(peer.Connection);
        serverDriver.ScheduleUpdate().Complete();
        serverDriver.Dispose();
        serverDriver = default;
        serverPeers.Clear();
        serverPeersByConnection.Clear();
        UseDirect();
    }

    private void RemovePeer(Peer peer)
    {
        serverPeers.Remove(peer.Id);
        serverPeersByConnection.Remove(peer.Connection);
    }

    public override void Shutdown()
    {
        ClientDisconnect();
        ServerStop();
    }

    private void OnDestroy() => Shutdown();

    // ---------------------------------------------------------------- send/receive

    private void Send(NetworkDriver driver, NetworkPipeline reliable, NetworkPipeline unreliable, Peer peer,
        ArraySegment<byte> segment, int channelId, bool server)
    {
        if (segment.Count == 0)
            return;
        if (channelId != Channels.Reliable)
        {
            if (segment.Count > unreliablePacketSize)
            {
                ReportError(server, peer.Id, TransportError.InvalidSend,
                    $"Unreliable message of {segment.Count} bytes exceeds {unreliablePacketSize}.");
                return;
            }
            // Unreliable data may be dropped when the send queue is full.
            if (driver.BeginSend(unreliable, peer.Connection, out DataStreamWriter writer, segment.Count) != 0)
                return;
            writer.WriteBytes(new Span<byte>(segment.Array, segment.Offset, segment.Count));
            driver.EndSend(writer);
            return;
        }

        if (segment.Count > maxReliableMessageSize)
        {
            ReportError(server, peer.Id, TransportError.InvalidSend,
                $"Reliable message of {segment.Count} bytes exceeds {maxReliableMessageSize}.");
            return;
        }

        int offset = 0;
        if (peer.Backlog.Count == 0)
        {
            int result = SendChunks(driver, reliable, peer.Connection, segment.Array, segment.Offset, segment.Count, ref offset);
            if (result == 0)
                return;
            if (result != (int)StatusCode.NetworkSendQueueFull)
            {
                ReportError(server, peer.Id, TransportError.InvalidSend, $"Reliable send failed ({(StatusCode)result}).");
                peer.Failed = true;
                return;
            }
        }
        if (peer.Backlog.Count >= maxBacklogMessages)
        {
            // Dropping a reliable message would desync Mirror, so the connection is closed in LateUpdate instead.
            ReportError(server, peer.Id, TransportError.Congestion, "Reliable backlog is full; the connection is too slow.");
            peer.Failed = true;
            return;
        }
        var copy = new byte[segment.Count];
        Buffer.BlockCopy(segment.Array, segment.Offset, copy, 0, segment.Count);
        peer.Backlog.Enqueue(new PendingSend { Data = copy, Length = segment.Count, Offset = offset });
    }

    /// <summary>Sends chunks from <paramref name="sent"/> onwards; returns 0 when everything went out, else the error.</summary>
    private static int SendChunks(NetworkDriver driver, NetworkPipeline pipeline, NetworkConnection connection,
        byte[] data, int start, int length, ref int sent)
    {
        while (sent < length)
        {
            int status = driver.BeginSend(pipeline, connection, out DataStreamWriter writer);
            if (status != 0)
                return status;
            int capacity = writer.Capacity - 1;
            if (capacity <= 0)
            {
                driver.AbortSend(writer);
                return (int)StatusCode.NetworkPacketOverflow;
            }
            int chunk = Math.Min(capacity, length - sent);
            bool last = sent + chunk >= length;
            writer.WriteByte(last ? FinalChunk : MoreChunks);
            writer.WriteBytes(new Span<byte>(data, start + sent, chunk));
            int result = driver.EndSend(writer);
            if (result < 0)
                return result;
            sent += chunk;
        }
        return 0;
    }

    /// <summary>Retries a peer's waiting reliable messages in order; false when the connection must be dropped.</summary>
    private bool FlushBacklog(NetworkDriver driver, NetworkPipeline reliable, Peer peer)
    {
        if (peer.Failed)
            return false;
        while (peer.Backlog.Count > 0)
        {
            PendingSend pending = peer.Backlog.Peek();
            int result = SendChunks(driver, reliable, peer.Connection, pending.Data, 0, pending.Length, ref pending.Offset);
            if (result == (int)StatusCode.NetworkSendQueueFull)
                return true;
            if (result != 0)
                return false;
            peer.Backlog.Dequeue();
        }
        return true;
    }

    private void Receive(Peer peer, ref DataStreamReader reader, bool reliable, bool server)
    {
        int length = reader.Length;
        if (length <= 0)
            return;
        if (!reliable)
        {
            EnsureCapacity(ref receiveBuffer, length);
            reader.ReadBytes(new Span<byte>(receiveBuffer, 0, length));
            Deliver(peer, new ArraySegment<byte>(receiveBuffer, 0, length), Channels.Unreliable, server);
            return;
        }

        byte flag = reader.ReadByte();
        int chunk = length - 1;
        if (peer.AssemblyLength + chunk > maxReliableMessageSize)
        {
            peer.AssemblyLength = 0;
            ReportError(server, peer.Id, TransportError.InvalidReceive, "Received a reliable message larger than allowed.");
            if (server)
                ServerDisconnect(peer.Id);
            else
                ClientDisconnect();
            return;
        }
        EnsureCapacity(ref peer.Assembly, peer.AssemblyLength + chunk);
        if (chunk > 0)
            reader.ReadBytes(new Span<byte>(peer.Assembly, peer.AssemblyLength, chunk));
        peer.AssemblyLength += chunk;
        if (flag == MoreChunks)
            return;
        int total = peer.AssemblyLength;
        peer.AssemblyLength = 0;
        Deliver(peer, new ArraySegment<byte>(peer.Assembly, 0, total), Channels.Reliable, server);
    }

    private void Deliver(Peer peer, ArraySegment<byte> segment, int channel, bool server)
    {
        if (server)
            OnServerDataReceived?.Invoke(peer.Id, segment, channel);
        else
            OnClientDataReceived?.Invoke(segment, channel);
    }

    private void ReportError(bool server, int connectionId, TransportError error, string message)
    {
        if (server)
            OnServerError?.Invoke(connectionId, error, message);
        else
            OnClientError?.Invoke(error, message);
    }

    private static void EnsureCapacity(ref byte[] buffer, int size)
    {
        if (buffer.Length >= size)
            return;
        int capacity = buffer.Length;
        while (capacity < size)
            capacity *= 2;
        Array.Resize(ref buffer, capacity);
    }

    private static string DescribeDisconnect(ref DataStreamReader reader, out TransportError error)
    {
        var reason = reader.Length > 0 ? (DisconnectReason)reader.ReadByte() : DisconnectReason.Default;
        switch (reason)
        {
            case DisconnectReason.Timeout:
                error = TransportError.Timeout;
                return "Connection timed out.";
            case DisconnectReason.MaxConnectionAttempts:
                error = TransportError.Refused;
                return "Could not reach the host.";
            case DisconnectReason.ProtocolError:
                error = TransportError.InvalidReceive;
                return "Protocol error.";
            case DisconnectReason.ClosedByRemote:
            case DisconnectReason.Default:
                error = TransportError.ConnectionClosed;
                return "Connection closed.";
            default:
                error = TransportError.Unexpected;
                return $"Disconnected ({reason}).";
        }
    }

    /// <summary>Resolves "localhost", IPv4/IPv6 literals or host names to a UDP endpoint.</summary>
    public static bool TryResolve(string address, ushort port, out NetworkEndpoint endpoint)
    {
        endpoint = default;
        if (string.IsNullOrWhiteSpace(address))
            return false;
        address = address.Trim();
        if (address == "localhost")
        {
            endpoint = NetworkEndpoint.LoopbackIpv4.WithPort(port);
            return true;
        }
        if (NetworkEndpoint.TryParse(address, port, out endpoint, NetworkFamily.Ipv4) ||
            NetworkEndpoint.TryParse(address, port, out endpoint, NetworkFamily.Ipv6))
            return true;
        try
        {
            foreach (IPAddress ip in Dns.GetHostAddresses(address))
            {
                if (ip.AddressFamily == AddressFamily.InterNetwork &&
                    NetworkEndpoint.TryParse(ip.ToString(), port, out endpoint, NetworkFamily.Ipv4))
                    return true;
            }
        }
        catch (Exception exception) when (exception is SocketException || exception is ArgumentException)
        {
        }
        return false;
    }

    public override string ToString() => hasRelayData ? "RelayTransport (Unity Relay)" : $"RelayTransport (UDP {port})";
}
