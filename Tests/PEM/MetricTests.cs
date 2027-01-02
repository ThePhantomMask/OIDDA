#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// The metrics a client reports, as untrusted data: what is taken, how much of it, and how far it can be trusted.
static partial class PemTests
{
    sealed class FakeValidator : IOIDDAMetricValidator
    {
        public Func<OIDDAMetricReport, OIDDAMetricCheck> Check; public readonly List<OIDDAMetricReport> Seen = new();
        public OIDDAMetricCheck Validate(in OIDDAMetricReport report) { Seen.Add(report); return Check(report); }
    }

    static void MetricTests()
    {
        static AllowedClientMetric Allow(string name, float min = 0f, float max = 10f, float perSecond = 0f, bool verify = false) => new() { Name = name, Min = min, Max = max, MaxPerSecond = perSecond, RequireVerification = verify };
        static FakeValidator Says(OIDDAMetricCheck check) => new() { Check = _ => check };
        // A session over a real manager, with clients 1 and 2. The time is given to each call.
        static (OIDDAManager, OIDDAServerSession) Session(AllowedClientMetric[] allowed, IOIDDAMetricValidator validator = null, int perSecond = 1000, string[] serverOnly = null, int violations = 3, float window = 60f)
        {
            var m = new World(3, 0f, 0f).Start().Manager; Debug.Lines.Clear();
            var se = new OIDDAServerSession(new ManagerPlayerHost(m), new OIDDAMetricGate(allowed, perSecond, serverOnly), maxMetricViolations: violations, metricViolationWindowSeconds: window) { MetricValidator = validator };
            se.Reconcile(new List<uint> { 1, 2 }, true, 0f); return (m, se);
        }
        static object Value(OIDDAManager m, uint id, string name) => m.GetContext(id)?.Store.Values.TryGetValue(name, out var v) == true ? v : null;
        // A script with its own settings, in place of the one the server started with.
        static Server Script(bool profiles, Action<OIDDANetworkSync> set, params uint[] clients)
        {
            var s = new Server(profiles); s.Sync.OnDisable(); s.Sync.AllowClientMetrics = true; s.Sync.AllowedClientMetrics = new() { Allow("v0") }; set(s.Sync); Debug.Lines.Clear(); s.Sync.OnEnable(); s.Connect(clients); s.Run(0.2f); return s;
        }

        // ---- What a client may send.
        {
            var (m, se) = Session(new[] { Allow("v0", -5f, 10f), Allow("swapped", 10f, 0f) }, violations: 0);
            bool up = se.HandleReport(1, "v0", 1e30f, 1f); var top = Value(m, 1, "v0"); bool down = se.HandleReport(1, "v0", -1e30f, 1f); var bottom = Value(m, 1, "v0"); se.HandleReport(1, "swapped", 99f, 1f);
            Check("METRIC A1 a made up value is brought inside the range, at both ends", up && down && top.Equals(10f) && bottom.Equals(-5f) && Value(m, 1, "swapped").Equals(10f), $"{top} {bottom}");
            se.HandleReport(1, "v0", 3f, 1f); bool any = false; foreach (var x in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity }) any |= se.HandleReport(1, "v0", x, 1f);
            Check("METRIC A2 NaN and infinities are refused, and the value stays", !any && Value(m, 1, "v0").Equals(3f));
            any = false; foreach (var name in new[] { null, "", "s", "V0", "v0 ", "v0\0", new string('v', 65), "EnemyDamage" }) any |= se.HandleReport(1, name, 1f, 1f);
            Check("METRIC A3 a name that is not exactly on the list is refused, and no variable is made for it", !any && Value(m, 1, "EnemyDamage") == null && Value(m, 1, "s").Equals(0.5f) && Value(m, 1, "V0") == null);
            Check("METRIC A4 ... without touching the other players", Value(m, 2, "v0").Equals(0f) && Value(m, 0, "v0").Equals(0f));
            se = new OIDDAServerSession(new ManagerPlayerHost(m)); se.Reconcile(new List<uint> { 1 }, true, 0f);
            Check("METRIC A5 without a gate every report is refused", !se.HandleReport(1, "v0", 1f, 1f) && Value(m, 1, "v0").Equals(3f));
        }
        {
            var (m, se) = Session(new[] { Allow("v0"), Allow("score") }, serverOnly: new[] { "score", "other", null }); bool taken = se.HandleReport(1, "score", 5f, 1f, out var origin);
            Check("METRIC A6 a server-only metric cannot be reported, even if it is on the list", !taken && origin == OIDDAMetricOrigin.Untrusted && Value(m, 1, "score") == null && se.HandleReport(1, "v0", 5f, 1f));
            Debug.Lines.Clear(); new OIDDAMetricGate(new[] { Allow("score") }, 10, new[] { "score", "other" }); Check("METRIC A7 ... with a warning about the contradiction, and only about that", Debug.Lines.Count(l => l.StartsWith("W ") && l.Contains("'score'")) == 1 && !Debug.Lines.Any(l => l.Contains("'other'")), string.Join("|", Debug.Lines));
            for (int i = 0; i < 3; i++) se.HandleReport(1, "score", 5f, 1f);
            Check("METRIC A8 ... and trying again and again removes the client", se.Kicked.Contains(1u) && !m.HasPlayer(1));
        }
        {
            Debug.Lines.Clear(); var gate = new OIDDAMetricGate(new[] { Allow("min", float.NaN, 1f), Allow("max", 0f, float.NaN), Allow("rate", perSecond: float.NaN), Allow("open", float.NegativeInfinity, float.PositiveInfinity), Allow("good") }, 1000);
            bool any = new[] { "min", "max", "rate" }.Any(n => gate.IsAllowed(n) || gate.TryAccept(1, n, 1e9f, 0f, out _));
            Check("METRIC A9 a limit that is NaN does not open the metric: it is closed, with a warning", !any && new[] { "'min'", "'max'", "'rate'" }.All(n => Debug.Lines.Count(l => l.StartsWith("W ") && l.Contains(n)) == 1));
            Check("METRIC A10 ... a range without an end still works", gate.TryAccept(1, "open", 1e9f, 0f, out var v) && v == 1e9f && !gate.TryAccept(1, "open", float.PositiveInfinity, 0f, out _) && gate.TryAccept(1, "good", 1e9f, 0f, out v) && v == 10f);
        }

        // ---- How often.
        {
            var (m, se) = Session(new[] { Allow("v0"), Allow("slow", perSecond: 2f), Allow("rare", perSecond: 0.1f) }, perSecond: 10); int Taken(uint id, string n, int times, float now) => Enumerable.Range(0, times).Count(_ => se.HandleReport(id, n, 1f, now));
            int burst = Taken(1, "v0", 50, 1f), other = Taken(2, "v0", 50, 1f), half = Taken(1, "v0", 50, 1.5f), later = Taken(1, "v0", 50, 100f);
            Check("METRIC B1 each client has its own number of reports per second", burst == 10 && other == 10 && half == 5 && later == 10, $"{burst} {other} {half} {later}");
            Check("METRIC B2 too many reports do not remove the client", !se.Kicked.Any() && m.HasPlayer(1));
            int slow = Taken(1, "slow", 5, 200f), rest = Taken(1, "v0", 50, 200f);
            Check("METRIC B3 a metric can have a lower limit of its own, and the others are not held back by it", slow == 2 && rest == 5, $"{slow} {rest}");
            int first = Taken(1, "rare", 3, 300f), soon = Taken(1, "rare", 3, 305f), then = Taken(1, "rare", 3, 311f), second = Taken(2, "rare", 3, 311f);
            Check("METRIC B4 ... also less than one a second, for each client apart", first == 1 && soon == 0 && then == 1 && second == 1 && !se.Kicked.Any(), $"{first} {soon} {then} {second}");
            (m, se) = Session(new[] { Allow("v0") }, perSecond: 3); for (int i = 0; i < 100; i++) se.HandleReport(1, "junk", 1f, 1f); Check("METRIC B5 a flood of invalid reports: those over the rate limit are not looked at, so 3 count in a second and 3 are allowed", !se.Kicked.Any()); se.HandleReport(1, "junk", 1f, 2f); Check("METRIC B6 ... one more in the next second and the client is removed", se.Kicked.Contains(1u));
            (m, se) = Session(new[] { Allow("v0") }, window: 10f); for (int i = 0; i < 10; i++) { se.HandleReport(1, "junk", 1f, i * 5f); } Check("METRIC B7 invalid reports spread over time do not add up", !se.Kicked.Any());
            (m, se) = Session(new[] { Allow("v0") }, perSecond: 0); Check("METRIC B8 no reports per second means none", !se.HandleReport(1, "v0", 1f, 5f));
        }
        {
            var (m, se) = Session(new[] { Allow("rare", perSecond: 0.01f) }); se.HandleReport(1, "rare", 1f, 1f); se.Reconcile(new List<uint> { 2 }, true, 2f); bool gone = se.HandleReport(1, "rare", 1f, 2f); se.Reconcile(new List<uint> { 1, 2 }, true, 3f);
            Check("METRIC B9 a client that left has no limits left over for the next one with its id", !gone && se.HandleReport(1, "rare", 1f, 3f));
        }

        // ---- The server checks.
        {
            var v = Says(OIDDAMetricCheck.Unverified); var (m, se) = Session(new[] { Allow("v0"), Allow("kills", verify: true) }, v);
            bool plain = se.HandleReport(1, "v0", 4f, 1f, out var o1), strict = se.HandleReport(1, "kills", 4f, 1f, out var o2);
            Check("METRIC C1 not verified: used as reported by the client, unless the metric must be verified", plain && o1 == OIDDAMetricOrigin.ClientReported && !strict && o2 == OIDDAMetricOrigin.Untrusted && Value(m, 1, "kills") == null);
            for (int i = 0; i < 20; i++) se.HandleReport(1, "kills", 4f, 1f); Check("METRIC C2 ... which is not held against the client", !se.Kicked.Any());
            v.Check = _ => OIDDAMetricCheck.Verified; plain = se.HandleReport(1, "v0", 5f, 1f, out o1); strict = se.HandleReport(1, "kills", 5f, 1f, out o2);
            Check("METRIC C3 verified: both are used, and the server says so", plain && strict && o1 == OIDDAMetricOrigin.ServerVerified && o2 == OIDDAMetricOrigin.ServerVerified && Value(m, 1, "kills").Equals(5f) && se.GetMetricOrigin(1, "kills") == OIDDAMetricOrigin.ServerVerified);
            v.Check = _ => (OIDDAMetricCheck)77; strict = se.HandleReport(1, "kills", 6f, 1f, out o2); Check("METRIC C4 an answer that does not exist is not a yes", !strict && o2 == OIDDAMetricOrigin.Untrusted && Value(m, 1, "kills").Equals(5f));
            v.Check = _ => OIDDAMetricCheck.Refused; bool refused = se.HandleReport(1, "v0", 9f, 1f, out o1);
            Check("METRIC C5 refused: dropped, and the value stays", !refused && o1 == OIDDAMetricOrigin.Untrusted && Value(m, 1, "v0").Equals(5f) && !se.Kicked.Any());
            for (int i = 0; i < 3; i++) se.HandleReport(1, "v0", 9f, 1f); Check("METRIC C6 ... and claims that cannot be true remove the client, not the others", se.Kicked.SequenceEqual(new[] { 1u }) && !m.HasPlayer(1) && m.HasPlayer(2));
            (m, se) = Session(new[] { Allow("kills", verify: true) }); Check("METRIC C7 a metric that must be verified is never taken without a validator", !se.HandleReport(1, "kills", 1f, 1f) && Value(m, 1, "kills") == null && !se.Kicked.Any());
        }
        {
            var v = new FakeValidator { Check = _ => throw new InvalidOperationException("token=hunter2") }; var (m, se) = Session(new[] { Allow("v0") }, v); bool threw = false, any = false;
            try { for (int i = 0; i < 50; i++) any |= se.HandleReport(1, "v0", 4f, 1f); } catch { threw = true; }
            Check("METRIC C8 a validator that throws: the report is dropped, the game goes on and the client is not blamed", !threw && !any && Value(m, 1, "v0").Equals(0f) && !se.Kicked.Any());
            var errors = Debug.Lines.Where(l => l.StartsWith("E ")).ToList(); Check("METRIC C9 ... one error in the log, with the type of the exception and not its text", errors.Count == 1 && errors[0].Contains("InvalidOperationException") && !Debug.Lines.Any(l => l.Contains("hunter2")), string.Join("|", Debug.Lines));
            v.Check = _ => OIDDAMetricCheck.Verified; Check("METRIC C10 ... and it is asked again: one client cannot turn it off for the others", se.HandleReport(2, "v0", 4f, 1f) && Value(m, 2, "v0").Equals(4f));
        }
        {
            var v = Says(OIDDAMetricCheck.Unverified); var (m, se) = Session(new[] { Allow("v0"), Allow("w") }, v); se.HandleReport(1, "v0", 50f, 1f); var a = v.Seen[^1]; se.HandleReport(2, "v0", 7f, 2f); var b = v.Seen[^1]; se.HandleReport(1, "w", 1f, 2f); var c = v.Seen[^1]; se.HandleReport(1, "v0", 3f, 3.5f); var d = v.Seen[^1];
            Check("METRIC C11 the validator sees who, what, the value to use and the one that was sent", a.ClientId == 1 && a.Name == "v0" && a.Value == 10f && a.SentValue == 50f && !a.HasPrevious && a.SecondsSincePrevious == 0f);
            Check("METRIC C12 ... and the last value taken from that client for that metric, with its age", !b.HasPrevious && !c.HasPrevious && d.HasPrevious && d.PreviousValue == 10f && Near(d.SecondsSincePrevious, 2.5f), $"{d.PreviousValue} {d.SecondsSincePrevious}");
            v.Check = _ => OIDDAMetricCheck.Refused; se.HandleReport(1, "v0", 9f, 4f); v.Check = _ => OIDDAMetricCheck.Unverified; se.HandleReport(1, "v0", 9f, 4.5f); d = v.Seen[^1];
            Check("METRIC C13 ... a refused one is not the previous value", d.PreviousValue == 3f && Near(d.SecondsSincePrevious, 1f)); int seen = v.Seen.Count;
            se.HandleReport(1, "v0", float.NaN, 5f); se.HandleReport(1, "no", 1f, 5f); se.HandleReport(7, "v0", 1f, 5f); Check("METRIC C14 what the gate refuses does not reach the validator", v.Seen.Count == seen);
            se.Reconcile(new List<uint> { 2 }, true, 6f); se.Reconcile(new List<uint> { 1, 2 }, true, 7f); se.HandleReport(1, "v0", 1f, 8f); Check("METRIC C15 a new client with the same id has no previous value", !v.Seen[^1].HasPrevious);
        }

        // ---- How far a value can be trusted.
        {
            var v = Says(OIDDAMetricCheck.Verified); var (m, se) = Session(new[] { Allow("v0") }, v);
            Check("METRIC D1 a metric clients may not report comes from the server; one they may report does not, until it is verified", se.GetMetricOrigin(1, "s") == OIDDAMetricOrigin.ServerComputed && se.GetMetricOrigin(1, "v0") == OIDDAMetricOrigin.ClientReported && se.GetMetricOrigin(1, null) == OIDDAMetricOrigin.ServerComputed);
            se.HandleReport(1, "v0", 4f, 1f); bool verified = se.GetMetricOrigin(1, "v0") == OIDDAMetricOrigin.ServerVerified; Check("METRIC D2 verified for client 1 says nothing about client 2", verified && se.GetMetricOrigin(2, "v0") == OIDDAMetricOrigin.ClientReported);
            m.GetContext(1).Store.SetValue("v0", 9f); bool changed = se.GetMetricOrigin(1, "v0") == OIDDAMetricOrigin.ClientReported; Check("METRIC D3 ... nor about a value written after it", changed);
            se.HandleReport(1, "v0", 4f, 2f); v.Check = _ => OIDDAMetricCheck.Unverified; se.HandleReport(1, "v0", 4f, 3f); Check("METRIC D4 a later report that is not verified takes the mark away, even with the same value", se.GetMetricOrigin(1, "v0") == OIDDAMetricOrigin.ClientReported);
        }
        {
            OIDDAClientMetrics.Validator = Says(OIDDAMetricCheck.Verified); using var s = Script(true, _ => { }, 1, 2); s.Sync.HandleIdentify(1, Server.Key); s.Sync.TakeReport(1, "v0", 6f);
            Check("METRIC D5 the sender comes from the network: a report only changes the player of its sender", s.Get(1) == 6f && s.Get(2) == 0f && s.Get(0) == 0f && s.Sync.GetMetricOrigin(1, "v0") == OIDDAMetricOrigin.ServerVerified);
            Check("METRIC D6 ... and nobody reports for the player of the server", !s.Sync.HandleReport(0, "v0", 6f) && s.Get(0) == 0f);
            s.Connect(2); s.Run(0.3f); bool left = s.Sync.HandleReport(1, "v0", 3f); s.Connect(2, 3); s.Run(0.2f); s.Sync.HandleIdentify(3, Server.Key); var resumed = s.Sync.GetMetricOrigin(3, "v0");
            Check("METRIC D7 a report of a client that left is ignored", !left); Check("METRIC D8 the value of a player that comes back is not verified any more", s.Get(3) == 6f && resumed == OIDDAMetricOrigin.ClientReported, $"{s.Get(3)} {resumed}");
            s.EndLevel(true); OIDDANetworkSync.ForgetActive(); s.Connect(4); s.LoadManager(); s.Sync.OnEnable(); s.Run(0.2f); var back = s.Sync.HandleIdentify(4, Server.Key);
            Check("METRIC D9 ... nor one that comes back with its saved profile", back == IdentifyResult.Restored && s.Get(4) == 6f && s.Sync.GetMetricOrigin(4, "v0") == OIDDAMetricOrigin.ClientReported, $"{back} {s.Get(4)}");
        }
        {
            var v = Says(OIDDAMetricCheck.Verified); var (m, se) = Session(new[] { Allow("v0") }, v); for (int i = 0; i < 4; i++) se.HandleReport(1, "no", 1f, 1f); int seen = v.Seen.Count; bool any = false; for (int i = 0; i < 10; i++) any |= se.HandleReport(1, "v0", 1f, 100f + i);
            se.Reconcile(new List<uint> { 1, 2 }, true, 200f); any |= se.HandleReport(1, "v0", 1f, 200f); Check("METRIC D10 a client that was removed is ignored from then on, also after the next updates", !any && v.Seen.Count == seen && !m.HasPlayer(1) && se.Stats.Kicked == 1);
            Check("METRIC D11 a client that never connected is ignored", !se.HandleReport(99, "v0", 1f, 1f, out var o) && o == OIDDAMetricOrigin.Untrusted && !m.HasPlayer(99));
            OIDDAServerSession self = null; var w = new FakeValidator(); (m, self) = Session(new[] { Allow("v0") }, w); w.Check = _ => { self.Reconcile(new List<uint> { 2 }, true, 1f); return OIDDAMetricCheck.Verified; };
            bool threw = false, taken = true; try { taken = self.HandleReport(1, "v0", 1f, 1f); } catch { threw = true; } Check("METRIC D12 a client that is taken out while its report is checked", !threw && !taken && !m.HasPlayer(1));
        }

        // ---- The variable keeps its type.
        {
            var (m, se) = Session(new[] { Allow("i", -100f, 100f), Allow("big", float.MinValue, float.MaxValue), Allow("b"), Allow("vec"), Allow("text"), Allow("new"), Allow("empty") }, Says(OIDDAMetricCheck.Verified)); var store = m.GetContext(1).Store;
            store.SetValue("i", 3); store.SetValue("big", 3); store.SetValue("b", false); store.SetValue("vec", new Float3(1, 2, 3)); store.SetValue("text", "x"); store.SetValue("empty", null);
            bool ok = se.HandleReport(1, "i", 6.6f, 1f); var up = Value(m, 1, "i"); var origin = se.GetMetricOrigin(1, "i"); se.HandleReport(1, "i", -6.6f, 1f); var down = Value(m, 1, "i");
            Check("METRIC E1 an int stays an int, rounded", ok && up.Equals(7) && down.Equals(-7), $"{up} {up?.GetType().Name} {down}"); Check("METRIC E2 ... and is still a verified value", origin == OIDDAMetricOrigin.ServerVerified);
            se.HandleReport(1, "big", 1e30f, 1f); var most = Value(m, 1, "big"); se.HandleReport(1, "big", -1e30f, 1f); Check("METRIC E3 ... and does not overflow", most.Equals(int.MaxValue) && Value(m, 1, "big").Equals(int.MinValue), $"{most} {Value(m, 1, "big")}");
            se.HandleReport(1, "b", 1f, 1f); var yes = Value(m, 1, "b"); se.HandleReport(1, "b", 0.4f, 1f); Check("METRIC E4 a bool stays a bool", yes.Equals(true) && Value(m, 1, "b").Equals(false));
            bool vec = se.HandleReport(1, "vec", 5f, 1f, out var o), text = se.HandleReport(1, "text", 5f, 1f); Check("METRIC E5 a variable that is not a number cannot be reported, and that is not the fault of the client", !vec && !text && o == OIDDAMetricOrigin.Untrusted && Value(m, 1, "vec").Equals(new Float3(1, 2, 3)) && Value(m, 1, "text").Equals("x") && !se.Kicked.Any());
            Check("METRIC E6 a variable that is not there yet, or has no value, becomes a float", se.HandleReport(1, "new", 5f, 1f) && Value(m, 1, "new").Equals(5f) && se.HandleReport(1, "empty", 5f, 1f) && Value(m, 1, "empty").Equals(5f));
        }

        // ---- The log, the script, the defaults.
        {
            var (m, se) = Session(new[] { Allow("v0") }); se.HandleReport(1, "a\nE fake\r\t\u001b[31m\u2028\u202eà", 1f, 1f); se.HandleReport(2, new string('x', 5000), 1f, 1f); se.HandleReport(1, "again", 1f, 1f);
            Check("METRIC F1 a name made up to write in the log: only plain characters, cut, and once for each client", Debug.Lines.Count == 2 && Debug.Lines.All(l => l.All(c => c >= ' ' && c <= '~') && l.Length < 400), string.Join("|", Debug.Lines));
            se = new OIDDAServerSession(new ManagerPlayerHost(m), new OIDDAMetricGate(new[] { Allow("v0") }, 10)); se.Reconcile(new List<uint> { 1 }, true, 0f); Debug.Lines.Clear(); bool threw = false; try { se.HandleReport(1, null, 1f, 1f); } catch { threw = true; } Check("METRIC F2 ... or without a name", !threw && Debug.Lines.Count == 1);
        }
        {
            using var s = Script(false, x => { x.AllowedClientMetrics.Add(Allow("score")); x.ServerOnlyMetrics = new() { "score" }; }, 1); Check("METRIC F3 the script hands over its server-only metrics", s.Sync.HandleReport(1, "v0", 3f) && !s.Sync.HandleReport(1, "score", 3f) && s.Sync.GetMetricOrigin(1, "score") == OIDDAMetricOrigin.ServerComputed);
        }
        {
            OIDDAClientMetrics.Validator = Says(OIDDAMetricCheck.Refused); using var s = Script(false, _ => { }, 1); Check("METRIC F4 ... and the validator", !s.Sync.HandleReport(1, "v0", 3f));
        }
        {
            var x = new OIDDANetworkSync(); var a = new AllowedClientMetric(); Check("METRIC F5 the defaults are as before: no client metrics, no limit of its own, no check", !x.AllowClientMetrics && x.MaxReportsPerSecond == 10 && x.MaxMetricViolations == 10 && x.ServerOnlyMetrics.Count == 0 && a.MaxPerSecond == 0f && !a.RequireVerification && a.Min == 0f && a.Max == 1f && OIDDAClientMetrics.Validator == null);
            using var s = new Server(false, 1); s.Run(0.2f); Check("METRIC F6 with client metrics off nothing is taken", !s.Sync.HandleReport(1, "v0", 3f) && s.Get(1) == 0f && s.Sync.GetMetricOrigin(1, "v0") == OIDDAMetricOrigin.ServerComputed);
        }
    }
}
#endif
