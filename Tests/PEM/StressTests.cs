#if PEM
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// Many players at once on a bad network, with the real manager and the real session. What is checked is that nobody gets what is not theirs and that nothing is left behind;
// the times are only printed (lines STRESS): they are of this .NET program with the stub of the engine, not of Flax, and no check depends on them.
static partial class PemTests
{
    /// <summary> A database in memory. </summary>
    sealed class StressProfiles : IOIDDAProfileProvider
    {
        public readonly Dictionary<string, byte[]> Data = new();
        public bool TrySave(string key, byte[] data) { Data[key] = data; return true; }
        public bool TryLoad(string key, out byte[] data) => Data.TryGetValue(key, out data);
        public bool TryDelete(string key) => Data.Remove(key);
    }

    /// <summary> One token for each account. Now and then it is slow, or does not answer; every answer is good for 20 seconds. </summary>
    sealed class StressAccounts : IOIDDAPlayerAuthenticator
    {
        readonly Random _r; readonly bool _calm; public StressAccounts(int seed, bool calm) { _r = new Random(seed); _calm = calm; }
        public static string Token(int account) => $"token.{account}"; public static string Profile(int account) => $"profile-{account:D4}";
        public OIDDAAuthResult Authenticate(in OIDDAAuthRequest request)
        {
            double x = _calm ? 1.0 : _r.NextDouble(); if (x < 0.01) return OIDDAAuthResult.Unavailable; if (x < 0.2) return OIDDAAuthResult.Pending;
            return request.Credential.StartsWith("token.") && int.TryParse(request.Credential.AsSpan(6), out int account) ? OIDDAAuthResult.Accept(Profile(account), 20f) : OIDDAAuthResult.Rejected;
        }
    }

    sealed class StressClient
    {
        public uint Id; public int Account; public float SendsKeyAt, LeavesListAt = float.MaxValue; public bool KeySent, Ghost, Recognised; public OIDDAStateCache Cache;
        public readonly List<(int Tick, byte[] Payload, ushort Sequence, uint Allowed, int Written)> OnTheWay = new(); public int LastReliable; public ushort Last; public bool HasLast; public int Newest = -1;
    }

    /// <summary> Times of one thing, in milliseconds. </summary>
    sealed class Times
    {
        readonly List<double> _ms = new(); long _start;
        public void Start() => _start = Stopwatch.GetTimestamp();
        public double Stop() { double ms = Stopwatch.GetElapsedTime(_start).TotalMilliseconds; _ms.Add(ms); return ms; }
        public override string ToString() { _ms.Sort(); return FormattableString.Invariant($"mean {_ms.Average():F3} p99 {_ms[(int)(_ms.Count * 0.99)]:F3} max {_ms[^1]:F3} ms"); }
    }

    sealed class StressRun
    {
        const float Grace = 15f; const int StressGroups = 8, TicksPerSecond = 10, FramesPerTick = 6;
        readonly int _n; readonly Random _r; readonly OIDDAManager _manager; readonly OIDDAServerSession _session; readonly OIDDAMetricGate _gate; readonly StressProfiles _db = new(); readonly bool _toAll;
        readonly OIDDAGroupVisibility _visibility; readonly List<StressClient> _clients = new(); readonly Dictionary<uint, StressClient> _byId = new(); readonly List<uint> _listed = new();
        readonly float[] _value, _comesBackAt; readonly bool[] _online; readonly Dictionary<int, float> _parked = new(); readonly OIDDAStateFrame _frame = new(); uint _nextId = 1; float _now; int _tick;

        public readonly Dictionary<string, int> Wrong = new(); // what went wrong, and how many times
        public int Sent, Lost, Late, Refused, Reports, ReportsRefused, Reconnections, Ghosts, GroupChanges; public long Bytes, Built, Allocated, Memory; public int Biggest;
        public readonly Times Session = new(), Update = new(), Report = new(); public double LeaveMs; int _updates;

        public StressRun(int players, OIDDAGroupVisibility visibility, bool toAll, int seed)
        {
            _n = players; _r = new Random(seed); _toAll = toAll; _visibility = visibility; _value = new float[players]; _comesBackAt = new float[players]; _online = new bool[players];
            var w = new World(3, 0f, 0f); w.Config.UseDirector = true;
            _manager = w.Start(10f, m =>
            {
                m.MaxPlayers = 2 * players + 1; m.MaxGroups = StressGroups; m.GroupGraceSeconds = 5f; m.DefaultPlayerIsReal = false;
                m.GroupConfig = new JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { JoinWarmupSeconds = 0f } };
            }).Manager;
            _gate = new OIDDAMetricGate(new[] { new AllowedClientMetric { Name = "s", Min = 0f, Max = 1f, MaxPerSecond = 8f } }, 10);
            OIDDAProfileStore.Provider = _db;
            _session = new OIDDAServerSession(new ManagerPlayerHost(_manager), _gate, Grace, Math.Max(64, players), true, 10f, 1000) { Authenticator = new StressAccounts(seed + 1, false), GroupVisibility = visibility };
            OIDDAGroupAccess.Authorizer = (client, group) => Authorized(_byId[client].Account, group);
            // The sequence numbers pass from 65535 to 0 during the run.
            typeof(OIDDAServerSession).GetField("_sequence", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, (ushort)65400);
        }

        void Fault(string what, bool isWrong) { if (isWrong) Wrong[what] = Wrong.GetValueOrDefault(what) + 1; }

        static bool Authorized(int account, uint group) => (account * 5 + (int)group * 2) % 4 != 0;

        // The groups a client may be told about now, one bit each.
        uint AllowedGroups(StressClient c)
        {
            uint own = _manager.GetContext(c.Id).GroupId, bits = 0;
            for (uint g = 0; g < StressGroups; g++)
                if (_visibility == OIDDAGroupVisibility.AllGroups || (_visibility == OIDDAGroupVisibility.OwnGroup ? g == own : Authorized(c.Account, g))) bits |= 1u << (int)g;
            return bits;
        }

        void Connect(int account, float keyDelay)
        {
            var c = new StressClient { Id = _nextId++, Account = account, SendsKeyAt = _now + keyDelay }; c.Cache = new OIDDAStateCache(new ServerClient { LocalClientId = c.Id });
            _clients.Add(c); _byId[c.Id] = c; _online[account] = true;
        }

        // The player closes the game, or loses the connection. A ghost is still connected for the server, for some seconds.
        void Drop(StressClient c, bool ghost)
        {
            c.Ghost = true; c.LeavesListAt = ghost ? _now + 1f + 4f * (float)_r.NextDouble() : _now; _online[c.Account] = false; c.OnTheWay.Clear();
            _comesBackAt[c.Account] = ghost ? _now : _now + 0.3f + 20f * (float)_r.NextDouble(); // 20 seconds: sometimes too late, and only the saved profile is left
            if (ghost) Ghosts++;
        }

        // Clients recognised since the last look: each must be its own account, with the value it had.
        void LookAtIdentities()
        {
            foreach (var c in _clients)
            {
                bool recognised = _session.TryGetProfileId(c.Id, out var profile);
                if (recognised && !c.Recognised)
                {
                    c.Recognised = true; Fault("a client is another account", profile != StressAccounts.Profile(c.Account));
                    if (_value[c.Account] != 0f) Reconnections++; else _value[c.Account] = 1000f * (c.Account + 1);
                    if (_manager.GetContext(c.Id).Store.GetValue<float>("account") == 0f && _value[c.Account] % 1000f == 0f) _manager.GetContext(c.Id).Store.SetValue("account", _value[c.Account]);
                    _parked.Remove(c.Account);
                    if (_manager.GetContext(c.Id).GroupId == 0) _manager.SetPlayerGroup(c.Id, (uint)(c.Account % StressGroups));
                }
                if (!recognised && c.Recognised) { Fault("an identity was lost", true); c.Recognised = false; }

                var context = _manager.GetContext(c.Id); if (context == null) continue;
                float has = context.Store.GetValue<float>("account");
                Fault("a player has not its own value", recognised && has != _value[c.Account]); Fault("a client that is not recognised has the value of a player", !recognised && has != 0f);
            }
        }

        public void Seconds(float seconds, bool measure, bool quiet = false) { for (int i = 0; i < (int)(seconds * TicksPerSecond); i++) Tick(measure, quiet); }

        public double EverybodyLeaves()
        {
            foreach (var c in _clients) if (!c.Ghost) Drop(c, false); else c.LeavesListAt = _now;
            for (int a = 0; a < _n; a++) _comesBackAt[a] = _now + 3f;
            var clock = new Times(); _tookLeave = clock; Tick(false, true); _tookLeave = null; return LeaveMs;
        }
        Times _tookLeave; long _ages, _looks; public int OldestState;

        public void Tick(bool measure, bool quiet)
        {
            _now += 1f / TicksPerSecond; _tick++;
            for (int f = 0; f < FramesPerTick; f++)
            {
                Time.DeltaTime = 1f / (TicksPerSecond * FramesPerTick); Time.GameTime += Time.DeltaTime;
                if (measure) Update.Start(); _manager.OnUpdate(); if (measure) Update.Stop();
            }

            // ---- What the clients do.
            if (!quiet)
            {
                for (int a = 0; a < _n; a++) if (!_online[a] && _now >= _comesBackAt[a]) Connect(a, _r.Next(4) * 0.1f);
                foreach (var c in _clients)
                {
                    if (c.Ghost) continue;
                    if (c.KeySent && _r.NextDouble() < 0.004) { Drop(c, _r.Next(3) == 0); continue; }
                    if (!c.Recognised) continue;
                    if (_r.Next(50) == 0) { _value[c.Account]++; _manager.GetContext(c.Id).Store.SetValue("account", _value[c.Account]); }
                    if (_r.NextDouble() < 0.002) { GroupChanges++; _manager.SetPlayerGroup(c.Id, (uint)_r.Next(StressGroups)); }
                    for (int k = _r.Next(100) == 0 ? 15 : _r.Next(2); k > 0; k--)
                    {
                        int kind = _r.Next(200); Reports++; if (measure) Report.Start();
                        bool taken = _session.HandleReport(c.Id, kind == 0 ? "account" : "s", kind == 1 ? float.NaN : (float)_r.NextDouble() * 1.2f, _now); if (measure) Report.Stop();
                        if (!taken) ReportsRefused++; Fault("a report that is not allowed was taken", taken && kind < 2);
                    }
                }
            }

            // ---- The update of the server.
            foreach (var c in _clients)
                if (_now >= c.LeavesListAt) { if (c.Recognised) _parked[c.Account] = _now + Grace; _byId.Remove(c.Id); Late += c.Cache.LateMessages; Refused += c.Cache.UnreadableMessages; }
            _clients.RemoveAll(c => _now >= c.LeavesListAt);
            foreach (var account in _parked.Where(p => _now >= p.Value).Select(p => p.Key).ToList()) _parked.Remove(account);
            foreach (var c in _clients)
                if (!c.KeySent && _now >= c.SendsKeyAt) { c.KeySent = true; _session.HandleIdentify(c.Id, StressAccounts.Token(c.Account), _now); }
            LookAtIdentities();

            _listed.Clear(); foreach (var c in _clients) _listed.Add(c.Id);
            long before = GC.GetAllocatedBytesForCurrentThread(); var clock = _tookLeave ?? Session; bool time = measure || _tookLeave != null; if (time) clock.Start();
            _session.Reconcile(_listed, false, _now);
            var messages = _session.BuildMessages(_toAll, false, true, false);
            if (time) { double ms = clock.Stop(); if (_tookLeave != null) LeaveMs = ms; }
            if (measure) { Allocated += GC.GetAllocatedBytesForCurrentThread() - before; _updates++; }

            // Before the identities: looking at them puts new players in their group, and the messages were written before that.
            Send(messages); LookAtIdentities();
            Fault("the players are not the connected clients", _session.Players.Count != _clients.Count || _manager.PlayerCount != _clients.Count + 1 || _session.Rejected.Count != 0 || _session.Kicked.Count != 0);
            Fault("the players kept are not those who left", _session.ParkedCount != _parked.Count);

            Deliver();
        }

        void Send(List<OutgoingState> messages)
        {
            var got = new HashSet<uint>();
            foreach (var m in messages)
            {
                Built++; Bytes += m.Payload.Length; Biggest = Math.Max(Biggest, m.Payload.Length);
                Fault("a message cannot be read", !OIDDANetworkCodec.TryDecode(m.Payload, _frame));
                uint groups = 0; foreach (var g in _frame.Groups.Keys) groups |= 1u << (int)g;
                foreach (var id in m.Targets)
                {
                    Fault("a client gets two messages", !got.Add(id)); var c = _byId[id]; uint allowed = AllowedGroups(c);
                    Fault("a message has a group its client may not see", (groups & ~allowed) != 0 || _frame.PlayerGroups.Any(p => p.Key != id && (allowed >> (int)p.Value & 1) == 0));
                    Fault("a client is not told its groups", (allowed & ~groups) != 0 && Enumerable.Range(0, StressGroups).Any(g => ((allowed & ~groups) >> g & 1) != 0 && _manager.GetGroup((uint)g) != null));
                    Fault("a client does not get its own state", !_frame.Players.ContainsKey(id)); // also when there is no room for everybody (256, and here the ghosts)
                    if (c.Ghost) continue;

                    Sent++; int delay = _r.Next(3);
                    if (m.Reliable) { c.LastReliable = Math.Max(c.LastReliable, _tick + delay); c.OnTheWay.Add((c.LastReliable, m.Payload, _frame.Sequence, allowed, _tick)); continue; }
                    if (_r.Next(10) == 0) { Lost++; continue; }
                    c.OnTheWay.Add((_tick + delay, _r.Next(200) == 0 ? m.Payload[..^1] : m.Payload, _frame.Sequence, allowed, _tick)); // some are damaged
                }
            }
            Fault("a client gets nothing", got.Count != _clients.Count);
        }

        void Deliver()
        {
            foreach (var c in _clients)
            {
                for (int i = 0; i < c.OnTheWay.Count; i++)
                {
                    var (tick, payload, sequence, allowed, written) = c.OnTheWay[i]; if (tick > _tick) continue;
                    c.OnTheWay.RemoveAt(i--);
                    if (!c.Cache.Apply(payload, 0)) continue;
                    Fault("a client goes back in time", c.HasLast && !OIDDANetworkCodec.IsNewer(sequence, c.Last)); c.Last = sequence; c.HasLast = true; c.Newest = written;
                    for (uint g = 0; g < StressGroups; g++) Fault("a client holds a group it may not see", c.Cache.TryGetGroupState(g, out _) && (allowed >> (int)g & 1) == 0);
                    Fault("a client does not know its own state", !c.Cache.TryGetPlayerState(c.Id, out _));
                }
                if (c.Newest >= 0 && !c.Ghost) { int age = _tick - c.Newest; _ages += age; _looks++; OldestState = Math.Max(OldestState, age); }
            }
        }

        public void TakeMemory() => Memory = GC.GetTotalMemory(true);

        /// <summary> Everybody leaves for good: after the time they are kept for, nothing of them may be left. Gives what is. </summary>
        public string Leftovers()
        {
            foreach (var c in _clients) { Late += c.Cache.LateMessages; Refused += c.Cache.UnreadableMessages; }
            _clients.Clear(); _byId.Clear(); _parked.Clear(); _listed.Clear(); _now += 0.1f; _session.Reconcile(_listed, false, _now); _session.BuildMessages(_toAll, false); _now += Grace + 1f;
            for (int i = 0; i < 3; i++) { _now += 0.1f; _session.Reconcile(_listed, false, _now); _session.BuildMessages(_toAll, false); }
            for (int i = 0; i < 70; i++) { Time.DeltaTime = 0.1f; Time.GameTime += 0.1f; _manager.OnUpdate(); }
            var left = new List<string>(); if (_manager.PlayerCount != 1) left.Add($"manager players {_manager.PlayerCount}"); var groups = new List<OIDDAGroup>(); _manager.GetGroups(groups); if (groups.Count != 1) left.Add($"manager groups {groups.Count}");
            foreach (var o in new object[] { _session, _gate })
                foreach (var f in o.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                {
                    if (f.Name == "_allowed" || f.GetValue(o) is not IEnumerable e || e is string or Array) continue;
                    int count = e.Cast<object>().Count(); bool scratch = f.FieldType.GetGenericTypeDefinition() == typeof(List<>); // lists are only reused, so they stop at the number of players
                    int most = scratch ? 2 * _n + StressGroups : f.Name == "_groupTargets" ? StressGroups : 0;
                    if (count > most) left.Add($"{f.Name} {count}");
                }
            return string.Join(", ", left);
        }

        public OIDDASessionStats Stats => _session.Stats;

        public string Line(string name) => FormattableString.Invariant(
            $"STRESS {name} players={_n}: session update {Session}; age of the state a client has (simulated network) mean {1000.0 * _ages / Math.Max(1, _looks) / TicksPerSecond:F0} max {1000 * OldestState / TicksPerSecond} ms; manager frame {Update}; report {Report}; allocated {Allocated / Math.Max(1, _updates)} B per session update; packet mean {Bytes / Math.Max(1, Built)} max {Biggest} B; packets sent {Sent} lost {Lost} late {Late} refused {Refused}; reports {Reports} refused {ReportsRefused}; reconnections {Reconnections} (resumed {Stats.Resumed}, from the profile {Stats.Restored}, over a ghost {Ghosts}); group changes {GroupChanges}; profiles saved {Stats.Saved}; everybody leaves {LeaveMs:F2} ms; managed memory {Memory / 1048576.0:F1} MB (clients included)");
    }

    // The update in which every player leaves at once, with the profiles in memory or in the encrypted files. They come back after the time they are kept for, so only the profile can know them.
    static (double Ms, double Back, bool Right) EverybodyLeaves(int players, bool files)
    {
        var folder = Path.Combine(Path.GetTempPath(), "oidda-stress-" + Guid.NewGuid().ToString("N"));
        try
        {
            OIDDAProfileStore.ResetForTests(); OIDDAProfileStore.FolderOverride = folder; if (files) OIDDAProfileStore.EncryptionKey = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray(); else OIDDAProfileStore.Provider = new StressProfiles();
            var m = new World(3, 0f, 0f).Start(60f, x => x.MaxPlayers = players + 1).Manager; for (int i = 0; i < 20; i++) m.DefaultContext.Store.SetValue("x" + i, (float)i);
            var s = new OIDDAServerSession(new ManagerPlayerHost(m), null, 10f, players, true) { Authenticator = new StressAccounts(1, true) }; var ids = Enumerable.Range(1, players).Select(i => (uint)i).ToList();
            s.Reconcile(ids, false, 1f); foreach (var id in ids) { s.HandleIdentify(id, StressAccounts.Token((int)id), 1f); for (int i = 0; i < 20; i++) m.GetContext(id).Store.SetValue("x" + i, id + i * 0.01f); }
            var clock = new Times(); clock.Start(); s.Reconcile(new List<uint>(), false, 2f); double ms = clock.Stop();
            bool kept = s.ParkedCount == players && s.Stats.Saved == players; s.Reconcile(new List<uint>(), false, 20f);
            var back = ids.Select(i => i + (uint)players).ToList(); clock.Start(); s.Reconcile(back, false, 21f); foreach (var id in ids) s.HandleIdentify(id + (uint)players, StressAccounts.Token((int)id), 21f); double returned = clock.Stop();
            return (ms, returned, kept && s.ParkedCount == 0 && s.Stats.Restored == players && ids.All(id => m.GetContext(id + (uint)players).Store.GetValue<float>("x3") == id + 3 * 0.01f));
        }
        finally { OIDDAProfileStore.ResetForTests(); if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    /// <summary> The messages alone: how long the standard codec takes to write and to read one with this many players, 8 groups and 4 resources each. </summary>
    static string Messages(int players, out bool right)
    {
        OIDDAStateSnapshot State(int i) => new() { State = DirectorState.Peak, Intensity = i % 100, Stress = 50f, Fatigue = 20f, Score = 0.5f, DifficultyMultiplier = 1f, ShortfallRisks = new[] { new ResourceRisk("health", 0.1f), new ResourceRisk("ammo", 0.2f), new ResourceRisk("mana", 0.3f), new ResourceRisk("stamina", 0.4f) } };
        var all = Enumerable.Range(0, players).Select(i => ((uint)i, (uint)(i % 8), State(i))).ToList(); var groups = Enumerable.Range(0, 8).Select(i => new KeyValuePair<uint, OIDDAStateSnapshot>((uint)i, State(i))).ToList(); var frame = new OIDDAStateFrame(); byte[] data = null; bool read = true;
        (double Us, long Bytes) Measure(Action action)
        {
            for (int i = 0; i < 2000; i++) action(); long before = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp(); int n = 0; TimeSpan took; do { for (int i = 0; i < 20; i++) action(); n += 20; } while ((took = Stopwatch.GetElapsedTime(start)).TotalMilliseconds < 150); return (took.TotalMicroseconds / n, (GC.GetAllocatedBytesForCurrentThread() - before) / n);
        }
        var write = Measure(() => data = OIDDANetworkCodec.Encode(all, groups, 1)); var take = Measure(() => read &= OIDDANetworkCodec.TryDecode(data, frame)); right = read && frame.Players.Count == players && frame.Groups.Count == 8;
        return FormattableString.Invariant($"STRESS messages players={players}: {data.Length} B; write {write.Us:F1} us ({1e6 / write.Us:F0} per second, {write.Bytes} B allocated); read {take.Us:F1} us ({1e6 / take.Us:F0} per second, {take.Bytes} B allocated)");
    }

    static void StressTests()
    {
        Console.WriteLine($"STRESS runs on .NET {Environment.Version} with the stub of the engine ({(Debugger.IsAttached ? "debugger, " : "")}{typeof(PemTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration}), {Environment.ProcessorCount} processors, seed {FuzzSeed}: not Flax.");
        void One(string name, int players, OIDDAGroupVisibility visibility, bool toAll, float seconds, bool print = true)
        {
            string error = "", left = ""; StressRun run = null;
            try
            {
                run = new StressRun(players, visibility, toAll, FuzzSeed + players); run.Seconds(3f, false); run.Seconds(seconds / 2f, true);
                run.EverybodyLeaves(); run.Seconds(2f, false, true); run.Seconds(seconds / 2f, true); run.TakeMemory(); left = run.Leftovers();
            }
            catch (Exception e) { error = e.ToString(); }
            finally { OIDDAProfileStore.ResetForTests(); OIDDAGroupAccess.Authorizer = null; }
            if (!print) return;

            if (run != null && error == "") Console.WriteLine(run.Line(name));
            Check($"STRESS {name} {players} players: no exception", error == "", error); if (error != "") return;
            Check($"STRESS {name} {players} players: each one has its own state, and sees only what it may", run.Wrong.Count == 0, string.Join("; ", run.Wrong.Select(w => $"{w.Key} (x{w.Value})")));
            Check($"STRESS {name} {players} players: what was meant to happen did (losses, late packets, returns from memory and from the profile, ghosts, group changes, refused reports)",
                (visibility != OIDDAGroupVisibility.OwnGroup || (run.Lost > 0 && run.Late > 0 && run.Refused > 0)) && // the other messages are too big for the unreliable channel
                 run.Stats.Resumed >= players / 2 && run.Reconnections > players && run.Ghosts > 0 && run.GroupChanges > 0 && run.ReportsRefused > 0 && run.Stats.Saved > players && (seconds < 60f || run.Stats.Restored > 0), run.Line(name));
            Check($"STRESS {name} {players} players: nothing is left when everybody is gone", left == "", left);
        }

        One("warm-up", 16, OIDDAGroupVisibility.OwnGroup, true, 20f, false); One("warm-up", 16, OIDDAGroupVisibility.AuthorizedGroups, true, 10f, false); One("warm-up", 16, OIDDAGroupVisibility.AllGroups, true, 10f, false);
        foreach (int n in new[] { 16, 32, 64, 128, 256 }) One("own group", n, OIDDAGroupVisibility.OwnGroup, true, 60f);
        foreach (int n in new[] { 64, 256 }) { One("every group", n, OIDDAGroupVisibility.AllGroups, true, 20f); One("authorized groups", n, OIDDAGroupVisibility.AuthorizedGroups, true, 20f); One("only itself", n, OIDDAGroupVisibility.OwnGroup, false, 20f); }

        foreach (int n in new[] { 16, 32, 64, 128, 256 }) { Console.WriteLine(Messages(n, out bool right)); Check($"STRESS a message with {n} players is read back", right); }

        EverybodyLeaves(16, false); EverybodyLeaves(16, true);
        foreach (int n in new[] { 16, 32, 64, 128, 256 })
        {
            var memory = EverybodyLeaves(n, false); var files = EverybodyLeaves(n, true);
            Console.WriteLine(FormattableString.Invariant($"STRESS everybody leaves in one update players={n}: provider in memory {memory.Ms:F2} ms, encrypted files {files.Ms:F2} ms ({files.Ms / n:F3} ms each); everybody comes back in one update: in memory {memory.Back:F2} ms, encrypted files {files.Back:F2} ms"));
            Check($"STRESS {n} players leave at once, and each finds its profile again", memory.Right && files.Right, $"{memory.Right} {files.Right}");
        }
    }
}
#endif
