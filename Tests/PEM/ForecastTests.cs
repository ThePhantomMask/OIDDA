#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
                var c = new OIDDAConfig { DirectorUpdateInterval = 0f }; change(c); return ConfigFingerprint.OfRule(rule, c, 0.3f, 0.7f, 30f, 60f, d);
            }
            Action<OIDDAConfig> With(float horizon) => c => { c.UseForecast = true; c.Forecasts.Add(new ResourceForecast { VariableName = "health", OutputVariable = "risk", HorizonSeconds = horizon }); };
            Check("FORECAST C1 the settings of a forecast count for a rule that reads it, and only for it", new[] { Print(_ => { }), Print(With(10f)), Print(With(20f)) }.Distinct().Count() == 3 && Print(_ => { }, false) == Print(With(10f), false));
            Action<OIDDAConfig> Segments(bool on, int size) => c => { With(10f)(c); c.UseSegmentHistory = on; c.SegmentHistorySize = size; };
            Check("SEGMENT D1 the history counts for the saved learning only when it is on", Print(Segments(false, 5)) == Print(With(10f)) && new[] { Print(With(10f)), Print(Segments(true, 5)), Print(Segments(true, 10)) }.Distinct().Count() == 3);
            Action<OIDDAConfig> Adaptive(bool history, bool on) => c => { Segments(history, 10)(c); c.UseAdaptiveSegmentHistory = on; };
            Check("ADAPTIVE D1 the adaptive history counts for the saved learning only when it is on, with the history", Print(Adaptive(true, true)) != Print(Segments(true, 10)) && Print(Adaptive(true, false)) == Print(Segments(true, 10)) &&
                Print(Adaptive(false, true)) == Print(With(10f)) && Print(Adaptive(true, true), false) == Print(_ => { }, false));
            // Written by the code before the adaptive history.
            Check("ADAPTIVE D2 off: the saves made before still match", Print(Segments(true, 10)) == "f9fbc3b01ae8e94f" && Print(With(10f)) == "b904673b97dd6f1c", Print(Segments(true, 10)) + " " + Print(With(10f)));
            Check("COMBAT C1 the hold counts when it is on", Print(_ => { }, false, new DirectorManager()) != Print(_ => { }, false, new DirectorManager { CombatHoldSeconds = 3f }));
        }

        SegmentTests();
        AdaptiveTests();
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
                ORS.Instance.BeginAttempt("b"); return (before, Risk(), Warnings("was still open after"));
            }
            var closed = Forgotten(600f); bool named = Warnings("'forgotten'") == 1; ORS.Instance.EndAttempt("forgotten", true); bool skill = Warnings("no such attempt is open") == 0;
            Check("SEGMENT C9 an attempt left open is closed after SegmentMaxSeconds: the next fight starts from the history, and a warning names it", new OIDDAConfig().SegmentMaxSeconds == 600f && closed.before < 0.05f && closed.after > 0.99f && closed.warnings == 1 && named, $"{closed} {named}");
            Check("SEGMENT C10 ... the skill estimate still waits for its end", skill);
            var never = Forgotten(0f); var silent = Forgotten(600f, false); var wrong = Forgotten(float.NaN);
            Check("SEGMENT C11 0 (or not a number): never closed; the warning is only for DebugMode", never.after < 0.05f && never.warnings == 0 && wrong.after < 0.05f && silent.after > 0.99f && silent.warnings == 0, $"{never} {wrong} {silent}");
        }
    }

    // The adaptive history (OIDDAConfig.UseAdaptiveSegmentHistory): it counts less while the fight is not like the past ones.
    static void AdaptiveTests()
    {
        // One value of the loss for each second; what is found keeps the level where it is.
        void Lose(ShortfallEstimator e, float level, params float[] losses) { foreach (var l in losses) { e.Update(level + l, 0f); e.Update(level, 1f); } }
        float[] Every(int period, float loss, int seconds) => Enumerable.Range(0, seconds).Select(i => i % period == 0 ? loss : 0f).ToArray();
        void Fight(ShortfallEstimator e, float level, params float[] losses) { e.Update(level, 0f); e.BeginSegment(); Lose(e, level, losses); e.EndSegment(level); }
        // Without [0] and with [1] the adaptive history, after the same three fights.
        ShortfallEstimator[] After(float level, float[] past)
        {
            var e = new[] { false, true }.Select(on => new ShortfallEstimator(0f, 10f, 20f, 10f, new PlaySegmentHistory(10, 10f), 10f, on)).ToArray();
            foreach (var x in e) { for (int i = 0; i < 3; i++) Fight(x, level, past); x.BeginSegment(); }
            return e;
        }
        void Both(ShortfallEstimator[] e, float level, params float[] losses) { foreach (var x in e) Lose(x, level, losses); }
        bool Same(ShortfallEstimator[] e) => Math.Abs(e[0].Risk - e[1].Risk) < 1e-5f;
        string Risks(ShortfallEstimator[] e) => $"{e[0].Risk} {e[1].Risk}";

        // Hits of 8, one second out of two: 4 lost each second.
        var half = Every(2, 8f, 30);
        var start = After(30f, half);
        Check("ADAPTIVE A1 at the start of a fight nothing was seen yet: the same risk, to the last bit", start[0].Risk == start[1].Risk && start[1].Risk > 0.5f, Risks(start));

        var alike = After(30f, half); bool same = true; foreach (var l in half) { Both(alike, 30f, l); same &= Same(alike); }
        foreach (var x in alike) x.EndSegment(30f); foreach (var l in new float[60]) { Both(alike, 30f, l); same &= Same(alike); }
        Check("ADAPTIVE A2 a fight like the past ones, and the calm after it: the same forecast as with the plain history", same, Risks(alike));

        var better = After(30f, half); Both(better, 30f, new float[5]);
        Check("ADAPTIVE A3 seconds without losses are enough to recognise a player who got better", better[1].Risk < 0.6f * better[0].Risk && better[0].Risk > 0.3f, Risks(better));
        var worse = After(60f, Every(10, 8f, 30)); Both(worse, 60f, 8f, 8f, 8f, 8f, 8f);
        Check("ADAPTIVE A4 a player who got worse is recognised too", worse[1].Risk > worse[0].Risk + 0.1f, Risks(worse));

        // A single blow, among seconds without losses or among the usual ones, in the first second or later.
        bool kept = true; var text = "";
        foreach (var past in new[] { Every(15, 40f, 30), half, Every(1, 2f, 30), new float[30] })
            for (int when = 0; when < 5; when++)
            {
                var blow = After(50f, past); for (int s = 0; s < 5; s++) { Both(blow, 50f, s == when ? 45f : past[1]); if (s >= when && !Same(blow)) { kept = false; text += $"{when}/{s}: {Risks(blow)}; "; } }
            }
        Check("ADAPTIVE A5 a single heavy blow never counts against the history", kept, text);

        var back = After(30f, half); Both(back, 30f, new float[5]); float gap = back[0].Risk - back[1].Risk; Both(back, 30f, 8f, 8f, 8f, 8f);
        Check("ADAPTIVE A6 the quiet start was chance: the history counts again", gap > 0.1f && Same(back), $"{gap} {Risks(back)}");

        // The fight ends after one second: the comparison would only start later, in the calm.
        bool calm = true; foreach (var close in new Action<ShortfallEstimator>[] { x => x.EndSegment(30f), x => x.DiscardSegment(), x => x.ClearSegments() })
        { var e = After(30f, half); Both(e, 30f, 0f); foreach (var x in e) close(x); for (int i = 0; i < 30; i++) { Both(e, 30f, 0f); calm &= Same(e); } }
        Check("ADAPTIVE A7 once the fight is closed the calm does not count against the history", calm);

        // The first segment has no history, and without segments the option does nothing.
        var plain = new ShortfallEstimator(0f, 10f, 20f, 10f); var first = new ShortfallEstimator(0f, 10f, 20f, 10f, new PlaySegmentHistory(10, 10f), 10f, true); var none = new ShortfallEstimator(0f, 10f, 20f, 10f, null, 10f, true);
        var random = new Random(3); float health = 100f; bool equal = true; foreach (var x in new[] { plain, first, none }) x.BeginSegment();
        for (int i = 0; i < 3000; i++)
        {
            health = random.NextDouble() < 0.1 ? 100f : health - (float)random.NextDouble(); float dt = (float)random.NextDouble() * 0.2f;
            foreach (var x in new[] { plain, first, none }) x.Update(health, dt); equal &= plain.Risk == first.Risk && plain.Risk == none.Risk;
        }
        Check("ADAPTIVE A8 no history yet, or no segments: the same forecast as without, to the last bit", equal);

        bool inRange = true;
        foreach (var prior in new[] { float.NaN, 0f, 10f, 1000f, float.PositiveInfinity })
            foreach (var past in new[] { new float[30], Every(1, 5f, 30), half })
            {
                var e = new ShortfallEstimator(0f, 10f, 20f, 10f, new PlaySegmentHistory(10, 10f), prior, true); Fight(e, 30f, past); e.BeginSegment();
                for (int i = 0; i < 200; i++) { Lose(e, 30f, random.Next(3) == 0 ? 20f : 0f); inRange &= e.Risk is >= 0f and <= 1f; }
            }
        Check("ADAPTIVE A9 past losses all equal or none, settings out of range: never a number out of 0-1", inRange);

        var memory = After(30f, half)[1]; float sum = memory.Risk; long before = GC.GetAllocatedBytesForCurrentThread();
        for (int n = 0; n < 20; n++) { memory.BeginSegment(); for (int i = 0; i < 300; i++) { memory.Update(40f + i % 2, 0.05f); sum += memory.Risk; } memory.EndSegment(40f); }
        long used = GC.GetAllocatedBytesForCurrentThread() - before;
        Check("ADAPTIVE A10 no allocations, in a frame or for a segment", used == 0 && sum > 0f, $"{used}");

        // In the game: a fight that takes 5 a second, kept at 40, then one in which nothing is lost.
        float[] Game2(bool segments, bool adaptive)
        {
            var (x, g, c) = Game(100f, 2f); g.Values["health"] = 40f; c.UseForecast = true; c.UseSegmentHistory = segments; c.UseAdaptiveSegmentHistory = adaptive; c.Forecasts.Add(new ResourceForecast { VariableName = "health" }); x.Load(null);
            var seen = new List<float>();
            void Live(float seconds, bool fight) { for (float t = 0f; t < seconds; t += 0.2f) { g.Values["health"] = fight ? 41f : 40f; x.Run(0.1f); g.Values["health"] = 40f; x.Run(0.1f); ORS.Instance.TryGetShortfallRisk("health", out var r); seen.Add(r); } }
            ORS.Instance.BeginAttempt("a"); Live(15f, true); ORS.Instance.EndAttempt("a", true); Live(30f, false); ORS.Instance.BeginAttempt("a"); Live(5f, false); return seen.ToArray();
        }
        var history = Game2(true, false); var adapted = Game2(true, true);
        Check("ADAPTIVE B1 off by default; in the game it lowers the risk of a player who stops losing", !new OIDDAConfig().UseAdaptiveSegmentHistory && history[^1] > 0.1f && adapted[^1] < 0.5f * history[^1], $"{history[^1]} {adapted[^1]}");
        Check("ADAPTIVE B2 without UseSegmentHistory it does nothing", Game2(false, false).SequenceEqual(Game2(false, true)));
    }

    // Hits at random: in each second of a fight, with probability "chance", the player loses "hit". The real risk is then known exactly (binomial distribution),
    // and the forecasts without the history, with it and with the adaptive one are compared with it. The table is in Docs/Forecast.md.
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

        // Mean distance from the real risk, and Brier score against what then happened, without the history [0], with it [1] and with the adaptive one [2], in the fights from "from" to "to" (the first is 0).
        (double[,] error, double[,] brier) Compare(Func<int, double> chance, float hit, int calm, int from, int to, int seed = 5, float prior = 10f)
        {
            var error = new double[3, at.Length]; var brier = new double[3, at.Length]; var random = new Random(seed); int n = 0; var hits = new bool[length];
            for (int g = 0; g < games; g++)
            {
                var e = new[] { new ShortfallEstimator(0f, 10f, 20f, 10f), new ShortfallEstimator(0f, 10f, 20f, 10f, new PlaySegmentHistory(10, 10f), prior), new ShortfallEstimator(0f, 10f, 20f, 10f, new PlaySegmentHistory(10, 10f), prior, true) };
                for (int f = 0; f <= to; f++)
                {
                    float left = 5f + 85f * (float)random.NextDouble(); double p = chance(f);
                    foreach (var x in e) for (int s = 0; s < calm + (f == 0 ? 10 : 0); s++) { x.Update(left, 0.5f); x.Update(left, 0.5f); }
                    for (int s = 0; s < length; s++) hits[s] = random.NextDouble() < p;
                    for (int k = 0; k < 3; k++)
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
            for (int k = 0; k < 3; k++) for (int j = 0; j < at.Length; j++) { error[k, j] /= n; brier[k, j] /= n; }
            return (error, brier);
        }

        // The second seed was not looked at while the constants were chosen.
        int[] seeds = { 5, 2027 };
        var cases = new (string name, Func<int, double> chance, float hit, int calm, int from, int to)[]
        {
            ("the same player", _ => 0.35, 8f, 30, 1, fights - 1),
            ("gets better slowly", f => 0.5 - 0.3 * f / (fights - 1), 8f, 30, 1, fights - 1),
            ("suddenly much better, next 3 fights", f => f < 6 ? 0.5 : 0.1, 8f, 30, 6, 8),
            ("suddenly much worse, next 3 fights", f => f < 6 ? 0.1 : 0.5, 8f, 30, 6, 8),
            ("easy and hard in turn", f => f % 2 == 0 ? 0.1 : 0.5, 8f, 30, 1, fights - 1),
            ("  only the easy ones", f => f % 2 == 0 ? 0.1 : 0.5, 8f, 30, 10, 10),
            ("  only the hard ones", f => f % 2 == 0 ? 0.1 : 0.5, 8f, 30, 11, 11),
            ("rare, heavy hits", _ => 0.05, 40f, 30, 1, fights - 1),
            ("the same player, no rest between fights", _ => 0.35, 8f, 0, 1, fights - 1)
        };

        // Each case has its own random numbers, so they can run side by side. Half of the processors, to leave some to the rest of the computer.
        var results = new (double[,] error, double[,] brier)[seeds.Length, cases.Length];
        Parallel.For(0, seeds.Length * cases.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
        {
            var c = cases[i % cases.Length]; results[i / cases.Length, i % cases.Length] = Compare(c.chance, c.hit, c.calm, c.from, c.to, seeds[i / cases.Length]);
        });

        Console.WriteLine($"     SIM without > with the history > with the adaptive one, at seconds {string.Join(", ", at)} of the fight");
        string Line(double[,] v) => string.Join(" | ", at.Select((_, j) => FormattableString.Invariant($"{v[0, j]:F3} > {v[1, j]:F3} > {v[2, j]:F3}")));
        for (int s = 0; s < seeds.Length; s++)
            for (int c = 0; c < cases.Length; c++)
            {
                Console.WriteLine($"     SIM seed {seeds[s]} {cases[c].name} | error | {Line(results[s, c].error)}"); Console.WriteLine($"     SIM seed {seeds[s]} {cases[c].name} | Brier | {Line(results[s, c].brier)}");
            }

        for (int s = 0; s < seeds.Length; s++)
        {
            var steady = results[s, 0].error; var easier = results[s, 2].error;
            Check($"SEGMENT E1 simulation: with the same player the history lowers the error in the first 10 seconds (seed {seeds[s]})", Enumerable.Range(0, 5).All(j => steady[1, j] < steady[0, j]) && steady[1, 0] < 0.5 * steady[0, 0]);
            // Known, and written in the documentation: this must not be hidden if the method changes.
            Check($"SEGMENT E2 simulation: after a sudden improvement the history makes the start of the fight worse (seed {seeds[s]})", easier[1, 0] > easier[0, 0]);
            // At 3, 5 and 10 seconds.
            Check($"ADAPTIVE E1 simulation: after a sudden improvement the adaptive history lowers the error at 3, 5 and 10 seconds (seed {seeds[s]})", new[] { 2, 3, 4 }.All(j => easier[2, j] < easier[1, j]),
                FormattableString.Invariant($"{easier[2, 2] - easier[1, 2]:F4} {easier[2, 3] - easier[1, 3]:F4} {easier[2, 4] - easier[1, 4]:F4}"));
            Check($"ADAPTIVE E2 simulation: at the start of a fight it changes nothing (seed {seeds[s]})", Enumerable.Range(0, cases.Length).All(c => results[s, c].error[2, 0] == results[s, c].error[1, 0]));
            double most = at.Select((_, j) => steady[2, j] - steady[1, j]).Max();
            Check($"ADAPTIVE E3 simulation: with the same player the error grows by 0.01 at most (seed {seeds[s]})", most <= 0.01, FormattableString.Invariant($"{most:F4}"));
        }
    }

    sealed class RemoteClient : IOIDDAStateProvider
    {
        public bool IsAuthority => false;
        public uint LocalPlayerId => 1;
        public bool TryGetPlayerState(uint playerId, out OIDDAStateSnapshot snapshot) { snapshot = default; return false; }
        public bool TryGetGroupState(out OIDDAStateSnapshot snapshot) { snapshot = default; return false; }
        public bool TryReportMetric(string name, object value) => false;
    }

    // The same two functions with several players: each one apart, and what the group takes from them.
    static void ForecastMultiplayerTests()
    {
        World Party(float playerHold, float groupHold, bool forecast = true, List<Rule> groupRules = null, float warmup = 0f)
        {
            var w = new World(5, 0f, 0f) { Peak = 0f }; w.Config.UseDirector = true; w.Globals.Values["health"] = 100f; w.Globals.Values["risk"] = 0f;
            w.Config.UseForecast = forecast; w.Config.Forecasts.Add(new ResourceForecast { VariableName = "health", OutputVariable = "risk" });
            return w.Start(30f, m =>
            {
                m.Director.CombatHoldSeconds = playerHold; m.GroupDirector.CombatHoldSeconds = groupHold; m.Director.IntensityDecayRate = m.GroupDirector.IntensityDecayRate = 2f;
                m.GroupConfig = new JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { Aggregation = GroupAggregation.Max, JoinWarmupSeconds = warmup, UseSmoothing = false, GroupRules = groupRules ?? new() } };
            });
        }
        // Loses 4 a second: from 100, the health is over in 25 s.
        void Hurt(OIDDAContext p) => p.SetGlobal("health", Math.Max(0f, p.QuickReceiver<float>("health") - 1f));
        float Risk(uint id) => ORS.Instance.TryGetShortfallRisk(id, "health", out var r) ? r : -1f;

        // ---- Combat.
        {
            var w = Party(3f, 0f); var m = w.Manager; var p1 = m.RegisterPlayer(1); var p2 = m.RegisterPlayer(2);
            ORS.Instance.AddDirectorIntensity(1, 50f); ORS.Instance.AddDirectorIntensity(2, 50f); ORS.Instance.AddDirectorIntensity(50f); ORS.Instance.ReportCombat(1);
            w.Run(10f, () => ORS.Instance.ReportCombat(1));
            Check("COMBAT M1 the fight of a player holds only their intensity", p1.Intensity == 50f && Near(p2.Intensity, 30f, 0.6f) && Near(m.Intensity, 30f, 0.6f) && p1.Director.InCombat && !p2.Director.InCombat, $"{p1.Intensity} {p2.Intensity} {m.Intensity}");
            ORS.Instance.ReportCombat(77);
            Check("COMBAT M2 a player who is not registered: ignored", !m.HasPlayer(77));
        }
        foreach (var interval in new[] { 0f, 0.25f, 2f })
        {
            float Left(float hold, bool fight, bool excluded = false)
            {
                var w = Party(3f, hold); var m = w.Manager; m.GroupConfig.Instance.UpdateInterval = interval; m.RegisterPlayer(1); var p2 = m.RegisterPlayer(2); p2.ExcludedFromGroup = excluded; w.Run(2f); m.Group.AddIntensity(50f); if (fight) ORS.Instance.ReportCombat(2);
                w.Run(10f, () => { if (fight) ORS.Instance.ReportCombat(2); }); return m.Group.Intensity;
            }
            Check($"COMBAT M3 the intensity of the group itself is held while any of its players fights (interval {interval})", Near(Left(0.1f, true), 50f, 0.01f) && Near(Left(0.1f, false), 30f, 1f), $"{Left(0.1f, true)} {Left(0.1f, false)}");
            Check($"COMBAT M4 ... not when it is off in the Director of the group, nor for a player left out of it (interval {interval})", Near(Left(0f, true), 30f, 1f) && Near(Left(0.1f, true, true), 30f, 1f), $"{Left(0f, true)} {Left(0.1f, true, true)}");
        }

        // ---- Forecast.
        {
            var help = RuleOn("help", new GameplayValue(1f), AdjustmentOperator.Set); help.IgnoreScoreFilter = true;
            help.Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = "Group.Risk.health", Operator = ComparisonOperator.Greater, CompareValue = new GameplayValue(0.6f) } } };
            var w = Party(0f, 0f, groupRules: new() { help }); w.Globals.Values["help"] = 0f; var m = w.Manager; var p1 = m.RegisterPlayer(1); var p2 = m.RegisterPlayer(2); m.Group.SetValue("help", 0f);
            w.Run(8f, () => Hurt(p1)); bool early = Risk(1) == -1f && !m.Group.TryGetShortfallRisk("health", out _);
            float before = m.Group.GetValue<float>("help"); w.Run(10f, () => Hurt(p1));
            Check("FORECAST M1 each player has their own risk, also in their own variable", early && Risk(1) > 0.6f && Risk(2) == 0f && Risk(0) == 0f && p1.QuickReceiver<float>("risk") == Risk(1) && p2.QuickReceiver<float>("risk") == 0f, $"{Risk(1)} {Risk(2)} {Risk(0)}");
            Check("FORECAST M2 a player who is not registered is not known", Risk(77) == -1f);
            m.Group.TryGetShortfallRisk("health", out var group); w.Run(0.5f);
            Check("FORECAST M3 the group has the highest one, and its rules can read it", group > 0.6f && before == 0f && m.Group.GetValue<float>("help") == 1f && m.Group.GetValue<float>("Group.Risk.health") > 0.6f, $"{group} {before} {m.Group.GetValue<float>("help")}");
            m.SetPlayerGroup(1, 5); w.Run(0.5f);
            Check("FORECAST M4 a player who changes group takes it along", m.Group.TryGetShortfallRisk("health", out var left) && left == 0f && m.GetGroup(5).TryGetShortfallRisk("health", out var five) && five > 0.6f);

            // Leaves and comes back: the time away is not in the forecast.
            float away = Risk(1); var parked = m.ParkPlayer(1); w.Run(120f); m.ResumePlayer(3, parked);
            Check("FORECAST M5 a parked player finds the risk as it was", Near(Risk(3), away), $"{away} {Risk(3)}");

            // A saved profile with little health, in a player who had it full and was watched for a while.
            var data = OIDDAProfile.Capture(parked); w.Run(15f); bool known = Risk(2) == 0f, restored = OIDDAProfile.TryRestore(p2, data); w.Run(0.25f); bool again = Risk(2) == -1f; float written = p2.QuickReceiver<float>("risk"); w.Run(15f);
            Check("FORECAST M6 a restored profile is not a loss: the forecast starts again", known && restored && again && written == 0f && p2.QuickReceiver<float>("health") < 50f && Risk(2) == 0f, $"{known} {restored} {again} {written} {Risk(2)}");
        }
        {
            var w = Party(0f, 0f, forecast: false); var m = w.Manager; m.RegisterPlayer(1); w.Run(15f);
            Check("FORECAST M7 off: no variable of the group", m.Group.GetValue<object>("Group.Risk.health") == null && !m.Group.TryGetShortfallRisk("health", out _));
            var late = Party(0f, 0f, warmup: 100f); var q = late.Manager.RegisterPlayer(1); late.Run(18f, () => Hurt(q));
            Check("FORECAST M8 a player in the warm-up of the group does not count", Risk(1) > 0.6f && !late.Manager.Group.TryGetShortfallRisk("health", out _));
            var x = new World(5, 0f, 0f); x.Config.UseForecast = true; x.Config.Forecasts.Add(new ResourceForecast { VariableName = "nothing" }); x.Start(); for (uint i = 1; i < 4; i++) x.Manager.RegisterPlayer(i);
            Check("FORECAST M9 a wrong name is said once, not once for each player", Warnings("'nothing' does not exist") == 1, $"{Warnings("'nothing' does not exist")}");
        }

        // ---- A remote client.
        {
            var w = Party(3f, 0f); w.Manager.RegisterPlayer(1); w.Run(15f); bool server = Risk(1) == 0f;
            try
            {
                ORS.StateProvider = new RemoteClient(); ORS.Instance.ReportCombat(); ORS.Instance.ReportCombat(1);
                Check("FORECAST M10 on a remote client that received nothing the risk is not known, and the fight is ignored, with one warning", server && Risk(1) == -1f && !ORS.Instance.TryGetShortfallRisk("health", out _) && Warnings("ReportCombat is ignored") == 1 && !w.Manager.Director.InCombat);
            }
            finally { ORS.StateProvider = null; }
        }
    }

    // The play segments with several players: the history and the open attempts of each one apart.
    static void SegmentMultiplayerTests()
    {
        World Party(bool on, float max = 600f, bool adaptive = false)
        {
            var w = new World(5, 0f, 0f) { Peak = 0f }; w.Globals.Values["health"] = 40f;
            w.Config.UseForecast = true; w.Config.UseSegmentHistory = on; w.Config.UseAdaptiveSegmentHistory = adaptive; w.Config.SegmentMaxSeconds = max; w.Config.Forecasts.Add(new ResourceForecast { VariableName = "health" });
            return w.Start(30f, m => m.GroupConfig = new JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { Aggregation = GroupAggregation.Max, JoinWarmupSeconds = 0f, UseSmoothing = false, GroupRules = new() } });
        }
        float Risk(uint id) => ORS.Instance.TryGetShortfallRisk(id, "health", out var r) ? r : -1f;
        // 5 a second, found again at once: the health stays at 40.
        void Hurt(World w, float seconds, params OIDDAContext[] players) { bool up = false; w.Run(seconds, () => { up = !up; foreach (var p in players) p.SetGlobal("health", up ? 42.5f : 40f); }); foreach (var p in players) p.SetGlobal("health", 40f); }
        void Fight(World w, uint id) { ORS.Instance.BeginAttempt(id, "boss"); Hurt(w, 15f, w.Manager.GetContext(id)); ORS.Instance.EndAttempt(id, "boss", true); w.Run(100f); }

        {
            var w = Party(true); var m = w.Manager; m.RegisterPlayer(1); var p2 = m.RegisterPlayer(2);
            ORS.Instance.BeginAttempt(2, "boss"); Fight(w, 1); float calm = Risk(1); ORS.Instance.EndAttempt(2, "boss", true); ORS.Instance.BeginAttempt(1, "boss"); ORS.Instance.BeginAttempt(2, "boss"); ORS.Instance.BeginAttempt("boss");
            Check("SEGMENT M1 each player starts from their own fights, with the same id open for all", calm is >= 0f and < 0.05f && Risk(1) > 0.99f && Risk(2) == 0f && Risk(0) == 0f, $"{calm} {Risk(1)} {Risk(2)} {Risk(0)}");
            w.Run(0.5f);
            Check("SEGMENT M2 the group has the highest risk from the start of the fight", m.Group.TryGetShortfallRisk("health", out var group) && group > 0.9f, $"{group}");
            ORS.Instance.EndAttempt(1, "boss", true); ORS.Instance.EndAttempt(77, "boss", true); ORS.Instance.BeginAttempt(77, "boss");
            Check("SEGMENT M3 a player who is not registered: ignored", !m.HasPlayer(77));

            Fight(w, 1); ORS.Instance.ClearLearningState(2); ORS.Instance.BeginAttempt(1, "boss"); bool kept = Risk(1) > 0.5f; ORS.Instance.CancelAttempt(1, "boss"); w.Run(100f); ORS.Instance.ClearLearningState(1); ORS.Instance.BeginAttempt(1, "boss");
            Check("SEGMENT M4 clearing what was learned about a player forgets only their fights", kept && Risk(1) < 0.05f, $"{kept} {Risk(1)}");
        }
        {
            // Away for longer than SegmentMaxSeconds, with an attempt open.
            var w = Party(true, 120f); var m = w.Manager; m.DebugMode = true; m.RegisterPlayer(1); Fight(w, 1); ORS.Instance.BeginAttempt(1, "boss"); w.Run(60f);
            var parked = m.ParkPlayer(1); w.Run(300f); m.ResumePlayer(3, parked); w.Run(50f); bool open = Warnings("was still open after") == 0;
            ORS.Instance.CancelAttempt(3, "boss"); w.Run(100f); float calm = Risk(3); ORS.Instance.BeginAttempt(3, "boss");
            Check("SEGMENT M5 a player who comes back, with another id, finds the past fights and the open attempt: the time away does not count", open && calm < 0.05f && Risk(3) > 0.99f, $"{open} {calm} {Risk(3)}");

            // Left open again, by this player only.
            var p2 = m.RegisterPlayer(2); w.Run(100f); ORS.Instance.BeginAttempt(2, "other"); w.Run(30f);
            Check("SEGMENT M6 the attempt left open is closed for its player only, and the warning says who", Warnings("a play segment of player 3 was still open after 120 seconds") == 1 && Warnings("was still open after") == 1 && Warnings("'boss'") == 1);
            ORS.Instance.BeginAttempt(3, "again");
            Check("SEGMENT M7 ... and their next fight starts from the history", Risk(3) > 0.99f, $"{Risk(3)}");

            m.UnregisterPlayer(3); m.RegisterPlayer(3); w.Run(15f); ORS.Instance.BeginAttempt(3, "boss");
            Check("SEGMENT M8 another player with the id of one who left has no history", Risk(3) == 0f, $"{Risk(3)}");
        }
        {
            var w = Party(true); var m = w.Manager; var p1 = m.RegisterPlayer(1); var data = OIDDAProfile.Capture(p1); Fight(w, 1); ORS.Instance.BeginAttempt(1, "boss");
            bool restored = OIDDAProfile.TryRestore(p1, data); w.Run(15f); ORS.Instance.BeginAttempt(1, "new"); float none = Risk(1); Hurt(w, 15f, p1); ORS.Instance.EndAttempt(1, "new", true); w.Run(100f); ORS.Instance.BeginAttempt(1, "boss");
            Check("SEGMENT M9 a restored profile starts without past fights and open attempts, and then has its own", restored && none == 0f && Risk(1) > 0.99f, $"{restored} {none} {Risk(1)}");

            try
            {
                ORS.Instance.EndAttempt(1, "boss", true); w.Run(100f); ORS.StateProvider = new RemoteClient(); ORS.Instance.BeginAttempt(1, "boss"); ORS.Instance.BeginAttempt(1, "boss"); ORS.StateProvider = null;
                Check("SEGMENT M10 on a remote client the attempts are ignored, with one warning", Risk(1) < 0.05f && Warnings("BeginAttempt is ignored") == 1, $"{Risk(1)} {Warnings("BeginAttempt is ignored")}");
            }
            finally { ORS.StateProvider = null; }
        }
        {
            List<float> Trace(bool attempts)
            {
                var w = Party(false); var p = w.Manager.RegisterPlayer(1); var all = new List<float>();
                for (int i = 0; i < 3; i++) { if (attempts) ORS.Instance.BeginAttempt(1, "a"); for (int s = 0; s < 15; s++) { Hurt(w, 1f, p); all.Add(Risk(1)); } if (attempts) ORS.Instance.EndAttempt(1, "a", true); for (int s = 0; s < 40; s++) { w.Run(1f); all.Add(Risk(1)); } }
                return all;
            }
            var plain = Trace(false);
            Check("SEGMENT M11 off: the attempts change nothing in the forecast of a player", plain.Max() > 0.9f && plain.SequenceEqual(Trace(true)), $"{plain.Max()}");
        }

        // ---- The adaptive history: each player is compared only with their own fights. In the last one the first player loses nothing, the second the same as always.
        {
            (float first, float second, float group) Last(bool adaptive)
            {
                var w = Party(true, adaptive: adaptive); var m = w.Manager; m.RegisterPlayer(1); var p2 = m.RegisterPlayer(2); Fight(w, 1); Fight(w, 2);
                ORS.Instance.BeginAttempt(1, "boss"); ORS.Instance.BeginAttempt(2, "boss"); Hurt(w, 4f, p2); m.Group.TryGetShortfallRisk("health", out var group); return (Risk(1), Risk(2), group);
            }
            var plain = Last(false); var adapted = Last(true);
            Check("ADAPTIVE M1 a player who stops losing lowers only their own risk, and the group still has the highest one", plain.first > 0.1f && adapted.first < 0.5f * plain.first && Near(adapted.second, plain.second, 0.01f) && adapted.second > 0.8f && adapted.group == adapted.second, $"{plain} {adapted}");

            // Away in the middle of the fight that is going better.
            float Back(bool away)
            {
                var w = Party(true, adaptive: true); var m = w.Manager; m.RegisterPlayer(1); Fight(w, 1); ORS.Instance.BeginAttempt(1, "boss"); w.Run(2f);
                if (away) { var parked = m.ParkPlayer(1); w.Run(300f); m.ResumePlayer(1, parked); }
                w.Run(1f); return Risk(1);
            }
            Check("ADAPTIVE M2 a player who leaves and comes back goes on with the comparison, as if never away", Near(Back(true), Back(false), 0.001f), $"{Back(true)} {Back(false)}");

            float Restored(bool adaptive)
            {
                var w = Party(true, adaptive: adaptive); var p1 = w.Manager.RegisterPlayer(1); OIDDAProfile.TryRestore(p1, OIDDAProfile.Capture(p1)); Fight(w, 1); ORS.Instance.BeginAttempt(1, "boss"); w.Run(4f); return Risk(1);
            }
            Check("ADAPTIVE M3 it works also after a saved profile is restored", Restored(true) < 0.5f * Restored(false), $"{Restored(true)} {Restored(false)}");
        }
    }
}
#endif
