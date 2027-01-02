using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace OIDDA.Network;

/// <summary>
/// Messages over TLS 1.2 or 1.3 and TCP, with the <see cref="SslStream"/> of .NET: there is no cryptography here. It knows nothing of the engine. The network runs on the threads of .NET; what arrives waits
/// until <see cref="TryTake"/> asks for it, and everything that waits is bounded, for each connection.
/// </summary>
/// <remarks> On the wire, inside TLS: the length of a message (2 bytes, little-endian), then the message. A length of 0 is a sign of life. </remarks>
internal sealed class OIDDATlsTransport : IDisposable
{
    public enum EventKind { Connected, Message, Disconnected }

    public readonly record struct Event(EventKind Kind, uint Id, byte[] Data);

    public sealed class Options
    {
        /// <summary> The longest message, in bytes. A longer one ends the connection. </summary>
        public int MaxMessage = 1500;

        /// <summary> Protected connections, those of one address (protected or not), and those that are not protected yet. </summary>
        public int MaxConnections = 32, MaxPerAddress = 16, MaxHandshakes = 64;

        /// <summary> Time to become protected, then to send a first message. After that, how long a silence means that nobody is there, and how often a sign of life is sent. </summary>
        public double HandshakeSeconds = 10, FirstMessageSeconds = 30, SilenceSeconds = 30, KeepAliveSeconds = 5;

        /// <summary> What may wait to be read by the game. Beyond it the connection is not read, and TCP makes the other side wait. </summary>
        public int MaxMessagesIn = 256, MaxBytesIn = 128 * 1024;

        /// <summary> What may wait to be sent. Beyond the first a message that may be lost is; beyond the second the other side is too slow, and the connection ends. </summary>
        public int MaxBytesOutUnreliable = 128 * 1024, MaxBytesOut = 1024 * 1024;

        /// <summary> Most messages of one connection handed out before <see cref="TryTake"/> says once that there is nothing more: the engine throws away what is over its own limit (64). </summary>
        public int MessagesPerTurn = 60;
    }

    sealed class Connection
    {
        public uint Id;
        public Socket Socket;
        public SslStream Stream;
        public string Address;
        public long Since, Heard;

        // Under the gate. Ready: protected. Ended: nothing more comes in. Closing: what is waiting still goes out.
        public bool Ready, Announced, Ended, Closing, Spoke, Full, Signalled, Disposed;
        public int Taken, BytesIn, BytesOut;

        // Sent: from the game, until the next Flush. Out: on its way.
        public readonly Queue<byte[]> In = new(), Out = new();
        public readonly List<byte[]> Sent = new();
        public readonly SemaphoreSlim Room = new(0), Work = new(0);
    }

    const double CloseSeconds = 2;

    readonly object _gate = new();
    readonly Options _options;
    readonly List<Connection> _open = new();                // what TryTake looks at, in turn
    readonly Dictionary<uint, Connection> _byId = new();
    readonly HashSet<Connection> _alive = new();            // those with a socket
    readonly Dictionary<string, int> _perAddress = new();
    readonly Timer _watch;

    Socket _listener;
    SslServerAuthenticationOptions _server;
    uint _lastId;
    int _next, _handshakes, _ready;
    long _stoppedAt;
    bool _started, _stopped;
    long _sent, _received;
    int _refused, _droppedOut;
    string _problem;

    public OIDDATlsTransport(Options options)
    {
        _options = options;
        _watch = new Timer(_ => Watch(), null, 500, 500);
    }

    public long BytesSent => Interlocked.Read(ref _sent);
    public long BytesReceived => Interlocked.Read(ref _received);

    /// <summary> Connections with a socket, protected or not. </summary>
    public int AliveCount { get { lock (_gate) return _alive.Count; } }

    /// <summary> Messages that could be lost, and were, because the other side reads slowly. </summary>
    public int DroppedOut { get { lock (_gate) return _droppedOut; } }

    /// <summary> How many connections were turned away or cut off since the last call, and why the last one was. No secrets and no text of the other side in it. </summary>
    public int TakeRefused(out string why)
    {
        lock (_gate)
        {
            int count = _refused;
            why = _problem;
            _refused = 0;
            _problem = null;
            return count;
        }
    }

    // ---- Start.

    /// <summary> Starts to take connections. Throws if the port cannot be had or the certificate cannot be used. </summary>
    public void Listen(IPAddress address, int port, X509Certificate2 certificate, X509Certificate2Collection chain)
    {
        Begin();
        _server = new SslServerAuthenticationOptions
        {
            ServerCertificateContext = SslStreamCertificateContext.Create(certificate, chain, offline: true),
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            EncryptionPolicy = EncryptionPolicy.RequireEncryption,
            ClientCertificateRequired = false,
            AllowRenegotiation = false
        };

        address ??= IPAddress.Any;
        var listener = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (OperatingSystem.IsWindows()) listener.ExclusiveAddressUse = true; // no other program may take the port too
            listener.Bind(new IPEndPoint(address, port));
            listener.Listen(128);
        }
        catch
        {
            listener.Dispose();
            throw;
        }
        _listener = listener;
        _ = Task.Run(() => Accept(listener));
    }

    /// <summary> For the tests, which cannot add an authority to the system: the only authorities a client trusts. The checks are the same. </summary>
    internal X509Certificate2Collection TestRoots;

    /// <summary> The port in use, for the tests. </summary>
    public int Port => ((IPEndPoint)_listener.LocalEndPoint).Port;

    /// <summary> Starts to connect to a server. Its connection is number 0. <paramref name="fingerprints"/>, in the form of <see cref="OIDDATls.TryNormalize"/>, or null to trust the system. </summary>
    public void Connect(string host, int port, string serverName, string[] fingerprints)
    {
        Begin();
        var c = new Connection { Id = 0, Since = Now };
        lock (_gate)
        {
            _open.Add(c);
            _byId[0] = c;
            _alive.Add(c);
            _handshakes++;
        }
        _ = Task.Run(() => Dial(c, host, port, serverName, fingerprints));
    }

    void Begin()
    {
        if (_started || _stopped) throw new InvalidOperationException();
        _started = true;
    }

    static long Now => Environment.TickCount64;

    async Task Accept(Socket listener)
    {
        while (true)
        {
            Socket socket;
            try
            {
                socket = await listener.AcceptAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                lock (_gate)
                    if (_stopped) return;
                await Task.Delay(50).ConfigureAwait(false); // for example no handles left: later there may be some
                continue;
            }

            if (Admit(socket) is { } c) _ = Task.Run(() => Serve(c));
            else Drop(socket);
        }
    }

    // Before anything is spent on it: a connection that is not protected yet costs a place among few, and for a short time.
    Connection Admit(Socket socket)
    {
        string address;
        try
        {
            address = KeyOf(((IPEndPoint)socket.RemoteEndPoint).Address);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            return null;
        }

        lock (_gate)
        {
            if (_stopped) return null;

            _perAddress.TryGetValue(address, out int same);
            string why = _ready >= _options.MaxConnections ? "the server is full" : _handshakes >= _options.MaxHandshakes ? "too many connections are not protected yet"
                : same >= _options.MaxPerAddress ? "too many connections from one address" : null;
            if (why != null)
            {
                Refused(why);
                return null;
            }

            do _lastId++; while (_lastId == 0 || _byId.ContainsKey(_lastId));
            var c = new Connection { Id = _lastId, Socket = socket, Address = address, Since = Now };
            _perAddress[address] = same + 1;
            _handshakes++;
            _alive.Add(c);
            _open.Add(c);
            _byId[c.Id] = c;
            return c;
        }
    }

    /// <summary> What counts as one address: an IPv4 address, or the /64 network of an IPv6 one, because a single customer has all of it. </summary>
    internal static string KeyOf(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes).ToString();
    }

    // ---- One connection.

    async Task Serve(Connection c)
    {
        try
        {
            c.Socket.NoDelay = true;
            var stream = new SslStream(new NetworkStream(c.Socket, true), false);
            if (!Attach(c, c.Socket, stream)) return;

            await stream.AuthenticateAsServerAsync(_server).ConfigureAwait(false);
            await Talk(c).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            End(c, Reason(e));
        }
    }

    async Task Dial(Connection c, string host, int port, string serverName, string[] fingerprints)
    {
        string certificateProblem = null;
        try
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            if (!Attach(c, socket, null)) return;
            await socket.ConnectAsync(host, port).ConfigureAwait(false);
            socket.NoDelay = true;

            var stream = new SslStream(new NetworkStream(socket, true), false);
            if (!Attach(c, socket, stream)) return;

            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = serverName,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                EncryptionPolicy = EncryptionPolicy.RequireEncryption,
                AllowRenegotiation = false,
                CertificateChainPolicy = TestRootsPolicy(),
                RemoteCertificateValidationCallback = (_, certificate, _, errors) => (certificateProblem = ProblemOf(certificate, errors, fingerprints)) == null
            }).ConfigureAwait(false);
            await Talk(c).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            End(c, certificateProblem ?? Reason(e));
        }
    }

    // Null, always in a game: the authorities of the system, without asking them about withdrawn certificates (what .NET does by itself).
    X509ChainPolicy TestRootsPolicy()
    {
        if (TestRoots == null) return null;

        var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
        policy.CustomTrustStore.AddRange(TestRoots);
        return policy;
    }

    // Null: the server is the right one. There is no other way to say yes.
    static string ProblemOf(X509Certificate certificate, SslPolicyErrors errors, string[] fingerprints)
    {
        if (certificate == null) return "the server has no certificate";
        if (fingerprints == null) return errors == SslPolicyErrors.None ? null : $"the certificate of the server is not good ({errors})";

        if (certificate is not X509Certificate2 whole) return "the certificate of the server cannot be read";
        if (Array.IndexOf(fingerprints, OIDDATls.FingerprintOf(whole)) < 0) return "the certificate of the server is not one of ServerFingerprints";
        var now = DateTime.Now;
        return now < whole.NotBefore || now > whole.NotAfter ? "the certificate of the server has expired, or is not good yet" : null;
    }

    bool Attach(Connection c, Socket socket, SslStream stream)
    {
        lock (_gate)
        {
            if (!c.Disposed)
            {
                c.Socket = socket;
                c.Stream = stream;
                return true;
            }
        }
        Drop(socket); // it was given up meanwhile
        return false;
    }

    async Task Talk(Connection c)
    {
        lock (_gate)
        {
            if (c.Ended || _stopped) return;
            if (!Protects(c.Stream)) throw new AuthenticationException();
            if (c.Id != 0 && _ready >= _options.MaxConnections)
            {
                End(c, "the server is full");
                return;
            }

            c.Ready = true;
            c.Since = c.Heard = Now;
            _handshakes--;
            _ready++;
        }

        _ = Task.Run(() => Write(c));
        await Read(c).ConfigureAwait(false);
    }

    /// <summary> What the stream itself says, after the handshake. </summary>
    static bool Protects(SslStream stream) =>
        stream.IsAuthenticated && stream.IsEncrypted && stream.IsSigned && stream.SslProtocol is SslProtocols.Tls12 or SslProtocols.Tls13;

    async Task Read(Connection c)
    {
        var header = new byte[2];
        while (true)
        {
            await c.Stream.ReadExactlyAsync(header).ConfigureAwait(false);
            Volatile.Write(ref c.Heard, Now);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(header);
            Interlocked.Add(ref _received, 2 + length);
            if (length == 0) continue;
            if (length > _options.MaxMessage)
            {
                End(c, "a message was too long");
                return;
            }

            var data = new byte[length];
            await c.Stream.ReadExactlyAsync(data).ConfigureAwait(false);

            bool full;
            lock (_gate)
            {
                if (c.Closing) continue; // read, and forgotten, until the other side closes
                if (c.Ended) return;
                c.Spoke = true;
                c.In.Enqueue(data);
                c.BytesIn += length;
                full = c.Full = c.In.Count >= _options.MaxMessagesIn || c.BytesIn >= _options.MaxBytesIn;
            }
            if (!full) continue;

            await c.Room.WaitAsync().ConfigureAwait(false);
            Volatile.Write(ref c.Heard, Now);
        }
    }

    async Task Write(Connection c)
    {
        var buffer = new byte[Math.Max(16 * 1024, _options.MaxMessage + 2)];
        try
        {
            while (true)
            {
                bool idle = !await c.Work.WaitAsync(TimeSpan.FromSeconds(_options.KeepAliveSeconds)).ConfigureAwait(false);
                while (true)
                {
                    int used = 0;
                    bool last;
                    lock (_gate)
                    {
                        if (c.Disposed) return;
                        c.Signalled = false;
                        while (c.Out.TryPeek(out var data) && used + 2 + data.Length <= buffer.Length)
                        {
                            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(used), (ushort)data.Length);
                            data.CopyTo(buffer, used + 2);
                            used += 2 + data.Length;
                            c.BytesOut -= data.Length;
                            c.Out.Dequeue();
                        }
                        last = c.Closing && c.Out.Count == 0;
                    }

                    if (used == 0 && idle && !last)
                    {
                        buffer[0] = buffer[1] = 0;
                        used = 2;
                    }
                    idle = false;
                    if (used > 0)
                    {
                        await c.Stream.WriteAsync(buffer.AsMemory(0, used)).ConfigureAwait(false);
                        Interlocked.Add(ref _sent, used);
                    }
                    if (last)
                    {
                        // Not closed here: Read does it when the other side has closed too, or Watch when that takes too long. A socket that closes while it is being read is reset, and the other
                        // side can lose what it has not read yet.
                        await c.Stream.ShutdownAsync().ConfigureAwait(false);
                        c.Socket.Shutdown(SocketShutdown.Send);
                        return;
                    }
                    if (used == 0) break;
                }
            }
        }
        catch (Exception e)
        {
            End(c, Reason(e));
        }
    }

    // ---- The end of one.

    // The type, never the message: it can have the text of a name or of a path in it. Null: the other side has gone, which is no fault.
    static string Reason(Exception e) => e switch
    {
        AuthenticationException => "it did not become protected (not TLS, or nothing both sides accept)",
        IOException or ObjectDisposedException or OperationCanceledException => null,
        SocketException s => $"the network said {s.SocketErrorCode}",
        _ => e.GetType().Name
    };

    // Nothing more comes in, and nothing goes out. What already arrived is still handed out, then that it ended.
    void End(Connection c, string why)
    {
        lock (_gate)
        {
            if (!c.Ended)
            {
                if (why != null || !c.Ready) Refused(why ?? "it ended before it was protected");
                MarkEnded(c);
            }
        }
        Dispose(c);
    }

    // Under the gate.
    void MarkEnded(Connection c)
    {
        c.Ended = true;
        if (c.Ready) _ready--;
        else _handshakes--;
    }

    void Refused(string why)
    {
        _refused++;
        _problem = why;
    }

    void Dispose(Connection c)
    {
        Socket socket;
        SslStream stream;
        lock (_gate)
        {
            if (c.Disposed) return;
            c.Disposed = true;
            c.Out.Clear();
            c.Sent.Clear();
            _alive.Remove(c);
            if (c.Address != null && --_perAddress[c.Address] == 0) _perAddress.Remove(c.Address);
            (socket, stream) = (c.Socket, c.Stream);
            c.Room.Release();
            c.Work.Release();
            if (_stopped && _alive.Count == 0) _watch.Dispose();
        }

        // The socket first: closing the stream must not wait for the other side.
        Drop(socket);
        try
        {
            stream?.Dispose();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or NotSupportedException)
        {
            // It was in use: its socket is closed already.
        }
    }

    static void Drop(Socket socket)
    {
        try
        {
            socket?.Dispose();
        }
        catch (SocketException)
        {
            // Closed by the other side at the same time.
        }
    }

    // Twice a second: who is late, who is silent.
    void Watch()
    {
        List<(Connection, string)> late = null;
        lock (_gate)
        {
            long now = Now;
            foreach (var c in _alive)
            {
                string why = null;
                if (_stopped) why = now - _stoppedAt > CloseSeconds * 1000 ? "" : null;
                else if (c.Closing) why = now - c.Since > CloseSeconds * 1000 ? "" : null;
                else if (!c.Ready) why = now - c.Since > _options.HandshakeSeconds * 1000 ? "it took too long to become protected" : null;
                else if (!c.Full && now - Volatile.Read(ref c.Heard) > _options.SilenceSeconds * 1000) why = "nothing was heard from it";
                else if (c.Id != 0 && !c.Spoke && now - c.Since > _options.FirstMessageSeconds * 1000) why = "it was connected and said nothing";
                if (why != null) (late ??= new()).Add((c, why == "" ? null : why));
            }
        }

        if (late == null) return;
        foreach (var (c, why) in late) End(c, why);
    }

    // ---- From the game.

    /// <summary> What happened next: for each connection that it is there, then its messages in order, then that it ended. False when there is nothing more for now. </summary>
    public bool TryTake(out Event e)
    {
        lock (_gate)
        {
            for (int i = 0; i < _open.Count; i++)
            {
                int at = (_next + i) % _open.Count;
                var c = _open[at];
                if (c.Ready && !c.Announced)
                {
                    c.Announced = true;
                    _next = at;
                    e = new Event(EventKind.Connected, c.Id, null);
                    return true;
                }

                if (c.In.Count > 0)
                {
                    if (c.Taken >= _options.MessagesPerTurn) continue;

                    c.Taken++;
                    _next = at + 1;
                    var data = c.In.Dequeue();
                    c.BytesIn -= data.Length;
                    if (c.Full && c.In.Count <= _options.MaxMessagesIn / 2 && c.BytesIn <= _options.MaxBytesIn / 2)
                    {
                        c.Full = false;
                        c.Room.Release();
                    }
                    e = new Event(EventKind.Message, c.Id, data);
                    return true;
                }

                if (!c.Ended) continue;

                _open.RemoveAt(at);
                _byId.Remove(c.Id);
                _next = at;
                if (c.Announced || c.Id == 0)
                {
                    e = new Event(EventKind.Disconnected, c.Id, null);
                    return true;
                }
                i = -1; // one that never became protected: the game does not hear of it. The list is another one now
            }

            foreach (var c in _open) c.Taken = 0;
            e = default;
            return false;
        }
    }

    /// <summary> Lets go what was sent since the last time. Until then <see cref="Disconnect"/> takes it back. </summary>
    public void Flush()
    {
        lock (_gate)
            foreach (var c in _open)
            {
                if (c.Sent.Count == 0) continue;
                foreach (var data in c.Sent) c.Out.Enqueue(data);
                c.Sent.Clear();
                Wake(c);
            }
    }

    /// <summary> Takes a message, which leaves at the next <see cref="Flush"/>. False if it will not: there is no such connection, the message is empty or too long, or (<paramref name="canDrop"/>) too much is waiting. The array is kept: do not change it afterwards. </summary>
    public bool Send(uint id, byte[] data, bool canDrop)
    {
        Connection slow;
        lock (_gate)
        {
            if (!_byId.TryGetValue(id, out var c) || !c.Ready || c.Ended || c.Closing || data.Length == 0 || data.Length > _options.MaxMessage) return false;

            if (c.BytesOut + data.Length <= (canDrop ? _options.MaxBytesOutUnreliable : _options.MaxBytesOut))
            {
                c.Sent.Add(data);
                c.BytesOut += data.Length;
                return true;
            }

            if (canDrop)
            {
                _droppedOut++;
                return false;
            }
            slow = c;
        }

        End(slow, "it reads too slowly");
        return false;
    }

    void Wake(Connection c)
    {
        if (c.Signalled) return;
        c.Signalled = true;
        c.Work.Release();
    }

    /// <summary> Ends one connection, after what is already on its way. What it sent and nobody has read yet is forgotten. </summary>
    public void Disconnect(uint id)
    {
        lock (_gate)
            if (_byId.TryGetValue(id, out var c)) Close(c);
    }

    // Under the gate.
    void Close(Connection c)
    {
        if (c.Ended) return;
        bool wasReady = c.Ready;
        MarkEnded(c);
        c.In.Clear();
        c.Sent.Clear();
        c.BytesIn = 0;
        c.Closing = true;
        c.Since = Now;
        if (c.Full)
        {
            c.Full = false;
            c.Room.Release();
        }
        if (wasReady) Wake(c);
    }

    /// <summary> True if this connection is protected now, as its stream says. </summary>
    public bool IsProtected(uint id)
    {
        lock (_gate)
        {
            if (!_byId.TryGetValue(id, out var c) || !c.Ready || c.Ended) return false;
            try
            {
                return Protects(c.Stream);
            }
            catch (InvalidOperationException)
            {
                return false; // closed in this moment
            }
        }
    }

    /// <summary> Where a connection comes from (see <see cref="KeyOf"/>). Null if there is none. </summary>
    public string AddressOf(uint id)
    {
        lock (_gate) return _byId.TryGetValue(id, out var c) ? c.Address : null;
    }

    /// <summary> Ends everything, without waiting: what was already sent has <see cref="CloseSeconds"/> to leave. The port is free at once. </summary>
    public void Dispose()
    {
        List<Connection> now = null;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            _stoppedAt = Now;
            _listener?.Dispose();
            foreach (var c in _alive)
            {
                if (!c.Ready || c.Ended && !c.Closing) (now ??= new()).Add(c);
                Close(c);
            }
            _open.Clear();
            _byId.Clear();
            if (_alive.Count == 0) _watch.Dispose();
        }

        if (now == null) return;
        foreach (var c in now) Dispose(c);
    }
}
