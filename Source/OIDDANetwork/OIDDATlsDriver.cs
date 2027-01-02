using FlaxEngine;
using FlaxEngine.Networking;
using System;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;

namespace OIDDA.Network;

/// <summary>
/// A network driver for the engine that encrypts: TLS 1.2 or 1.3 over TCP, as .NET does it. Choose it in the Network Settings (<c>Network Driver</c>: <c>OIDDA.Network.OIDDATlsDriver</c>), for the
/// server and the clients, and set <see cref="OIDDATls"/> before the network starts. <see cref="OIDDATransport"/> then knows by itself which connections are protected.
/// </summary>
/// <remarks>
/// The price is TCP: a packet that is lost holds back everything after it, also what goes on an unreliable channel. Such messages are left out only when too many are waiting for a slow client.
/// The engine calls it on the thread that updates the network, and it touches the engine only there.
/// </remarks>
public sealed class OIDDATlsDriver : FlaxEngine.Object, INetworkDriver
{
    const double SecondsBetweenLogs = 60.0;

    NetworkPeer _host;
    NetworkConfig _config;
    OIDDATlsTransport _transport;
    bool _client;
    double _nextLog = double.NegativeInfinity;

    /// <summary> The driver the engine is using, if it is this one. Asked to the engine, so that one that was only created does not count. </summary>
    internal static OIDDATlsDriver InUse => NetworkManager.Peer?.NetworkDriver as OIDDATlsDriver;

    /// <inheritdoc />
    public string DriverName() => "OIDDA TLS";

    /// <inheritdoc />
    public bool Initialize(NetworkPeer host, NetworkConfig config)
    {
        _host = host;
        _config = config;
        return false;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _transport?.Dispose();
        _transport = null;
        _host = null;
    }

    // Here, and in Connect, the engine wants true for a success; in Initialize, for a failure.
    /// <inheritdoc />
    public bool Listen()
    {
        var certificate = OIDDATls.ServerCertificate;
        if (certificate == null) return Fail("OIDDATls.ServerCertificate is not set");
        if (!certificate.HasPrivateKey) return Fail("OIDDATls.ServerCertificate has no private key");
        var now = DateTime.Now;
        if (now < certificate.NotBefore || now > certificate.NotAfter) return Fail("OIDDATls.ServerCertificate has expired, or is not good yet: no client would take it");
        if (OIDDATls.MaxConnectionsPerAddress < 1) return Fail("OIDDATls.MaxConnectionsPerAddress is not at least 1");

        return Start(false, t => t.Listen(OIDDATls.ListenAddress, _config.Port, certificate, OIDDATls.ServerCertificateChain));
    }

    /// <inheritdoc />
    public bool Connect()
    {
        string[] fingerprints = null;
        if (OIDDATls.ServerFingerprints != null && !OIDDATls.TryNormalize(OIDDATls.ServerFingerprints, out fingerprints))
            return Fail("OIDDATls.ServerFingerprints is empty, or has something that is not a SHA-256 in hexadecimal");

        return Start(true, t => t.Connect(_config.Address, _config.Port, string.IsNullOrEmpty(OIDDATls.ServerName) ? _config.Address : OIDDATls.ServerName, fingerprints));
    }

    bool Start(bool client, Action<OIDDATlsTransport> start)
    {
        _transport?.Dispose();
        _client = client;
        _transport = new OIDDATlsTransport(new OIDDATlsTransport.Options
        {
            MaxMessage = _config.MessageSize, MaxConnections = _config.ConnectionsLimit, MaxPerAddress = OIDDATls.MaxConnectionsPerAddress,
            // The server is trusted, and can have a lot to say while a client loads a level.
            MaxMessagesIn = client ? 4096 : 256, MaxBytesIn = client ? 4 * 1024 * 1024 : 128 * 1024
        });

        try
        {
            start(_transport);
            return true;
        }
        catch (Exception e) when (e is SocketException or CryptographicException or AuthenticationException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            _transport.Dispose();
            _transport = null;
            return Fail(e is SocketException s ? $"the port {_config.Port} cannot be used ({s.SocketErrorCode})" : $"the certificate cannot be used ({e.GetType().Name})");
        }
    }

    static bool Fail(string why)
    {
        Debug.LogError($"[OIDDA Network] The protected network does not start: {why}. Nothing is sent in clear in its place.");
        return false;
    }

    /// <inheritdoc />
    public void Disconnect()
    {
        if (_client) _transport?.Disconnect(0);
    }

    /// <summary> Sends one client away. Unlike the default driver, it also tells the engine that the client is gone, so its place is free. </summary>
    public void Disconnect(NetworkConnection connection)
    {
        if (!_client) _transport?.Disconnect(connection.ConnectionId);
    }

    /// <inheritdoc />
    public bool PopEvent(out NetworkEvent eventPtr)
    {
        eventPtr = default;
        if (_transport == null) return false;
        // Not at SendMessage, like the default driver. The engine sends the client it refuses an answer, and disconnects it at once: that answer must not arrive, because the client would stop its network
        // while it is still reading the message, and the engine (1.13) crashes.
        _transport.Flush();
        if (!_transport.TryTake(out var e))
        {
            Report();
            return false;
        }

        // On a client 0 would be the client itself, and the engine would take the messages of the server for its own.
        eventPtr.Sender = new NetworkConnection { ConnectionId = _client ? 1 : e.Id };
        switch (e.Kind)
        {
            case OIDDATlsTransport.EventKind.Connected:
                eventPtr.EventType = NetworkEventType.Connected;
                break;

            case OIDDATlsTransport.EventKind.Message:
                // The engine gives it back to the pool when it has read it.
                var message = _host.CreateMessage();
                message.WriteBytes(e.Data, e.Data.Length);
                message.BufferSize = (uint)e.Data.Length;
                message.Position = 0;
                eventPtr.EventType = NetworkEventType.Message;
                eventPtr.Message = message;
                break;

            default:
                eventPtr.EventType = NetworkEventType.Disconnected;
                if (_client) Report(true);
                break;
        }
        return true;
    }

    // Why connections were turned away. A server hears it at most once a minute: whoever can reach the port can cause it.
    void Report(bool now = false)
    {
        var time = OIDDAProviderGuard.Clock();
        if (!now && time < _nextLog) return;

        int count = _transport.TakeRefused(out var why);
        if (count == 0) return;

        _nextLog = time + SecondsBetweenLogs;
        if (_client) Debug.LogError($"[OIDDA Network] The protected connection to the server ended: {why}.");
        else Debug.LogWarning($"[OIDDA Network] {count} connections were turned away or cut off. The last one: {why}.");
    }

    /// <inheritdoc />
    public void SendMessage(NetworkChannelType channelType, NetworkMessage message)
    {
        if (_client) _transport?.Send(0, BytesOf(message), CanDrop(channelType));
    }

    /// <inheritdoc />
    public void SendMessage(NetworkChannelType channelType, NetworkMessage message, NetworkConnection target)
    {
        if (!_client) _transport?.Send(target.ConnectionId, BytesOf(message), CanDrop(channelType));
    }

    /// <inheritdoc />
    public void SendMessage(NetworkChannelType channelType, NetworkMessage message, NetworkConnection[] targets)
    {
        if (_client || _transport == null || targets == null || targets.Length == 0) return;

        var data = BytesOf(message);
        foreach (var target in targets) _transport.Send(target.ConnectionId, data, CanDrop(channelType));
    }

    static bool CanDrop(NetworkChannelType channel) => channel is NetworkChannelType.Unreliable or NetworkChannelType.UnreliableOrdered;

    // The message goes back to the pool of the engine right after the call: this is a copy. What was written ends at Position.
    static byte[] BytesOf(NetworkMessage message)
    {
        var data = new byte[message.Position];
        message.Position = 0;
        message.ReadBytes(data, data.Length);
        return data;
    }

    /// <inheritdoc />
    public NetworkDriverStats GetStats() => new()
    {
        TotalDataSent = unchecked((uint)(_transport?.BytesSent ?? 0)), TotalDataReceived = unchecked((uint)(_transport?.BytesReceived ?? 0))
    };

    /// <summary> Those of all the connections: they are not counted apart. </summary>
    public NetworkDriverStats GetStats(NetworkConnection target) => GetStats();

    /// <summary> What the stream of this connection says. On a client: that to the server, whatever the connection. </summary>
    internal bool IsProtected(NetworkConnection connection) => _transport?.IsProtected(_client ? 0 : connection.ConnectionId) == true;

    /// <summary> The address of a client (of its /64 network with IPv6). Null if it is not known. </summary>
    internal string AddressOf(NetworkConnection connection) => _client ? null : _transport?.AddressOf(connection.ConnectionId);
}
