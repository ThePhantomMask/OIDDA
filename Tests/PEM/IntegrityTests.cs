#if PEM
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// What a modified client can still do once its reports pass the checks: choose its own difficulty, pass off an old value as a verified one, or start clean by connecting again.
// And what is in the bytes of the others.
static partial class PemTests
{
    /// <summary> Each player and each group has a resource of its own, so its name in a message tells whose state is in it. </summary>
    sealed class MarkedHost : IOIDDAPlayerHost
    {
        public readonly Dictionary<uint, uint> GroupOf = new() { [0] = 0 };
        static OIDDAStateSnapshot With(string name) => new() { State = DirectorState.Peak, Score = 0.5f, PlayerCount = 1, ShortfallRisks = new[] { new ResourceRisk(name, 0.5f) } };
        public static string OfPlayer(uint id) => $"<player {id}>";
        public static string OfGroup(uint id) => $"<group {id}>";
        public bool RegisterPlayer(uint id) { GroupOf.TryAdd(id, 0); return true; }
        public bool UnregisterPlayer(uint id) => GroupOf.Remove(id);
        public object ParkPlayer(uint id) => null;
        public bool ResumePlayer(uint id, object parked) => false;
        public bool TryGetPlayerState(uint id, out OIDDAStateSnapshot s) { s = With(OfPlayer(id)); return GroupOf.ContainsKey(id); }
        public bool TryGetGroupState(out OIDDAStateSnapshot s) { s = With(OfGroup(0)); return true; }
        public void SetDefaultPlayerIsReal(bool value) { }
        public uint GetPlayerGroup(uint id) => GroupOf.GetValueOrDefault(id);
        public void GetGroupStates(List<KeyValuePair<uint, OIDDAStateSnapshot>> into) { foreach (var g in GroupOf.Values.Distinct()) into.Add(new(g, With(OfGroup(g)))); }
        public bool WriteMetric(uint id, string name, float value) => false;
    }

    /// <summary> The real manager, with code of the game that runs while a metric is written. </summary>
    sealed class MeddlingHost : IOIDDAPlayerHost
    {
        readonly ManagerPlayerHost _h; public Action<uint> OnWrite;
        public MeddlingHost(OIDDAManager m) => _h = new ManagerPlayerHost(m);
        public bool RegisterPlayer(uint id) => _h.RegisterPlayer(id);
        public bool UnregisterPlayer(uint id) => _h.UnregisterPlayer(id);
        public object ParkPlayer(uint id) => _h.ParkPlayer(id);
        public bool ResumePlayer(uint id, object parked) => _h.ResumePlayer(id, parked);
        public bool TryGetPlayerState(uint id, out OIDDAStateSnapshot s) => _h.TryGetPlayerState(id, out s);
        public bool TryGetGroupState(out OIDDAStateSnapshot s) => _h.TryGetGroupState(out s);
        public void SetDefaultPlayerIsReal(bool value) => _h.SetDefaultPlayerIsReal(value);
        public bool TryReadMetric(uint id, string name, out float value) => _h.TryReadMetric(id, name, out value);
        public bool ResetPlayer(uint id) => _h.ResetPlayer(id);
        public bool WriteMetric(uint id, string name, float value) { bool ok = _h.WriteMetric(id, name, value); OnWrite?.Invoke(id); return ok; }
    }

    static void IntegrityTests()
    {
        static AllowedClientMetric Allow(string name, float max = 100f, bool verify = false) => new() { Name = name, Min = 0f, Max = max, MaxPerSecond = 1000f, RequireVerification = verify };
        static FakeValidator Says(OIDDAMetricCheck check) => new() { Check = _ => check };
        const string Ann = "player-key-0001", Bob = "player-key-0002";

        // ---- The risk of a forecast is written by OIDDA, and only when it changes: a value of a client would stay in its place, and the rules would read it.
        {
            var w = new World(3, 0f, 0f); w.Globals.Values["health"] = 50f; w.Globals.Values["risk"] = 0f; w.Config.UseForecast = true; w.Config.Forecasts.Add(new ResourceForecast { VariableName = "health", OutputVariable = "risk" }); var m = w.Start().Manager;
            var se = new OIDDAServerSession(new ManagerPlayerHost(m), new OIDDAMetricGate(new[] { Allow("risk", 1f), Allow("health") }, 1000)) { MetricValidator = Says(OIDDAMetricCheck.Verified) }; se.Reconcile(new List<uint> { 1 }, true, 0f); w.Run(2f); bool taken = se.HandleReport(1, "risk", 1f, 1f, out var origin); w.Run(2f);
            float risk = m.GetContext(1).Store.GetValue<float>("risk"); Check("INTEGRITY A1 a client cannot write the risk that a forecast computes", !taken && origin == OIDDAMetricOrigin.Untrusted && risk == 0f && se.GetMetricOrigin(1, "risk") == OIDDAMetricOrigin.ServerAuthoritative && se.Stats.ReportsServerOwned == 1, $"{taken} {risk}");
            Check("INTEGRITY A2 ... the resource itself can be reported", se.HandleReport(1, "health", 40f, 1f)); w.Config.UseForecast = false; Check("INTEGRITY A3 ... and so can that variable while the forecasts are off", se.HandleReport(1, "risk", 1f, 1f));
        }

        // ---- A client that lies inside the range. What the whole game is like after it: the rules, the Director and the experience of its player, and the group.
        {
            static (string Player, string Other, string Group, float Rule, float Score, OIDDASessionStats Stats, string Values, OIDDAProfileOrigin Origin) Game(bool onlyVerified, float? lie, IOIDDAMetricValidator validator = null)
            {
                var w = new World(3, 0f, 0f, 0f); w.Config.UseDirector = true; w.Config.Metrics.Add(new Metrics { MetricName = "f", Weight = 1, ThresholdMin = 0, ThresholdMax = 100, Dimension = ExperienceDimension.Frustration }); w.Globals.Values["f"] = 0f;
                w.Config.UseForecast = true; w.Globals.Values["health"] = 100f; w.Config.Forecasts.Add(new ResourceForecast { VariableName = "health" }); w.Config.Rules[0].Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = "f", Operator = ComparisonOperator.Greater, CompareValue = new GameplayValue(50f) } } };
                var m = w.Start(1f, x => { x.MaxPlayers = 8; x.GroupConfig = new JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { JoinWarmupSeconds = 0f, UseGroupFrustration = true } }; }).Manager;
                var se = new OIDDAServerSession(new ManagerPlayerHost(m), new OIDDAMetricGate(new[] { Allow("s", 1f), Allow("f"), Allow("health") }, 1000) { RequireVerification = onlyVerified }) { MetricValidator = validator }; se.Reconcile(new List<uint> { 1, 2 }, true, 0f); float t = 0f;
                w.Run(60f, () => { t += 0.25f; if (lie == null) return; se.HandleReport(1, "s", lie.Value, t); se.HandleReport(1, "f", lie.Value * 100f, t); se.HandleReport(1, "health", 100f - lie.Value * (t % 50f), t); });
                // Without where the values come from.
                static string Values(OIDDAContext c) => string.Join(" ", c.Store.Values.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value:R}")) + FormattableString.Invariant($" {c.Director.CurrentState} {c.Director.CurrentIntensity:R} {c.Director.StressLevel:R} {c.Director.FatigueLevel:R} {c.Director.EngagementLevel:R} {c.Director.StateTimer:R} {c.Age:R}");
                // The first bytes of a profile are the version and the date.
                string Of(uint id) => Convert.ToHexString(OIDDAProfile.Capture(m.GetContext(id)).AsSpan(9)); m.TryGetGroupState(out var g);
                return (Of(1), Of(2), $"{g.State} {g.Score} {g.Intensity} {g.Stress} {g.Fatigue} {g.Frustration}", m.GetContext(1).Store.GetValue<float>("v0"), g.Score, se.Stats, Values(m.GetContext(1)), se.GetProfileOrigin(1));
            }
            var honest = Game(false, null); var lied = Game(false, 1f); var closed = Game(true, 1f); var unverified = Game(true, 1f, Says(OIDDAMetricCheck.Unverified)); var verified = Game(true, 1f, Says(OIDDAMetricCheck.Verified));
            Check("INTEGRITY B1 (by default a client that lies moves its own rules and the difficulty of its whole group)", lied.Player != honest.Player && lied.Group != honest.Group && lied.Rule != honest.Rule && lied.Score > honest.Score && lied.Other == honest.Other, $"{honest.Group} | {lied.Group} | {honest.Rule} {lied.Rule}");
            Check("INTEGRITY B2 only verified metrics: after a minute of lies the game is the one of a client that never reported, to the last bit", closed.Player == honest.Player && closed.Other == honest.Other && closed.Group == honest.Group && closed.Stats.ReportsUnverified == 720, $"{honest.Group} | {closed.Group} {closed.Stats.ReportsUnverified}");
            Check("INTEGRITY B3 ... also when the validator cannot tell", unverified.Player == honest.Player && unverified.Group == honest.Group); Check("INTEGRITY B4 ... and what it verified is used like before", verified.Values == lied.Values && verified.Group == lied.Group && verified.Values != honest.Values); Check("INTEGRITY B7 ... and the profile tells the two apart", verified.Origin == OIDDAProfileOrigin.Clean && closed.Origin == OIDDAProfileOrigin.Clean && lied.Origin == OIDDAProfileOrigin.Unverified && verified.Player != lied.Player, $"{verified.Origin} {lied.Origin}");
            bool threw = Game(true, 1f, new FakeValidator { Check = _ => throw new InvalidOperationException() }).Player == honest.Player; Check("INTEGRITY B5 ... a validator that fails opens nothing", threw);
        }
        {
            using var s = new Server(false, 1); Check("INTEGRITY B6 off by default", !new OIDDANetworkSync().OnlyVerifiedMetrics && !new OIDDAMetricGate(null, 1).RequireVerification);
            (bool Taken, int Errors, int Rules, float Value) Script(bool only, IOIDDAMetricValidator validator, bool verify = false)
            {
                OIDDAClientMetrics.Validator = validator; s.EndLevel(true); s.LoadManager(); var config = s.Manager.Director.currentConfig; var reads = new RuleCondition { Clauses = new() { null, new ConditionClause { MetricName = "v0" }, new ConditionClause { MetricName = "other" } } };
                config.Rules.Add(null); config.Rules.Add(new Rule { RuleName = "plain", Condition = reads }); config.Rules.Add(new Rule { RuleName = "except", RuleExceptions = new() { null, new RuleException { Condition = reads } } });
                s.Sync = new OIDDANetworkSync { AllowClientMetrics = true, AllowedClientMetrics = new() { Allow("v0", verify: verify) }, OnlyVerifiedMetrics = only, StateSender = (_, _, _) => { } }; Debug.Lines.Clear(); s.Sync.OnEnable(); s.Run(0.5f); bool taken = s.Sync.HandleReport(1, "v0", 6f);
                return (taken, Debug.Lines.Count(l => l.StartsWith("E ") && l.Contains("'v0'") && l.Contains("Validator")), Debug.Lines.Count(l => l.StartsWith("W ") && l.Contains("'v0'") && (l.Contains("'plain'") || l.Contains("'except'"))), s.Get(1));
            }
            var open = Script(false, null); var closed = Script(true, null); var own = Script(false, null, true); var good = Script(true, Says(OIDDAMetricCheck.Verified));
            Check("INTEGRITY C1 the script: without the setting a report is used, and the log names the rules that depend on it", open == (true, 0, 2, 6f), $"{open}"); Check("INTEGRITY C2 ... with it, and no validator, none is, and that is an error in the log", closed == (false, 1, 0, 0f), $"{closed}");
            Check("INTEGRITY C3 ... like for a single metric that must be verified", own == (false, 1, 0, 0f), $"{own}"); Check("INTEGRITY C4 ... and with a validator all is well", good == (true, 0, 0, 6f), $"{good}");
        }

        foreach (bool last in new[] { false, true })
        {
            var gate = new OIDDAMetricGate(new[] { Allow("aim", verify: !last), Allow("aim", verify: last) }, 10); Check($"INTEGRITY C5 a metric that is twice on the list, once to be verified and once not (last {last}): it must be", gate.RequiresVerification("aim"));
        }

        // ---- "Verified" belongs to the value that was checked, not to the same number in another state.
        {
            var check = OIDDAMetricCheck.Unverified; var m = new World(3, 0f, 0f).Start().Manager; var se = new OIDDAServerSession(new ManagerPlayerHost(m), new OIDDAMetricGate(new[] { Allow("hits") }, 1000), 100f) { MetricValidator = new FakeValidator { Check = _ => check } };
            se.Reconcile(new List<uint> { 1 }, true, 0f); se.HandleIdentify(1, Ann, 0f); se.HandleReport(1, "hits", 7f, 1f); se.Reconcile(new List<uint>(), true, 2f); se.Reconcile(new List<uint> { 2 }, true, 3f); check = OIDDAMetricCheck.Verified; se.HandleReport(2, "hits", 7f, 3f); bool before = se.GetMetricOrigin(2, "hits") == OIDDAMetricOrigin.Verified;
            var result = se.HandleIdentify(2, Ann, 3f); Check("INTEGRITY D1 the state a player comes back to is not verified by a report from before it came back", before && result == IdentifyResult.Resumed && m.GetContext(2).Store.GetValue<float>("hits") == 7f && se.GetMetricOrigin(2, "hits") == OIDDAMetricOrigin.ClientReported && !se.TryGetTrustedMetric(2, "hits", out _), $"{result}");
        }
        {
            using var s = new Server(true); var check = OIDDAMetricCheck.Unverified; var se = new OIDDAServerSession(new ManagerPlayerHost(s.Manager), new OIDDAMetricGate(new[] { Allow("hits") }, 1000), saveProfiles: true) { MetricValidator = new FakeValidator { Check = _ => check } };
            se.Reconcile(new List<uint> { 1 }, true, 0f); se.HandleIdentify(1, Ann, 0f); se.HandleReport(1, "hits", 7f, 1f); se.Reconcile(new List<uint>(), true, 2f); se.Reconcile(new List<uint> { 2 }, true, 3f); check = OIDDAMetricCheck.Verified; se.HandleReport(2, "hits", 7f, 3f); var result = se.HandleIdentify(2, Ann, 3f);
            bool restored = result == IdentifyResult.Restored && s.Manager.GetContext(2).Store.GetValue<float>("hits") == 7f; Check("INTEGRITY D2 ... nor is a saved profile", restored && se.GetMetricOrigin(2, "hits") == OIDDAMetricOrigin.ClientReported, $"{result} {se.GetMetricOrigin(2, "hits")}");
        }
        {
            // The write runs the rules, and the rules code of the game.
            var m = new World(3, 0f, 0f).Start().Manager; m.DefaultContext.Store.SetValue("hits", 0f); var host = new MeddlingHost(m); var se = new OIDDAServerSession(host, new OIDDAMetricGate(new[] { Allow("hits") }, 1000), 100f) { MetricValidator = Says(OIDDAMetricCheck.Verified) };
            se.Reconcile(new List<uint> { 1, 2 }, true, 0f); se.HandleIdentify(1, Ann, 0f); host.OnWrite = _ => se.RevokeProfile(Ann); se.HandleReport(1, "hits", 7f, 1f); host.OnWrite = null; m.GetContext(1).Store.SetValue("hits", 7f);
            Check("INTEGRITY D3 a profile withdrawn while its metric is written: what is there now was never verified", se.GetMetricOrigin(1, "hits") == OIDDAMetricOrigin.ClientReported);
            host.OnWrite = _ => se.Reconcile(new List<uint> { 1 }, true, 2f); bool threw = false; try { se.HandleReport(2, "hits", 7f, 2f); } catch { threw = true; } Check("INTEGRITY D4 ... and a client taken out meanwhile leaves nothing behind", !threw && !m.HasPlayer(2) && Reports(se) == 0, $"{threw} {Reports(se)}");
            static int Reports(OIDDAServerSession se) => ((System.Collections.ICollection)typeof(OIDDAServerSession).GetField("_reports", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(se)).Count;
        }

        // ---- Connecting again is no way to start clean.
        {
            static OIDDAServerSession Session(float grace = 100f) => new(new ManagerPlayerHost(new World(3, 0f, 0f).Start(60f, x => x.MaxPlayers = 8).Manager), new OIDDAMetricGate(new[] { Allow("hits") }, 1000), grace, maxMetricViolations: 3, metricViolationWindowSeconds: 60f);
            static void Bad(OIDDAServerSession se, uint id, int times, float now) { for (int i = 0; i < times; i++) se.HandleReport(id, "no", 1f, now); }
            static void Come(OIDDAServerSession se, uint id, string key, float now) { se.Reconcile(new List<uint>(), true, now); se.Reconcile(new List<uint> { id }, true, now); if (key != null) se.HandleIdentify(id, key, now); }
            var se = Session(); Come(se, 1, Ann, 0f); Bad(se, 1, 3, 1f); Come(se, 2, Ann, 2f); bool still = !se.Kicked.Contains(2u); Bad(se, 2, 1, 3f); Check("INTEGRITY E1 the invalid reports of a player that connects again go on from where they were", still && se.Kicked.Contains(2u));
            Come(se, 3, Ann, 4f); bool back = se.Players.Contains(3u) && !se.Kicked.Contains(3u); Bad(se, 3, 1, 5f); Check("INTEGRITY E2 one that was removed and comes back plays, and the next invalid report is enough", back && se.Kicked.Contains(3u));
            Come(se, 4, Bob, 6f); Bad(se, 4, 3, 7f); Check("INTEGRITY E3 another player does not pay for it", se.Kicked.Count == 0); Come(se, 5, Ann, 70f); Bad(se, 5, 3, 70f); Check("INTEGRITY E4 after the window it starts clean", se.Kicked.Count == 0 && se.ClientConduct.ByPlayer.Count == 0, $"{se.ClientConduct.ByPlayer.Count}");
            se = Session(); Come(se, 1, Ann, 0f); Bad(se, 1, 2, 1f); Come(se, 2, null, 2f); Bad(se, 2, 2, 3f); se.HandleIdentify(2, Ann, 3f); bool notYet = se.Kicked.Count == 0; Bad(se, 2, 1, 4f); Check("INTEGRITY E5 what a client did before it said who it is counts too", notYet && se.Kicked.Contains(2u));
            se = Session(); for (uint i = 1; i <= 3000; i++) { Come(se, i, $"made-up-key-{i}", 1f + i * 0.001f); Bad(se, i, 1, 1f + i * 0.001f); } Check("INTEGRITY E6 keys that are made up do not fill the memory of the server", se.ClientConduct.ByPlayer.Count is > 0 and <= 1024 && se.ClientConduct.ByClient.Count <= 1, $"{se.ClientConduct.ByPlayer.Count}");
            se = new OIDDAServerSession(new ManagerPlayerHost(new World(3, 0f, 0f).Start().Manager), new OIDDAMetricGate(new[] { Allow("hits") }, 1000), 100f, maxMetricViolations: 0); Come(se, 1, Ann, 0f); Bad(se, 1, 50, 1f); Come(se, 2, Ann, 2f); Bad(se, 2, 50, 3f); Check("INTEGRITY E7 with no limit nobody is removed", se.Kicked.Count == 0);
        }
        {
            using var s = new Server(false, 1, 2) { Metrics = new() { Allow("v0") } }; s.EndLevel(true); s.LoadManager(); s.LoadSync(); s.Run(0.2f); for (int i = 0; i < 4; i++) s.Sync.HandleReport(1, "no", 1f); for (int i = 0; i < 3; i++) s.Sync.HandleReport(2, "no", 1f); bool removed = !s.Manager.HasPlayer(1) && s.Manager.HasPlayer(2);
            s.EndLevel(true); s.LoadManager(); s.LoadSync(); s.Run(0.3f); bool outside = !s.Manager.HasPlayer(1) && !s.Sync.HandleReport(1, "v0", 5f), second = s.Manager.HasPlayer(2); s.Sync.HandleReport(2, "no", 1f); Check("INTEGRITY E8 a client that was removed stays out in the next level", removed && outside, $"{removed} {outside}"); Check("INTEGRITY E9 ... and the count of the others goes on", second && !s.Manager.HasPlayer(2));
            NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Disconnecting); NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Offline); NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Connecting); NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Connected); s.Connect(1); s.Run(0.3f); Check("INTEGRITY E10 the server starts again: the ids belong to others", s.Manager.HasPlayer(1));
        }

        // ---- Whose state is in the bytes: the names too. Random groups, permissions and settings.
        {
            string wrong = ""; int looked = 0; var r = new Random(FuzzSeed); var modes = Enum.GetValues<OIDDAGroupVisibility>();
            for (int n = 0; n < 400 && wrong == ""; n++)
            {
                var host = new MarkedHost(); var se = new OIDDAServerSession(host); uint count = (uint)r.Next(1, 9), groups = (uint)r.Next(1, 5); var ids = Enumerable.Range(1, (int)count).Select(i => (uint)i).ToList(); se.Reconcile(ids, true, n); var allowed = new HashSet<(uint, uint)>();
                for (int step = 0; step < 3 && wrong == ""; step++)
                {
                    foreach (var id in ids.Append(0u)) host.GroupOf[id] = (uint)r.Next((int)groups); allowed.Clear(); for (int i = r.Next(12); i > 0; i--) allowed.Add(((uint)r.Next(1, 9), (uint)r.Next(5)));
                    OIDDAGroupAccess.Authorizer = (c, g) => allowed.Contains((c, g)); se.GroupVisibility = modes[r.Next(modes.Length)]; bool toAll = r.Next(2) == 0, own = r.Next(2) == 0, hostToo = r.Next(2) == 0; var served = new HashSet<uint>();
                    bool May(uint c, uint g) => se.GroupVisibility switch { OIDDAGroupVisibility.AllGroups => true, OIDDAGroupVisibility.OwnGroup => g == host.GroupOf[c], _ => allowed.Contains((c, g)) };
                    foreach (var message in se.BuildMessages(toAll, hostToo, r.Next(2) == 0, own))
                        foreach (var c in message.Targets)
                        {
                            var text = Encoding.Latin1.GetString(message.Payload); looked++; if (!served.Add(c)) wrong += $"[{c} twice]";
                            foreach (var p in ids.Append(0u)) { bool expected = p == c || (toAll && (p != 0 || hostToo) && (!own || host.GroupOf[p] == host.GroupOf[c]) && May(c, host.GroupOf[p])); if (text.Contains(MarkedHost.OfPlayer(p)) != expected) wrong += $"[{n} {se.GroupVisibility} {toAll} {own}: {c} player {p} {!expected}]"; }
                            foreach (var g in Enumerable.Range(0, 5).Select(i => (uint)i)) { bool expected = host.GroupOf.ContainsValue(g) && May(c, g); if (text.Contains(MarkedHost.OfGroup(g)) != expected) wrong += $"[{n} {se.GroupVisibility} {toAll} {own}: {c} group {g} {!expected}]"; }
                        }
                    if (!served.SetEquals(ids)) wrong += "[not everybody]";
                }
            }
            OIDDAGroupAccess.Authorizer = null; Check($"INTEGRITY F1 no message has the name of a resource of a player or a group its client may not see (seed {FuzzSeed})", wrong == "" && looked > 2000, $"{looked} {wrong}");
        }
        {
            // A client that is no longer a player, and one that never was.
            var host = new MarkedHost(); var se = new OIDDAServerSession(host, new OIDDAMetricGate(new[] { Allow("x") }, 1000), maxMetricViolations: 1); se.Reconcile(new List<uint> { 1, 2, 3 }, true, 0f); se.HandleReport(2, "no", 1f, 1f); se.HandleReport(2, "no", 1f, 1f); bool clean = true;
            foreach (var mode in Enum.GetValues<OIDDAGroupVisibility>()) foreach (bool toAll in new[] { false, true }) { se.GroupVisibility = mode; foreach (var message in se.BuildMessages(toAll, true)) clean &= !message.Targets.Contains(2u) && !Encoding.Latin1.GetString(message.Payload).Contains(MarkedHost.OfPlayer(2)); }
            OIDDAGroupAccess.Authorizer = null; Check("INTEGRITY F2 a client that was removed is sent nothing, and nobody is sent its state", se.Kicked.Contains(2u) && clean);
        }

        // ---- What a client sends costs the server nothing that grows with it.
        {
            using var s = new Server(false, 1) { Metrics = new() { Allow("v0") } }; s.EndLevel(true); s.LoadManager(); s.LoadSync(); s.Sync.MaxMetricViolations = 0; s.Run(0.2f); var huge = new string('k', 10_000_000); s.Sync.TakeReport(1, huge, 1f); s.Sync.TakeIdentify(1, huge); long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++) { s.Sync.TakeReport(1, huge, 1f); s.Sync.TakeIdentify(1, huge); } long used = GC.GetAllocatedBytesForCurrentThread() - before; Check("INTEGRITY G1 names and keys of 10 MB, a hundred times: refused before anything is made of them", used < 100_000 && Debug.Lines.All(l => l.Length < 500), $"{used} B");
        }
    }
}
#endif
