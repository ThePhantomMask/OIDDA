#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// Who decides the value of a variable: the server, or a client that only says it.
static partial class PemTests
{
    static void TrustTests()
    {
        static AllowedClientMetric Allow(string name, bool verify = false, float perSecond = 1000f) => new() { Name = name, Min = 0f, Max = 100f, MaxPerSecond = perSecond, RequireVerification = verify };
        // The rules of this world change v0 and v1.
        static (World, OIDDAManager, OIDDAServerSession) Session(IOIDDAMetricValidator validator, params AllowedClientMetric[] allowed)
        {
            var w = new World(3, 0f, 0f); var m = w.Start(60f, x => { x.MaxPlayers = 8; x.GroupConfig = new JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { JoinWarmupSeconds = 0f, GroupRules = new() { new Rule { RuleName = "g", Values = new() { new RuleValue { TargetGlobal = "boss" } } } } } }; }).Manager;
            Debug.Lines.Clear(); var se = new OIDDAServerSession(new ManagerPlayerHost(m), new OIDDAMetricGate(allowed, 1000), maxMetricViolations: 3) { MetricValidator = validator }; se.Reconcile(new List<uint> { 1, 2 }, true, 0f); return (w, m, se);
        }
        static object Value(OIDDAManager m, uint id, string name) => m.GetContext(id)?.Store.Values.TryGetValue(name, out var v) == true ? v : null;

        // ---- What the server decides is not for clients, whatever the list says.
        {
            var seen = new FakeValidator { Check = _ => OIDDAMetricCheck.Verified }; var (w, m, se) = Session(seen, Allow("v0"), Allow("boss"), Allow("Group.Score"), Allow("bonus"), Allow("ok"));
            w.Config.Rules[0].RuleExceptions = new() { null, new RuleException { RuleExceptionName = "e", Values = new() { null, new RuleValue { TargetGlobal = "bonus" } } } }; var before = Value(m, 1, "v0");
            foreach (var (what, name) in new[] { ("a rule changes", "v0"), ("an exception of a rule changes", "bonus"), ("a rule of the group changes", "boss"), ("the group publishes", "Group.Score") })
            {
                bool any = false; var origin = OIDDAMetricOrigin.Verified; for (int i = 0; i < 20; i++) any |= se.HandleReport(1, name, 50f, 1f, out origin);
                Check($"TRUST A1 a variable that {what}: no client can write it", !any && origin == OIDDAMetricOrigin.Untrusted && !50f.Equals(Value(m, 1, name)) && se.GetMetricOrigin(1, name) == OIDDAMetricOrigin.ServerAuthoritative && Debug.Lines.Count(l => l.StartsWith("E ") && l.Contains($"'{name}'")) == 1, $"{any} {origin} {Value(m, 1, name)}");
            }
            Check("TRUST A2 ... it is the list that is wrong, not the client: counted apart, nobody is removed, the validator is not asked", se.Stats.ReportsServerOwned == 80 && se.Stats.ReportsInvalid == 0 && se.Kicked.Count == 0 && seen.Seen.Count == 0 && Equals(before, Value(m, 1, "v0")));
            Check("TRUST A3 ... and the others work", se.HandleReport(1, "ok", 50f, 1f) && Value(m, 1, "ok").Equals(50f)); w.Config.Rules.Clear(); Check("TRUST A4 a rule taken away while the game runs: the variable can be reported", se.HandleReport(1, "v0", 50f, 1f) && Value(m, 1, "v0").Equals(50f));
        }

        // ---- The four classes.
        {
            var check = OIDDAMetricCheck.Unverified; var (_, m, se) = Session(new FakeValidator { Check = _ => check }, Allow("hits"), Allow("aim", verify: true)); m.GetContext(1).Store.SetValue("gold", 5f);
            Check("TRUST B1 never reported: what clients may not report is the server's, what they may is only reported", se.GetMetricOrigin(1, "gold") == OIDDAMetricOrigin.ServerAuthoritative && se.GetMetricOrigin(1, "hits") == OIDDAMetricOrigin.ClientReported);
            se.HandleReport(1, "hits", 7f, 1f, out var reported); bool no = se.TryGetTrustedMetric(1, "hits", out var none); Check("TRUST B2 a report that nobody checked is used, and is not a proof", reported == OIDDAMetricOrigin.ClientReported && Value(m, 1, "hits").Equals(7f) && !no && none == 0f);
            bool refused = !se.HandleReport(1, "aim", 99f, 1f, out var untrusted); Check("TRUST B3 a metric that must be verified, and was not: not written", refused && untrusted == OIDDAMetricOrigin.Untrusted && Value(m, 1, "aim") == null && se.Stats.ReportsUnverified == 1 && !se.TryGetTrustedMetric(1, "aim", out _));
            check = OIDDAMetricCheck.Verified; se.HandleReport(1, "aim", 60f, 2f, out var verified); bool yes = se.TryGetTrustedMetric(1, "aim", out var aim); Check("TRUST B4 verified: it is a proof", verified == OIDDAMetricOrigin.Verified && yes && aim == 60f);
            m.GetContext(1).Store.SetValue("aim", 61f); Check("TRUST B5 ... until something else writes the variable", !se.TryGetTrustedMetric(1, "aim", out aim) && aim == 0f && se.GetMetricOrigin(1, "aim") == OIDDAMetricOrigin.ClientReported);
            Check("TRUST B6 the server's own is a proof, and one that is not there is not", se.TryGetTrustedMetric(1, "gold", out var gold) && gold == 5f && !se.TryGetTrustedMetric(1, "nothing", out _));
            Check("TRUST B7 a client that is not there, and no name: untrusted", se.GetMetricOrigin(77, "gold") == OIDDAMetricOrigin.Untrusted && se.GetMetricOrigin(1, null) == OIDDAMetricOrigin.Untrusted && se.GetMetricOrigin(1, "") == OIDDAMetricOrigin.Untrusted && !se.TryGetTrustedMetric(77, "gold", out _));
            se.HandleReport(1, "aim", 60f, 3f); se.Reconcile(new List<uint> { 2 }, true, 4f); se.Reconcile(new List<uint> { 1, 2 }, true, 5f); Check("TRUST B8 the next client with the same id does not inherit the check", se.GetMetricOrigin(1, "aim") == OIDDAMetricOrigin.ClientReported);
        }
        {
            var (_, m, se) = Session(new FakeValidator { Check = _ => throw new InvalidOperationException("hunter2") }, Allow("hits")); bool any = se.HandleReport(1, "hits", 7f, 1f, out var origin);
            Check("TRUST B9 a validator that fails lets nothing through, and the log has no text of it", !any && origin == OIDDAMetricOrigin.Untrusted && Value(m, 1, "hits") == null && se.Stats.ReportsUnverified == 1 && Debug.Lines.Count == 1 && !Debug.Lines[0].Contains("hunter2"));
        }

        // ---- The limit does not depend on what the report says, and each refusal is counted for what it is.
        {
            var (_, m, se) = Session(new FakeValidator { Check = r => r.Value > 50f ? OIDDAMetricCheck.Refused : OIDDAMetricCheck.Verified }, Allow("hits", perSecond: 2f)); bool first = se.HandleReport(1, "hits", 90f, 1f), second = se.HandleReport(1, "hits", 10f, 1f), third = se.HandleReport(1, "hits", 10f, 1f), nan = se.HandleReport(1, "hits", float.NaN, 1f);
            Check("TRUST C1 a report refused by the validator counts for the limit like a good one", !first && second && !third && !nan && se.Stats.ReportsInvalid == 2 && se.Stats.ReportsLimited == 1, $"{first} {second} {third} {se.Stats.ReportsInvalid} {se.Stats.ReportsLimited}");
            for (int i = 0; i < 100; i++) se.HandleReport(1, "hits", 10f, 1f); Check("TRUST C2 a client that is only too fast is not removed", se.Kicked.Count == 0 && m.HasPlayer(1) && se.Stats.ReportsLimited == 101);
            for (int i = 0; i < 5; i++) se.HandleReport(1, "hits", float.NaN, 10f + i); Check("TRUST C3 one that goes on sending what is not a number is", se.Kicked.Contains(1u) && !m.HasPlayer(1));
        }

        // ---- The script says it when the skill of a player is in the hands of its client.
        {
            static int Warnings(bool verify, ExperienceDimension dimension)
            {
                using var s = new Server(false, 1); s.Manager.Director.currentConfig.Metrics.Add(new Metrics { MetricName = "aim", Weight = 1, ThresholdMin = 0, ThresholdMax = 1, Dimension = dimension }); s.Sync.OnDisable(); s.Metrics = new() { Allow("aim", verify) }; Debug.Lines.Clear(); s.LoadSync(); s.Run(0.5f);
                return Debug.Lines.Count(l => l.StartsWith("W ") && l.Contains("'aim'"));
            }
            int open = Warnings(false, ExperienceDimension.Performance), verified = Warnings(true, ExperienceDimension.Performance), other = Warnings(false, ExperienceDimension.Frustration); Check("TRUST D1 a metric of performance that clients report without a check: a warning, once", open == 1 && verified == 0 && other == 0, $"{open} {verified} {other}");
            using var s = new Server(false, 1); Check("TRUST D2 the script, before there is a session: nothing is trusted", s.Sync.GetMetricOrigin(1, "v0") == OIDDAMetricOrigin.Untrusted && !s.Sync.TryGetTrustedMetric(1, "v0", out _)); s.Run(0.2f); s.Set(1, 4f); Check("TRUST D3 ... and with one", s.Sync.TryGetTrustedMetric(1, "v0", out var v) && v == 4f);
        }
    }
}
#endif
