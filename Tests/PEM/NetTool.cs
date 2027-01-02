#if PEM
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OIDDA.Network;
using Kind = OIDDA.Network.OIDDATlsTransport.EventKind;

// The protected transport between two computers, without the engine: the same OIDDATlsTransport that OIDDATlsDriver uses, over whatever network is in between. See README.md, "Two computers".
static partial class PemTests
{
    // In every message. Whoever looks at the traffic must not find it.
    const string NetMarker = "ticket.OIDDA-MARKER.0123456789";

    public static int NetTool(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8; Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        string Option(string name, string otherwise) { int i = Array.IndexOf(args, name); return i > 0 && i + 1 < args.Length ? args[i + 1] : otherwise; }
        float Number(string name, float otherwise) => float.Parse(Option(name, otherwise.ToString()), System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            switch (args[0])
            {
                case "--net-server" when args.Length >= 2: return NetServer(int.Parse(args[1]), Number("--seconds", 60), Option("--pin-file", null));
                case "--net-client" when args.Length >= 4: return NetClient(args[1], int.Parse(args[2]), args[3], Number("--seconds", 60), Number("--reconnect-every", 15), (int)Number("--cuts", 0));
                case "--net-relay" when args.Length >= 4: return NetRelay(int.Parse(args[1]), args[2], int.Parse(args[3]), Number("--seconds", 60), Number("--delay", 0), Option("--stall", ""), Option("--cut", ""));
            }
        }
        catch (Exception e) when (e is FormatException or SocketException or IOException) { Console.WriteLine($"FAIL {e.GetType().Name}: {e.Message}"); return 2; }
        Console.WriteLine("""
            --net-server <port> [--seconds 60] [--pin-file <file>]
            --net-client <address> <port> <fingerprint of the server> [--seconds 60] [--reconnect-every 15] [--cuts <how many times the network will be cut, at least>]
            --net-relay <port> <address> <port> [--seconds 60] [--delay <ms each way>] [--stall <at>:<seconds>,...] [--cut <at>,...]
            """);
        return 2;
    }

    // number, the clock of the client, the marker, some noise, and the SHA-256 of all that
    static byte[] NetMessage(int number, Random random)
    {
        var noise = new byte[random.Next(0, 1100)]; random.NextBytes(noise); using var m = new MemoryStream(); using var w = new BinaryWriter(m);
        w.Write(number); w.Write(Stopwatch.GetTimestamp()); w.Write(Encoding.ASCII.GetBytes(NetMarker)); w.Write(noise); w.Flush(); var body = m.ToArray(); return body.Concat(SHA256.HashData(body)).ToArray();
    }
    static bool NetIsWhole(byte[] d) => d.Length >= 12 + 32 && SHA256.HashData(d.AsSpan(0, d.Length - 32)).AsSpan().SequenceEqual(d.AsSpan(d.Length - 32));

    static X509Certificate2 NetCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); var request = new CertificateRequest("CN=game.example", key, HashAlgorithmName.SHA256); using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null); // Windows wants a key of its own for TLS
    }

    /// <summary> Sends back what arrives. Good if somebody came, every connection was protected, and every message whole. </summary>
    static int NetServer(int port, float seconds, string pinFile)
    {
        using var certificate = NetCertificate(); var pin = OIDDATls.FingerprintOf(certificate); using var t = new OIDDATlsTransport(new() { MaxPerAddress = 64 }); t.Listen(IPAddress.Any, port, certificate, null);
        if (pinFile != null) { File.WriteAllText(pinFile + ".tmp", pin); File.Move(pinFile + ".tmp", pinFile, true); }
        Console.WriteLine($"{Environment.OSVersion.Platform}, .NET {Environment.Version}: listening on port {t.Port}\nFINGERPRINT {pin}"); int came = 0, went = 0, messages = 0, bad = 0, open = 0, refused = 0, most = 0; var clock = Stopwatch.StartNew(); var from = new HashSet<string>();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            while (t.TryTake(out var e))
                switch (e.Kind)
                {
                    case Kind.Connected: came++; most = Math.Max(most, ++open); from.Add(t.AddressOf(e.Id) ?? "?"); Console.WriteLine($"{clock.Elapsed.TotalSeconds,7:F1} s  client {e.Id} from {t.AddressOf(e.Id)}, protected: {t.IsProtected(e.Id)}"); break;
                    case Kind.Disconnected: went++; open--; Console.WriteLine($"{clock.Elapsed.TotalSeconds,7:F1} s  client {e.Id} has gone"); break;
                    case Kind.Message: messages++; if (!NetIsWhole(e.Data)) bad++; t.Send(e.Id, e.Data, false); break;
                }
            int n = t.TakeRefused(out var why); if (n > 0) { refused += n; Console.WriteLine($"{clock.Elapsed.TotalSeconds,7:F1} s  turned away or cut off: {n}, the last one because {why}"); }
            t.Flush(); Thread.Sleep(5);
        }
        bool good = came > 0 && messages > 0 && bad == 0;
        Console.WriteLine($"{(good ? "PASS" : "FAIL")} server: {came} connections from {from.Count} address(es), {went} ended, {open} open now, {messages} messages, {bad} damaged, {refused} turned away or cut off"); return good ? 0 : 1;
    }

    /// <summary> Sends numbered messages and looks at what comes back; leaves and returns on purpose, and returns when the network is cut. First it asks for a server with another certificate, which must not answer. </summary>
    static int NetClient(string host, int port, string pin, float seconds, float every, int cuts)
    {
        if (!OIDDATls.TryNormalize(new[] { pin }, out var pins)) { Console.WriteLine("FAIL that is not a fingerprint"); return 2; }
        int failed = 0; void Report(string what, bool ok, string detail) { if (!ok) failed++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what} :: {detail}"); }
        {
            using var wrong = new OIDDATlsTransport(new()); wrong.Connect(host, port, "game.example", new[] { new string('0', 64) }); var w = Stopwatch.StartNew(); bool met = false, over = false; string why = null;
            while (w.Elapsed.TotalSeconds < 15 && !over) { while (wrong.TryTake(out var e)) { met |= e.Kind == Kind.Connected; over |= e.Kind == Kind.Disconnected; } if (wrong.TakeRefused(out var y) > 0) why = y; Thread.Sleep(5); }
            Report("NET 1 a server with another certificate than the expected one: no connection", over && !met && why != null && why.Contains("certificate"), why ?? "nothing came");
        }
        var random = new Random(1); var clock = Stopwatch.StartNew(); var trips = new List<double>(); var outages = new List<double>(); int number = 0, sent = 0, back = 0, wrongOrder = 0, damaged = 0, clear = 0, connected = 0, onPurpose = 0, lostIt = 0, silent = 0; double lostAt = -1, longest = 0;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            using var t = new OIDDATlsTransport(new()); t.Connect(host, port, "game.example", pins); bool on = false, over = false; double since = 0, heard = 0, next = 0; int expected = number;
            while (!over && clock.Elapsed.TotalSeconds < seconds)
            {
                double now = clock.Elapsed.TotalSeconds;
                while (t.TryTake(out var e))
                    switch (e.Kind)
                    {
                        case Kind.Connected:
                            on = true; connected++; since = heard = next = now; if (!t.IsProtected(0) && t.AliveCount > 0) clear++;
                            if (lostAt >= 0) { outages.Add(now - lostAt); Console.WriteLine($"{now,7:F1} s  back, {now - lostAt:F1} s after it was lost"); lostAt = -1; } break;
                        case Kind.Disconnected: over = true; break;
                        case Kind.Message:
                            if (!NetIsWhole(e.Data)) { damaged++; break; }
                            if (BitConverter.ToInt32(e.Data) != expected++) wrongOrder++;
                            back++; trips.Add((Stopwatch.GetTimestamp() - BitConverter.ToInt64(e.Data, 4)) * 1000.0 / Stopwatch.Frequency); longest = Math.Max(longest, now - heard); heard = now; break;
                    }
                if (on && !over && now >= next) { if (t.Send(0, NetMessage(number, random), false)) { number++; sent++; } next = Math.Max(next + 1 / 30.0, now - 0.2); }
                t.Flush();
                // All is back: then it leaves and returns. Not in the last seconds, which show that it is still there.
                if (on && !over && every > 0 && now - since > every && now < seconds - 5 && back > 0) { onPurpose++; break; }
                Thread.Sleep(3);
            }
            if (on && over && lostAt < 0) { lostIt++; lostAt = clock.Elapsed.TotalSeconds; Console.WriteLine($"{lostAt,7:F1} s  the connection was lost"); } else if (!on && over) silent++;
            number = Math.Max(number, expected); t.Dispose(); if (over) Thread.Sleep(500);
        }
        trips.Sort(); double At(double p) => trips.Count == 0 ? double.NaN : trips[(int)(p * (trips.Count - 1))];
        Report("NET 2 messages go there and back", back > 0 && connected > 0, $"{connected} connections, {sent} sent, {back} back; there and back: median {At(0.5):F0}, 95% {At(0.95):F0}, longest {At(1):F0} ms; longest time without any: {longest:F1} s");
        Report("NET 3 in each connection all in order, none missing, none twice, none damaged", wrongOrder == 0 && damaged == 0, $"{wrongOrder} out of order, {damaged} damaged"); Report("NET 4 every connection says that it is protected", clear == 0 && connected > 0, $"{clear} not protected of {connected}");
        Report("NET 5 it is there at the end, and came back each time", lostAt < 0 && connected > 0, $"left on purpose {onPurpose}, lost {lostIt}, attempts that did not connect {silent}; away for {string.Join(", ", outages.Select(o => o.ToString("F1")))} s");
        if (cuts > 0) Report("NET 6 the network was cut, and the client noticed", lostIt >= cuts, $"{lostIt} of {cuts}");
        return failed == 0 ? 0 : 1;
    }

    /// <summary> In between, when there is no second network: carries the bytes later, stops for some seconds, or cuts every connection. It does not lose packets: with TCP that is for the system to do. </summary>
    static int NetRelay(int port, string host, int to, float seconds, float delay, string stall, string cut)
    {
        var clock = Stopwatch.StartNew(); double Now() => clock.Elapsed.TotalSeconds; float F(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture); long bytes = 0; bool seen = false;
        var stalls = stall.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split(':')).Select(s => (From: F(s[0]), To: F(s[0]) + F(s[1]))).ToArray(); var cuts = new Queue<float>(cut.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(F)); var open = new List<Socket>(); var marker = Encoding.ASCII.GetBytes(NetMarker);
        var listener = new TcpListener(IPAddress.Any, port); listener.Start(); Console.WriteLine($"relay {port} -> {host}:{to}");
        async Task Carry(Socket a, Socket b)
        {
            var line = System.Threading.Channels.Channel.CreateBounded<(double At, byte[] Data)>(1024);
            async Task Out() { await foreach (var (at, data) in line.Reader.ReadAllAsync()) { while (Now() < at || stalls.Any(s => Now() >= s.From && Now() < s.To)) await Task.Delay(1); await b.SendAsync(data); } b.Shutdown(SocketShutdown.Send); }
            var sending = Out(); var buffer = new byte[65536];
            try { int n; while ((n = await a.ReceiveAsync(buffer)) > 0) { Interlocked.Add(ref bytes, n); if (buffer.AsSpan(0, n).IndexOf(marker) >= 0) seen = true; await line.Writer.WriteAsync((Now() + delay / 1000, buffer[..n])); } } catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
            line.Writer.TryComplete(); try { await sending; } catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        }
        Task.Run(async () =>
        {
            while (true)
            {
                var a = await listener.AcceptSocketAsync(); var b = new Socket(SocketType.Stream, ProtocolType.Tcp); try { await b.ConnectAsync(host, to); } catch (SocketException) { a.Dispose(); continue; }
                a.NoDelay = b.NoDelay = true; lock (open) { open.Add(a); open.Add(b); } _ = Carry(a, b); _ = Carry(b, a);
            }
        });
        while (Now() < seconds)
        {
            if (cuts.TryPeek(out float at) && Now() >= at) { cuts.Dequeue(); lock (open) { foreach (var s in open) { s.LingerState = new LingerOption(true, 0); s.Dispose(); } open.Clear(); } Console.WriteLine($"{Now(),7:F1} s  cut"); }
            Thread.Sleep(20);
        }
        listener.Stop(); bool good = bytes > 0 && !seen; Console.WriteLine($"{(good ? "PASS" : "FAIL")} relay: {bytes} bytes carried, the marker readable in them: {seen}"); return good ? 0 : 1;
    }
}
#endif
