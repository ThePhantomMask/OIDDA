#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// Where the values of a saved profile come from, and what happens to the old ones when only verified metrics are used.
static partial class PemTests
{
    static void OriginTests()
    {
        static AllowedClientMetric Allow(string name) => new() { Name = name, Min = 0f, Max = 1000f, MaxPerSecond = 1000f };
        static OIDDAProfileOrigin OriginOf(byte[] data) => OIDDAProfile.TryReadOrigin(data, out var o) ? o : (OIDDAProfileOrigin)255;
        static OIDDAContext Fresh() => new World(3, 0f, 0f).Start().Manager.RegisterPlayer(1);
        const byte Bit = 0x80;
        // v0 is what a client reports, xp what only the server writes, hard what a rule computes.
        static (string, byte, byte[])[] Values(byte mark = 0) => new[] { ("v0", (byte)(TFloat | mark), Floats(900f)), ("xp", TFloat, Floats(77f)), ("hard", TFloat, Floats(9f)) };

        // ---- The format.
        {
            var p = Fresh(); p.Store.SetValue("v0", 5f); var clean = OIDDAProfile.Capture(p); p.Origin.Note("v0", false); var said = OIDDAProfile.Capture(p); p.Origin.Note("v0", true); var later = OIDDAProfile.Capture(p);
            Check("ORIGIN A1 a player nobody reported for is clean; after a report that was not verified it is not, and stays so when a later one is", OriginOf(clean) == OIDDAProfileOrigin.Clean && OriginOf(said) == OIDDAProfileOrigin.Unverified && OriginOf(later) == OIDDAProfileOrigin.Unverified && !p.Origin.IsUnverified("v0"));
            var b = Fresh(); bool ok = OIDDAProfile.TryRestore(b, said); Check("ORIGIN A2 it comes back with the profile, for each value", ok && b.Origin.IsUnverified("v0") && !b.Origin.IsUnverified("v1") && b.Origin.Profile == OIDDAProfileOrigin.Unverified && OIDDAProfile.Capture(b).AsSpan(9).SequenceEqual(said.AsSpan(9)));
            Check("ORIGIN A3 a profile of version 1 is still good, and nothing is known about it", OIDDAProfile.TryRestore(b = Fresh(), RawProfile(Values())) && b.Store.GetValue<float>("v0") == 900f && b.Origin.Profile == OIDDAProfileOrigin.Unknown && !b.Origin.IsUnverified("v0"));
            Check("ORIGIN A4 ... and it stays unknown when it is saved again", OriginOf(OIDDAProfile.Capture(b)) == OIDDAProfileOrigin.Unknown && OIDDAProfile.Capture(b)[0] == OIDDAProfile.Version);
            Check("ORIGIN A5 refused: an origin that does not exist, a marked value in a profile that says it is clean, and the mark in version 1", !OIDDAProfile.IsValid(RawProfile(Values(), version: 2, origin: 4)) && !OIDDAProfile.IsValid(RawProfile(Values(Bit), version: 2)) && !OIDDAProfile.IsValid(RawProfile(Values(Bit), version: 2, origin: 1)) && !OIDDAProfile.IsValid(RawProfile(Values(Bit))) && OIDDAProfile.IsValid(RawProfile(Values(Bit), version: 2, origin: 2)));
        }
        {
            var broken = new BrokenStore(); var p = Fresh(); p.Store.SetValue("v0", 5f); p.Origin.Note("v0", false); var said = OIDDAProfile.Capture(p);
            var b = Fresh(); var before = OIDDAProfile.Capture(b); bool bad = OIDDAProfile.TryRestore(b, said[..^1]); Check("ORIGIN A6 a profile that is not applied leaves the origin too as it was", !bad && b.Origin.Profile == OIDDAProfileOrigin.Clean && OIDDAProfile.Capture(b).AsSpan(9).SequenceEqual(before.AsSpan(9)));
        }

        // ---- The server, with a rule that computes "hard".
        (float V0, float Xp, float Hard, DirectorState State, OIDDAProfileOrigin Origin, OIDDAMetricOrigin Metric, OIDDASessionStats Stats, byte[] Saved) Load(byte[] profile, OIDDAUnverifiedProfiles policy, bool only = true, bool competitive = false, bool reports = true)
        {
            using var s = new Server(true, 1); var db = new MemoryProfiles(); OIDDAProfileStore.Provider = db; if (profile != null) db.Data[Server.Key] = profile;
            s.Sync.OnDisable();
            s.Manager.Director.currentConfig.Rules.Add(new Rule { RuleName = "r", Type = RuleType.All, Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = "never", Operator = ComparisonOperator.Greater, CompareValue = new GameplayValue(1e9f) } } }, Values = new() { new RuleValue { TargetGlobal = "hard" } } });
            OIDDAPlugin.Instance.Settings.Competitive = competitive; if (competitive) OIDDATransport.Security = new FakeTransport { Says = _ => true };
            try
            {
                s.Sync = new OIDDANetworkSync { SaveProfiles = true, ProfileAutosaveSeconds = 1f, AllowClientMetrics = reports, AllowedClientMetrics = new() { Allow("v0"), null, new() }, MaxReportsPerSecond = 100, OnlyVerifiedMetrics = only, UnverifiedProfiles = policy, StateSender = (_, _, _) => { } }; s.Sync.OnEnable();
                s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); var c = s.Manager.GetContext(1); var got = (c.Store.GetValue<float>("v0"), c.Store.GetValue<float>("xp"), c.Store.GetValue<float>("hard"), c.Director.CurrentState, s.Sync.GetProfileOrigin(1), s.Sync.GetMetricOrigin(1, "v0"));
                var stats = ((OIDDAServerSession)typeof(OIDDANetworkSync).GetField("_session", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(s.Sync)).Stats; s.Run(3f);
                return (got.Item1, got.Item2, got.Item3, got.Item4, got.Item5, got.Item6, stats, db.Data[Server.Key]);
            }
            finally { OIDDAPlugin.Instance.Settings.Competitive = false; OIDDATransport.ResetForTests(); }
        }
        var start = Load(null, OIDDAUnverifiedProfiles.Clean); var old = RawProfile(Values()); var marked = RawProfile(Values(Bit), version: 2, origin: 2); var good = RawProfile(Values(), version: 2);
        Check("ORIGIN B0 the setting is off by default, and then the old profiles are cleaned", new OIDDANetworkSync().UnverifiedProfiles == OIDDAUnverifiedProfiles.Clean && start.V0 == 0f && start.Xp == 0f && start.Hard == 0f && start.Origin == OIDDAProfileOrigin.Clean, $"{start}");
        foreach (var (name, profile) in new[] { ("that says what a client reported", marked), ("of before, which does not say it", old) })
        {
            Debug.Lines.Clear(); var c = Load(profile, OIDDAUnverifiedProfiles.Clean);
            Check($"ORIGIN B1 a profile {name}: what the server wrote comes back; the report, what the rule computed and the Director do not", c.Xp == 77f && c.V0 == start.V0 && c.Hard == start.Hard && c.State == start.State && c.Origin == OIDDAProfileOrigin.Cleaned && c.Stats.Cleaned == 1 && c.Stats.Restored == 1, $"{c}");
            Check($"ORIGIN B2 ... the log says it ({name})", Debug.Lines.Count(l => l.StartsWith("W ") && l.Contains("nobody verified")) == 1);
            var again = Load(c.Saved, OIDDAUnverifiedProfiles.Clean); Check($"ORIGIN B3 ... and it is done once: what is saved after it is used whole ({name})", OriginOf(c.Saved) == OIDDAProfileOrigin.Cleaned && again.Xp == 77f && again.Stats.Cleaned == 0 && again.Origin == OIDDAProfileOrigin.Cleaned);
            var o = Load(profile, OIDDAUnverifiedProfiles.StartOver); Check($"ORIGIN B4 start over: nothing of it is used, and the new one takes its place ({name})", o.Xp == start.Xp && o.V0 == start.V0 && o.Hard == start.Hard && o.Origin == OIDDAProfileOrigin.Clean && o.Stats.StartedOver == 1 && o.Stats.Restored == 0 && OriginOf(o.Saved) == OIDDAProfileOrigin.Clean, $"{o}");
            var k = Load(profile, OIDDAUnverifiedProfiles.Keep); Check($"ORIGIN B5 keep: all of it, and it does not become clean ({name})", k.V0 == 900f && k.Xp == 77f && k.Hard == 9f && k.State == DirectorState.Peak && k.Origin == OriginOf(profile) && OriginOf(k.Saved) == OriginOf(profile) && k.Metric == OIDDAMetricOrigin.ClientReported, $"{k}");
            var off = Load(profile, OIDDAUnverifiedProfiles.Clean, only: false); Check($"ORIGIN B6 without only verified metrics nothing changes ({name})", off.V0 == 900f && off.Hard == 9f && off.Stats.Cleaned == 0);
            var none = Load(profile, OIDDAUnverifiedProfiles.Clean, reports: false); Check($"ORIGIN B7 the reports are off now, and were on then: the same ({name})", none.V0 == start.V0 && none.Xp == 77f && none.Hard == start.Hard, $"{none}");
            var hard = Load(profile, OIDDAUnverifiedProfiles.Keep, only: false, competitive: true); Check($"ORIGIN B8 a competitive game never keeps it, whatever the settings say ({name})", hard.V0 == start.V0 && hard.Xp == 77f && hard.Hard == start.Hard && hard.Origin == OIDDAProfileOrigin.Cleaned, $"{hard}");
        }
        foreach (var policy in Enum.GetValues<OIDDAUnverifiedProfiles>()) { var g = Load(good, policy); Check($"ORIGIN B9 a clean profile is always used whole ({policy})", g.V0 == 900f && g.Xp == 77f && g.Hard == 9f && g.State == DirectorState.Peak && g.Origin == OIDDAProfileOrigin.Clean && g.Stats.Cleaned + g.Stats.StartedOver == 0, $"{g}"); }

        // ---- From the report to the next server.
        {
            byte[] Play(IOIDDAMetricValidator validator)
            {
                OIDDAClientMetrics.Validator = validator; using var s = new Server(true); s.Sync.OnDisable(); s.Metrics = new() { Allow("v0") }; s.LoadSync(); OIDDAClientMetrics.Validator = validator; var db = new MemoryProfiles(); OIDDAProfileStore.Provider = db; s.Connect(1); s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Sync.HandleReport(1, "v0", 900f);
                s.Connect(); s.Run(0.2f); s.Connect(2); s.Run(0.2f); var back = s.Sync.HandleIdentify(2, Server.Key); var origin = s.Sync.GetProfileOrigin(2); s.Run(2f); Check($"ORIGIN C1 a player that comes back in time keeps its origin too ({(validator == null ? "not verified" : "verified")})", back == IdentifyResult.Resumed && origin == (validator == null ? OIDDAProfileOrigin.Unverified : OIDDAProfileOrigin.Clean), $"{back} {origin}"); return db.Data[Server.Key];
            }
            var said = Play(null); var proved = Play(new FakeValidator { Check = _ => OIDDAMetricCheck.Verified }); var a = Load(said, OIDDAUnverifiedProfiles.Clean); var b = Load(proved, OIDDAUnverifiedProfiles.Clean);
            Check("ORIGIN C2 played before the setting was turned on, then loaded after: the reported value is gone, the verified one is kept", a.V0 == start.V0 && a.Origin == OIDDAProfileOrigin.Cleaned && b.V0 == 900f && b.Origin == OIDDAProfileOrigin.Clean, $"{a.V0} {b.V0}");
        }
        {
            var w = new World(3, 0f, 0f); w.Config.Rules.Clear(); var m = w.Start().Manager; var host = new ManagerPlayerHost(m); var one = new OIDDAServerSession(host, new OIDDAMetricGate(new[] { Allow("v0") }, 1000)); one.Reconcile(new List<uint> { 1 }, true, 0f); one.HandleReport(1, "v0", 5f, 1f);
            var two = new OIDDAServerSession(host, new OIDDAMetricGate(new[] { Allow("v1") }, 1000)); two.Reconcile(new List<uint> { 1 }, true, 0f); Check("ORIGIN C3 a metric taken off the list does not become a proof", two.GetMetricOrigin(1, "v0") == OIDDAMetricOrigin.ClientReported && !two.TryGetTrustedMetric(1, "v0", out _) && two.GetMetricOrigin(1, "s") == OIDDAMetricOrigin.ServerAuthoritative);
            host.ResetPlayer(1); Check("ORIGIN C4 a player that starts again is clean", host.GetProfileOrigin(1) == OIDDAProfileOrigin.Clean && !host.IsUnverified(1, "v0") && two.GetProfileOrigin(9) == OIDDAProfileOrigin.Unknown);
        }
        {
            // A host of the game, written before all this.
            var se = new OIDDAServerSession(new MarkedHost(), null, saveProfiles: true) { UnverifiedProfiles = OIDDAUnverifiedProfiles.Clean }; var db = new MemoryProfiles(); OIDDAProfileStore.Provider = db; db.Data[Server.Key] = old; se.Reconcile(new List<uint> { 1 }, true, 0f); se.HandleIdentify(1, Server.Key, 0f); se.FlushProfiles(); OIDDAProfileStore.ResetForTests();
            Check("ORIGIN C5 a host that cannot clean a profile does not use it, and it is not lost", se.Stats.Restored == 0 && ReferenceEquals(db.Data[Server.Key], old));
        }
    }
}
#endif
