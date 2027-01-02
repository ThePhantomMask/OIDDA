#if PEM
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FlaxEngine.Networking;
using OIDDA.Network;
using Debug = FlaxEngine.Debug;
using Kind = OIDDA.Network.OIDDATlsTransport.EventKind;

// The protected driver, over real sockets of this computer and with real TLS. The engine is the stand-in: what it does with the driver is tried in Tests/Flax.
static partial class PemTests
{
    /// <summary> Certificates made now, in memory: none is in the repository, and nothing is added to the authorities the system trusts. </summary>
    sealed class TlsCertificates : IDisposable
    {
        readonly List<IDisposable> _all = new(); readonly X509Certificate2 _authority;
        public readonly X509Certificate2 Good, Expired, Own, Other; public readonly X509Certificate2Collection Roots = new();

        public TlsCertificates()
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); var request = new CertificateRequest("CN=OIDDA test authority", key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true)); request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            _authority = Keep(request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-400), DateTimeOffset.Now.AddDays(10))); Roots.Add(_authority);
            Good = Make("game.example", -1, 5, true); Expired = Make("game.example", -300, -2, true); Own = Make("own", -1, 5, false); Other = Make("own", -1, 5, false);
        }

        X509Certificate2 Keep(X509Certificate2 c) { _all.Add(c); return c; }

        X509Certificate2 Make(string name, int from, int to, bool signed)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256); var names = new SubjectAlternativeNameBuilder(); names.AddDnsName(name); request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false)); var (a, b) = (DateTimeOffset.Now.AddDays(from), DateTimeOffset.Now.AddDays(to));
            using var bare = signed ? request.Create(_authority, a, b, RandomNumberGenerator.GetBytes(12)) : null; using var made = signed ? bare.CopyWithPrivateKey(key) : request.CreateSelfSigned(a, b);
            return Keep(X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null)); // Windows does not serve with a key that is only in memory
        }

        public void Dispose() { foreach (var c in _all) c.Dispose(); }
    }

    /// <summary> One end, with what it has handed out so far. </summary>
    sealed class TlsEnd : IDisposable
    {
        public readonly OIDDATlsTransport T; public readonly List<OIDDATlsTransport.Event> Got = new(); public string Why; public int Refused;
        public TlsEnd(OIDDATlsTransport.Options o = null) => T = new(o ?? new());
        public TlsEnd Serve(X509Certificate2 c, int port = 0) { T.Listen(IPAddress.Loopback, port, c, null); return this; }
        public TlsEnd Dial(int port, X509Certificate2 pin = null, string name = "game.example") { T.Connect("127.0.0.1", port, name, pin == null ? null : new[] { OIDDATls.FingerprintOf(pin) }); return this; }
        public int Count(Kind kind) => Got.Count(e => e.Kind == kind);
        public IEnumerable<byte[]> Messages(uint? id = null) => Got.Where(e => e.Kind == Kind.Message && (id == null || e.Id == id)).Select(e => e.Data);
        public void Pump() { T.Flush(); while (T.TryTake(out var e)) Got.Add(e); int n = T.TakeRefused(out var why); if (n > 0) { Refused += n; Why = why; } }
        public void Dispose() => T.Dispose();
    }

    static bool TlsWait(Func<bool> done, float seconds, params TlsEnd[] ends)
    {
        var t = Stopwatch.StartNew();
        while (true) { foreach (var e in ends) e.Pump(); if (done()) return true; if (t.Elapsed.TotalSeconds > seconds) return false; Thread.Sleep(5); }
    }

    /// <summary> Whoever is between a client and a server: keeps all it sees, and can change it. </summary>
    sealed class TlsTap : IDisposable
    {
        readonly TcpListener _listener = new(IPAddress.Loopback, 0); readonly List<byte> _seen = new(); readonly List<Socket> _sockets = new(); public volatile bool Spoil; public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public TlsTap(int to)
        {
            _listener.Start(); Task.Run(async () =>
            {
                try { while (true) { var a = await _listener.AcceptSocketAsync(); var b = new Socket(SocketType.Stream, ProtocolType.Tcp); await b.ConnectAsync("127.0.0.1", to); lock (_sockets) { _sockets.Add(a); _sockets.Add(b); } _ = Carry(a, b, true); _ = Carry(b, a, false); } }
                catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
            });
        }
        async Task Carry(Socket a, Socket b, bool up)
        {
            var buffer = new byte[65536];
            try { int n; while ((n = await a.ReceiveAsync(buffer)) > 0) { lock (_seen) _seen.AddRange(buffer.Take(n)); if (Spoil && up) buffer[n - 1] ^= 1; await b.SendAsync(buffer.AsMemory(0, n)); } b.Shutdown(SocketShutdown.Send); }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { a.Dispose(); b.Dispose(); } // a reset goes through too: Linux sends one when a socket is closed before all was read
        }
        public bool Has(byte[] what) { lock (_seen) return _seen.ToArray().AsSpan().IndexOf(what) >= 0; }
        public int Bytes { get { lock (_seen) return _seen.Count; } }
        public void Dispose() { _listener.Stop(); lock (_sockets) foreach (var s in _sockets) s.Dispose(); }
    }

    /// <summary> A client of somebody else: good TLS, and then whatever it likes. </summary>
    static SslStream TlsStranger(int port)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp); socket.Connect("127.0.0.1", port); var s = new SslStream(new NetworkStream(socket, true), false); s.AuthenticateAsClient(new SslClientAuthenticationOptions { TargetHost = "x", RemoteCertificateValidationCallback = (_, _, _, _) => true }); return s;
    }
    static byte[] TlsFrame(params byte[] data) => new[] { (byte)data.Length, (byte)(data.Length >> 8) }.Concat(data).ToArray();

    static void TlsTests()
    {
        using var certs = new TlsCertificates(); const string Ticket = "ticket.ann.0123456789"; byte[] ascii = Encoding.ASCII.GetBytes(Ticket), wide = Encoding.Unicode.GetBytes(Ticket);

        // ---- Who the server is.
        {
            using var s = new TlsEnd().Serve(certs.Own); using var c = new TlsEnd().Dial(s.T.Port, certs.Own); bool met = TlsWait(() => s.Count(Kind.Connected) == 1 && c.Count(Kind.Connected) == 1, 10, s, c); uint id = s.Got.FirstOrDefault().Id;
            Check("TLS A1 the server has the certificate the client expects: connected, and both streams say they are protected", met && id != 0 && s.T.IsProtected(id) && c.T.IsProtected(0) && !s.T.IsProtected(id + 1) && !s.T.IsProtected(0), c.Why ?? s.Why ?? "");
            var random = new Random(5); var sent = new List<byte[]>(); for (int i = 0; i < 1000; i++) { var d = new byte[i == 7 ? 1500 : 1 + random.Next(300)]; random.NextBytes(d); sent.Add(d); }
            foreach (var d in sent) { c.T.Send(0, d, false); s.T.Send(id, d, false); } bool all = TlsWait(() => s.Messages().Count() == 1000 && c.Messages().Count() == 1000, 10, s, c);
            bool Same(TlsEnd e) => e.Messages().Zip(sent).All(p => p.First.AsSpan().SequenceEqual(p.Second)); Check("TLS A2 1000 messages each way, whole and in order", all && Same(s) && Same(c), $"{s.Messages().Count()} {c.Messages().Count()}");
            Check("TLS A3 a message that is empty or too long is not sent", !c.T.Send(0, Array.Empty<byte>(), false) && !c.T.Send(0, new byte[1501], false) && !c.T.Send(9, new byte[1], false)); c.Dispose(); Check("TLS A4 the client leaves: the server knows at once", TlsWait(() => s.Count(Kind.Disconnected) == 1 && s.T.AliveCount == 0, 3, s) && !s.T.IsProtected(id));
        }
        void Refused(string name, X509Certificate2 server, X509Certificate2 pin, string host, bool roots, string why)
        {
            using var s = new TlsEnd().Serve(server); using var tap = new TlsTap(s.T.Port); using var c = new TlsEnd(); if (roots) c.T.TestRoots = certs.Roots; c.T.Connect("127.0.0.1", tap.Port, host, pin == null ? null : new[] { OIDDATls.FingerprintOf(pin) });
            bool over = TlsWait(() => c.Count(Kind.Disconnected) == 1 && s.T.AliveCount == 0, 10, s, c); bool sent = c.T.Send(0, ascii, false); Check(name, over && !sent && c.Count(Kind.Connected) == 0 && !c.T.IsProtected(0) && s.Messages().Count() == 0 && (c.Why?.Contains(why) ?? false), $"{over} {c.Why}");
        }
        Refused("TLS A5 another certificate than the expected one: not connected, and nothing can be sent", certs.Other, certs.Own, "own", false, "ServerFingerprints"); Refused("TLS A6 a certificate no authority has signed, and no fingerprint", certs.Own, null, "own", false, "RemoteCertificateChainErrors");
        Refused("TLS A7 signed by an authority, with the name of another server", certs.Good, null, "other.example", true, "RemoteCertificateNameMismatch"); Refused("TLS A8 expired, by authority", certs.Expired, null, "game.example", true, "RemoteCertificateChainErrors"); Refused("TLS A9 expired, by fingerprint", certs.Expired, certs.Expired, "x", false, "expired");
        {
            using var s = new TlsEnd().Serve(certs.Good); using var c = new TlsEnd(); c.T.TestRoots = certs.Roots; c.T.Connect("127.0.0.1", s.T.Port, "game.example", null); Check("TLS A10 signed by an authority, with the right name: connected", TlsWait(() => c.Count(Kind.Connected) == 1 && c.T.IsProtected(0), 10, s, c), c.Why ?? "");
        }
        {
            string good = OIDDATls.FingerprintOf(certs.Own), colons = string.Join(":", Enumerable.Range(0, 32).Select(i => good.Substring(i * 2, 2))).ToLowerInvariant(); bool ok = OIDDATls.TryNormalize(new[] { colons, good }, out var n) && n[0] == good && n[1] == good;
            Check("TLS A11 fingerprints: colons and case do not count; an empty list, or one with a mistake, is not good", ok && new[] { null, Array.Empty<string>(), new[] { good, "" }, new[] { good, null }, new[] { good[..62] }, new[] { good[..63] + "G" } }.All(l => !OIDDATls.TryNormalize(l, out _)));
        }

        // ---- No way around it.
        {
            using var s = new TlsEnd().Serve(certs.Own); using var clear = new TcpClient(); clear.Connect("127.0.0.1", s.T.Port); var stream = clear.GetStream(); stream.Write(TlsFrame(ascii)); stream.ReadTimeout = 5000; int n; try { n = stream.Read(new byte[100]); while (n > 0) n = stream.Read(new byte[100]); } catch (System.IO.IOException) { n = 0; }
            Check("TLS B1 a client that talks in clear: cut off, and the game never hears of it", TlsWait(() => s.T.AliveCount == 0, 5, s) && n == 0 && s.Got.Count == 0 && s.Refused == 1, $"{s.Got.Count} {s.Refused} {s.Why}");
        }
        {
            var clear = new TcpListener(IPAddress.Loopback, 0); clear.Start(); var got = new List<byte>(); var server = Task.Run(() => { using var a = clear.AcceptSocket(); var b = new byte[4096]; a.ReceiveTimeout = 3000; try { int n = a.Receive(b); got.AddRange(b.Take(n)); a.Send(TlsFrame(1, 2, 3)); while ((n = a.Receive(b)) > 0) got.AddRange(b.Take(n)); } catch (SocketException) { } });
            using var c = new TlsEnd().Dial(((IPEndPoint)clear.LocalEndpoint).Port, certs.Own); bool over = TlsWait(() => c.Count(Kind.Disconnected) == 1, 10, c); server.Wait(5000); clear.Stop();
            Check("TLS B2 a server that talks in clear: the client does not connect, and does not go on in clear", over && c.Count(Kind.Connected) == 0 && got.Count > 0 && got[0] == 0x16, c.Why ?? "");
        }
        {
            int port; using (var s = new TlsEnd().Serve(certs.Own)) port = s.T.Port; using var c = new TlsEnd().Dial(port, certs.Own); Check("TLS B3 there is no server: the client is told", TlsWait(() => c.Count(Kind.Disconnected) == 1, 12, c) && c.Count(Kind.Connected) == 0 && c.Why.Contains("ConnectionRefused"), c.Why ?? "");
        }

        // ---- What can be read on the way.
        {
            using var s = new TlsEnd().Serve(certs.Own); using var tap = new TlsTap(s.T.Port); using var c = new TlsEnd().Dial(tap.Port, certs.Own); bool met = TlsWait(() => c.Count(Kind.Connected) == 1 && s.Count(Kind.Connected) == 1, 10, s, c); uint id = s.Got[0].Id;
            foreach (var d in new[] { ascii, wide }) { c.T.Send(0, d, false); s.T.Send(id, d, false); } bool arrived = TlsWait(() => s.Messages().Count() == 2 && c.Messages().Count() == 2, 10, s, c);
            Check("TLS C1 the ticket, as ASCII and as UTF-16, arrives both ways, and is not in the bytes on the wire", met && arrived && tap.Bytes > 500 && !tap.Has(ascii) && !tap.Has(wide), $"{tap.Bytes}");
            tap.Spoil = true; c.T.Send(0, new byte[] { 1, 2, 3 }, false); bool cut = TlsWait(() => s.Count(Kind.Disconnected) == 1, 10, s, c); Check("TLS C2 one bit changed on the way: the connection ends, and the message does not arrive", cut && s.Messages().Count() == 2);
        }
        {
            var clear = new TcpListener(IPAddress.Loopback, 0); clear.Start(); using var tap = new TlsTap(((IPEndPoint)clear.LocalEndpoint).Port); using var c = new TcpClient(); c.Connect("127.0.0.1", tap.Port); using var a = clear.AcceptSocket(); c.GetStream().Write(TlsFrame(ascii)); c.GetStream().Write(TlsFrame(wide)); int n = 0; var b = new byte[999]; while (n < ascii.Length + wide.Length + 4) n += a.Receive(b); clear.Stop();
            Check("TLS C3 control: the same bytes without TLS, and the same tap finds them", tap.Has(ascii) && tap.Has(wide));
        }

        // ---- Hostile clients.
        {
            using var s = new TlsEnd().Serve(certs.Own); using var bad = TlsStranger(s.T.Port); bad.Write(TlsFrame(1, 2)); bad.Write(new byte[] { 0xDD, 0x05 }); bad.Write(new byte[100]); bool cut = TlsWait(() => s.Count(Kind.Disconnected) == 1, 10, s);
            Check("TLS D1 a message that says it is longer than the longest: cut off, what came before is kept", cut && s.Messages().Count() == 1 && s.Why == "a message was too long", $"{s.Messages().Count()} {s.Why}"); using var half = TlsStranger(s.T.Port); half.Write(new byte[] { 10, 0, 1, 2 }); half.Dispose();
            Check("TLS D2 a message cut in the middle does not arrive", TlsWait(() => s.Count(Kind.Disconnected) == 2, 10, s) && s.Messages().Count() == 1);
            var random = new Random(77); for (int i = 0; i < 20; i++) { using var noise = TlsStranger(s.T.Port); var d = new byte[1 + random.Next(5000)]; random.NextBytes(d); try { noise.Write(d); } catch (System.IO.IOException) { } }
            bool over = TlsWait(() => s.Count(Kind.Disconnected) == s.Count(Kind.Connected) && s.T.AliveCount == 0, 10, s); using var c = new TlsEnd().Dial(s.T.Port, certs.Own); Check("TLS D3 noise inside good TLS, 20 times: only messages of a size that is allowed, and the server goes on", over && s.Messages().All(m => m.Length is >= 1 and <= 1500) && TlsWait(() => c.Count(Kind.Connected) == 1, 10, s, c));
        }
        {
            using var s = new TlsEnd(new() { HandshakeSeconds = 1, MaxHandshakes = 8, MaxPerAddress = 100 }).Serve(certs.Own); var silent = Enumerable.Range(0, 40).Select(_ => { var c = new TcpClient(); c.Connect("127.0.0.1", s.T.Port); return c; }).ToArray(); TlsWait(() => s.Refused >= 32, 3, s); int alive = s.T.AliveCount, refused = s.Refused;
            bool freed = TlsWait(() => s.T.AliveCount == 0, 4, s); using var good = new TlsEnd().Dial(s.T.Port, certs.Own); Check("TLS D4 40 connections that never become protected: 8 are held, and for a second", alive == 8 && refused == 32 && freed && s.Got.Count == 0, $"{alive} {refused}"); Check("TLS D5 ... then a player gets in", TlsWait(() => good.Count(Kind.Connected) == 1, 10, s, good)); foreach (var c in silent) c.Dispose();
        }
        {
            using var s = new TlsEnd(new() { MaxPerAddress = 3 }).Serve(certs.Own); var many = Enumerable.Range(0, 6).Select(_ => new TlsEnd().Dial(s.T.Port, certs.Own)).ToArray(); var all = many.Append(s).ToArray(); TlsWait(() => many.Count(c => c.Count(Kind.Connected) + c.Count(Kind.Disconnected) == 1) == 6 && s.Count(Kind.Connected) >= 3, 10, all);
            Check("TLS D6 at most so many connections from one address", s.Count(Kind.Connected) == 3 && s.Why == "too many connections from one address", $"{s.Count(Kind.Connected)} {s.Why}"); many.First(c => c.Count(Kind.Connected) == 1).Dispose(); TlsWait(() => s.T.AliveCount == 2, 5, s); using var next = new TlsEnd().Dial(s.T.Port, certs.Own); Check("TLS D7 ... one leaves, and there is a place again", TlsWait(() => next.Count(Kind.Connected) == 1, 10, s, next)); foreach (var c in many) c.Dispose();
        }
        {
            using var s = new TlsEnd(new() { MaxConnections = 2 }).Serve(certs.Own); var many = Enumerable.Range(0, 6).Select(_ => new TlsEnd().Dial(s.T.Port, certs.Own)).ToArray(); TlsWait(() => s.Count(Kind.Connected) == 2 && s.Refused == 4, 10, many.Append(s).ToArray()); Check("TLS D8 never more connections than the engine has places", s.Count(Kind.Connected) == 2 && s.Refused == 4, $"{s.Count(Kind.Connected)} {s.Refused}"); foreach (var c in many) c.Dispose();
        }
        {
            // A connection can end at any moment, also while it is being written, read or still becoming protected. It is the system's library that does the rest, and a wrong moment there is not an exception: the process is gone.
            int ended = 0, left = 0; string wrong = null; var watch = Stopwatch.StartNew();
            var pairs = Enumerable.Range(0, 6).Select(n => new Thread(() =>
            {
                try
                {
                    var rnd = new Random(n); using var s = new TlsEnd(new() { MaxPerAddress = 100 }).Serve(certs.Own); var open = new List<(TlsEnd End, double Until, int How)>();
                    while (watch.Elapsed.TotalSeconds < 6)
                    {
                        while (open.Count < 8) open.Add((new TlsEnd().Dial(s.T.Port, certs.Own), watch.Elapsed.TotalMilliseconds + rnd.Next(60), rnd.Next(3)));
                        s.Pump(); foreach (var e in s.Got) if (e.Kind == Kind.Message) s.T.Send(e.Id, e.Data, false); s.Got.Clear();
                        foreach (var (end, _, _) in open) { end.Pump(); end.Got.Clear(); for (int i = 0; i < 5; i++) end.T.Send(0, ascii, false); }
                        for (int i = open.Count - 1; i >= 0; i--)
                        {
                            if (watch.Elapsed.TotalMilliseconds < open[i].Until) continue;
                            if (open[i].How == 0) open[i].End.T.Disconnect(0); // it says goodbye, and then the game stops its network
                            else if (open[i].How == 1) for (uint id = 1; id < 20000; id++) if (s.T.IsProtected(id)) { s.T.Disconnect(id); break; }
                            open[i].End.Dispose(); open.RemoveAt(i); Interlocked.Increment(ref ended);
                        }
                    }
                    foreach (var (end, _, _) in open) end.Dispose(); if (!TlsWait(() => s.T.AliveCount == 0, 8, s)) Interlocked.Add(ref left, s.T.AliveCount);
                }
                catch (Exception e) { wrong = e.ToString(); }
            })).ToList(); pairs.ForEach(t => t.Start()); bool all = pairs.All(t => t.Join(30000));
            Check("TLS D14 hundreds of connections that end at any moment, in three ways, while both sides talk: every one is closed", all && wrong == null && left == 0 && ended > 100, $"{all} {ended} ended, {left} left, {wrong}"); Console.WriteLine($"FACT {ended} connections ended");
        }
        {
            using var s = new TlsEnd().Serve(certs.Own); using var good = new TlsEnd().Dial(s.T.Port, certs.Own); TlsWait(() => s.Count(Kind.Connected) == 1, 10, s, good); uint id = s.Got[0].Id; using var flood = TlsStranger(s.T.Port); long wrote = 0; var one = Enumerable.Repeat(TlsFrame(7), 500).SelectMany(f => f).ToArray();
            var writer = Task.Run(() => { try { while (wrote < 200_000_000) { flood.Write(one); wrote += one.Length; } } catch (Exception e) when (e is System.IO.IOException or ObjectDisposedException) { } }); 
            // It stops when the buffers of the system are full: after how long depends on the computer.
            bool held = false; for (var t = Stopwatch.StartNew(); !held && t.Elapsed.TotalSeconds < 15;) { long before = Interlocked.Read(ref wrote); Thread.Sleep(1000); held = before > 0 && Interlocked.Read(ref wrote) == before; }
             good.T.Send(0, ascii, false); good.Pump(); Thread.Sleep(100);
            s.Got.Clear(); s.T.Flush(); var turn = new List<OIDDATlsTransport.Event>(); while (s.T.TryTake(out var e)) turn.Add(e); int mine = turn.FindIndex(e => e.Kind == Kind.Message && e.Id == id); Check("TLS D9 a flood while the game is busy: it is not read any more, so it holds no memory here", held && wrote < 20_000_000, $"{wrote}");
            Check("TLS D10 ... at most 60 of its messages in one turn, and the message of another client is among the first", turn.Count(e => e.Kind == Kind.Message && e.Id != id) == 60 && mine is >= 0 and <= 3, $"{turn.Count} {mine}"); flood.Dispose(); writer.Wait(3000);
        }
        {
            using var s = new TlsEnd().Serve(certs.Own); using var slow = TlsStranger(s.T.Port); slow.Write(TlsFrame(1)); TlsWait(() => s.Messages().Any(), 10, s); uint id = s.Got[0].Id; var big = new byte[1500]; int lost = 0; for (int i = 0; i < 20000 && lost < 50; i++) { if (!s.T.Send(id, big, true)) lost++; if (i % 50 == 0) { s.Pump(); Thread.Sleep(1); } }
            bool there = s.Count(Kind.Disconnected) == 0 && s.T.IsProtected(id); Check("TLS D11 a client that does not read: messages that may be lost are left out, and it stays", lost == 50 && there && s.T.DroppedOut == 50, $"{lost} {there}"); int sent = 0; while (sent < 5000 && s.T.Send(id, big, false)) { sent++; if (sent % 50 == 0) s.Pump(); }
            Check("TLS D12 ... the others cannot be lost: when 1 MB is waiting the connection ends", sent < 1400 && TlsWait(() => s.Count(Kind.Disconnected) == 1, 5, s) && s.Why == "it reads too slowly", $"{sent} {s.Why}");
        }
        {
            using var s = new TlsEnd(new() { SilenceSeconds = 1.5, FirstMessageSeconds = 1 }).Serve(certs.Own); using var mute = TlsStranger(s.T.Port); using var gone = TlsStranger(s.T.Port); gone.Write(TlsFrame(1)); using var idle = new TlsEnd(new() { KeepAliveSeconds = 0.3 }).Dial(s.T.Port, certs.Own); TlsWait(() => s.Count(Kind.Connected) == 3, 10, s, idle); idle.T.Send(0, new byte[] { 2 }, false);
            TlsWait(() => false, 3.5f, s, idle); uint left = s.Messages().Any() ? s.Got.First(e => e.Kind == Kind.Message && e.Data[0] == 2).Id : 0; Check("TLS D13 one that says nothing after it is protected, and one that goes silent, are cut off; a player that only waits stays", s.Count(Kind.Disconnected) == 2 && s.T.IsProtected(left) && idle.Count(Kind.Disconnected) == 0, $"{s.Count(Kind.Disconnected)} {s.Why}");
        }

        // ---- Start, stop, send away.
        {
            int port = 0; bool good = true; for (int i = 0; i < 5; i++) { using var s = new TlsEnd().Serve(certs.Own, port); port = s.T.Port; var many = Enumerable.Range(0, 8).Select(_ => new TlsEnd().Dial(port, certs.Own)).ToArray(); good &= TlsWait(() => s.Count(Kind.Connected) == 8, 10, many.Append(s).ToArray()); s.Dispose(); good &= TlsWait(() => many.All(c => c.Count(Kind.Disconnected) == 1) && s.T.AliveCount == 0, 5, many); foreach (var c in many) c.Dispose(); }
            Check("TLS E1 the server stops and starts on the same port 5 times, with 8 clients: each time all know, and no connection stays", good);
        }
        {
            using var s = new TlsEnd().Serve(certs.Own); using var c = new TlsEnd().Dial(s.T.Port, certs.Own); TlsWait(() => s.Count(Kind.Connected) == 1 && c.Count(Kind.Connected) == 1, 10, s, c); uint id = s.Got[0].Id; s.T.Send(id, new byte[] { 1 }, false); s.T.Flush(); s.T.Send(id, new byte[] { 2 }, false); s.T.Disconnect(id);
            bool both = TlsWait(() => s.Count(Kind.Disconnected) == 1 && c.Count(Kind.Disconnected) == 1, 5, s, c); Check("TLS E2 sent away: both sides know, what was on its way arrives, what was sent in the same moment does not", both && c.Messages().Select(m => m[0]).SequenceEqual(new byte[] { 1 }) && !s.T.IsProtected(id), $"{both} {c.Messages().Count()}");
        }
        {
            // A socket that closes while it is being read is reset, and Windows then forgets what the other side had not read yet. This client is slow to read, and still writing.
            using var s = new TlsEnd().Serve(certs.Own); using var slow = TlsStranger(s.T.Port); slow.Write(TlsFrame(7)); TlsWait(() => s.Messages().Count() == 1, 10, s); uint id = s.Got[0].Id; s.T.Send(id, new byte[] { 1 }, false); s.T.Flush(); s.T.Disconnect(id);
            string got; try { for (int i = 0; i < 6; i++) { Thread.Sleep(50); slow.Write(TlsFrame(8)); } var frame = new byte[3]; slow.ReadExactly(frame); got = Convert.ToHexString(frame) + " then " + slow.Read(new byte[10]); } catch (System.IO.IOException e) { got = e.GetType().Name; }
            s.Pump(); Check("TLS E4 sent away while it is slow to read and still writes: it gets what was on its way, and what it writes is forgotten", got == "010001 then 0" && s.Messages().Count() == 1, $"{got}, {s.Messages().Count()}");
            Check("TLS E5 ... and if it never closes, the server does", s.T.AliveCount == 1 && TlsWait(() => s.T.AliveCount == 0, 5, s), $"{s.T.AliveCount}");
        }
        {
            bool mapped = OIDDATlsTransport.KeyOf(IPAddress.Parse("::ffff:203.0.113.9")) == "203.0.113.9" && OIDDATlsTransport.KeyOf(IPAddress.Parse("203.0.113.9")) == "203.0.113.9"; string a = OIDDATlsTransport.KeyOf(IPAddress.Parse("2001:db8:1:2::1")), b = OIDDATlsTransport.KeyOf(IPAddress.Parse("2001:db8:1:2:ffff::9")), d = OIDDATlsTransport.KeyOf(IPAddress.Parse("2001:db8:1:3::1")); Check("TLS E3 one address: an IPv4 one however it is written, and the whole /64 of an IPv6 one", mapped && a == b && a != d, $"{a} {b} {d}");
        }
        TlsDriverTests(certs);
    }

    // The driver as the engine calls it, and what OIDDA asks it.
    static void TlsDriverTests(TlsCertificates certs)
    {
        static (OIDDATlsDriver, NetworkPeer) Make(ushort port) { var d = new OIDDATlsDriver(); var p = new NetworkPeer { NetworkDriver = d }; d.Initialize(p, new NetworkConfig { Address = "127.0.0.1", Port = port, ConnectionsLimit = 10, MessageSize = 1500 }); return (d, p); }
        static List<NetworkEvent> Pump(OIDDATlsDriver d, List<NetworkEvent> into) { while (d.PopEvent(out var e)) into.Add(e); return into; }
        static NetworkMessage Message(NetworkPeer p, byte[] data) { var m = p.CreateMessage(); m.WriteBytes(data, data.Length); return m; }
        int probe; { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); probe = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); } ushort port = (ushort)probe;
        OIDDATls.ResetForTests(); OIDDAPlayerAuth.ResetForTests(); OIDDAProviderGuard.Clock = OIDDAProviderGuard.DefaultClock;
        try
        {
            OIDDATls.ListenAddress = IPAddress.Loopback; Debug.Lines.Clear(); bool none = Make(port).Item1.Listen(); using var bare = X509CertificateLoader.LoadCertificate(certs.Own.Export(X509ContentType.Cert)); OIDDATls.ServerCertificate = bare; bool noKey = Make(port).Item1.Listen(); OIDDATls.ServerCertificate = certs.Expired; bool expired = Make(port).Item1.Listen();
            OIDDATls.ServerCertificate = certs.Own; OIDDATls.MaxConnectionsPerAddress = 0; bool zero = Make(port).Item1.Listen(); OIDDATls.MaxConnectionsPerAddress = 16; OIDDATls.ServerFingerprints = new[] { "not a fingerprint" }; bool wrong = Make(port).Item1.Connect(); OIDDATls.ServerFingerprints = Array.Empty<string>(); bool empty = Make(port).Item1.Connect();
            Check("TLS F1 no certificate, one without its key, an expired one, a limit of 0, fingerprints that are wrong or none: it does not start, and the log says why", !none && !noKey && !expired && !zero && !wrong && !empty && Debug.Lines.Count(l => l.StartsWith("E ") && l.Contains("does not start")) == 6, string.Join("|", Debug.Lines));
            var (sd, sp) = Make(port); var (cd, cp) = Make(port); var se = new List<NetworkEvent>(); var ce = new List<NetworkEvent>(); OIDDATls.ServerFingerprints = new[] { OIDDATls.FingerprintOf(certs.Own) }; bool up = sd.Listen(); Debug.Lines.Clear(); bool taken = Make(port).Item1.Listen(); Check("TLS F2 the port is taken: the second server does not start", up && !taken && Debug.Lines.Count(l => l.Contains("cannot be used")) == 1); cd.Connect();
            void Both(Func<bool> until) { var t = Stopwatch.StartNew(); while (!until() && t.Elapsed.TotalSeconds < 10) { Pump(sd, se); Pump(cd, ce); Thread.Sleep(5); } }
            Both(() => se.Count == 1 && ce.Count == 1); var connection = se[0].Sender; cd.SendMessage(NetworkChannelType.ReliableOrdered, Message(cp, new byte[] { 1, 2, 3 })); sd.SendMessage(NetworkChannelType.Unreliable, Message(sp, new byte[] { 4, 5 }), new[] { connection, new NetworkConnection { ConnectionId = 99 } }); Both(() => se.Count == 2 && ce.Count == 2);
            static byte[] Read(NetworkEvent e) { var b = new byte[e.Message.BufferSize]; e.Message.ReadBytes(b, b.Length); return b; }
            Check("TLS F3 through the calls of the engine: the events, the sizes and the contents", se[0].EventType == NetworkEventType.Connected && se[1].EventType == NetworkEventType.Message && Read(se[1]).SequenceEqual(new byte[] { 1, 2, 3 }) && Read(ce[1]).SequenceEqual(new byte[] { 4, 5 }) && se[1].Sender.ConnectionId == connection.ConnectionId); Check("TLS F4 on a client the server is not connection 0, which the engine takes for the client itself", ce.All(e => e.Sender.ConnectionId != 0));

            // ---- What OIDDA knows by itself when the engine uses it.
            var one = new NetworkClient { ClientId = 7, Connection = connection }; var two = new NetworkClient { ClientId = 8, Connection = new NetworkConnection { ConnectionId = 99 } };
            NetworkManager.Mode = NetworkManagerMode.Server; NetworkManager.Clients = new[] { one, two }; bool before = OIDDATransport.Security == null && !OIDDATransport.IsProtected(7); NetworkManager.Peer = sp;
            Check("TLS G1 a driver the engine does not use says nothing; the one it uses is asked without a word from the game", before && OIDDATransport.Security != null && OIDDATransport.IsProtected(7)); Check("TLS G2 ... about the connection of that client, and not about one that is not there", !OIDDATransport.IsProtected(8) && !OIDDATransport.IsProtected(9) && !OIDDATransport.IsProtected(0)); Check("TLS G3 the address comes from the connection", OIDDATransport.AddressOf(7) == "127.0.0.1" && OIDDATransport.AddressOf(8) == null);
            int Ask(NetworkClient client) { var data = new NetworkClientConnectionData { Client = client }; OIDDATransport.OnClientConnecting(ref data); return data.Result; }
            OIDDATransport.RequireProtected = true; Debug.Lines.Clear(); bool right = Ask(one) == 0 && Ask(two) != 0 && Ask(two) != 0; NetworkManager.Peer = new NetworkPeer(); bool other = Ask(one) != 0; NetworkManager.Peer = null; right &= other && Ask(one) != 0; OIDDATransport.RequireProtected = false; right &= Ask(one) == 0;
            Check("TLS G4 protection required: only the protected connection may become a client, with another driver nobody, and the log says it once", right && Debug.Lines.Count(l => l.StartsWith("W ") && l.Contains("is not protected")) == 1); var refused = new NetworkClientConnectionData { Client = one, Result = 5 }; OIDDATransport.OnClientConnecting(ref refused); Check("TLS G5 ... and a refusal of the game stays", refused.Result == 5);
            OIDDATransport.RequireProtected = true; OIDDATransport.Security = new FakeTransport { Says = id => id == 8 }; Check("TLS G6 an answer of the game comes before that of the driver", Ask(two) == 0 && Ask(one) != 0); OIDDATransport.Security = null; NetworkManager.Mode = NetworkManagerMode.Client; NetworkManager.Peer = cp; Check("TLS G7 on a client: the connection to the server, and no other", OIDDATransport.Allows(OIDDANetworkIds.Server) && !OIDDATransport.Allows(7));
            sd.Disconnect(connection); Both(() => se.Count == 3 && ce.Count == 3); Check("TLS G8 sent away: both engines hear of it, and the stream is not protected any more", se[2].EventType == NetworkEventType.Disconnected && ce[2].EventType == NetworkEventType.Disconnected && !OIDDATransport.Allows(OIDDANetworkIds.Server)); cd.Dispose(); sd.Dispose(); Check("TLS G9 after Dispose it takes calls and does nothing", !sd.PopEvent(out _) && sd.GetStats().TotalDataSent == 0);
        }
        finally { NetworkManager.Peer = null; NetworkManager.Clients = Array.Empty<NetworkClient>(); NetworkManager.Mode = NetworkManagerMode.Offline; OIDDATls.ResetForTests(); OIDDAPlayerAuth.ResetForTests(); }
    }
}
#endif
