using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// The server part of OIDDANetwork: the clients of a server while it changes level, stops, and turns its manager off.
static partial class PemTests
{
    sealed class ServerClient : INetworkEnvironment
    {
        public OIDDANetworkMode Mode => OIDDANetworkMode.Client;
        public bool IsConnected => true;
        public uint LocalClientId { get; init; }
    }

    /// <summary> A server with its scripts. What it sends to client 1 goes to the cache of that client. </summary>
    sealed class Server : IDisposable
    {
        public const string Key = "player-key-0001";
        public OIDDAManager Manager; public OIDDANetworkSync Sync; public OIDDAStateCache Client = new(new ServerClient { LocalClientId = 1 });
        public int Sent, Received; public bool SaveProfiles; public List<AllowedClientMetric> Metrics;
        readonly OIDDANetworkPlugin _plugin = new(); readonly string _folder = Path.Combine(Path.GetTempPath(), "oidda-tests-" + Guid.NewGuid().ToString("N"));

        public Server(bool saveProfiles, params uint[] clients)
        {
            SaveProfiles = saveProfiles; OIDDAProfileStore.FolderOverride = _folder; OIDDANetworkSync.ForgetActive(); Time.UnscaledGameTime = 0f;
            NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Connected); Connect(clients);
            LoadManager(); _plugin.Initialize(); LoadSync();
        }

        public void Connect(params uint[] clients) => NetworkManager.Clients = clients.Select(id => new NetworkClient { ClientId = id }).ToArray();

        public void LoadManager(int maxPlayers = 8, bool groups = false)
        {
            // Without its rules: a client may not report what a rule changes, and they change v0 and v1.
            var w = new World(3, 0f, 0f); w.Config.Rules.Clear(); Manager = w.Start(60f, m =>
            {
                m.MaxPlayers = maxPlayers; m.MaxGroups = 16;
                if (groups) m.GroupConfig = new JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { JoinWarmupSeconds = 0f } };
            }).Manager;
            OIDDAPlugin.Instance.Settings.EnableNetwork = true;
        }

        public void LoadSync()
        {
            Sync = new OIDDANetworkSync { SaveProfiles = SaveProfiles, ProfileAutosaveSeconds = 1f, AllowClientMetrics = Metrics != null, AllowedClientMetrics = Metrics ?? new(), MaxReportsPerSecond = 100, MaxMetricViolations = 3 };
            Sync.StateSender = (payload, targets, _) => { if (!targets.Contains(1u)) return; Sent++; if (Client.Apply(payload, 0)) Received++; };
            Sync.OnEnable();
        }

        public void Run(float seconds) { for (int i = 0; i < (int)MathF.Round(seconds / 0.1f); i++) { Time.UnscaledGameTime += 0.1f; Sync.ServerTick(0.1f); } }

        public void Set(uint id, float value) => Manager.GetContext(id).Store.SetValue("v0", value);
        public float Get(uint id) => Manager.GetContext(id)?.Store.GetValue<float>("v0") ?? float.NaN;

        /// <summary> Every script of the level stops, in one order or the other. </summary>
        public void EndLevel(bool managerFirst) { if (managerFirst) Manager.OnDisable(); Sync.OnDisable(); if (!managerFirst) Manager.OnDisable(); }

        public void Dispose()
        {
            Sync.OnDisable(); _plugin.Deinitialize(); OIDDANetworkSync.ForgetActive(); OIDDAProfileStore.ResetForTests(); Connect();
            OIDDAPlayerAuth.ResetForTests(); OIDDAClientMetrics.Validator = null; OIDDAGroupAccess.Authorizer = null; OIDDAPlayerCredential.Provider = null; OIDDAPlayerKey.Provider = null;
            OIDDANetworkCodec.Current = null; OIDDAProviderGuard.Clock = OIDDAProviderGuard.DefaultClock;
            NetworkManager.Set(NetworkManagerMode.Offline, NetworkConnectionState.Offline);
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }
    }

    static void ServerTests()
    {
        // ---- The basics.
        {
            using var s = new Server(false, 1, 2); s.Run(1f);
            Check("SERVER A1 every client gets a player, and its state", s.Manager.HasPlayer(1) && s.Manager.HasPlayer(2) && s.Received == s.Sent && s.Sent >= 9 && s.Client.TryGetPlayerState(1, out _) && !s.Client.TryGetPlayerState(2, out _), $"{s.Received} {s.Sent}");

            bool identified = s.Sync.HandleIdentify(1, Server.Key) == IdentifyResult.Identified;
            Check("SERVER A2 a key in use cannot be taken by another client, and one that is not valid is refused", identified && s.Sync.HandleIdentify(2, Server.Key) == IdentifyResult.Rejected && s.Sync.HandleIdentify(2, "no") == IdentifyResult.Rejected);

            s.Set(1, 42f); s.Connect(2); s.Run(1f); bool gone = !s.Manager.HasPlayer(1); s.Connect(2, 3); s.Run(0.2f); var back = s.Sync.HandleIdentify(3, Server.Key);
            Check("SERVER A3 a client that comes back with a new id finds its state", gone && back == IdentifyResult.Resumed && s.Get(3) == 42f, $"{gone} {back} {s.Get(3)}");

            s.Connect(2); s.Run(130f); s.Connect(2, 4); s.Run(0.2f); back = s.Sync.HandleIdentify(4, Server.Key);
            Check("SERVER A4 ... not after the time it is kept for", back == IdentifyResult.Identified && s.Get(4) == 0f, $"{back} {s.Get(4)}");
        }
        {
            using var s = new Server(false); s.Sync.OnDisable(); s.Metrics = new() { new AllowedClientMetric { Name = "v0", Min = 0f, Max = 10f } }; s.LoadSync(); s.Connect(1); s.Run(0.2f);
            bool taken = s.Sync.HandleReport(1, "v0", 99f); float value = s.Get(1);
            Check("SERVER A5 a metric of a client is limited to its range, and one of an unknown client is ignored", taken && value == 10f && !s.Sync.HandleReport(7, "v0", 1f), $"{taken} {value}");
            for (int i = 0; i < 4; i++) s.Sync.HandleReport(1, "s", 1f);
            s.Run(1f); Check("SERVER A6 a client that goes on sending metrics it may not send is removed", !s.Manager.HasPlayer(1) && !s.Sync.HandleReport(1, "v0", 1f));
        }

        // ---- Another level, with the same clients connected.
        foreach (var managerFirst in new[] { false, true })
        {
            var order = managerFirst ? "the manager stops first" : "the network script stops first";
            using var s = new Server(true, 1); s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Run(60f); s.Set(1, 42f);
            s.EndLevel(managerFirst); s.LoadManager(); s.LoadSync(); s.Sent = s.Received = 0; s.Run(1f);
            Check($"SERVER B1 the clients take the states of the new level at once ({order})", s.Sent >= 9 && s.Received == s.Sent, $"{s.Received} {s.Sent}");
            Check($"SERVER B2 ... and the player goes on from its profile, without sending the key again ({order})", s.Get(1) == 42f, $"{s.Get(1)}");
            s.Set(1, 43f); s.Connect(); s.Run(0.2f); s.Connect(5); s.Run(0.2f); var back = s.Sync.HandleIdentify(5, Server.Key);
            Check($"SERVER B3 ... and it is recognised when it reconnects ({order})", back == IdentifyResult.Resumed && s.Get(5) == 43f, $"{back} {s.Get(5)}");
        }
        foreach (var off in new[] { false, true })
        {
            using var s = new Server(true, 1); s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Set(1, 42f);
            if (off) s.Manager.OnDisable(); var old = s.Manager; s.LoadManager(); s.Run(0.3f);
            Check($"SERVER B4 the network script stays and the manager is another: the player goes on (old manager {(off ? "off" : "still on")})", s.Get(1) == 42f, $"{s.Get(1)}");
            s.Set(1, 50f); old.OnEnable(); old.OnDisable(); s.Manager.OnDisable(); OIDDAProfileStore.TryLoad(Server.Key, out var saved);
            var w = new World(3, 0f, 0f).Start().Manager.RegisterPlayer(1); OIDDAProfile.TryRestore(w, saved);
            Check($"SERVER B5 ... and only the new manager saves it ({(off ? "off" : "on")})", w.Store.GetValue<float>("v0") == 50f, $"{w.Store.GetValue<float>("v0")}");
        }
        {
            using var s = new Server(false, 1); s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.EndLevel(true); s.LoadManager(); s.LoadSync(); s.Run(0.2f); s.Set(1, 7f);
            s.Connect(); s.Run(0.2f); s.Connect(2); s.Run(0.2f); var back = s.Sync.HandleIdentify(2, Server.Key);
            Check("SERVER B6 without profiles the player starts the level again, and is still recognised", back == IdentifyResult.Resumed && s.Get(2) == 7f, $"{back} {s.Get(2)}");
        }
        {
            using var s = new Server(false, 1); var early = s.Sync.HandleIdentify(1, Server.Key); s.Run(0.2f); var again = s.Sync.HandleIdentify(1, Server.Key);
            Check("SERVER B7 a key sent before the first update is not lost", early == IdentifyResult.Pending && again == IdentifyResult.Rejected, $"{early} {again}");
        }

        // ---- The ids start again from 1 with each run of the server: a key must never go to another client.
        {
            using var s = new Server(true, 1); s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Set(1, 42f); s.EndLevel(true);
            NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Disconnecting); NetworkManager.Set(NetworkManagerMode.Offline, NetworkConnectionState.Disconnected);
            NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Connected); s.LoadManager(); s.LoadSync(); s.Run(0.3f);
            var other = s.Sync.HandleIdentify(1, "another-player-2");
            Check("SERVER C1 the server stopped between two levels: the new client 1 is not the old one", s.Get(1) == 0f && other == IdentifyResult.Identified, $"{s.Get(1)} {other}");
        }
        {
            using var s = new Server(true, 1); s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.EndLevel(true); s.Connect(2); s.LoadManager(); s.LoadSync(); s.Run(0.3f);
            Check("SERVER C2 a client that left between two levels: its key is free", s.Sync.HandleIdentify(2, Server.Key) == IdentifyResult.Restored);
        }

        // ---- The manager is turned off and on, in the same level.
        {
            using var s = new Server(true, 1); s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Set(1, 42f); s.Manager.OnDisable(); s.Run(5f); float off = s.Get(1); s.Manager.OnEnable(); s.Run(5f);
            Check("SERVER D1 turned off and on: the profile is not replaced by the starting values, and comes back", off == 0f && s.Get(1) == 42f, $"{off} {s.Get(1)}");
            s.Manager.OnDisable(); s.Connect(); s.Run(0.2f); s.Manager.OnEnable(); s.Connect(2); s.Run(0.2f); var back = s.Sync.HandleIdentify(2, Server.Key);
            Check("SERVER D2 a player who leaves while it is off comes back from the profile", back == IdentifyResult.Restored && s.Get(2) == 42f, $"{back} {s.Get(2)}");
        }

        // ---- The values the rules read.
        {
            var first = RuleOn("v", new GameplayValue(5f)); var second = RuleOn("z", new GameplayValue(1f));
            second.Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = "v", Operator = ComparisonOperator.Less, CompareValue = new GameplayValue(100f) } } };
            var (x, g, c) = Game(100f, 5f, first, second); g.Values["z"] = 100f; var p = x.Of(x.Load(null)).RegisterPlayer(1);
            x.Run(6.2f); float v = p.Store.GetValue<float>("v"), z = p.Store.GetValue<float>("z"); x.Run(5.5f);
            Check("SERVER E1 a rule does not see what the rule before it has just written, as for the default player", v == 95f && z == 100f, $"{v} {z}");
            Check("SERVER E2 ... it does at the next adjustment", p.Store.GetValue<float>("z") < 100f, $"{p.Store.GetValue<float>("z")}");
        }
    }
}
