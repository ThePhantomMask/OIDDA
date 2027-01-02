#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA;
using OIDDA.Network;

// The door between the other threads and the game: full, closed, or used by what it is running. And code of the game that turns the script off from inside.
static partial class PemTests
{
    static void QueueTests()
    {
        const int Capacity = OIDDAGameThreadQueue.Capacity, Room = OIDDAGameThreadQueue.ControlRoom, Mine = OIDDAGameThreadQueue.MaxPerSender, Bytes = OIDDAGameThreadQueue.MaxBytes;
        static void Elsewhere(Action action) { Exception e = null; var t = new Thread(() => { try { action(); } catch (Exception x) { e = x; } }); t.Start(); t.Join(); if (e != null) throw new Exception("on the other thread", e); }
        static void Frame(Server s) { Time.UnscaledDeltaTime = 0.1f; Time.UnscaledGameTime += 0.1f; Scripting.Update(); s.Sync.OnUpdate(); Time.UnscaledDeltaTime = 1f / 60f; }
        double clock = 0; OIDDAProviderGuard.Clock = () => clock;

        // ---- What runs may use the queue.
        {
            var q = new OIDDAGameThreadQueue(); var did = new List<int>(); q.Post(() => { did.Add(1); q.Run(); }, false); q.Post(() => did.Add(2), false); q.Post(() => { did.Add(3); q.Run(); }, false); q.Run(); Check("QUEUE A1 Run inside Run: each thing once, in order", did.SequenceEqual(new[] { 1, 2, 3 }) && q.Count == 0, string.Join(",", did));
            did.Clear(); q.Post(() => { did.Add(1); q.Close(); }, false); q.Post(() => did.Add(2), false); q.Run(); bool after = q.Post(() => did.Add(3), false); q.Run(); Check("QUEUE A2 closed by what runs: nothing else is done, and nothing is taken", did.SequenceEqual(new[] { 1 }) && !after && q.Count == 0 && q.Dropped == 0);
            q.Open(); q.Post(() => did.Add(4), false); q.Run(); Check("QUEUE A3 ... until it is opened again", did.SequenceEqual(new[] { 1, 4 }));
        }

        // ---- Full.
        {
            var q = new OIDDAGameThreadQueue(); int droppable = 0, important = 0, control = 0; for (int i = 0; i < 3000; i++) { if (q.Post(() => { }, OIDDAQueueLane.Droppable)) droppable++; if (q.Post(() => { }, OIDDAQueueLane.Important)) important++; } for (int i = 0; i < 200; i++) if (q.Post(() => { }, OIDDAQueueLane.Control)) control++;
            Check("QUEUE B1 metrics leave room for keys, and keys for the changes of the network", droppable + important == Capacity && important >= Capacity / 2 && control == Room && q.Count == Capacity + Room, $"{droppable} {important} {control}"); Check("QUEUE B2 what is refused is counted, and apart what should not be lost", q.Dropped == 6200 - Capacity - Room && q.Lost == 3000 - important + 200 - control);
            Debug.Lines.Clear(); q.Run(); bool said = Debug.Lines.Count == 1 && Debug.Lines[0].StartsWith("E ") && Debug.Lines[0].Contains($"{q.Lost} keys"); for (int i = 0; i < 3000; i++) q.Post(() => { }, OIDDAQueueLane.Important); q.Run(); bool quiet = Debug.Lines.Count == 1; clock += 61; q.Run(); bool later = Debug.Lines.Count == 2 && Debug.Lines[1].Contains($"{3000 - Capacity} keys"); clock += 61; q.Run();
            Check("QUEUE B3 it is an error in the log, once a minute, with all of them in the end", said && quiet && later && Debug.Lines.Count == 2, string.Join("|", Debug.Lines)); clock += 61; for (int i = 0; i < 1000; i++) q.Post(() => { }, OIDDAQueueLane.Droppable); q.Run(); Check("QUEUE B4 ... and only a warning for what may be lost", Debug.Lines.Count == 3 && Debug.Lines[2].StartsWith("W "));
        }
        {
            var q = new OIDDAGameThreadQueue(); int one = 0, two = 0; for (int i = 0; i < 1000; i++) if (q.Post(() => { }, OIDDAQueueLane.Droppable, 1)) one++; for (int i = 0; i < 10; i++) if (q.Post(() => { }, OIDDAQueueLane.Droppable, 2)) two++; q.Run(); bool again = q.Post(() => { }, OIDDAQueueLane.Droppable, 1);
            Check("QUEUE B5 a client that sends too much does not take the room of another, and can send again after the update", one == Mine && two == 10 && again, $"{one} {two}"); q.Clear(); for (int i = 0; i < Mine; i++) again &= q.Post(() => { }, OIDDAQueueLane.Droppable, 1); Check("QUEUE B6 ... and after what waited was forgotten", again);
            q = new OIDDAGameThreadQueue(); int big = 0; for (uint i = 0; i < 100; i++) if (q.Post(() => { }, OIDDAQueueLane.Droppable, i, 1024 * 1024)) big++; bool small = q.Post(() => { }, OIDDAQueueLane.Droppable, 200, 1); q.Run(); bool huge = q.Post(() => { }, OIDDAQueueLane.Droppable, 1, Bytes + 1), whole = q.Post(() => { }, OIDDAQueueLane.Droppable, 1, Bytes); Check("QUEUE B7 the bytes have a limit too", big == 4 && !small && !huge && whole, $"{big}");
            q = new OIDDAGameThreadQueue(); int ran = 0; for (int i = 1; i <= 5000; i++) { int n = i; q.Post(() => ran += n, OIDDAQueueLane.Important, 1); } int waiting = q.Count; q.Run(); Check("QUEUE B8 5000 credentials of one client: the last one, in one place, and nothing is lost", waiting == 1 && ran == 5000 && q.Lost == 0, $"{waiting} {ran}");
        }
        {
            var q = new OIDDAGameThreadQueue(); var did = new List<int>(); for (int i = 0; i < 12; i++) { int n = i; q.Post(() => did.Add(n), (OIDDAQueueLane)(i % 3), i % 3 == 2 ? null : 1); } q.Clear(keepControl: true); q.Run(); Check("QUEUE B9 the changes of the network can outlive the rest, in their order", did.SequenceEqual(new[] { 2, 5, 8, 11 }), string.Join(",", did));
        }

        // ---- Many threads and the game at once.
        {
            var q = new OIDDAGameThreadQueue(); var did = new List<(int, int)>(); int running = 8, taken = 0; var threads = Enumerable.Range(0, 8).Select(t => new Thread(() => { for (int i = 0; i < 20000; i++) { int n = i; if (q.Post(() => did.Add((t, n)), OIDDAQueueLane.Important)) Interlocked.Increment(ref taken); } Interlocked.Decrement(ref running); })).ToList();
            threads.ForEach(t => t.Start()); while (Volatile.Read(ref running) > 0) q.Run(); threads.ForEach(t => t.Join()); q.Run(); bool ordered = did.GroupBy(d => d.Item1).All(g => g.Select(d => d.Item2).SequenceEqual(g.Select(d => d.Item2).Order())); Check("QUEUE C1 8 threads, 160000 actions: each one taken is done once, in the order of its thread, and the others are counted", did.Count == taken && did.Distinct().Count() == taken && q.Lost == 160000 - taken && ordered, $"{did.Count} {taken} {q.Lost}");
        }

        // ---- The game turns the script off from the code that OIDDA calls.
        void Off(string who, bool profiles, Action<Server, Action> set)
        {
            using var s = new Server(profiles, 1, 2); int times = 0; void Stop() { times++; s.Sync.OnDisable(); } bool threw = false; string what = "";
            try { set(s, Stop); for (int i = 0; i < 20; i++) Frame(s); } catch (Exception e) { threw = true; what = e.ToString(); }
            int sent = s.Sent; try { s.Sync.TakeReport(1, "v0", 1f); s.Sync.TakeIdentify(1, Server.Key); Elsewhere(() => s.Sync.TakeIdentify(1, Server.Key)); Frame(s); } catch (Exception e) { threw = true; what = e.ToString(); } Check($"QUEUE D1 the script is turned off by {who}: no exception, and it does nothing more", !threw && times > 0 && s.Sent == sent, $"{times} {what}");
            bool works; try { s.Sync = null; s.LoadSync(); s.Run(0.3f); works = s.Manager.HasPlayer(2); } catch { works = false; } Check($"QUEUE D2 ... and one that is turned on again works ({who})", works);
        }
        Off("the authenticator", false, (s, stop) => { var a = new FakeAccounts { AskAgain = 1f }; int calls = 0; a.Hook = _ => { if (++calls == 2) { stop(); } return calls < 2 ? OIDDAAuthResult.Pending : null; }; a.With("token.1", "profile-one"); OIDDAPlayerAuth.Authenticator = a; s.Sync.OnDisable(); s.LoadSync(); s.Run(0.2f); s.Sync.HandleIdentify(1, "token.1"); });
        Off("the authorizer of the groups", false, (s, stop) => { s.Sync.GroupVisibility = OIDDAGroupVisibility.AuthorizedGroups; bool done = false; OIDDAGroupAccess.Authorizer = (_, _) => { if (!done) { done = true; stop(); } return true; }; });
        Off("the store of the profiles", true, (s, stop) => { bool done = false; OIDDAProfileStore.Provider = new StoppingProfiles { OnSave = () => { if (!done) { done = true; stop(); } } }; s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Set(1, 5f); s.Connect(2); });
        Off("the store of the profiles, while it is turned off", true, (s, stop) => { int depth = 0; OIDDAProfileStore.Provider = new StoppingProfiles { OnSave = () => { if (depth++ < 3) stop(); } }; s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Set(1, 5f); stop(); });

        // ---- Callbacks that come late.
        {
            bool threw = false; var plugin = new OIDDANetworkPlugin(); using (var s = new Server(false, 1)) { } OIDDAPlugin.Instance.Settings.EnableNetwork = true; plugin.Initialize(); Elsewhere(() => NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Disconnected)); plugin.Deinitialize(); try { Scripting.Update(); } catch { threw = true; }
            Check("QUEUE E1 a change of the network that was waiting when the plugin went away", !threw && OIDDANetworkPlugin.Cache == null);
        }
        {
            static void Raise(string name, NetworkClient c) => ((Action<NetworkClient>)typeof(NetworkManager).GetField(name, BindingFlags.Static | BindingFlags.NonPublic).GetValue(null))?.Invoke(c);
            using var s = new Server(false); s.Sync.OnDisable(); s.LoadSync(); var kept = s.Sync.HandleIdentify(5, Server.Key); var c = new NetworkClient { ClientId = 5 }; Elsewhere(() => Raise("ClientDisconnected", c)); c.ClientId = 6; Scripting.Update(); s.Sync.OnUpdate(); s.Connect(5); s.Run(0.2f);
            Check("QUEUE E2 a client gone on another thread, whose object is no longer good at the update: its key does not wait for the next one", kept == IdentifyResult.Pending && s.Sync.HandleIdentify(5, "another-player-2") == IdentifyResult.Identified, $"{kept}");
            s.Sync.OnDisable(); bool threw = false; try { Raise("ClientConnected", c); Raise("ClientDisconnected", c); Elsewhere(() => { Raise("ClientConnected", c); s.Sync.TakeReport(5, "v0", 1f); s.Sync.TakeState(new byte[10], 0); }); } catch { threw = true; } Check("QUEUE E3 events and messages after the script is off", !threw);
        }
        OIDDAProviderGuard.Clock = OIDDAProviderGuard.DefaultClock;
    }

    sealed class StoppingProfiles : IOIDDAProfileProvider
    {
        public Action OnSave; readonly Dictionary<string, byte[]> _data = new();
        public bool TrySave(string key, byte[] data) { OnSave(); _data[key] = data; return true; }
        public bool TryLoad(string key, out byte[] data) => _data.TryGetValue(key, out data);
        public bool TryDelete(string key) => _data.Remove(key);
    }
}
#endif
