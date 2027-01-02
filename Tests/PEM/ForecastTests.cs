#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// The intensity held during a fight (DDEE.CombatHoldSeconds) and the forecast of a shortfall (OIDDAConfig.Forecasts).
static partial class PemTests
{
    static void ForecastTests()
    {
        // ---- Combat hold.
        {
            Rig Fight(float hold, float interval = 0f) { var r = new Rig(new DirectorManager { CombatHoldSeconds = hold, IntensityDecayRate = 2f }, false); r.C.DirectorUpdateInterval = interval; r.D.AddIntensity(50f); return r; }

            var off = Fight(0f); var plain = Fight(0f);
            for (int i = 0; i < 10; i++) { off.D.ReportCombat(); off.Run(1f); plain.Run(1f); }
            Check("COMBAT A1 off by default: the reports change nothing", new DirectorManager().CombatHoldSeconds == 0f && !off.D.InCombat && off.D.CurrentIntensity == plain.D.CurrentIntensity && Near(off.D.CurrentIntensity, 30f, 0.05f), $"{off.D.CurrentIntensity} {plain.D.CurrentIntensity}");

            foreach (var interval in new[] { 0f, 0.5f, 2f })
            {
                var r = Fight(3f, interval);
                for (int i = 0; i < 20; i++) { r.D.ReportCombat(); r.Run(1f); }
                bool held = r.D.InCombat && r.D.CurrentIntensity == 50f;
                r.Run(12.4f); // about 2 s are left of the hold, then 10 s of decay; the last evaluation can come up to one interval before the end
                Check($"COMBAT A2 held during the fight, then it decays after the hold (interval {interval})", held && !r.D.InCombat && Near(r.D.CurrentIntensity, 29.7f, 0.65f), $"{held} {r.D.CurrentIntensity}");
            }

            var odd = Fight(0.75f, 2f); odd.D.ReportCombat(); odd.Run(2.1f);
            Check("COMBAT A3 only the time in combat is taken off a long evaluation", Near(odd.D.CurrentIntensity, 50f - 2f * 1.25f, 0.1f), $"{odd.D.CurrentIntensity}");

            var fade = new Rig(new DirectorManager { CombatHoldSeconds = 2f, IntensityDecayRate = 10f, MaxPeakDuration = 3f }, false); fade.D.AddIntensity(95f);
            for (int i = 0; i < 60; i++) { fade.D.ReportCombat(); fade.Run(1f); }
            bool waits = fade.D.CurrentState == DirectorState.Fade; fade.Run(10f);
            Check("COMBAT A4 the Peak still ends by its time, and the rest waits for the end of the fight", waits && fade.D.CurrentState == DirectorState.Relax, $"{waits} {fade.D.CurrentState}");

            var (x, _, c) = Game(100f, 5f); c.UseDirector = true; var m = x.Of(x.Load(null)); m.Director.CombatHoldSeconds = 3f; m.Director.IntensityDecayRate = 2f; ORS.Instance.AddDirectorIntensity(50f);
            for (int i = 0; i < 5; i++) { ORS.Instance.ReportCombat(); x.Run(1f); }
            Check("COMBAT A5 from the ORS", m.Director.InCombat && m.Intensity == 50f, $"{m.Intensity}");
        }

        // ---- The estimator.
        {
            Check("FORECAST A1 normal distribution", Math.Abs(ShortfallEstimator.NormalCdf(0) - 0.5) < 1e-6 && Math.Abs(ShortfallEstimator.NormalCdf(1) - 0.8413447) < 1e-6 &&
                Math.Abs(ShortfallEstimator.NormalCdf(1.959964) - 0.975) < 1e-6 && Math.Abs(ShortfallEstimator.NormalCdf(-1.959964) - 0.025) < 1e-6);

            // A player with "level" left who loses "loss" per second, for "seconds"; kept at the same level by what is found.
            ShortfallEstimator Losing(float level, float loss, int seconds, float horizon = 10f, int fps = 10)
            {
                var e = new ShortfallEstimator(0f, horizon, 20f, 10f);
                for (int i = 0; i < seconds * fps; i++) { e.Update(level + loss / fps, 0.5f / fps); e.Update(level, 0.5f / fps); }
                return e;
            }
            var early = Losing(5f, 5f, 8); var later = Losing(5f, 5f, 12);
            Check("FORECAST A2 not known until it has watched long enough", !early.IsKnown && early.Risk == 0f && later.IsKnown && later.Risk > 0.99f, $"{early.Risk} {later.Risk}");
            Check("FORECAST A3 steady losses: certain when they reach the level in time, none when they do not", Losing(40f, 5f, 60).Risk > 0.99f && Losing(70f, 5f, 60).Risk < 0.01f, $"{Losing(40f, 5f, 60).Risk} {Losing(70f, 5f, 60).Risk}");
            Check("FORECAST A4 a longer horizon, more risk", Losing(70f, 5f, 60, 20f).Risk > 0.99f);
            Check("FORECAST A5 what is found is not a loss, and nothing lost is no risk, also when empty", Losing(1f, 0f, 60).Risk == 0f && Losing(0f, 0f, 60).Risk == 0f);

            var calm = Losing(40f, 5f, 60); float risky = calm.Risk; for (int i = 0; i < 1200; i++) calm.Update(40f, 0.1f);
            Check("FORECAST A6 after the fight the risk goes away", risky > 0.99f && calm.Risk < 0.01f, $"{risky} {calm.Risk}");
            calm.Update(0f, 0.1f);
            Check("FORECAST A7 run out: 1", calm.Risk == 1f);

            var gap = Losing(100f, 0f, 20); gap.Update(float.NaN, 0.1f); bool unknown = !gap.IsKnown; for (int i = 0; i < 20; i++) gap.Update(1f, 0.1f);
            Check("FORECAST A8 a gap in the values is not a loss", unknown && gap.IsKnown && gap.Risk == 0f, $"{gap.Risk}");
            var strange = new ShortfallEstimator(0f, float.NaN, -5f, float.NaN); for (int i = 0; i < 300; i++) strange.Update(50f - i * 0.1f, 0.1f);
            Check("FORECAST A9 settings out of range never give a number out of 0-1", strange.Risk is >= 0f and <= 1f, $"{strange.Risk}");

            // Losses at random (a hit of 10 one second out of four): the forecast against what then happens, for several levels.
            var random = new Random(11); var worst = 0.0; var text = "";
            foreach (var level in new[] { 15f, 25f, 35f, 45f })
            {
                double forecast = 0; int ranOut = 0; const int games = 4000;
                for (int g = 0; g < games; g++)
                {
                    var e = new ShortfallEstimator(0f, 10f, 60f, 10f);
                    for (int s = 0; s < 120; s++) { bool hit = random.NextDouble() < 0.25; e.Update(hit ? level + 10f : level, 0.5f); e.Update(level, 0.5f); }
                    forecast += e.Risk;
                    float left = level; for (int s = 0; s < 10; s++) if (random.NextDouble() < 0.25) left -= 10f;
                    if (left <= 0f) ranOut++;
                }
                double f = forecast / games, o = ranOut / (double)games; worst = Math.Max(worst, Math.Abs(f - o)); text += $"level {level}: forecast {f:F3}, happened {o:F3}; ";
            }
            Check("FORECAST A10 on random hits the forecast is close to what happens", worst < 0.08, text);
        }

        // ---- In the game: health goes down by 4 a second from 100, and is found again at 60.
        {
            (Levels x, GameplayGlobals g, OIDDAConfig c) Play(bool on, string output = "risk", object start = null)
            {
                // The score stays in the band, so only the condition on the risk can make the rule act.
                var rule = RuleOn("v", new GameplayValue(1f)); rule.IgnoreScoreFilter = true;
                rule.Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = "risk", Operator = ComparisonOperator.Greater, CompareValue = new GameplayValue(0.6f) } } };
                var (x, g, c) = Game(100f, 2f, rule); g.Values["s"] = 0.5f; g.Values["health"] = 100f; g.Values["risk"] = start ?? 0f;
                c.UseForecast = on; c.Forecasts.Add(new ResourceForecast { VariableName = "health", OutputVariable = output });
                return (x, g, c);
            }
            void Hurt(Levels x, GameplayGlobals g, float seconds) { for (float t = 0f; t < seconds; t += 0.1f) { g.Values["health"] = Math.Max(0f, (float)g.Values["health"] - 0.4f); x.Run(0.05f); } }

            var (x, g, _) = Play(true); var m = x.Of(x.Load(null)); Hurt(x, g, 12f);
            bool known = ORS.Instance.TryGetShortfallRisk("health", out var safe); float untouched = (float)g.Values["v"]; Hurt(x, g, 6f);
            ORS.Instance.TryGetShortfallRisk("health", out var risk);
            Check("FORECAST B1 a rule acts on the risk before the health is over", known && safe < 0.01f && untouched == 100f && risk > 0.6f && (float)g.Values["risk"] == risk && (float)g.Values["v"] < 100f && (float)g.Values["health"] > 20f, $"{safe} {risk} health {g.Values["health"]} v {g.Values["v"]}");
            Check("FORECAST B2 a variable with no forecast is not known", !ORS.Instance.TryGetShortfallRisk("v", out var none) && none == 0f);

            var (y, h, _) = Play(false); y.Load(null); Hurt(y, h, 18f);
            Check("FORECAST B3 off: nothing is known, written or changed", !new OIDDAConfig().UseForecast && !ORS.Instance.TryGetShortfallRisk("health", out _) && (float)h.Values["risk"] == 0f && (float)h.Values["v"] == 100f);

            var (z, i, k) = Play(true, "risk", 3); k.Forecasts.Add(new ResourceForecast { VariableName = "nothing" }); k.Forecasts.Add(null); k.Forecasts.Add(new ResourceForecast());
            z.Load(null); Hurt(z, i, 18f);
            Check("FORECAST B4 an output that is not a Float is left alone, with a warning: the ORS still has the risk", i.Values["risk"] is 3 && Warnings("cannot be written in 'risk'") == 1 && ORS.Instance.TryGetShortfallRisk("health", out var r4) && r4 > 0.6f);
            Check("FORECAST B5 a forecast of a variable that does not exist is left out, with a warning", Warnings("'nothing' does not exist") == 1 && Warnings("'' does not exist") == 1);

            var (w, j, _) = Play(true); var level = w.Load(null); Hurt(w, j, 18f); w.Unload(level); w.Load(null); w.Run(1f);
            Check("FORECAST B6 the next level starts from zero", !ORS.Instance.TryGetShortfallRisk("health", out _));
        }

        // ---- Saved learning.
        {
            string Print(Action<OIDDAConfig> change, bool reads = true, DDEE d = null)
            {
                var rule = new Rule { RuleName = "r", Type = RuleType.All }; if (reads) rule.Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = "risk" } } };
                var c = new OIDDAConfig(); change(c); return ConfigFingerprint.OfRule(rule, c, 0.3f, 0.7f, 30f, 60f, d);
            }
            Action<OIDDAConfig> With(float horizon) => c => { c.UseForecast = true; c.Forecasts.Add(new ResourceForecast { VariableName = "health", OutputVariable = "risk", HorizonSeconds = horizon }); };
            Check("FORECAST C1 the settings of a forecast count for a rule that reads it, and only for it", new[] { Print(_ => { }), Print(With(10f)), Print(With(20f)) }.Distinct().Count() == 3 && Print(_ => { }, false) == Print(With(10f), false));
            Action<OIDDAConfig> Segments(bool on, int size) => c => { With(10f)(c); c.UseSegmentHistory = on; c.SegmentHistorySize = size; };
            Check("SEGMENT D1 the history counts for the saved learning only when it is on", Print(Segments(false, 5)) == Print(With(10f)) && new[] { Print(With(10f)), Print(Segments(true, 5)), Print(Segments(true, 10)) }.Distinct().Count() == 3);
            Check("COMBAT C1 the hold counts when it is on", Print(_ => { }, false, new DirectorManager()) != Print(_ => { }, false, new DirectorManager { CombatHoldSeconds = 3f }));
        }

        SegmentTests();
        SegmentSimulation();
    }

    // The play segments (OIDDAConfig.UseSegmentHistory): each fight starts its forecasts from what was lost in the past ones.
    static void SegmentTests()
    {
        // ---- The history.
        {
            void Add(PlaySegmentHistory h, params double[] losses) { h.Begin(); foreach (var l in losses) { h.Observe(l, 0.5); h.Observe(0, 0.5); } h.End(); }
            double[] Same(double loss, int seconds) => Enumerable.Repeat(loss, seconds).ToArray();
            (double mean, double variance, int seconds) Sum(PlaySegmentHistory h) { h.Summarize(out var m, out var v, out var s); return (m, v, s); }
            bool Is(double a, double b) => Math.Abs(a - b) < 1e-9;

            var one = new PlaySegmentHistory(10, 10f); bool empty = Sum(one) == (0, 0, 0); Add(one, 8, 0, 0, 0, 8, 0, 0, 0, 8, 0, 0, 0);
            var s1 = Sum(one);
            Check("SEGMENT A1 seconds, mean and variance of one segment, with the seconds without losses", empty && s1.seconds == 12 && Is(s1.mean, 2) && Is(s1.variance, 12), $"{s1}");

            var ring = new PlaySegmentHistory(3, 10f); Add(ring, Same(100, 10)); foreach (var l in new[] { 1.0, 2.0, 4.0 }) Add(ring, Same(l, 10));
            double a = Math.Pow(0.5, 2 / 3.0), b = Math.Pow(0.5, 1 / 3.0), w = a + b + 1, mean = (a * 1 + b * 2 + 4) / w, between = (a * Math.Pow(1 - mean, 2) + b * Math.Pow(2 - mean, 2) + Math.Pow(4 - mean, 2)) / w;
            var s3 = Sum(ring);
            Check("SEGMENT A2 only the last N, the recent ones with more weight; the variance has the difference between them", ring.Count == 3 && s3.seconds == 30 && Is(s3.mean, mean) && Is(s3.variance, between) && s3.mean > 7 / 3.0, $"{s3} {mean} {between}");

            var few = new PlaySegmentHistory(10, 10f); Add(few, Same(0, 10)); Add(few, Same(10, 1));
            double quick = 0.1 / (0.1 + b);
            Check("SEGMENT A3 a short segment counts less, but it counts", Is(Sum(few).mean, 10 * quick), $"{Sum(few)}");

            var drop = new PlaySegmentHistory(10, 10f); drop.End(); drop.Begin(); drop.End(); drop.Begin(); drop.Observe(5, 1); drop.Discard(); drop.End(); drop.Begin(); drop.Observe(9, 1); Add(drop, 1, 1);
            Check("SEGMENT A4 nothing watched, dropped and started again are not kept", drop.Count == 1 && Is(Sum(drop).mean, 1), $"{Sum(drop)}");

            var blow = new PlaySegmentHistory(10, 10f); blow.Begin(); blow.Observe(0, 1); blow.Observe(30, 0.1); blow.End(); var quiet = new PlaySegmentHistory(10, 10f); quiet.Begin(); quiet.Observe(0, 1); quiet.Observe(0, 0.1); quiet.End();
            Check("SEGMENT A5 the blow in the last, unfinished second counts", Sum(blow).seconds == 2 && Is(Sum(blow).mean, 15) && Sum(quiet).seconds == 1, $"{Sum(blow)} {Sum(quiet)}");
            Check("SEGMENT A6 a size out of range", new[] { -5, 0, int.MaxValue }.All(n => { var h = new PlaySegmentHistory(n, float.NaN); for (int i = 0; i < 150; i++) Add(h, 1); return h.Count == Math.Clamp(n, 1, 100) && Is(Sum(h).mean, 1); }));
        }

        // ---- The estimator: it loses "loss" per second and is kept at the same level by what is found.
        {
            void Lose(ShortfallEstimator e, float level, float loss, int seconds) { for (int i = 0; i < seconds * 10; i++) { e.Update(level + loss / 10f, 0.05f); e.Update(level, 0.05f); } }
            ShortfallEstimator New(int size = 10, float prior = 10f) => new(0f, 10f, 20f, 10f, new PlaySegmentHistory(size, 10f), prior);
            void Fight(ShortfallEstimator e, float level, float loss, int seconds) { e.BeginSegment(); Lose(e, level, loss, seconds); e.EndSegment(level); }

            var plain = new ShortfallEstimator(0f, 10f, 20f, 10f); var first = New(); bool same = true; var random = new Random(3); float health = 100f;
            first.BeginSegment(); plain.BeginSegment();
            for (int i = 0; i < 3000; i++)
            {
                health = random.NextDouble() < 0.1 ? 100f : health - (float)random.NextDouble(); float dt = (float)random.NextDouble() * 0.2f;
                plain.Update(health, dt); first.Update(health, dt); same &= plain.Risk == first.Risk && plain.IsKnown == first.IsKnown;
            }
            first.EndSegment(health); plain.EndSegment(health); first.Update(health, 0.1f); plain.Update(health, 0.1f);
            Check("SEGMENT B1 the first segment has no history: the same forecast as without, to the last bit", same && plain.Risk == first.Risk);

            // Ten seconds of fight, a long calm, then another fight: 40 left, 5 lost each second.
            var with = New(); var without = new ShortfallEstimator(0f, 10f, 20f, 10f);
            Fight(with, 40f, 5f, 20); Lose(without, 40f, 5f, 20); Lose(with, 40f, 0f, 120); Lose(without, 40f, 0f, 120); float calm = with.Risk; with.BeginSegment();
            Check("SEGMENT B2 a fight starts from what the past ones were like", calm < 0.01f && without.Risk < 0.01f && with.IsKnown && with.Risk > 0.99f, $"{calm} {without.Risk} {with.Risk}");

            var few = New(); Fight(few, 40f, 5f, 4); few.BeginSegment(); bool early = few.IsKnown; Lose(few, 40f, 5f, 4); few.EndSegment(40f); few.BeginSegment(); Lose(few, 40f, 5f, 2); few.EndSegment(40f); few.BeginSegment();
            Check("SEGMENT B3 less history than MinObservedSeconds is not enough", !early && few.IsKnown && few.Risk > 0.99f, $"{early} {few.Risk}");

            // The past fights cost 5 a second, in this one nothing is lost: after 10 s the history, worth 10 s, counts half.
            var change = New(); for (int i = 0; i < 3; i++) Fight(change, 26f, 5f, 20); change.BeginSegment(); Lose(change, 26f, 0f, 1); float start = change.Risk; Lose(change, 26f, 0f, 9); float half = change.Risk; Lose(change, 26f, 0f, 60);
            Check("SEGMENT B4 the player changes: the history loses weight as the new seconds come", start > 0.95f && half is > 0.3f and < 0.6f && change.Risk < 0.05f, $"{start} {half} {change.Risk}");
            change.EndSegment(26f); for (int i = 0; i < 9; i++) Fight(change, 26f, 0f, 30); change.BeginSegment(); float mostly = change.Risk; change.DiscardSegment(); Fight(change, 26f, 0f, 30); change.BeginSegment();
            Check("SEGMENT B5 ... and after N segments the old behaviour is forgotten", mostly < 0.2f && change.Risk == 0f, $"{mostly} {change.Risk}");

            var hole = New(); Fight(hole, 40f, 5f, 20); hole.BeginSegment(); for (int i = 0; i < 100; i++) hole.Update(float.NaN, 0.1f); hole.EndSegment(float.NaN); hole.BeginSegment(); hole.Update(float.NaN, 0.1f);
            bool unknown = !hole.IsKnown && hole.Risk == 0f; hole.Update(40f, 0.1f);
            Check("SEGMENT B6 a resource with no value: not known, and that segment is not kept", unknown && hole.IsKnown && hole.Risk > 0.99f, $"{unknown} {hole.Risk}");

            var odd = New(0, float.NaN); var huge = New(10, float.PositiveInfinity); foreach (var e in new[] { odd, huge }) { Fight(e, 40f, 5f, 20); e.BeginSegment(); Lose(e, 40f, 5f, 2); }
            Check("SEGMENT B7 settings out of range never give a number out of 0-1", odd.Risk is >= 0f and <= 1f && huge.Risk is >= 0f and <= 1f, $"{odd.Risk} {huge.Risk}");

            var memory = New(); Fight(memory, 40f, 5f, 20); float sum = memory.Risk; long before = GC.GetAllocatedBytesForCurrentThread();
            for (int n = 0; n < 20; n++) { memory.BeginSegment(); for (int i = 0; i < 300; i++) { memory.Update(40f + i % 2, 0.05f); sum += memory.Risk; } memory.EndSegment(40f); }
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            Check("SEGMENT B8 no allocations, in a frame or for a segment", used == 0 && sum > 0f, $"{used}");
        }

        // ---- In the game: health is kept at 40, and a fight takes 5 a second. It is found again at each frame.
        {
            (Levels x, GameplayGlobals g, OIDDAConfig c) Play(bool on)
            {
                var (x, g, c) = Game(100f, 2f); g.Values["health"] = 40f; g.Values["risk"] = 0f; g.Values["nothing"] = null; c.UseForecast = true; c.UseSegmentHistory = on;
                c.Forecasts.Add(new ResourceForecast { VariableName = "health", OutputVariable = "risk" }); c.Forecasts.Add(new ResourceForecast { VariableName = "nothing" });
                return (x, g, c);
            }
            // The values of the risk, one for each two frames of 0.1 s.
            List<float> Live(Levels x, GameplayGlobals g, float seconds, bool fight)
            {
                var seen = new List<float>();
                for (float t = 0f; t < seconds; t += 0.2f) { g.Values["health"] = fight ? 41f : 40f; x.Run(0.1f); g.Values["health"] = 40f; x.Run(0.1f); ORS.Instance.TryGetShortfallRisk("health", out var r); seen.Add(r); }
                return seen;
            }
            float Risk() => ORS.Instance.TryGetShortfallRisk("health", out var r) ? r : -1f;
            void Fight(Levels x, GameplayGlobals g, string id = "a", float seconds = 15f) { ORS.Instance.BeginAttempt(id); Live(x, g, seconds, true); ORS.Instance.EndAttempt(id, true); Live(x, g, 100f, false); }

            List<float> Trace(bool attempts)
            {
                var (x, g, _) = Play(false); x.Load(null); var all = new List<float>();
                for (int i = 0; i < 3; i++) { if (attempts) ORS.Instance.BeginAttempt("a"); all.AddRange(Live(x, g, 15f, true)); if (attempts) ORS.Instance.EndAttempt("a", i == 1); all.AddRange(Live(x, g, 40f, false)); if (attempts) ORS.Instance.CancelAttempt("a"); }
                return all;
            }
            var quiet = Trace(false);
            Check("SEGMENT C1 off by default: the attempts change nothing in the forecast", !new OIDDAConfig().UseSegmentHistory && quiet.Any(r => r > 0.9f) && quiet.SequenceEqual(Trace(true)));

            var (x, g, _) = Play(true); var level = x.Load(null); Fight(x, g); float calm = Risk(); ORS.Instance.BeginAttempt("b"); float start = Risk(); x.Run(0.05f);
            Check("SEGMENT C2 on: the next fight starts from the past one, with the skill estimate off, and the rules can read it", calm is >= 0f and < 0.05f && start > 0.99f && (float)g.Values["risk"] > 0.9f, $"{calm} {start} {g.Values["risk"]}");
            Check("SEGMENT C3 a resource with no value is not known", !ORS.Instance.TryGetShortfallRisk("nothing", out var none) && none == 0f);
            x.Unload(level); g.Values["health"] = 40f; x.Load(null); Live(x, g, 12f, false); ORS.Instance.BeginAttempt("b");
            Check("SEGMENT C4 the next level has no history", Risk() == 0f, $"{Risk()}");

            var (y, h, _) = Play(true); var m = y.Of(y.Load(null)); Live(y, h, 12f, false);
            ORS.Instance.BeginAttempt("a"); Live(y, h, 15f, true); ORS.Instance.CancelAttempt("a"); Live(y, h, 100f, false); ORS.Instance.EndAttempt("a", true); ORS.Instance.EndAttempt("never", true); ORS.Instance.BeginAttempt("a");
            bool cancelled = Risk() < 0.05f;
            // Still open: started again, the seconds before are dropped.
            Live(y, h, 15f, true); ORS.Instance.BeginAttempt("a"); Live(y, h, 100f, false); ORS.Instance.EndAttempt("a", true); ORS.Instance.BeginAttempt(null);
            Check("SEGMENT C5 cancelled, never opened or started again: what was lost there is not kept", cancelled && Risk() == 0f, $"{cancelled} {Risk()}");

            ORS.Instance.EndAttempt(null, true); m.ClearLearningState(); ORS.Instance.BeginAttempt("outer"); Live(y, h, 5f, true); ORS.Instance.BeginAttempt("inner"); Live(y, h, 15f, true); ORS.Instance.EndAttempt("inner", true);
            // 20 s of losses and 10 without: a segment with the inner attempt alone would give a risk of 1.
            Live(y, h, 10f, false); ORS.Instance.BeginAttempt("inner"); float still = Risk(); ORS.Instance.EndAttempt("inner", true); ORS.Instance.EndAttempt("outer", true); ORS.Instance.BeginAttempt("a"); float mean = Risk();
            Check("SEGMENT C6 attempts inside another are one segment, which ends with the last", still < 0.9f && mean is > 0.05f and < 0.5f, $"{still} {mean}");
            ORS.Instance.EndAttempt("a", true); m.ClearLearningState(); Live(y, h, 200f, false); ORS.Instance.BeginAttempt("a");
            Check("SEGMENT C7 another player: the history is forgotten", Risk() < 0.001f, $"{Risk()}");

            // The blow that ends the fight comes in the same frame as EndAttempt: no update of the manager sees it before.
            var (z, i, _) = Play(true); z.Load(null); ORS.Instance.BeginAttempt("a"); Live(z, i, 10f, false); i.Values["health"] = 0f; ORS.Instance.EndAttempt("a", false); i.Values["health"] = 1f; z.Run(0.05f); ORS.Instance.BeginAttempt("a");
            Check("SEGMENT C8 the last blow counts", Risk() > 0.5f, $"{Risk()}");

            // One fight, then "forgotten" is left open. The risk at the start of a fight after 9 and after 11 minutes, and the warnings.
            (float before, float after, int warnings) Forgotten(float max, bool debug = true)
            {
                var (w, v, c) = Play(true); c.SegmentMaxSeconds = max; c.UseExperienceModel = c.ExperienceSettings.UseSkillEstimate = true; w.Of(w.Load(null)).DebugMode = debug;
                Fight(w, v); ORS.Instance.BeginAttempt("forgotten"); Live(w, v, 540f, false);
                ORS.Instance.BeginAttempt("b"); float before = Risk(); ORS.Instance.EndAttempt("b", true); Live(w, v, 120f, false);
                ORS.Instance.BeginAttempt("b"); return (before, Risk(), Warnings("a play segment was still open after"));
            }
            var closed = Forgotten(600f); bool named = Warnings("'forgotten'") == 1; ORS.Instance.EndAttempt("forgotten", true); bool skill = Warnings("no such attempt is open") == 0;
            Check("SEGMENT C9 an attempt left open is closed after SegmentMaxSeconds: the next fight starts from the history, and a warning names it", new OIDDAConfig().SegmentMaxSeconds == 600f && closed.before < 0.05f && closed.after > 0.99f && closed.warnings == 1 && named, $"{closed} {named}");
            Check("SEGMENT C10 ... the skill estimate still waits for its end", skill);
            var never = Forgotten(0f); var silent = Forgotten(600f, false); var wrong = Forgotten(float.NaN);
            Check("SEGMENT C11 0 (or not a number): never closed; the warning is only for DebugMode", never.after < 0.05f && never.warnings == 0 && wrong.after < 0.05f && silent.after > 0.99f && silent.warnings == 0, $"{never} {wrong} {silent}");
        }
    }

    // Hits at random: in each second of a fight, with probability "chance", the player loses "hit". The real risk is then known exactly (binomial distribution),
    // and the forecasts with and without the history are compared with it. The table is in Docs/Forecast.md.
    static void SegmentSimulation()
    {
        const int games = 1500, fights = 12, length = 30;
        int[] at = { 0, 1, 3, 5, 10, 20 };

        double Real(float left, double chance, float hit)
        {
            int needed = (int)Math.Ceiling(left / hit); double none = 0, p = Math.Pow(1 - chance, 10);
            for (int k = 0; k < needed && k <= 10; k++) { none += p; p *= (10 - k) / (k + 1.0) * chance / (1 - chance); }
            return Math.Clamp(1 - none, 0, 1);
        }

        // Mean distance from the real risk, and Brier score against what then happened, without [0] and with [1] the history, in the fights from "from" to "to" (the first is 0).
        (double[,] error, double[,] brier) Compare(Func<int, double> chance, float hit, int calm, int from, int to, int seed = 5, float prior = 10f)
        {
            var error = new double[2, at.Length]; var brier = new double[2, at.Length]; var random = new Random(seed); int n = 0; var hits = new bool[length];
            for (int g = 0; g < games; g++)
            {
                var e = new[] { new ShortfallEstimator(0f, 10f, 20f, 10f), new ShortfallEstimator(0f, 10f, 20f, 10f, new PlaySegmentHistory(10, 10f), prior) };
                for (int f = 0; f <= to; f++)
                {
                    float left = 5f + 85f * (float)random.NextDouble(); double p = chance(f);
                    foreach (var x in e) for (int s = 0; s < calm + (f == 0 ? 10 : 0); s++) { x.Update(left, 0.5f); x.Update(left, 0.5f); }
                    for (int s = 0; s < length; s++) hits[s] = random.NextDouble() < p;
                    for (int k = 0; k < 2; k++)
                    {
                        // What is found keeps the level where it is.
                        e[k].Update(left, 0f); e[k].BeginSegment();
                        for (int s = 0, next = 0; s < length; s++)
                        {
                            if (f >= from && next < at.Length && s == at[next])
                            {
                                float lost = 0f; for (int j = s; j < s + 10; j++) if (hits[j]) lost += hit;
                                double risk = e[k].Risk; error[k, next] += Math.Abs(risk - Real(left, p, hit)); brier[k, next] += Math.Pow(risk - (lost >= left ? 1 : 0), 2); next++;
                            }
                            if (hits[s]) e[k].Update(left + hit, 0f);
                            e[k].Update(left, 1f);
                        }
                        e[k].EndSegment(left);
                    }
                    if (f >= from) n++;
                }
            }
            for (int k = 0; k < 2; k++) for (int j = 0; j < at.Length; j++) { error[k, j] /= n; brier[k, j] /= n; }
            return (error, brier);
        }

        double[,] Row(string name, Func<int, double> chance, float hit, int calm = 30, int from = 1, int to = fights - 1)
        {
            var (error, brier) = Compare(chance, hit, calm, from, to);
            string Line(double[,] v) => string.Join(" | ", at.Select((_, j) => FormattableString.Invariant($"{v[0, j]:F3} > {v[1, j]:F3}")));
            Console.WriteLine($"     SIM {name} | error | {Line(error)}"); Console.WriteLine($"     SIM {name} | Brier | {Line(brier)}");
            return error;
        }

        Console.WriteLine($"     SIM without > with the history, at seconds {string.Join(", ", at)} of the fight");
        var steady = Row("the same player", _ => 0.35, 8f);
        var better = Row("gets better slowly", f => 0.5 - 0.3 * f / (fights - 1), 8f);
        var easier = Row("suddenly much better, next 3 fights", f => f < 6 ? 0.5 : 0.1, 8f, 30, 6, 8);
        var harder = Row("suddenly much worse, next 3 fights", f => f < 6 ? 0.1 : 0.5, 8f, 30, 6, 8);
        var mixed = Row("easy and hard in turn", f => f % 2 == 0 ? 0.1 : 0.5, 8f);
        var easy = Row("  only the easy ones", f => f % 2 == 0 ? 0.1 : 0.5, 8f, 30, 10, 10);
        var hard = Row("  only the hard ones", f => f % 2 == 0 ? 0.1 : 0.5, 8f, 30, 11, 11);
        var rare = Row("rare, heavy hits", _ => 0.05, 40f);
        var close = Row("the same player, no rest between fights", _ => 0.35, 8f, 0);

        bool Better(double[,] e, int last) => Enumerable.Range(0, last).All(j => e[1, j] < e[0, j]);
        Check("SEGMENT E1 simulation: with the same player the history lowers the error in the first 10 seconds", Better(steady, 5) && steady[1, 0] < 0.5 * steady[0, 0]);
        // Known, and written in the documentation: this must not be hidden if the method changes.
        Check("SEGMENT E2 simulation: after a sudden improvement the history makes the start of the fight worse", easier[1, 0] > easier[0, 0]);
    }
}
#endif
