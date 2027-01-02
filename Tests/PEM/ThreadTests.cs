#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// What arrives on another thread, and players that come and go at the worst moment.
static partial class PemTests
{
    // Every player has a copy of it: the hook sees each one when it is updated.
    sealed class HookDirector : DDEE
    {
        [NoSerialize] public static Action<DDEE> OnUpdate, OnFingerprint;
        public override void OnDirectorUpdate(float deltaTime, IValueStore store) { OnUpdate?.Invoke(this); base.OnDirectorUpdate(deltaTime, store); }
        protected internal override string LearningFingerprint { get { OnFingerprint?.Invoke(this); return ""; } }
    }

    static void ThreadTests()
    {
        static void Elsewhere(Action action) { Exception e = null; var t = new Thread(() => { try { action(); } catch (Exception x) { e = x; } }); t.Start(); t.Join(); if (e != null) throw new Exception("on the other thread", e); }
        static void Frame(Server s) { Time.UnscaledDeltaTime = 0.1f; Time.UnscaledGameTime += 0.1f; Scripting.Update(); s.Sync.OnUpdate(); Time.UnscaledDeltaTime = 1f / 60f; }
        Server WithMetrics(params uint[] clients)
        {
            var s = new Server(false, clients); s.Sync.OnDisable(); s.Metrics = new() { new AllowedClientMetric { Name = "v0", Min = 0f, Max = 1e6f } }; s.LoadSync(); s.Sync.MaxReportsPerSecond = 1; s.Run(0.2f); return s;
        }

        // ---- Messages on another thread wait for the update.
        {
            using var s = WithMetrics(1); Elsewhere(() => { for (int i = 1; i <= 20; i++) s.Sync.TakeReport(1, "v0", i); }); float before = s.Get(1); Frame(s);
            Check("THREAD A1 a metric that arrives on another thread changes nothing until the update, then all of them in order", before == 0f && s.Get(1) == 20f, $"{before} {s.Get(1)}");
            s.Sync.TakeReport(1, "v0", 77f); Check("THREAD A2 on the game thread it is used at once", s.Get(1) == 77f);
            s.Sync.ReportMetric("v0", 78f, new NetworkRpcParams { SenderId = 1 }); Check("THREAD A3 the RPC goes the same way, with the id the engine gives", s.Get(1) == 78f);
        }
        {
            OIDDAPlayerAuth.Authenticator = new FakeAccounts().With("token.1", "profile-one"); using var s = new Server(false, 1); s.Run(0.2f); Elsewhere(() => s.Sync.Identify("token.1", new NetworkRpcParams { SenderId = 1 })); bool early = s.Sync.TryGetProfileId(1, out string _); Frame(s);
            Check("THREAD A4 a credential too", !early && s.Sync.TryGetProfileId(1, out string _));
        }
        {
            using var s = new Server(false, 1); s.Run(0.3f); var cache = OIDDANetworkPlugin.Cache; byte[] data = null; var send = s.Sync.StateSender; s.Sync.StateSender = (p, t, r) => { data = p; send(p, t, r); }; s.Run(0.1f);
            NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Connected); NetworkManager.LocalClientId = 1; Elsewhere(() => s.Sync.ReceiveState(data)); int early = cache.AppliedMessages; s.Sync.SendPlayerKey = false; s.Sync.OnUpdate();
            Check("THREAD A5 and a state, on a client", early == 0 && cache.AppliedMessages == 1 && cache.TryGetPlayerState(1, out OIDDAStateSnapshot _), $"{early} {cache.AppliedMessages}"); NetworkManager.LocalClientId = 0;
        }

        // ---- The queue.
        {
            var q = new OIDDAGameThreadQueue(); int ran = 0; for (int i = 0; i < 2000; i++) q.Post(() => ran++, true); bool half = q.Dropped == 2000 - OIDDAGameThreadQueue.Capacity / 2; bool room = q.Post(() => ran += 10000, false); q.Run();
            Check("THREAD B1 too many metrics: the rest is dropped, and there is still room for what must not be lost", half && room && ran == 10000 + OIDDAGameThreadQueue.Capacity / 2, $"{q.Dropped} {ran}");
            for (int i = 0; i < 3000; i++) q.Post(() => { }, false); Check("THREAD B2 the queue has a limit for everything", q.Dropped == 2000 - 512 + 3000 - 1024, $"{q.Dropped}"); q.Clear();
            var order = new List<int>(); q.Post(() => { order.Add(1); q.Post(() => order.Add(3), false); }, false); q.Post(() => order.Add(2), false); q.Run(); bool first = order.SequenceEqual(new[] { 1, 2 }); q.Run();
            Check("THREAD B3 what is added while it runs waits for the next time, so an update always ends", first && order.SequenceEqual(new[] { 1, 2, 3 }));
            Debug.Lines.Clear(); ran = 0; q.Post(() => throw new Exception("hunter2"), false); q.Post(() => ran++, false); q.Run(); Check("THREAD B4 one that throws does not stop the others, and is in the log without its text", ran == 1 && Debug.Lines.Count == 1 && !Debug.Lines[0].Contains("hunter2"));
        }

        // ---- Many threads at once, with the game running.
        {
            var accounts = new FakeAccounts(); for (int i = 1; i <= 64; i++) accounts.With($"token.{i}", $"profile-{i:D4}"); OIDDAPlayerAuth.Authenticator = accounts;
            using var s = new Server(false); s.Sync.OnDisable(); s.Metrics = new() { new AllowedClientMetric { Name = "v0", Min = 0f, Max = 1e6f } }; s.LoadManager(65); s.LoadSync(); s.Connect(Enumerable.Range(1, 64).Select(i => (uint)i).ToArray()); s.Run(0.2f);
            int running = 8, frames = 0; Exception failed = null; bool gameFailed = false;
            var threads = Enumerable.Range(0, 8).Select(t => new Thread(() =>
            {
                try { for (int n = 0; n < 4000; n++) { if (n == 2000) { int seen = Volatile.Read(ref frames); SpinWait.SpinUntil(() => Volatile.Read(ref frames) > seen + 1, 10000); } /* the game goes on meanwhile, also with one processor */ s.Sync.TakeReport((uint)(1 + (t * 8 + n) % 64), "v0", n); if (n % 500 == 250) s.Sync.TakeIdentify((uint)(1 + t * 8 + n / 500), $"token.{1 + t * 8 + n / 500}"); } }
                catch (Exception e) { failed = e; } finally { Interlocked.Decrement(ref running); }
            })).ToList();
            threads.ForEach(t => t.Start()); try { while (Volatile.Read(ref running) > 0) { Frame(s); Interlocked.Increment(ref frames); } } catch { gameFailed = true; } threads.ForEach(t => t.Join()); Frame(s);
            int known = Enumerable.Range(1, 64).Count(i => s.Sync.TryGetProfileId((uint)i, out var id) && id == $"profile-{i:D4}"); Check("THREAD C1 8 threads, 32000 metrics and 64 credentials while the game runs: no exception, and no credential is lost", failed == null && !gameFailed && known == 64 && frames > 1, $"{failed?.Message} {gameFailed} {known}, {frames} frames");
        }

        // ---- The network changes on another thread.
        {
            using var s = new Server(true, 1); s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Set(1, 42f);
            Elsewhere(() => { NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Disconnecting); NetworkManager.Set(NetworkManagerMode.Offline, NetworkConnectionState.Disconnected); NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Connected); }); bool still = s.Manager.HasPlayer(1) && s.Get(1) == 42f; Frame(s); s.Run(0.2f);
            Check("THREAD D1 the server stops and starts on another thread, all between two updates: the new client 1 is not the old one", still && s.Get(1) == 0f && s.Sync.HandleIdentify(1, "another-player-2") == IdentifyResult.Identified, $"{still} {s.Get(1)}");
            s.Connect(1, 2); s.Run(0.2f); Check("THREAD D2 ... and the old player was saved", s.Sync.HandleIdentify(2, Server.Key) is IdentifyResult.Resumed or IdentifyResult.Restored && s.Get(2) == 42f);
        }
        {
            using var s = new Server(false, 1); s.Run(0.2f); Elsewhere(() => s.Sync.TakeIdentify(1, Server.Key));
            NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Disconnecting); NetworkManager.Set(NetworkManagerMode.Offline, NetworkConnectionState.Disconnected); NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Connected); Frame(s); s.Run(0.3f);
            Check("THREAD D3 a key that was waiting when the server stopped does not go to a client of the next run", s.Sync.HandleIdentify(1, "another-player-2") == IdentifyResult.Identified);
        }
        {
            using var s = new Server(false, 1); s.Run(0.2f); Elsewhere(() => s.Sync.TakeIdentify(1, Server.Key)); s.EndLevel(true); s.LoadManager(); s.LoadSync(); s.Run(0.2f);
            Check("THREAD D4 a key that was waiting when the level changed is not lost: the client sends it only once", s.Sync.HandleIdentify(1, "another-player-2") == IdentifyResult.Rejected);
        }
        {
            using var s = new Server(false, 1); s.Run(0.2f); Elsewhere(() => s.Sync.TakeIdentify(1, Server.Key)); s.Connect(); Frame(s); s.Run(0.2f); s.Connect(2); s.Run(0.2f);
            Check("THREAD D5 a key that was waiting when its client left: nobody else gets it", s.Sync.HandleIdentify(2, Server.Key) is IdentifyResult.Identified or IdentifyResult.Resumed);
        }

        {
            using var s = new Server(false, 1); byte[] data = null; s.Sync.StateSender = (p, _, _) => data = p; s.Run(0.3f); NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Connected); NetworkManager.LocalClientId = 1; var cache = OIDDANetworkPlugin.Cache; cache.Apply(data, 0);
            Elsewhere(() => { NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Disconnected); NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Connected); }); bool still = cache.TryGetPlayerState(1, out OIDDAStateSnapshot _); Scripting.Update();
            Check("THREAD D6 a client that loses the connection on another thread: what it had is forgotten on the game thread", still && !cache.TryGetPlayerState(1, out OIDDAStateSnapshot _)); NetworkManager.LocalClientId = 0;
        }

        // ---- Players removed while they are updated.
        World Hooked(int players) { HookDirector.OnUpdate = null; HookDirector.OnFingerprint = null; var w = new World(5, 0f, -0.3f); w.Config.UseDirector = true; w.Start(10f, m => { m.MaxPlayers = 64; m.Director = new HookDirector(); }); for (uint i = 1; i <= players; i++) w.Manager.RegisterPlayer(i); w.Run(0.5f); return w; }
        foreach (var (name, by, gone) in new (string, uint, uint[])[] { ("itself", 3, new uint[] { 3 }), ("one before it", 3, new uint[] { 1 }), ("one after it", 3, new uint[] { 5 }), ("itself and both neighbours", 3, new uint[] { 2, 3, 4 }), ("everybody", 3, new uint[] { 1, 2, 3, 4, 5, 6 }) })
        {
            var w = Hooked(6); var m = w.Manager; var seen = new Dictionary<DDEE, int>(); var all = Enumerable.Range(1, 6).ToDictionary(i => (uint)i, i => m.GetContext((uint)i).Director); bool threw = false, done = false;
            HookDirector.OnUpdate = d => { seen[d] = seen.GetValueOrDefault(d) + 1; if (done || !ReferenceEquals(d, all[by])) return; done = true; foreach (var id in gone) m.UnregisterPlayer(id); };
            try { w.Run(0.25f); } catch { threw = true; }
            bool right = all.All(p => seen.GetValueOrDefault(p.Value) == (gone.Contains(p.Key) && p.Key > by ? 0 : 1)); Check($"THREAD E1 a player that removes {name} during the update: every other one is updated, once", done && !threw && right && m.PlayerCount == 7 - gone.Length, $"{done} {threw} {string.Join(" ", all.Select(p => seen.GetValueOrDefault(p.Value)))}");
            seen.Clear(); w.Run(0.25f); Check($"THREAD E2 ... also at the next update ({name})", all.All(p => seen.GetValueOrDefault(p.Value) == (gone.Contains(p.Key) ? 0 : 1)));
        }
        {
            var w = Hooked(3); var m = w.Manager; var two = m.GetContext(2).Director; bool done = false; HookDirector.OnUpdate = d => { if (done || !ReferenceEquals(d, two)) return; done = true; var p = m.ParkPlayer(1); m.ResumePlayer(9, p); m.RegisterPlayer(10); }; bool threw = false; try { w.Run(1f); } catch { threw = true; }
            Check("THREAD E3 a player parked, resumed and another registered during the update", done && !threw && m.HasPlayer(9) && m.HasPlayer(10) && !m.HasPlayer(1));
        }
        {
            var w = new World(5, 0f, -0.3f, -0.3f); var m = w.Start(10f).Manager; var x = m.RegisterPlayer(1); m.RegisterPlayer(2); x.SetGlobal("s", 0.95f); int verdicts = 0; x.OnDecisionEvaluated += _ => { verdicts++; m.UnregisterPlayer(1); }; w.Run(14f); int before = verdicts; bool threw = false;
            try { m.OnDisable(); } catch { threw = true; } Check("THREAD E4 a player removed by a verdict while the manager stops", !threw && before == 0 && verdicts > 0 && !m.HasPlayer(1) && m.HasPlayer(2), $"{threw} {before} {verdicts}");
        }
        {
            var w = Hooked(4); var m = w.Manager; w.Config.UseAdaptiveLearning = w.Config.LearningSettings.UseHoldouts = true; w.Config.LearningSettings.HoldoutProbability = 0.5f; w.Config.Rules[0].Type = RuleType.All; m.OnDisable(); int calls = 0; var three = m.GetContext(3).Director; HookDirector.OnFingerprint = d => { if (!ReferenceEquals(d, three)) return; calls++; m.UnregisterPlayer(2); }; bool threw = false;
            try { m.OnEnable(); } catch { threw = true; } HookDirector.OnFingerprint = null; Check("THREAD E5 a player removed while the manager starts", !threw && calls > 0 && !m.HasPlayer(2) && m.HasPlayer(4), $"{threw} {calls}");
        }
        HookDirector.OnUpdate = null;

        // ---- Clients that come and go faster than the updates.
        {
            using var s = new Server(false, 1); s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Set(1, 42f); s.Connect(); s.Connect(2); var early = s.Sync.HandleIdentify(2, Server.Key); s.Run(0.2f);
            Check("THREAD F1 gone and back between two updates: the state is found", early == IdentifyResult.Pending && s.Get(2) == 42f, $"{early} {s.Get(2)}");
        }
        {
            var r = new Random(FuzzSeed); using var s = new Server(false); s.LoadManager(64, true); s.Run(0.1f); var online = new Dictionary<uint, int>(); var value = new Dictionary<int, float>(); uint next = 1; bool right = true, threw = false; int resumed = 0;
            try
            {
                for (int i = 0; i < 3000; i++)
                {
                    for (int k = r.Next(4); k > 0; k--)
                    {
                        int who = r.Next(24); var at = online.FirstOrDefault(o => o.Value == who).Key;
                        if (at != 0) { if (r.Next(2) == 0) { online.Remove(at); s.Connect(online.Keys.ToArray()); } else s.Manager.SetPlayerGroup(at, (uint)r.Next(6)); continue; }
                        online[next] = who; s.Connect(online.Keys.ToArray()); s.Sync.HandleIdentify(next, $"player-key-{who:D4}"); next++;
                    }
                    s.Run(0.1f); right &= s.Manager.PlayerCount == online.Count + 1;
                    foreach (var (id, who) in online) { if (value.TryGetValue(who, out float v) && v != 0f) { if (s.Get(id) != v) right = false; else resumed++; } value[who] = r.Next(1, 1000); s.Set(id, value[who]); }
                }
            }
            catch { threw = true; }
            Check($"THREAD F2 3000 updates of players that leave, come back and change group (seed {FuzzSeed}): each one always has its own state", !threw && right && resumed > 1000, $"{threw} {right} {resumed}");
        }
    }
}
#endif
