using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;
using Debug = FlaxEngine.Debug;

namespace Game;

/// <summary> RPCs of the test itself: on which thread the engine runs them, and how long they take. </summary>
public class Probe : Script
{
    public static int OnMain, Elsewhere;
    public static readonly List<double> RoundTrips = new();
    public static readonly List<int> Back = new(), Frames = new();
    public static int Came;
    public override void OnUpdate() { if (!NetworkManager.IsOffline) NetworkReplicator.AddObject(this); }
    public static void Note() { if (Platform.IsInMainThread) OnMain++; else Elsewhere++; }
    [NetworkRpc(Server = true)] public void Ping(long ticks, int number, NetworkRpcParams rpc = new NetworkRpcParams())
    {
        Note();
        Came++;
        Pong(ticks, number, new NetworkRpcParams { TargetIds = new[] { rpc.SenderId } });
    }
    [NetworkRpc(Client = true)] public void Pong(long ticks, int number, NetworkRpcParams rpc = new NetworkRpcParams())
    {
        Note();
        Back.Add(number);
        RoundTrips.Add((Stopwatch.GetTimestamp() - ticks) * 1000.0 / Stopwatch.Frequency);
    }
}

/// <summary> The scenario "competitive": what a game with that setting does when its driver is the default one. The editor does not build such a game, so the setting is turned on here. </summary>
public class MakeCompetitive : GamePlugin
{
    // Every plugin is made before the first one is initialized, and OIDDAPlugin has read the settings before OIDDANetworkPlugin looks at them.
    public MakeCompetitive()
    {
        if (Environment.GetEnvironmentVariable("OIDDA_RT_SCENARIO") == "competitive")
            PluginManager.PluginLoading += plugin => { if (plugin is OIDDANetworkPlugin) OIDDAPlugin.Instance.Settings.Competitive = true; };
    }
}

[PluginLoadOrder(InitializeAfter = typeof(OIDDANetworkPlugin))]
public class RealTest : GamePlugin
{
    sealed class Accounts : IOIDDAPlayerAuthenticator
    {
        public int Calls;
        // ticket.<name>.<number>: this service would take the same ticket for ever.
        public OIDDAAuthResult Authenticate(in OIDDAAuthRequest r)
        {
            Calls++;
            Probe.Note();
            var p = r.Credential.Split('.');
            return p.Length == 3 && p[0] == "ticket" ? OIDDAAuthResult.AcceptOnce("profile-" + p[1]) : OIDDAAuthResult.Rejected;
        }
    }
    sealed class Memory : IOIDDAProfileProvider
    {
        public readonly Dictionary<string, byte[]> Data = new();
        public bool TrySave(string key, byte[] data) { Data[key] = data; return true; }
        public bool TryLoad(string key, out byte[] data) => Data.TryGetValue(key, out data);
        public bool TryDelete(string key) => Data.Remove(key);
    }

    string _role, _dir;
    IEnumerator<Func<bool>> _steps;
    Func<bool> _wait;
    float _until;
    int _pass, _fail;
    string _step = "start";
    Accounts _accounts;
    int _ticket;
    readonly Memory _profiles = new();
    int _slow;
    // The game was cooked with OIDDATlsDriver in its Network Settings; the short scenario without protection, on the default driver.
    bool _tls, _clear;
    X509Certificate2 _certificate;
    int _asked;
    static OIDDAManager Manager => OIDDAPlugin.Instance.Manager;
    static OIDDANetworkSync Sync => Level.FindScript<OIDDANetworkSync>();
    static OIDDAStateCache Cache => OIDDANetworkPlugin.Cache;

    public override void Initialize()
    {
        base.Initialize();
        _role = Environment.GetEnvironmentVariable("OIDDA_RT_ROLE");
        _dir = Environment.GetEnvironmentVariable("OIDDA_RT_DIR");
        if (string.IsNullOrEmpty(_role)) return;
        _tls = Environment.GetEnvironmentVariable("OIDDA_RT_DRIVER") == "tls";
        _clear = Environment.GetEnvironmentVariable("OIDDA_RT_SCENARIO") == "clear";
        if (_tls) OIDDATransport.RequireProtected = true;
        OIDDAProfileStore.Provider = _profiles;
        Scripting.Update += Tick;
        NetworkManager.ClientConnected += _ => Probe.Note();
        NetworkManager.ClientDisconnected += _ => Probe.Note();
        NetworkManager.StateChanged += Probe.Note;
        NetworkManager.ClientConnecting += Connecting;
        if (_role is "server" or "host") { OIDDAPlayerAuth.Authenticator = _accounts = new Accounts(); _steps = _clear ? ClearServerSteps() : ServerSteps(); }
        else { OIDDAPlayerCredential.Provider = () => { _asked++; return Credential; }; _steps = _clear ? ClearClientSteps() : ClientSteps(); }
    }
    public override void Deinitialize() { Scripting.Update -= Tick; base.Deinitialize(); }

    string _build = "build-1"; int _turnedAway;
    void Connecting(ref NetworkClientConnectionData data)
    {
        Probe.Note();
        if (NetworkManager.Mode == NetworkManagerMode.Client) { data.PayloadData = System.Text.Encoding.ASCII.GetBytes(_build); return; }
        if (data.PayloadData == null || System.Text.Encoding.ASCII.GetString(data.PayloadData) != "build-1") { _turnedAway++; data.Result = 1; }
    }

    void Write(string line) { File.AppendAllText(Path.Combine(_dir, $"result-{_role}.txt"), line + "\n"); Debug.Log("[RT] " + line); }
    void Check(string name, bool ok, string detail = "")
    {
        if (ok) _pass++;
        else _fail++;
        Write($"{(ok ? "PASS" : "FAIL")} {name}{(detail == "" ? "" : " :: " + detail)}");
    }
    void Signal(string name)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p + ".tmp", Stopwatch.GetTimestamp().ToString());
        File.Move(p + ".tmp", p, true);
    }
    bool Has(string name) => File.Exists(Path.Combine(_dir, name)); long At(string name) => long.Parse(File.ReadAllText(Path.Combine(_dir, name)));
    Func<bool> Until(string what, Func<bool> f, float seconds = 20f) { _step = what; _until = Time.UnscaledGameTime + seconds; return f; }
    Func<bool> Seconds(float s) { float t = Time.UnscaledGameTime + s; return Until("wait", () => Time.UnscaledGameTime >= t, s + 5f); }

    void Tick()
    {
        try
        {
            if (_wait != null)
            {
                if (_wait()) _wait = null;
                else if (Time.UnscaledGameTime < _until) return;
                else { Check($"(step '{_step}' did not come)", false); _wait = null; if (++_slow > 2) { End(); return; } }
            }
            if (_steps.MoveNext()) _wait = _steps.Current; else End();
        }
        catch (Exception e) { Check($"(exception in step '{_step}')", false, e.ToString()); End(); }
    }
    void End()
    {
        Scripting.Update -= Tick;
        Write($"FACT pings that arrived here {Probe.Came}");
        Write($"{_pass} passed, {_fail} failed; callbacks on the main thread {Probe.OnMain}, elsewhere {Probe.Elsewhere}");
        Signal("end-" + _role);
        Engine.RequestExit(_fail == 0 ? 0 : 1);
    }

    // ------------------------------------------------------------------ server
    uint IdOf(string name)
    {
        foreach (var c in NetworkManager.Clients) if (Sync.TryGetProfileId(c.ClientId, out var p) && p == "profile-" + name) return c.ClientId;
        return 0;
    }
    static OIDDASessionStats Stats => ((OIDDAServerSession)typeof(OIDDANetworkSync).GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(Sync)).Stats;

    // A certificate made now, that no authority has signed: the clients know it by its fingerprint. The key never leaves the process, except to the store of Windows, until the certificate is disposed.
    void MakeCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=oidda-real-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(2));
        _certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
        OIDDATls.ServerCertificate = _certificate;
        OIDDATls.ListenAddress = IPAddress.Parse("127.0.0.2"); // the program in the middle is at 127.0.0.1
        File.WriteAllText(Path.Combine(_dir, "pin"), OIDDATls.FingerprintOf(_certificate));
    }

    IEnumerator<Func<bool>> ServerSteps()
    {
        yield return Until("the scene", () => OIDDAPlugin.Instance && Manager && Sync);
        // ---- The variables of the engine, without the stub.
        {
            var g = FlaxEngine.Content.CreateVirtualAsset<GameplayGlobals>();
            g.DefaultValues = new Dictionary<string, object> { ["a"] = 1f, ["b"] = 2f };
            g.ResetValues();
            g.SetValue("zzz", 5f);
            bool ignored = !g.Values.ContainsKey("zzz");
            g.SetValue("a", 9f);
            bool set = g.Values["a"].Equals(9f);
            var s = (IRemovableValueStore)Activator.CreateInstance(typeof(OIDDAManager).Assembly.GetType("OIDDA.Data.GameplayGlobalsStore")
                ?? typeof(OIDDAManager).Assembly.GetTypes().First(t => t.Name == "GameplayGlobalsStore"),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { g }, null);
            s.SetValue("zzz", 5f);
            bool added = s.Values.ContainsKey("zzz");
            s.Remove("a");
            bool removed = !g.Values.ContainsKey("a") && g.Values.ContainsKey("b");
            Check("REAL 1 GameplayGlobals: a value is written, and Remove of the store takes it away", set && removed,
                $"set {set}, removed {removed}; a name that is not there: engine ignores it {ignored}, through the store added {added}");
        }
        {
            var m = Manager;
            var c = m.DefaultContext;
            var before = OIDDAProfile.Capture(c);
            var x = m.RegisterPlayer(50);
            x.Store.SetValue("OnlyInProfile", 3f);
            x.Store.SetValue("Health", 12f);
            var data = OIDDAProfile.Capture(x);
            bool ok = OIDDAProfile.TryRestore(c, data, out var r);
            var v = c.Store.Values;
            Check("REAL 2 a profile with a variable more, into the globals of the engine", ok == (r == ProfileRestoreResult.Restored),
                $"{r}; Health {v["Health"]}, new variable there {v.ContainsKey("OnlyInProfile")}");
            OIDDAProfile.TryRestore(c, before, out r);
            m.UnregisterPlayer(50);
        }
        if (_tls)
        {
            bool none = NetworkManager.StartServer();
            Check("REAL T1 the protected driver without a certificate: the server does not start, and nothing else takes its place", none
                && NetworkManager.IsOffline, $"{NetworkManager.State}");
            if (!NetworkManager.IsOffline) NetworkManager.Stop();
            yield return Seconds(0.3f);
            MakeCertificate();
        }
        bool host = _role == "host";
        bool failed = host ? NetworkManager.StartHost() : NetworkManager.StartServer();
        Check($"REAL 3 the engine starts as {_role}", !failed);
        Signal("up");
        yield return Until("ann is recognised", () => IdOf("ann") != 0, 40f);
        uint ann = IdOf("ann");
        Check("REAL 4 a client of another process sends its ticket by RPC and is recognised", ann != 0 && Manager.HasPlayer(ann), $"client {ann}");
        Signal("ann-in");

        yield return Until("the copy arrives", () => NetworkManager.Clients.Any(c => Sync.GetAuthStatus(c.ClientId) == OIDDAAuthStatus.Replayed));
        uint bob = NetworkManager.Clients.First(c => Sync.GetAuthStatus(c.ClientId) == OIDDAAuthStatus.Replayed).ClientId;
        Check("REAL 5 another process sends a copy of the same ticket: Replayed, no profile", !Sync.TryGetProfileId(bob, out string _)
            && IdOf("ann") == ann && _accounts.Calls == 1, $"asked {_accounts.Calls}");
        Signal("copy-refused");
        yield return Until("everybody is in", () => IdOf("bob") != 0 && IdOf("carl") != 0 && IdOf("dana") != 0, 40f);
        bob = IdOf("bob");
        Check("REAL 5b a client refused in ClientConnecting never becomes a player", _turnedAway == 1 && Has("c4-refused"), $"refused {_turnedAway}");
        Check("REAL 6 four clients, four identities", new[] { "ann", "bob", "carl", "dana" }.Select(IdOf).Distinct().Count() == 4);

        Manager.SetPlayerGroup(ann, 1);
        Manager.SetPlayerGroup(bob, 2);
        Manager.SetPlayerGroup(IdOf("carl"), 3);
        Manager.SetPlayerGroup(IdOf("dana"), 3);
        yield return Seconds(1f);
        Signal("groups");
        yield return Until("the clients looked at the groups", () => Has("c1-groups") && Has("c2-groups") && Has("c3-groups") && Has("c4-groups"));
        for (int i = 0; i < 20; i++)
        {
            Manager.SetPlayerGroup(bob, i % 2 == 0 ? 1u : 2u);
            Signal("move" + i);
            yield return Until("bob sees the move", () => Has("moved" + i));
            yield return Seconds(0.15f + i * 0.011f);
        }

        var store = Manager.GetContext(ann).Store;
        store.SetValue("aim", 0f);
        var damage = store.GetValue<object>("EnemyDamage");
        var s0 = Stats;
        Signal("metrics");
        yield return Until("the metrics are sent", () => Has("c1-metrics"));
        yield return Seconds(0.5f);
        var s1 = Stats;
        store = Manager.GetContext(ann).Store;
        float now = store.GetValue<float>("EnemyDamage");
        Check("REAL 7 the metric that is allowed arrives, brought inside the range", store.GetValue<float>("Health") == 100f,
            $"{store.GetValue<object>("Health")}");
        Check("REAL 8 a variable that a rule changes cannot be written by a client", now != 77f && s1.ReportsServerOwned > s0.ReportsServerOwned,
            $"{damage} -> {now}, refused {s1.ReportsServerOwned}");
        Check("REAL 9 NaN, infinity and a name that is not on the list", s1.ReportsInvalid - s0.ReportsInvalid == 3
            && !store.Values.ContainsKey("cheat"), $"{s1.ReportsInvalid - s0.ReportsInvalid}");
        Check("REAL 10 a metric that needs a check, with no validator: not written, and not a proof", store.GetValue<float>("aim") == 0f
            && s1.ReportsUnverified > 0 && !Sync.TryGetTrustedMetric(ann, "aim", out _)
            && Sync.GetMetricOrigin(ann, "Health") == OIDDAMetricOrigin.ClientReported);
        Check("REAL 11 a flood is limited", s1.ReportsLimited > s0.ReportsLimited, $"{s1.ReportsLimited - s0.ReportsLimited} dropped");

        store.SetValue("Mark", 777f);
        Signal("leave");
        yield return Until("ann leaves", () => NetworkManager.Clients.All(c => c.ClientId != ann));
        yield return Seconds(0.5f);
        Check("REAL 12 a client that stops: its player is taken away", !Manager.HasPlayer(ann));
        int asked = _accounts.Calls;
        Signal("left");
        yield return Until("ann comes back with the old ticket",
            () => NetworkManager.Clients.Any(c => Sync.GetAuthStatus(c.ClientId) == OIDDAAuthStatus.Replayed));
        uint again = NetworkManager.Clients.First(c => Sync.GetAuthStatus(c.ClientId) == OIDDAAuthStatus.Replayed).ClientId;
        Check("REAL 13 the old ticket after a reconnection is refused", IdOf("ann") == 0 && _accounts.Calls == asked
            && !Manager.GetContext(again).Store.Values.ContainsKey("Mark"));
        Signal("old-refused");
        yield return Until("ann comes back", () => IdOf("ann") != 0);
        ann = IdOf("ann");
        Check("REAL 14 a new ticket: same player, same state, same group", ann == again
            && Manager.GetContext(ann).Store.GetValue<float>("Mark") == 777f && Manager.GetContext(ann).GroupId == 1,
            $"{Manager.GetContext(ann).Store.GetValue<object>("Mark")} group {Manager.GetContext(ann).GroupId}");

        // ---- The engine can send one client away.
        bob = IdOf("bob");
        uint ghost = bob;
        var client = NetworkManager.GetClient(bob);
        NetworkManager.Peer.Disconnect(client.Connection);
        // The default driver says it once, and a packet can be lost: then the client only notices that nothing comes any more, after about 30 seconds.
        float sentAway = Time.UnscaledGameTime;
        yield return Until("bob knows", () => Has("c2-kicked"), 60f);
        Write($"FACT the client knew that it was sent away after {Time.UnscaledGameTime - sentAway:F1} s");
        yield return Seconds(3f);
        bool there = NetworkManager.Clients.Any(c => c.ClientId == ghost);
        Write($"FACT after NetworkManager.Peer.Disconnect the client is offline, and 3 seconds later the server still has it in NetworkManager.Clients: {there}{(there ? $" (state {client.State})" : "")}");
        Signal("bob-again");
        if (_tls)
        {
            yield return Until("bob is back at once", () => IdOf("bob") != 0, 30f);
            Check("REAL T2 sent away with the protected driver: the server knows too, so its place and its profile are free", !there && IdOf("bob") != 0);
        }
        else
        {
            yield return Until("bob waits", () => NetworkManager.Clients.Any(c => Sync.GetAuthStatus(c.ClientId) == OIDDAAuthStatus.InUse), 30f);
            Check("REAL 15 ... so its profile is in use, and the player that comes back waits", there
                && NetworkManager.Clients.Any(c => Sync.GetAuthStatus(c.ClientId) == OIDDAAuthStatus.InUse));
        }
        Sync.RevokeProfile("profile-bob");
        yield return Seconds(0.3f);
        Check("REAL 16 RevokeProfile frees it, and withdraws the ticket that was waiting too", IdOf("bob") == 0);
        Signal("revoked");
        yield return Until("bob is back", () => IdOf("bob") != 0, 30f);
        bob = IdOf("bob");
        Check("REAL 16b ... with a new ticket it is in", bob != 0 && (_tls || bob != ghost)); // without a ghost the engine gives the number again
        Manager.GetContext(bob).Store.SetValue("Mark", 5f);
        bool revoked = Sync.RevokeProfile("profile-bob");
        yield return Seconds(0.3f);
        Check("REAL 17 RevokeProfile of a player that is there: it stays connected, without the identity and the state", revoked
            && !Sync.TryGetProfileId(bob, out string _) && Sync.GetAuthStatus(bob) == OIDDAAuthStatus.Revoked && Manager.HasPlayer(bob)
            && !Manager.GetContext(bob).Store.Values.ContainsKey("Mark"));
        Signal("revoked2");
        yield return Until("bob logs in again", () => IdOf("bob") != 0);

        // ---- Everybody leaves and comes back at once, again and again.
        var names = new[] { "ann", "bob", "carl", "dana" };
        for (int n = 0; n < 4; n++) Manager.GetContext(IdOf(names[n])).Store.SetValue("Mark", 1000f + n);
        bool right = true;
        double worst = 0;
        int resumed = Stats.Resumed;
        for (int i = 0; i < 6; i++)
        {
            // When the goodbye of a client is lost the engine needs about 30 s to notice, and its player waits until then.
            var old = NetworkManager.Clients.Select(c => c.ClientId).ToHashSet();
            Signal("storm" + i);
            long start = Stopwatch.GetTimestamp();
            yield return Until("everybody is back", () => names.All(n => IdOf(n) != 0 && !old.Contains(IdOf(n))), 60f);
            worst = Math.Max(worst, (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
            for (int n = 0; n < 4; n++) right &= IdOf(names[n]) != 0 && Manager.GetContext(IdOf(names[n])).Store.GetValue<float>("Mark") == 1000f + n;
            yield return Seconds(0.4f);
        }
        Check("REAL 18 four clients reconnect at the same time, 6 times: each one has its own state", right
            && Manager.PlayerCount == 5 + (_tls ? 0 : NetworkManager.Clients.Count(c => c.ClientId == ghost)),
            $"resumed {Stats.Resumed - resumed}, slowest {worst:F0} ms, players {Manager.PlayerCount}");

        if (_tls)
        {
            var ids = NetworkManager.Clients.Where(c => c.ClientId != NetworkManager.LocalClientId).Select(c => c.ClientId).ToArray();
            var type = NetworkManager.Peer.NetworkDriver?.GetType().Name;
            Check("REAL T3 the streams of all the clients say that they are protected, and nobody else is", ids.Length == 4 && ids.All(OIDDATransport.Security.IsProtected)
                && !OIDDATransport.Security.IsProtected(4711), $"{ids.Length} clients, driver {type}, bytes {NetworkManager.Peer.NetworkDriver?.GetStats().TotalDataReceived}");
        }

        // ---- A process that dies.
        Signal("die");
        uint carl = IdOf("carl");
        start2 = Time.UnscaledGameTime;
        yield return Until("carl is missed", () => NetworkManager.Clients.All(c => c.ClientId != carl), 60f);
        Check("REAL 19 a process that is killed: the engine notices, and the player is kept for its return",
            !NetworkManager.Clients.Any(c => c.ClientId == carl), $"after {Time.UnscaledGameTime - start2:F1} s");

        // ---- The server stops and starts.
        NetworkManager.Stop();
        yield return Until("the server is off", () => NetworkManager.IsOffline);
        Check("REAL 20 the server stops: no player is left, and the profiles are saved", Manager.PlayerCount == 1
            && names.All(n => _profiles.Data.ContainsKey("profile-" + n)),
            $"players {Manager.PlayerCount}, profiles {string.Join(",", _profiles.Data.Keys.Select(k => k.Length))}");
        yield return Until("the clients know", () => Has("c1-down") && Has("c2-down") && Has("c4-down"), 40f);
        failed = host ? NetworkManager.StartHost() : NetworkManager.StartServer();
        Signal("up2");
        yield return Until("old ticket after the restart",
            () => NetworkManager.Clients.Any(c => Sync.GetAuthStatus(c.ClientId) == OIDDAAuthStatus.Replayed), 30f);
        Check("REAL 21 the server starts again: the tickets of before are refused", !failed
            && NetworkManager.Clients.Any(c => Sync.GetAuthStatus(c.ClientId) == OIDDAAuthStatus.Replayed) && IdOf("ann") == 0);
        Signal("old2");
        yield return Until("ann after the restart", () => IdOf("ann") != 0, 30f);
        yield return Seconds(0.3f);
        Check("REAL 22 ... and a new one finds the state of before", Manager.GetContext(IdOf("ann"))?.Store.GetValue<float>("Mark") == 1000f);
        Check("REAL 23 every RPC and event of the engine came on the game thread", Probe.Elsewhere == 0 && Probe.OnMain > 20,
            $"{Probe.OnMain} {Probe.Elsewhere}");
        Signal("finish"); yield return Until("the clients end", () => Has("end-c1") && Has("end-c2") && Has("end-c4"), 20f); NetworkManager.Stop();
    }
    float start2;

    // ---- Without protection, on the default driver: what is refused, and what the program in the middle can read.
    IEnumerator<Func<bool>> ClearServerSteps()
    {
        yield return Until("the scene", () => OIDDAPlugin.Instance && Manager && Sync);
        OIDDATransport.RequireProtected = true;
        Check("CLEAR 1 the engine starts as server", !NetworkManager.StartServer());
        Signal("up");
        yield return Until("the first client", () => Has("c1-refused"), 60f);
        yield return Seconds(1f);
        // ENet does not tell the engine about a client that the server itself sent away, so the engine keeps an entry for it: what counts is that none is connected.
        Check("CLEAR 2 protection required, default driver: the client never becomes a player, and its ticket is not looked at", !NetworkManager.Clients.Any(In)
            && !NetworkManager.Clients.Any(c => Manager.HasPlayer(c.ClientId)) && _accounts.Calls == 0, $"{NetworkManager.Clients.Count(In)} connected, {_accounts.Calls} calls");
        Write($"FACT after 3 refused attempts NetworkManager.Clients has: {string.Join(", ", NetworkManager.Clients.Select(c => $"{c.ClientId} {c.State}"))}");
        OIDDATransport.RequireProtected = false;
        Signal("open");
        yield return Until("the second client", () => Has("c1-silent"), 60f);
        Check("CLEAR 3 protection required only by the client: it is connected, and sends no ticket", NetworkManager.Clients.Count(In) == 1 && _accounts.Calls == 0
            && Sync.GetAuthStatus(NetworkManager.Clients.First(In).ClientId) == OIDDAAuthStatus.None, $"{NetworkManager.Clients.Count(In)} connected");
        Signal("now");
        yield return Until("ann", () => IdOf("ann") != 0, 30f);
        Check("CLEAR 4 protection required by nobody: the ticket arrives", IdOf("ann") != 0);
        OIDDATransport.RequireProtected = true;
        Sync.RevokeProfile("profile-ann");
        Signal("again");
        yield return Until("not protected", () => NetworkManager.Clients.Any(c => In(c) && Sync.GetAuthStatus(c.ClientId) == OIDDAAuthStatus.NotProtected), 30f);
        Check("CLEAR 5 a client that was already in when protection became required: NotProtected, and the service is not asked", _accounts.Calls == 1
            && Sync.GetAuthStatus(NetworkManager.Clients.First(In).ClientId) == OIDDAAuthStatus.NotProtected, $"{_accounts.Calls} calls");
        Signal("finish");
        yield return Until("the client ends", () => Has("end-c1"), 20f);
        NetworkManager.Stop();
    }

    static bool In(NetworkClient c) => c.State == NetworkConnectionState.Connected;

    IEnumerator<Func<bool>> ClearClientSteps()
    {
        yield return Until("the server", () => OIDDAPlugin.Instance && Sync && Has("up"), 60f);
        for (int i = 0; i < 3; i++)
        {
            Join();
            yield return Until("refused", () => NetworkManager.IsOffline || NetworkManager.State == NetworkConnectionState.Disconnected, 40f);
            Check("CLEAR C1 a server that requires protection refuses the connection", NetworkManager.State != NetworkConnectionState.Connected && _asked == 0, $"{NetworkManager.State}");
            if (!NetworkManager.IsOffline) NetworkManager.Stop();
            yield return Seconds(0.5f);
        }
        Signal("c1-refused");
        yield return Until("open", () => Has("open"), 60f);
        OIDDATransport.RequireProtected = true;
        Join();
        yield return Until("connected", () => NetworkManager.State == NetworkConnectionState.Connected, 40f);
        yield return Seconds(3f);
        Check("CLEAR C2 a client that requires protection does not even ask for its ticket", NetworkManager.State == NetworkConnectionState.Connected && _asked == 0);
        Signal("c1-silent");
        yield return Until("now", () => Has("now"), 60f);
        Signal("ticket-in-clear"); // from here on the program in the middle can find it
        OIDDATransport.RequireProtected = false;
        yield return Until("again", () => Has("again"), 60f);
        _ticket++;
        Sync.ResendCredential();
        yield return Until("finish", () => Has("finish"), 60f);
        NetworkManager.Stop();
    }

    // ------------------------------------------------------------------ clients
    string Me => _role switch { "c1" => "ann", "c2" => "bob", "c3" => "carl", _ => "dana" };
    string _use;
    string Credential => _use ?? $"ticket.{Me}.{_ticket}";
    static bool Online => NetworkManager.State == NetworkConnectionState.Connected && Cache.TryGetPlayerState(NetworkManager.LocalClientId,
        out OIDDAStateSnapshot _);
    string Sees() => "g" + string.Join(",", Enumerable.Range(0, 5).Where(g => Cache.TryGetGroupState((uint)g, out OIDDAStateSnapshot _))) + " p" + Enumerable.Range(0, 40).Count(p => Cache.TryGetPlayerState((uint)p, out OIDDAStateSnapshot _));
    void Join() { _ticket++; NetworkManager.StartClient(); }

    IEnumerator<Func<bool>> ClientSteps()
    {
        yield return Until("the server", () => OIDDAPlugin.Instance && Sync && Has("up"), 60f);
        if (_role != "c1") yield return Until("ann", () => Has("ann-in"), 60f);
        if (_role == "c2") _use = "ticket.ann.1";
        if (_tls)
        {
            OIDDATls.ServerFingerprints = new[] { File.ReadAllText(Path.Combine(_dir, "pin")) };
        }
        if (_role is "c3" or "c4") yield return Until("the copy", () => Has("copy-refused"), 60f);
        if (_role == "c4")
        {
            if (_tls)
            {
                // The wrong server, as far as this client knows: first by its fingerprint, then by an authority nobody trusts.
                var right = OIDDATls.ServerFingerprints;
                for (int i = 0; i < 2; i++)
                {
                    OIDDATls.ServerFingerprints = i == 0 ? new[] { new string('A', 64) } : null;
                    NetworkManager.StartClient();
                    yield return Until("not the server", () => NetworkManager.IsOffline || NetworkManager.State == NetworkConnectionState.Disconnected, 40f);
                    Check(i == 0 ? "REAL T4 a server with another certificate: the client does not connect, and does not even ask for its ticket"
                        : "REAL T5 the same for a certificate that the system does not trust", NetworkManager.State != NetworkConnectionState.Connected && _asked == 0, $"{NetworkManager.State}");
                    if (!NetworkManager.IsOffline) NetworkManager.Stop();
                    yield return Seconds(0.3f);
                }
                OIDDATls.ServerFingerprints = right;
            }
            _build = "another-build";
            NetworkManager.StartClient();
            yield return Until("refused", () => NetworkManager.IsOffline || NetworkManager.State == NetworkConnectionState.Disconnected, 40f);
            Check("REAL C0 another build of the game is refused when it connects", NetworkManager.State != NetworkConnectionState.Connected,
                $"{NetworkManager.State}");
            if (!NetworkManager.IsOffline) NetworkManager.Stop();
            yield return Seconds(0.3f);
            _build = "build-1";
            Signal("c4-refused");
        }
        Join();
        yield return Until("the first state", () => Online, 20f);
        if (_tls) Check("REAL T6 the stream to the server says that it is protected", OIDDATransport.Security?.IsProtected(NetworkManager.ServerClientId) == true);
        Check("REAL C1 connected, and its own state arrives", Online, $"client {NetworkManager.LocalClientId}");
        if (_role == "c2") { yield return Until("refused", () => Has("copy-refused")); _use = null; Sync.ResendCredential(); }
        yield return Until("the groups", () => Has("groups"), 60f);
        uint mine = _role switch { "c1" => 1, "c2" => 2, _ => 3 };
        Check("REAL C2 only its own group, and only the players in it", Sees() == $"g{mine} p{(mine == 3 ? 2 : 1)}", Sees());
        Signal(_role + "-groups");
        if (_role == "c2")
        {
            var ms = new List<double>();
            for (int i = 0; i < 20; i++)
            {
                uint to = i % 2 == 0 ? 1u : 2u, from = 3 - to;
                yield return Until("move " + i, () => Has("move" + i) && Cache.TryGetGroupState(to, out OIDDAStateSnapshot _)
                    && !Cache.TryGetGroupState(from, out OIDDAStateSnapshot _));
                ms.Add((Stopwatch.GetTimestamp() - At("move" + i)) * 1000.0 / Stopwatch.Frequency);
                Signal("moved" + i);
            }
            Check("REAL C3 20 changes of group: each time the new one and not the old one", ms.Count == 20,
                FormattableString.Invariant($"from the change to the client: mean {ms.Average():F0} max {ms.Max():F0} ms"));
        }
        if (_role == "c1")
        {
            yield return Until("metrics", () => Has("metrics"), 60f);
            bool sent = Cache.TryReportMetric("Health", 1e30f);
            var s = Sync;
            s.ReportMetric("EnemyDamage", 77f);
            s.ReportMetric("Health", float.NaN);
            s.ReportMetric("Health", float.PositiveInfinity);
            s.ReportMetric("cheat", 1f);
            s.ReportMetric("aim", 1f);
            yield return Seconds(1.2f);
            for (int i = 0; i < 300; i++) s.ReportMetric("Health", 100f);
            Check("REAL C4 the metrics are sent", sent);
            Signal("c1-metrics");
            // The engine throws away what is over 64 messages in one update, and the log of each one holds the server: wait for it to be over.
            yield return Seconds(4f);
            ulong f0 = Engine.FrameCount;
            float t0 = Time.UnscaledGameTime;
            for (int i = 0; i < 50; i++) { Level.FindScript<Probe>().Ping(Stopwatch.GetTimestamp(), i); yield return Seconds(0.03f); }
            float fps = (Engine.FrameCount - f0) / (Time.UnscaledGameTime - t0);
            float stop = Time.UnscaledGameTime + 5f;
            yield return Until("all the pings", () => Probe.Back.Count >= 50 || Time.UnscaledGameTime > stop, 8f);
            var ms = Probe.RoundTrips.ToList();
            ms.Sort();
            Check("REAL C5 50 reliable RPCs there and back, in order", Probe.Back.SequenceEqual(Enumerable.Range(0, 50)) && ms[0] > 0.5,
                ms.Count == 0 ? "none" : FormattableString.Invariant($"{ms.Count} back; missing {string.Join(",", Enumerable.Range(0, 50).Except(Probe.Back))}; median {ms[ms.Count / 2]:F0} max {ms[^1]:F0} ms, at {fps:F0} frames per second, {NetworkManager.State}"));
            yield return Until("leave", () => Has("leave"));
            NetworkManager.Stop();
            yield return Until("offline", () => NetworkManager.IsOffline);
            Check("REAL C6 after the disconnection nothing of the state is left", Sees() == "g p0", Sees());
            yield return Until("left", () => Has("left"));
            _use = "ticket.ann.1";
            NetworkManager.StartClient();
            yield return Until("old ticket", () => Has("old-refused"));
            _use = null;
            _ticket++;
            Sync.ResendCredential();
        }
        if (_role == "c2")
        {
            yield return Until("kicked", () => NetworkManager.State != NetworkConnectionState.Connected || NetworkManager.IsOffline, 90f);
            Check("REAL C7 sent away by the server: the client knows", NetworkManager.State != NetworkConnectionState.Connected,
                $"{NetworkManager.State}");
            if (!NetworkManager.IsOffline) NetworkManager.Stop();
            yield return Seconds(0.3f);
            Signal("c2-kicked");
            yield return Until("again", () => Has("bob-again"), 40f);
            Join();
            yield return Until("revoked", () => Has("revoked"), 60f);
            _ticket++;
            Sync.ResendCredential();
            yield return Until("revoked again", () => Has("revoked2"), 60f);
            _ticket++;
            Sync.ResendCredential();
        }
        for (int i = 0; i < 6; i++)
        {
            yield return Until("storm " + i, () => Has("storm" + i), 200f);
            NetworkManager.Stop();
            yield return Until("offline", () => NetworkManager.IsOffline);
            Join();
            yield return Until("back", () => Online, 30f);
            Check("REAL C8 back after a reconnection of everybody", Online);
        }
        yield return Until("die", () => Has("die"), 60f);
        if (_role == "c3")
        {
            Write($"{_pass} passed, {_fail} failed; killed from outside");
            Signal("c3-kill-me");
            yield return Until("the end", () => false, 100f);
        }
        yield return Until("the server goes", () => NetworkManager.IsOffline || NetworkManager.State == NetworkConnectionState.Disconnected, 90f);
        Check("REAL C9 the server stops: the client is offline, and has no state", Sees() == "g p0", $"{NetworkManager.State} {Sees()}");
        if (!NetworkManager.IsOffline) NetworkManager.Stop();
        Signal(_role + "-down");
        yield return Until("up again", () => Has("up2"), 60f);
        if (_role == "c1")
        {
            _use = "ticket.ann.3";
            NetworkManager.StartClient();
            yield return Until("old ticket", () => Has("old2"), 40f);
            _use = null;
            _ticket++;
            Sync.ResendCredential();
        }
        yield return Until("finish", () => Has("finish"), 60f); NetworkManager.Stop();
    }
}
