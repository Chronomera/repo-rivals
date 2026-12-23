using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Rivals.Rules;
using Steamworks;
using Steamworks.Data;

namespace Rivals.Plugin;

internal sealed class SteamLobbyTransport : ISocketManager, IConnectionManager, IDisposable
{
    // App-local Steam relay port. It is independent of the game's Photon rooms.
    private const int VirtualPort = 391;
    private const int Capacity = RivalCrewRoster.Capacity;
    private readonly ulong host;
    private readonly ulong local;
    private readonly ulong? expectedGuest;
    private readonly object admissions = new();
    private readonly ConcurrentDictionary<uint, Peer> inbound = new();
    private readonly ConcurrentQueue<(ulong Sender, byte[] Packet)> packets = new();
    private readonly ConcurrentQueue<ulong> disconnected = new();
    private SocketManager? socket;
    private ConnectionManager? client;
    private int connectedToHost;
    private int hostDisconnected;
    private volatile bool disposed;

    private sealed class Peer(Connection connection, ulong steam, DateTimeOffset acceptedAt)
    {
        public Connection Connection { get; } = connection;
        public ulong Steam { get; } = steam;
        public DateTimeOffset AcceptedAt { get; } = acceptedAt;
        public volatile bool Authenticated;
    }

    private SteamLobbyTransport(ulong host, ulong local, ulong? expectedGuest)
    {
        this.host = host;
        this.local = local;
        this.expectedGuest = expectedGuest;
    }

    public static SteamLobbyTransport? Open(InternetLobbyCode code, bool hosting, ulong? expectedGuest = null)
    {
        return code.Secret == Guid.Empty ? null : OpenRelay(code.Host, hosting, expectedGuest);
    }

    public static SteamLobbyTransport? OpenReservedFriend(ulong host, ulong peer, bool hosting)
    {
        if (peer == 0 || peer == (ulong)SteamClient.SteamId || (!hosting && peer != host))
            return null;
        return OpenRelay(host, hosting, hosting ? peer : null);
    }

    private static SteamLobbyTransport? OpenRelay(ulong host, bool hosting, ulong? expectedGuest)
    {
        if (!SteamClient.IsValid || !SteamClient.IsLoggedOn || host == 0 ||
            hosting != ((ulong)SteamClient.SteamId == host))
            return null;
        var transport = new SteamLobbyTransport(host, SteamClient.SteamId, expectedGuest);
        SteamNetworkingUtils.InitRelayNetworkAccess();
        if (hosting)
        {
            transport.socket = SteamNetworkingSockets.CreateRelaySocket(VirtualPort, transport);
            if (transport.socket is not null && (uint)transport.socket.Socket != 0)
                return transport;
        }
        else
        {
            transport.client = SteamNetworkingSockets.ConnectRelay((SteamId)host, VirtualPort, transport);
            if (transport.client is not null && transport.client.Connection.Id != 0)
                return transport;
        }
        transport.Dispose();
        return null;
    }

    public bool HostDisconnected => Volatile.Read(ref hostDisconnected) != 0;

    public int? Ping(ulong steam)
    {
        if (Volatile.Read(ref connectedToHost) != 0 && steam == host && client is { } connection)
            return connection.Connection.QuickStatus().Ping;
        return inbound.Values.SingleOrDefault(value => value.Steam == steam)?.Connection.QuickStatus().Ping;
    }

    public void Poll(DateTimeOffset now)
    {
        socket?.Receive(16, receiveToEnd: false);
        client?.Receive(16, receiveToEnd: false);
        foreach (var peer in inbound.Values)
            if (!peer.Authenticated && now - peer.AcceptedAt > TimeSpan.FromSeconds(8))
                Drop(peer.Steam);
    }

    public bool Read(out (ulong Sender, byte[] Packet) frame) => packets.TryDequeue(out frame);
    public bool Disconnected(out ulong peer) => disconnected.TryDequeue(out peer);

    public void Authenticate(ulong steam)
    {
        var peer = inbound.Values.SingleOrDefault(peer => peer.Steam == steam);
        if (peer is not null)
            peer.Authenticated = true;
    }

    public bool SendToHost(byte[] packet) => Volatile.Read(ref connectedToHost) != 0 && client is not null &&
        client.Connection.SendMessage(packet, SendType.Reliable, laneIndex: 0) == Result.OK;

    public bool SendToPeer(ulong steam, byte[] packet) => inbound.Values.SingleOrDefault(peer => peer.Steam == steam) is { Authenticated: true } peer &&
        peer.Connection.SendMessage(packet, SendType.Reliable, laneIndex: 0) == Result.OK;

    public void Drop(ulong steam)
    {
        var peer = inbound.Values.SingleOrDefault(peer => peer.Steam == steam);
        if (peer is not null && inbound.TryRemove(peer.Connection.Id, out _))
        {
            peer.Connection.Close(linger: false, reasonCode: 0, debugString: null);
            disconnected.Enqueue(steam);
        }
    }

    public void OnConnecting(Connection connection, ConnectionInfo info)
    {
        var identity = info.Identity;
        var steam = (ulong)identity.SteamId;
        bool accepted;
        lock (admissions)
        {
            accepted = !disposed && identity.IsSteamId && steam != 0 && steam != local && (!expectedGuest.HasValue || expectedGuest == steam) &&
                inbound.Count < Capacity &&
                !inbound.Values.Any(peer => peer.Steam == steam) &&
                inbound.TryAdd(connection.Id, new Peer(connection, steam, DateTimeOffset.UtcNow));
        }
        if (!accepted)
        {
            connection.Close(linger: false, reasonCode: 0, debugString: null);
            return;
        }
        if (connection.Accept() != Result.OK)
            Drop(steam);
    }

    public void OnConnected(Connection connection, ConnectionInfo info) { }

    public void OnDisconnected(Connection connection, ConnectionInfo info)
    {
        if (inbound.TryRemove(connection.Id, out var peer))
        {
            connection.Close(linger: false, reasonCode: 0, debugString: null);
            disconnected.Enqueue(peer.Steam);
        }
    }

    public void OnMessage(Connection connection, NetIdentity identity, IntPtr data, int size, long messageNum, long recvTime, int channel)
    {
        if (inbound.TryGetValue(connection.Id, out var peer) && identity.IsSteamId && (ulong)identity.SteamId == peer.Steam)
            ReadPacket(peer.Steam, data, size);
    }

    public void OnConnecting(ConnectionInfo info) { }
    public void OnConnected(ConnectionInfo info)
    {
        if (!disposed && info.Identity.IsSteamId && (ulong)info.Identity.SteamId == host)
            Volatile.Write(ref connectedToHost, 1);
        else
            Volatile.Write(ref hostDisconnected, 1);
    }

    public void OnDisconnected(ConnectionInfo info)
    {
        Volatile.Write(ref connectedToHost, 0);
        Volatile.Write(ref hostDisconnected, 1);
    }

    public void OnMessage(IntPtr data, int size, long messageNum, long recvTime, int channel)
    {
        if (Volatile.Read(ref connectedToHost) != 0)
            ReadPacket(host, data, size);
    }

    private void ReadPacket(ulong sender, IntPtr data, int size)
    {
        if (disposed || data == IntPtr.Zero || size is < 1 or > InternetLobbyWire.MaxBytes || packets.Count >= 32)
            return;
        var packet = new byte[size];
        Marshal.Copy(data, packet, 0, size);
        packets.Enqueue((sender, packet));
    }

    public void Dispose()
    {
        disposed = true;
        foreach (var peer in inbound.Values)
            peer.Connection.Close(linger: true, reasonCode: 0, debugString: null);
        inbound.Clear();
        if (socket is not null && (uint)socket.Socket != 0)
            socket.Close();
        if (client is not null && client.Connection.Id != 0)
            client.Close(linger: true, reasonCode: 0, debugString: null);
        socket = null;
        client = null;
    }
}
