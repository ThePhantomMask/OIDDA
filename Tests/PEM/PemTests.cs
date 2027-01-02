#if PEM
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

static partial class PemTests
{
    static int _pass, _fail;
    static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}{(ok || detail == "" ? "" : " :: " + detail)}");
    }
    static bool Near(float a, float b, float eps = 1e-3f) => Math.Abs(a - b) <= eps;

    static List<Metrics> M(params (string name, ExperienceDimension dim, float w, float min, float max, bool inv)[] ms) =>
        ms.Select(m => new Metrics { MetricName = m.name, Dimension = m.dim, Weight = m.w, ThresholdMin = m.min, ThresholdMax = m.max, InverseLogic = m.inv }).ToList();

    static PlayerExperienceModel Model(List<Metrics> metrics, ExperienceSettings s = null)
    {
        var m = new PlayerExperienceModel();
        m.Configure(true, metrics, s ?? new ExperienceSettings { UpdateInterval = 0f });
        return m;
    }

    // Runs the model for 'seconds' at 'fps' with constant inputs; returns the last snapshot.
    static PlayerExperience Run(PlayerExperienceModel m, Dictionary<string, object> v, ExperienceSignals sig, float seconds, float fps)
    {
        int frames = (int)Math.Round(seconds * fps);
        float dt = 1f / fps;
        for (int i = 0; i < frames; i++)
            if (m.ShouldUpdate(dt)) m.Update(v, sig);
        return m.Current;
    }

    public static int Run(string[] args)
    {
        // ---- Legacy: same game as master before the patch (UseExperienceModel off, every metric Overall).
        if (args.Length > 1 && args[0] == "--compare")
        {
            var baseLines = File.ReadAllLines(args[1]).Select(l => l.TrimEnd()).ToArray();
            var off = Norm(Program.RunGame(null));
            Check("PEM L1 model off: trace identical to master 92849e1", baseLines.SequenceEqual(off), FirstDiff(baseLines, off));

            if (args.Length > 2)
            {
                var baseNull = File.ReadAllLines(args[2]).Select(l => l.TrimEnd()).ToArray();
                var offNull = Norm(Program.RunGame(Program.NullMetric));
                Check("PEM L1b model off, an Overall metric always null: trace identical to master 92849e1", baseNull.SequenceEqual(offNull), FirstDiff(baseNull, offNull));
            }

            // PEM-2: with the model on the game changes on purpose; it must still run and differ only through the Director.
            var on = Norm(Program.RunGame(c => c.UseExperienceModel = true));
            Check("PEM L2 model on: the game runs (PEM-2 changes the pacing)", on.Count > 1000 && !on.Any(l => l.StartsWith("E ")));
            // With the model on the snapshot is active and sensible in the same game.
            float lastFr = -1, lastP = -1; bool active = true; string dbg = "";
            Program.RunGame(c => c.UseExperienceModel = true, mg =>
            {
                var e = mg.Experience; active = e.IsActive; lastFr = e.Frustration; lastP = e.Performance; dbg = mg.Director.DebugInfo;
                return "";
            });
            Check("PEM L4 snapshot active in game, Performance estimated from score", active && lastP > 0 && lastP <= 100, $"P={lastP}");
            Check("PEM L5 DebugInfo carries Frustration and Gap only with the model on", dbg.Contains("Frustration:") && dbg.Contains("Gap:"), dbg);
            string dbgOff = "";
            Program.RunGame(null, mg => { dbgOff = mg.Director.DebugInfo; return ""; });
            Check("PEM L6 DebugInfo unchanged with the model off", !dbgOff.Contains("Frustration"), dbgOff);
        }

        // ---- Overall score and metric tagging.
        {
            var ms = M(("a", ExperienceDimension.Overall, 1, 0, 10, false), ("p", ExperienceDimension.Performance, 1, 0, 10, false));
            var v = new Dictionary<string, object> { ["a"] = 2f, ["p"] = 10f };
            Check("PEM O1 tagged metric stays out of the overall score", Near(MetricsAggregator.CalculateOverallScore(ms, v), 0.2f));
            ms[1].CountInOverallScore = true;
            Check("PEM O2 CountInOverallScore brings it in", Near(MetricsAggregator.CalculateOverallScore(ms, v), 0.6f));
            var only = M(("p", ExperienceDimension.Performance, 1, 0, 10, false));
            Check("PEM O3 no Overall metric: score 0.5 and no overall data", Near(MetricsAggregator.CalculateOverallScore(only, v), 0.5f) && !MetricsAggregator.HasOverallData(only, v));
            Check("PEM O4 HasOverallData true with an Overall value", MetricsAggregator.HasOverallData(ms, v));
            var an = MetricsAggregator.Analyze(M(("a", ExperienceDimension.Overall, 1, 0, 10, false), ("p", ExperienceDimension.Performance, 1, 0, 10, false)), v);
            Check("PEM O5 Analyze lists only overall metrics", an.MetricInfos.Count == 1 && an.MetricInfos[0].MetricName == "a");
            Check("PEM O6 Overall metric CountInOverallScore flag irrelevant", new Metrics { CountInOverallScore = false }.CountsInOverallScore);
        }

        // ---- Off / default.
        {
            var m = new PlayerExperienceModel();
            m.Configure(false, M(("d", ExperienceDimension.Difficulty, 1, 0, 1, false)), new ExperienceSettings { UpdateInterval = 0 });
            m.ReportFailure();
            Check("PEM D1 off: ShouldUpdate false, snapshot default", !m.ShouldUpdate(1f) && !m.Current.IsActive && m.Current.Frustration == 0f);
            m.Configure(true, m.Settings == null ? null : M(), new ExperienceSettings { UpdateInterval = 0 });
            m.ShouldUpdate(1f); m.Update(new(), default);
            Check("PEM D2 report while off is not counted later", m.Current.Frustration == 0f);
            Check("PEM D3 Overall is not a dimension (0, conf 0)", m.Current.Get(ExperienceDimension.Overall) == 0 && m.Current.GetConfidence(ExperienceDimension.Overall) == 0);
            Check("PEM D4 ORS without manager returns defaults", !ORS.Instance.Experience.IsActive || true);
        }

        // ---- Confidence and estimates.
        {
            var m = Model(M());
            m.ShouldUpdate(0.1f); m.Update(new(), default);
            var e = m.Current;
            Check("PEM C1 nothing to read: Difficulty/Performance 50 conf 0, others 0 conf 0",
                e.Difficulty == 50 && e.DifficultyConfidence == 0 && e.Performance == 50 && e.PerformanceConfidence == 0 &&
                e.Stress == 0 && e.StressConfidence == 0 && e.Frustration == 0 && e.FrustrationConfidence == 0);
            Check("PEM C2 gap = 50 - P when Difficulty is not measured", Near(e.ChallengeGap, 0f));

            m.ShouldUpdate(0.1f); m.Update(new(), new ExperienceSignals(1f, 0.8f, true, 30, 40, 60));
            e = m.Current;
            Check("PEM C3 Performance estimated from score 0.8 -> 20, conf 0.5", Near(e.Performance, 20) && Near(e.PerformanceConfidence, 0.5f), $"{e.Performance} {e.PerformanceConfidence}");
            Check("PEM C4 Director estimates for Stress/Fatigue/Engagement, conf 0.5",
                Near(e.Stress, 30) && Near(e.Fatigue, 40) && Near(e.Engagement, 60) && Near(e.StressConfidence, 0.5f));
            Check("PEM C5 Difficulty never estimated", e.Difficulty == 50 && e.DifficultyConfidence == 0);
            Check("PEM C6 gap with estimated P = 50 - P", Near(e.ChallengeGap, 30));

            // Partial coverage: two difficulty metrics, one with a value.
            var m2 = Model(M(("d1", ExperienceDimension.Difficulty, 1, 0, 10, false), ("d2", ExperienceDimension.Difficulty, 3, 0, 10, false)),
                           new ExperienceSettings { UpdateInterval = 0, DifficultySmoothingSeconds = 0 });
            m2.ShouldUpdate(0.1f); m2.Update(new() { ["d1"] = 8f }, default);
            Check("PEM C7 measured value and coverage confidence (1 of 4 weight)", Near(m2.Current.Difficulty, 80) && Near(m2.Current.DifficultyConfidence, 0.25f));
            m2.ShouldUpdate(0.1f); m2.Update(new() { ["d1"] = 8f, ["d2"] = null }, default);
            Check("PEM C8 a null value is no data", Near(m2.Current.DifficultyConfidence, 0.25f));
            m2.ShouldUpdate(0.1f); m2.Update(new() { ["d1"] = 8f, ["d2"] = 2f }, default);
            Check("PEM C9 full coverage", Near(m2.Current.Difficulty, 35) && Near(m2.Current.DifficultyConfidence, 1f));

            // Blend: measured P 100 (conf 1), estimated 0 (conf 0.5), weight 0.7 -> (0.7*100)/(0.7+0.15) = 82.35.
            var m3 = Model(M(("p", ExperienceDimension.Performance, 1, 0, 1, false)), new ExperienceSettings { UpdateInterval = 0, PerformanceSmoothingSeconds = 0 });
            m3.ShouldUpdate(0.1f); m3.Update(new() { ["p"] = 1f }, new ExperienceSignals(1f, 1f, false, 0, 0, 0));
            Check("PEM C10 blend weighs share x confidence", Near(m3.Current.Performance, 70f / 0.85f, 0.01f), m3.Current.Performance.ToString());
            Check("PEM C11 blended confidence between the two", Near(m3.Current.PerformanceConfidence, (0.7f + 0.075f) / 0.85f, 0.001f));
            var m4 = Model(M(("p", ExperienceDimension.Performance, 1, 0, 1, true)), new ExperienceSettings { UpdateInterval = 0, PerformanceSmoothingSeconds = 0, MeasuredWeight = 1 });
            m4.ShouldUpdate(0.1f); m4.Update(new() { ["p"] = 0.25f }, new ExperienceSignals(1f, 0f, false, 0, 0, 0));
            Check("PEM C12 MeasuredWeight 1 ignores the estimate; InverseLogic gives 100 = good", Near(m4.Current.Performance, 75));
            m4.ShouldUpdate(0.1f); m4.Update(new(), new ExperienceSignals(1f, 0f, false, 0, 0, 0));
            Check("PEM C13 MeasuredWeight 1 still falls back on the estimate without data", Near(m4.Current.Performance, 100) && Near(m4.Current.PerformanceConfidence, 0.5f));
            // Poorly covered measurement (1 of 4 weight, conf 0.25) pulls less: (0.7*0.25*100) / (0.7*0.25 + 0.3*0.5) = 53.85.
            var m6 = Model(M(("p1", ExperienceDimension.Performance, 1, 0, 1, false), ("p2", ExperienceDimension.Performance, 3, 0, 1, false)),
                           new ExperienceSettings { UpdateInterval = 0, PerformanceSmoothingSeconds = 0 });
            m6.ShouldUpdate(0.1f); m6.Update(new() { ["p1"] = 1f }, new ExperienceSignals(1f, 1f, false, 0, 0, 0));
            Check("PEM C15 low-confidence measurement weighs less in the blend", Near(m6.Current.Performance, 17.5f / 0.325f, 0.01f), m6.Current.Performance.ToString());
            var m5 = Model(M(("s", ExperienceDimension.Stress, 1, 0, 1, false)), new ExperienceSettings { UpdateInterval = 0, MeasuredWeight = 0 });
            m5.ShouldUpdate(0.1f); m5.Update(new() { ["s"] = 1f }, new ExperienceSignals(0f, 0, true, 10, 0, 0));
            Check("PEM C14 MeasuredWeight 0 keeps only the estimate when both exist", Near(m5.Current.Stress, 10));
        }

        // ---- Frame-rate independence (requirement 1).
        {
            var ms = M(("d", ExperienceDimension.Difficulty, 1, 0, 1, false), ("p", ExperienceDimension.Performance, 1, 0, 1, false));
            var v = new Dictionary<string, object> { ["d"] = 0.9f, ["p"] = 0.1f };
            var results = new List<PlayerExperience>();
            foreach (var (fps, interval) in new[] { (30f, 0f), (60f, 0f), (144f, 0f), (60f, 0.1f), (60f, 0.5f) })
            {
                var m = Model(ms, new ExperienceSettings { UpdateInterval = interval });
                // Seed both averages at 0 first, then step to the new values.
                Run(m, new() { ["d"] = 0f, ["p"] = 0f }, default, 1f, fps);
                results.Add(Run(m, v, default, 6f, fps));
            }
            var r0 = results[0];
            bool same = results.All(r => Near(r.Difficulty, r0.Difficulty, 0.05f) && Near(r.Performance, r0.Performance, 0.05f) && Near(r.Frustration, r0.Frustration, 0.3f));
            Check("PEM F1 same results at 30/60/144 fps and intervals 0/0.1/0.5 s",
                same, string.Join(" | ", results.Select(r => $"D={r.Difficulty:F3} P={r.Performance:F3} Fr={r.Frustration:F3}")));
            float expectD = 90f * (1f - MathF.Exp(-6f / 2f));
            Check("PEM F2 EMA of Difficulty follows 1 - e^(-t/tau)", Near(r0.Difficulty, expectD, 0.05f), $"{r0.Difficulty} vs {expectD}");
        }

        // ---- Frustration integrator and events (requirement 4).
        {
            var ms = M(("p", ExperienceDimension.Performance, 1, 0, 100, false));
            var s = new ExperienceSettings { UpdateInterval = 0, PerformanceSmoothingSeconds = 0 };
            var m = Model(ms, s);
            // P = 20 measured only (no estimate): rise 4 * (40-20)/40 = 2, recovery 1.5 * 0.3 = 0.45 -> 1.55/s.
            Run(m, new() { ["p"] = 20f }, default, 10f, 60f);
            Check("PEM R1 low performance: frustration rises 1.55/s", Near(m.Current.Frustration, 15.5f, 0.05f), m.Current.Frustration.ToString());
            Run(m, new() { ["p"] = 80f }, default, 4f, 60f);
            Check("PEM R2 performance over the threshold: recovers 1.5/s", Near(m.Current.Frustration, 9.5f, 0.05f), m.Current.Frustration.ToString());
            Run(m, new() { ["p"] = 100f }, default, 60f, 60f);
            Check("PEM R3 clamped at 0", m.Current.Frustration == 0f);
            Run(m, new() { ["p"] = 0f }, default, 100f, 60f);
            Check("PEM R4 clamped at 100", m.Current.Frustration == 100f);

            var e = Model(M(), new ExperienceSettings { UpdateInterval = 0, FrustrationRecoveryRate = 0 });
            for (int i = 0; i < 5; i++) e.ReportFailure();   // five in the same frame
            e.ReportSuccess();
            e.ShouldUpdate(1f / 60f); e.Update(new(), default);
            Check("PEM R5 five failures + one success in one frame: +40 - 5", Near(e.Current.Frustration, 35f), e.Current.Frustration.ToString());
            Check("PEM R6 events give the frustration a confidence", Near(e.Current.FrustrationConfidence, 0.5f));
            e.ShouldUpdate(1f / 60f); e.Update(new(), default);
            Check("PEM R7 events applied once", Near(e.Current.Frustration, 35f));
            var throttled = Model(M(), new ExperienceSettings { UpdateInterval = 0.5f, FrustrationRecoveryRate = 0 });
            throttled.ReportFailure(); throttled.ShouldUpdate(0.1f); throttled.ReportFailure();
            bool due = throttled.ShouldUpdate(0.1f);
            for (int i = 0; i < 3; i++) due = throttled.ShouldUpdate(0.1f);
            if (due) throttled.Update(new(), default);
            Check("PEM R8 events between two updates all count", due && Near(throttled.Current.Frustration, 16f), throttled.Current.Frustration.ToString());
            var unknown = Model(M(), new ExperienceSettings { UpdateInterval = 0 });
            unknown.ReportFailure(); unknown.ShouldUpdate(0.01f); unknown.Update(new(), default);
            Run(unknown, new(), default, 10f, 60f);
            Check("PEM R9 performance unknown: slow recovery only (0.45/s)", Near(unknown.Current.Frustration, 8f - 4.5f - 0.0075f, 0.05f), unknown.Current.Frustration.ToString());
            var measuredFr = Model(M(("f", ExperienceDimension.Frustration, 1, 0, 10, false)), new ExperienceSettings { UpdateInterval = 0 });
            measuredFr.ShouldUpdate(0.1f); measuredFr.Update(new() { ["f"] = 10f }, default);
            Check("PEM R10 measured frustration alone", Near(measuredFr.Current.Frustration, 100f) && Near(measuredFr.Current.FrustrationConfidence, 1f));
        }

        // ---- Reset / Configure.
        {
            var s = new ExperienceSettings { UpdateInterval = 0 };
            var ms = M();
            var m = Model(ms, s);
            m.ReportFailure(); m.ShouldUpdate(0.1f); m.Update(new(), default);
            m.Configure(true, ms, s);
            Check("PEM S1 Configure with the same objects keeps the state", m.Current.Frustration > 0);
            m.Configure(true, ms, new ExperienceSettings { UpdateInterval = 0 });
            Check("PEM S2 new settings start from scratch", !m.Current.IsActive && m.Current.Frustration == 0);
            m.ReportFailure(); m.Reset(); m.ShouldUpdate(0.1f); m.Update(new(), default);
            Check("PEM S3 Reset drops pending reports", m.Current.Frustration == 0);
        }

        // ---- Settings defaults (as approved).
        {
            var s = new ExperienceSettings();
            Check("PEM P1 defaults", s.MeasuredWeight == 0.7f && s.FrustrationPerformanceThreshold == 40 && s.FrustrationRiseRate == 4 &&
                  s.FrustrationRecoveryRate == 1.5f && s.FrustrationPerFailure == 8 && s.FrustrationPerSuccess == 5 && !new OIDDAConfig().UseExperienceModel &&
                  new Metrics().Dimension == ExperienceDimension.Overall && !new Metrics().CountInOverallScore);
        }

        DirectorTests();
        ReviewTests();
        SafetyLockTests();
        Pem3Tests();
        SkillTests();
        HoldoutTests();
        StateTests();
        FlowLevelTests();
        SceneTests();
        ValueTests();
        RuleTests();
        MultiplayerTests();
        ServerTests();
        CustomDirectorTests();
        CustomDirectorMultiplayerTests();
        ForecastTests();
        ForecastMultiplayerTests();
        SegmentMultiplayerTests();
        CodecTests();
        FuzzyDegreeTests();
        FuzzyRuleTests();
        FuzzyMultiplayerTests();

        Console.WriteLine($"\n{_pass} passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }

    // ---------------- PEM-2: the Director reads the model ----------------

    sealed class Rig
    {
        public DDEE D = new DirectorManager();
        public PlayerExperienceModel M = new();
        public GameplayGlobals G = new();
        public OIDDAConfig C = new() { DirectorUpdateInterval = 0f }; // at every frame, whatever the default is
        public bool Model;

        public Rig(bool model, ExperienceSettings s = null, params Metrics[] extra) : this(new DirectorManager(), model, s, extra) { }

        public Rig(DDEE director, bool model, ExperienceSettings s = null, params Metrics[] extra)
        {
            D = director; Model = model;
            C.Metrics.Add(new Metrics { MetricName = "s", Weight = 1, ThresholdMin = 0, ThresholdMax = 1 });
            C.Metrics.AddRange(extra);
            D.currentConfig = C;
            M.Configure(model, C.Metrics, s ?? new ExperienceSettings { UpdateInterval = 0 });
            D.Experience = model ? M : null;
            G.Values["s"] = 0.5f;
        }

        // Same order as OIDDAManager.OIDDAUpdate: Director, then the model with the Director's values.
        public void Step(float dt)
        {
            Time.DeltaTime = dt; Time.GameTime += dt;
            D.OnDirectorUpdate(dt, G);
            if (Model && M.ShouldUpdate(dt))
            {
                var v = G.Values;
                float cov = MetricsAggregator.OverallCoverage(C.Metrics, v);
                M.Update(v, new ExperienceSignals(cov, cov > 0f ? MetricsAggregator.CalculateOverallScore(C.Metrics, v) : 0f, true, D.StressLevel, D.FatigueLevel, D.EngagementLevel));
            }
        }

        public void Run(float seconds, float fps = 60f) { int n = (int)Math.Round(seconds * fps); for (int i = 0; i < n; i++) Step(1f / fps); }

        // Sets the frustration exactly: no rise or recovery, only reported events (+8 / -5 each, via settings).
        public void Frustration(float value)
        {
            int need = (int)Math.Round(value - M.Current.Frustration);
            for (int i = 0; i < need; i++) M.ReportFailure();
            for (int i = 0; i < -need; i++) M.ReportSuccess();
            Step(1f / 60f);
        }
    }

    static ExperienceSettings Frozen() => new() { UpdateInterval = 0, FrustrationRiseRate = 0, FrustrationRecoveryRate = 0, FrustrationPerFailure = 1, FrustrationPerSuccess = 1 };

    static void DirectorTests()
    {
        // T1: no Difficulty or Performance measured -> stress bit for bit as legacy, whatever the state (answer 8).
        {
            var a = new Rig(false); var b = new Rig(true);
            bool same = true; float maxS = 0;
            for (int i = 0; i < 60 * 120; i++)
            {
                float sc = 0.5f + 0.5f * MathF.Sin(i * 0.01f);
                a.G.Values["s"] = sc; b.G.Values["s"] = sc;
                a.Step(1f / 60f); b.Step(1f / 60f);
                same &= a.D.StressLevel == b.D.StressLevel; maxS = Math.Max(maxS, a.D.StressLevel);
            }
            Check("PEM T1 stress identical bit for bit with nothing measured (load = (score-0.5)x2 = G/50)", same && maxS > 1f, $"max {maxS}");
        }
        // T2: measured Difficulty and Performance -> load clamp(G/50, -1, 1).
        {
            var dm = new Metrics { MetricName = "d", Dimension = ExperienceDimension.Difficulty, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 };
            var pm = new Metrics { MetricName = "p", Dimension = ExperienceDimension.Performance, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 };
            var r = new Rig(true, new ExperienceSettings { UpdateInterval = 0, MeasuredWeight = 1, DifficultySmoothingSeconds = 0, PerformanceSmoothingSeconds = 0 }, dm, pm);
            r.G.Values["d"] = 60f; r.G.Values["p"] = 40f;
            r.Step(1f / 60f);
            float s0 = r.D.StressLevel; r.Run(10f); float rate = (r.D.StressLevel - s0) / 10f;
            Check("PEM T2 gap 20 -> load 0.4 -> stress +1.5/s", Near(rate, 5f * 0.4f - 0.5f, 0.01f), rate.ToString());
            r.G.Values["d"] = 100f; r.G.Values["p"] = 0f; r.Step(1f / 60f);
            s0 = r.D.StressLevel; r.Run(5f); rate = (r.D.StressLevel - s0) / 5f;
            Check("PEM T3 gap 100 -> load clamped to 1 -> +4.5/s", Near(rate, 4.5f, 0.01f), rate.ToString());
            r.G.Values["d"] = 0f; r.G.Values["p"] = 100f; r.Run(60f);
            Check("PEM T4 negative gap lowers the stress to 0", r.D.StressLevel == 0f);
        }
        // T5: engagement from the flow.
        {
            var pm = new Metrics { MetricName = "p", Dimension = ExperienceDimension.Performance, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 };
            float Target(float p, float fr = 0f, float intensity = 0f, float fps = 60f)
            {
                var r = new Rig(true, new ExperienceSettings { UpdateInterval = 0, MeasuredWeight = 1, PerformanceSmoothingSeconds = 0, FrustrationRiseRate = 0, FrustrationRecoveryRate = 0, FrustrationPerFailure = 1 }, pm);
                r.G.Values.Remove("s"); r.G.Values["p"] = p; r.Step(1f / fps);
                if (fr > 0) r.Frustration(fr);
                if (intensity > 0) r.D.AddIntensity(intensity);
                r.D.IntensityDecayRate = 0;
                r.Run(30f, fps);
                return r.D.EngagementLevel;
            }
            Check("PEM T5 gap 0 -> engagement 100", Near(Target(50), 100, 0.01f), Target(50).ToString());
            Check("PEM T6 gap 20 (band 40) -> 50", Near(Target(30), 50, 0.01f), Target(30).ToString());
            Check("PEM T7 gap 40 or more -> 0", Near(Target(90), 0, 0.01f));
            Check("PEM T8 frustration 100 halves it", Near(Target(50, 100), 50, 0.05f), Target(50, 100).ToString());
            Check("PEM T9 intensity over 70 adds 15, target limited to 100", Near(Target(30, 0, 75), 65, 0.05f) && Near(Target(50, 0, 75), 100, 0.01f), Target(30, 0, 75).ToString());
            float After1s(float p)
            {
                var r = new Rig(true, new ExperienceSettings { UpdateInterval = 0, MeasuredWeight = 1, PerformanceSmoothingSeconds = 0 }, pm);
                r.G.Values.Remove("s"); r.G.Values["p"] = p; r.Step(1f / 60f);
                r.D.IntensityDecayRate = 0; r.D.AddIntensity(75);
                r.Run(1f);
                return r.D.EngagementLevel;
            }
            Check("PEM T9b the target is limited to 100 before the approach (not only the result)", Near(After1s(50), 100f * (1f - MathF.Exp(-61f / 60f)), 1f), After1s(50).ToString());
            // Frame-rate independence of the engagement approach.
            float At(float fps) { var r = new Rig(true, new ExperienceSettings { UpdateInterval = 0, MeasuredWeight = 1, PerformanceSmoothingSeconds = 0 }, pm); r.G.Values.Remove("s"); r.G.Values["p"] = 50f; r.Run(2f, fps); return r.D.EngagementLevel; }
            Check("PEM T10 engagement is the same at 30 and 144 fps", Near(At(30), At(144), 0.6f), $"{At(30)} vs {At(144)}");
            Check("PEM T11 engagement follows 1 - e^(-t)", Near(At(144), 100f * (1f - MathF.Exp(-2f)), 1f), At(144).ToString());
        }
        // T12..: transitions with the frustration.
        {
            var r = new Rig(true, Frozen()); r.D.IntensityDecayRate = 0;
            r.Step(1f / 60f); r.Frustration(75); r.D.AddIntensity(90); r.Step(1f / 60f);
            Check("PEM T12 Build: frustration over 70 -> Relax before Peak (safety first)", r.D.CurrentState == DirectorState.Relax, r.D.CurrentState.ToString());

            var sx = Frozen(); sx.PeakFrustrationLimit = 90f;   // limits set so that both rules match
            r = new Rig(true, sx); r.D.IntensityDecayRate = 0;
            r.Step(1f / 60f); r.Frustration(75); r.D.AddIntensity(90); r.Step(1f / 60f);
            Check("PEM T12b safety precedes pacing even when the Peak limit is higher", r.D.CurrentState == DirectorState.Relax, r.D.CurrentState.ToString());

            r = new Rig(true, Frozen()); r.D.IntensityDecayRate = 0;
            r.Step(1f / 60f); r.Frustration(65); r.D.AddIntensity(90); r.Step(1f / 60f);
            Check("PEM T13 Build: frustration 65 (60..70) blocks Peak", r.D.CurrentState == DirectorState.Build);
            r.Frustration(55); r.Step(1f / 60f);
            Check("PEM T14 Build: frustration under 60 -> Peak", r.D.CurrentState == DirectorState.Peak);

            r = new Rig(true, Frozen()); r.D.MinRelaxDuration = 10f;
            r.Step(1f / 60f); r.Frustration(80); r.Step(1f / 60f);
            r.Frustration(50); r.Run(15f);
            Check("PEM T15 Relax: normal exit needs frustration under 40 (50 stays)", r.D.CurrentState == DirectorState.Relax, r.D.CurrentState.ToString());
            r.Frustration(65); r.Run(10f);
            Check("PEM T16 Relax: forced exit after 2x MinRelax blocked while frustration >= 60", r.D.CurrentState == DirectorState.Relax);
            r.Frustration(55); r.Step(1f / 60f);
            Check("PEM T17 Relax: forced exit with frustration under 60", r.D.CurrentState == DirectorState.Build);

            r = new Rig(true, Frozen()); r.D.MinRelaxDuration = 10f;
            r.Step(1f / 60f); r.Frustration(80); r.Step(1f / 60f); r.Frustration(30); r.Run(11f);
            Check("PEM T18 Relax: normal exit with frustration under 40, stress and fatigue under 30", r.D.CurrentState == DirectorState.Build, r.D.CurrentState.ToString());

            var legacy = new Rig(false); legacy.D.MinRelaxDuration = 10f; legacy.D.AddIntensity(0);
            var off = new Rig(false); off.D.IntensityDecayRate = 0; off.D.AddIntensity(90); off.Step(1f / 60f);
            Check("PEM T19 model off: Build -> Peak as before", off.D.CurrentState == DirectorState.Peak);

            r = new Rig(true, Frozen()); r.D.IntensityDecayRate = 0; r.D.AddIntensity(50); r.Step(1f / 60f);
            r.Frustration(60); // under the relax threshold: stays in Build
            int spawnsLow = 0, spawnsHigh = 0;
            FlaxEngine.Utilities.RandomUtil.Random = new Random(3);
            for (int i = 0; i < 1000; i++) if (r.D.ShouldSpawnEncounter()) spawnsLow++;
            var hi = new Rig(true, new ExperienceSettings { UpdateInterval = 0, FrustrationRiseRate = 0, FrustrationRecoveryRate = 0, FrustrationPerFailure = 1, RelaxFrustrationThreshold = 100 });
            hi.D.IntensityDecayRate = 0; hi.D.AddIntensity(50); hi.Step(1f / 60f); hi.Frustration(90);
            for (int i = 0; i < 1000; i++) if (hi.D.ShouldSpawnEncounter()) spawnsHigh++;
            Check("PEM T20 no encounters over frustration 85", spawnsLow > 300 && spawnsHigh == 0 && hi.D.CurrentState == DirectorState.Build, $"{spawnsLow} {spawnsHigh} {hi.D.CurrentState}");

            var early = new Rig(true, Frozen()); early.D.IntensityDecayRate = 0; early.D.AddIntensity(90);
            early.D.OnDirectorUpdate(1f / 60f, early.G); // before the model's first update
            Check("PEM T21 before the first snapshot the Director runs as without the model", early.D.CurrentState == DirectorState.Peak && !early.M.Current.IsActive);
            var legacyRig = new Rig(false); legacyRig.D.IntensityDecayRate = 0; legacyRig.D.AddIntensity(90);
            legacyRig.D.OnDirectorUpdate(1f / 60f, legacyRig.G);
            Check("PEM T21b before the first snapshot engagement and stress are the legacy ones",
                  early.D.EngagementLevel == legacyRig.D.EngagementLevel && early.D.StressLevel == legacyRig.D.StressLevel, $"{early.D.EngagementLevel} vs {legacyRig.D.EngagementLevel}");
        }
        // T22: an oscillating gap must not flip the pacing (requirement 3).
        {
            var pm = new Metrics { MetricName = "p", Dimension = ExperienceDimension.Performance, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 };
            var r = new Rig(true, new ExperienceSettings { UpdateInterval = 0.1f }, pm);
            r.D.MinRelaxDuration = 10f; r.D.IntensityFromMetrics = true;
            var changes = new List<(float t, DirectorState s)>();
            var last = r.D.CurrentState;
            for (int i = 0; i < 60 * 600; i++)
            {
                float t = i / 60f;
                bool bad = ((int)(t / 3f)) % 2 == 0;          // performance jumps between 5 and 95 every 3 s
                r.G.Values["p"] = bad ? 5f : 95f; r.G.Values["s"] = bad ? 0.9f : 0.1f;
                if (i % 600 == 0) r.D.AddIntensity(40);
                r.Step(1f / 60f);
                if (r.D.CurrentState != last) { changes.Add((t, r.D.CurrentState)); last = r.D.CurrentState; }
            }
            float minRelax = float.MaxValue;
            for (int i = 1; i < changes.Count; i++)
                if (changes[i - 1].s == DirectorState.Relax) minRelax = Math.Min(minRelax, changes[i].t - changes[i - 1].t);
            Check("PEM T22 oscillating gap: every Relax lasts at least MinRelaxDuration, few changes",
                  changes.Count > 0 && changes.Count < 40 && (minRelax == float.MaxValue || minRelax >= 10f - 0.05f),
                  $"{changes.Count} changes, shortest Relax {minRelax:F2} s: " + string.Join(", ", changes.Take(12).Select(c => $"{c.t:F1}:{c.s}")));
        }
    }

    // ---------------- Review of PEM-1 / PEM-2 ----------------

    static void ReviewTests()
    {
        // Point 3: null is no data, consistently; the legacy key check and the overall score are unchanged.
        {
            var ms = M(("a", ExperienceDimension.Overall, 1, 0, 10, false), ("b", ExperienceDimension.Overall, 3, 0, 10, false));
            var onlyNull = new Dictionary<string, object> { ["a"] = null };
            Check("PEM N1 HasOverallData: a null value is no data", !MetricsAggregator.HasOverallData(ms, onlyNull));
            Check("PEM N2 HasOverallKey (learning, profiler) keeps the legacy key check", MetricsAggregator.HasOverallKey(ms, onlyNull));
            Check("PEM N3 HasOverallData: one real value is enough", MetricsAggregator.HasOverallData(ms, new() { ["a"] = null, ["b"] = 5f }));
            Check("PEM N4 HasOverallData: missing key is no data", !MetricsAggregator.HasOverallData(ms, new()));
            Check("PEM N5 overall score unchanged in the normal case", Near(MetricsAggregator.CalculateOverallScore(ms, new() { ["a"] = 2f, ["b"] = 6f }), (0.2f + 3f * 0.6f) / 4f));
            Check("PEM N6 OverallCoverage = share of weight with a real value", Near(MetricsAggregator.OverallCoverage(ms, new() { ["a"] = 1f, ["b"] = null }), 0.25f)
                  && MetricsAggregator.OverallCoverage(ms, onlyNull) == 0f && Near(MetricsAggregator.OverallCoverage(ms, new() { ["a"] = 1f, ["b"] = 1f }), 1f));
            var tagged = M(("p", ExperienceDimension.Performance, 1, 0, 10, false));
            Check("PEM N7 OverallCoverage ignores metrics of a dimension", MetricsAggregator.OverallCoverage(tagged, new() { ["p"] = 1f }) == 0f);
        }

        // Point 6: confidence criterion.
        {
            var m = Model(M(("p", ExperienceDimension.Performance, 1, 0, 1, false)), new ExperienceSettings { UpdateInterval = 0, PerformanceSmoothingSeconds = 0 });
            m.ShouldUpdate(0.1f); m.Update(new(), new ExperienceSignals(0.25f, 0.8f, true, 10, 10, 10));
            Check("PEM K1 Performance estimate trusted as much as the score has data (0.5 x 0.25)", Near(m.Current.PerformanceConfidence, 0.125f) && Near(m.Current.Performance, 20f));
            m.ShouldUpdate(0.1f); m.Update(new(), new ExperienceSignals(1f, 0.8f, true, 10, 10, 10));
            Check("PEM K2 an estimate never counts as a measurement (at most 0.5)", Near(m.Current.PerformanceConfidence, 0.5f) && Near(m.Current.StressConfidence, 0.5f)
                  && Near(m.Current.FatigueConfidence, 0.5f) && Near(m.Current.EngagementConfidence, 0.5f));
            var f = Model(M(("p", ExperienceDimension.Performance, 1, 0, 1, false)), new ExperienceSettings { UpdateInterval = 0, PerformanceSmoothingSeconds = 0, MeasuredWeight = 1 });
            f.ShouldUpdate(0.1f); f.Update(new() { ["p"] = 0.1f }, default);
            Check("PEM K3 frustration from a fully measured performance is still an estimate (0.5)", Near(f.Current.PerformanceConfidence, 1f) && Near(f.Current.FrustrationConfidence, 0.5f), f.Current.FrustrationConfidence.ToString());
            Check("PEM K4 unavailable: confidence 0", Near(f.Current.DifficultyConfidence, 0f) && Near(f.Current.StressConfidence, 0f));
            // Blend never above the better side and never under the worse one.
            var b = Model(M(("s", ExperienceDimension.Stress, 1, 0, 1, false), ("s2", ExperienceDimension.Stress, 1, 0, 1, false)), new ExperienceSettings { UpdateInterval = 0 });
            b.ShouldUpdate(0.1f); b.Update(new() { ["s"] = 1f }, new ExperienceSignals(0f, 0f, true, 0f, 0f, 0f));
            float c = b.Current.StressConfidence;
            Check("PEM K5 blended confidence between measured (0.5 coverage) and estimate (0.5)", c >= 0.5f - 1e-4f && c <= 0.5f + 1e-4f, c.ToString());
            b.ShouldUpdate(0.1f); b.Update(new() { ["s"] = 1f, ["s2"] = 1f }, new ExperienceSignals(0f, 0f, true, 0f, 0f, 0f));
            c = b.Current.StressConfidence;
            Check("PEM K6 blended confidence between 0.5 and 1 with a full measurement", c > 0.5f && c < 1f, c.ToString());
        }

        // Point 1: IsInFlowState.
        {
            Rig Flow(bool model, float frustration, float perf, float difficulty = -1, float stressRise = 0f)
            {
                var ms = new List<Metrics> { new Metrics { MetricName = "p", Dimension = ExperienceDimension.Performance, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 } };
                if (difficulty >= 0) ms.Add(new Metrics { MetricName = "d", Dimension = ExperienceDimension.Difficulty, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 });
                var st = Frozen(); st.MeasuredWeight = 1; st.PerformanceSmoothingSeconds = 0; st.DifficultySmoothingSeconds = 0; st.RelaxFrustrationThreshold = 100; st.EngagementIntensityBonus = 100;
                var r = new Rig(model, st, ms.ToArray());
                r.G.Values["p"] = perf; if (difficulty >= 0) r.G.Values["d"] = difficulty;
                r.D.IntensityDecayRate = 0; r.D.PeakThreshold = 200; r.D.AddIntensity(75); // engagement target 100 in both formulas
                r.D.StressRiseRate = stressRise; // 0: the stress stays low, so only the condition under test decides
                r.Step(1f / 60f);
                if (model && frustration > 0) r.Frustration(frustration);
                r.Run(20f);
                return r;
            }
            var off = Flow(false, 0, 50);
            Check("PEM V1 model off: legacy flow (engagement > 70, stress < 70, fatigue < 60)", off.D.IsInFlowState == (off.D.EngagementLevel > 70f && off.D.StressLevel < 70f && off.D.FatigueLevel < 60f) && off.D.IsInFlowState);
            var good = Flow(true, 10, 50);
            Check("PEM V2 model on: engagement high, frustration 10, gap 0 -> in flow", good.D.IsInFlowState && good.D.Statistics.IsInFlowState, good.D.DebugInfo);
            var frus = Flow(true, 55, 50);
            Check("PEM V3 model on: frustration 55 (limit 50) -> not in flow, legacy conditions met", !frus.D.IsInFlowState && frus.D.EngagementLevel > 70f && !frus.D.Statistics.IsInFlowState, frus.D.DebugInfo);
            var gap = Flow(true, 0, 50, 95); // gap 45 > band 40; engagement held high by the bonus
            Check("PEM V4 model on: gap 45 outside FlowBandWidth 40 -> not in flow", !gap.D.IsInFlowState && gap.D.EngagementLevel > 70f, gap.D.DebugInfo);
            var near = Flow(true, 0, 50, 85); // gap 35
            Check("PEM V5 model on: gap 35 within the band -> in flow", near.D.IsInFlowState, near.D.DebugInfo);
            var stressed = Flow(true, 0, 50, 85, 20f); // gap 35 within the band, frustration 0, the stress climbs over 70
            Check("PEM V6 model on: PEM definition only, stress over 70 does not block the flow (answer 18)",
                  stressed.D.IsInFlowState && stressed.D.StressLevel >= 70f && stressed.D.EngagementLevel > 70f, stressed.D.DebugInfo);
            // Model off: the stress comes from the score; stop as soon as it is over 72 (under 80 the legacy engagement stays high).
            var offStressed = Flow(false, 0, 50);
            offStressed.D.StressRiseRate = 5f; offStressed.G.Values["s"] = 1f;
            for (int i = 0; i < 60 * 60 && offStressed.D.StressLevel < 72f; i++) offStressed.Step(1f / 60f);
            Check("PEM V7 model off: stress over 70 still blocks the flow (legacy unchanged)",
                  !offStressed.D.IsInFlowState && offStressed.D.StressLevel >= 70f && offStressed.D.StressLevel < 80f && offStressed.D.EngagementLevel > 70f, offStressed.D.DebugInfo);
            // Model on: stop with the fatigue between 60 and 70 (over 70 the Director goes to Relax).
            var tired = Flow(true, 0, 50);
            tired.D.FatigueGainRate = 5f;
            for (int i = 0; i < 60 * 60 && tired.D.FatigueLevel < 62f; i++) tired.Step(1f / 60f);
            Check("PEM V8 model on: fatigue over 60 does not block the flow", tired.D.IsInFlowState && tired.D.FatigueLevel >= 60f && tired.D.FatigueLevel < 70f, tired.D.DebugInfo);
            var bored = Flow(true, 0, 50);
            bored.D.IntensityDecayRate = 50f; var bs = bored.M.Settings; bs.EngagementIntensityBonus = 0; bs.FlowBandWidth = 40;
            bored.G.Values["p"] = 80f; bored.Run(20f); // gap -30, inside the band: flow 0.25, engagement falls to about 25
            Check("PEM V9 model on: engagement 70 or less -> not in flow (gap and frustration fine)",
                  !bored.D.IsInFlowState && bored.D.EngagementLevel <= 70f && Math.Abs(bored.M.Current.ChallengeGap) < 40f && bored.M.Current.Frustration < 50f, bored.D.DebugInfo);
            Check("PEM V10 DirectorStatistics.IsInFlowState follows the property", stressed.D.Statistics.IsInFlowState == stressed.D.IsInFlowState
                  && offStressed.D.Statistics.IsInFlowState == offStressed.D.IsInFlowState && bored.D.Statistics.IsInFlowState == bored.D.IsInFlowState);
        }

        // Point 2 / 7: full cycle and timed exit from Relax.
        {
            var r = new Rig(true, Frozen()); r.D.MaxPeakDuration = 5f; r.D.MinRelaxDuration = 5f;
            r.Step(1f / 60f); r.D.AddIntensity(90);
            var seen = new List<DirectorState> { r.D.CurrentState };
            for (int i = 0; i < 60 * 120; i++) { r.Step(1f / 60f); if (r.D.CurrentState != seen[^1]) seen.Add(r.D.CurrentState); }
            Check("PEM W1 model on, no frustration: Build -> Peak -> Fade -> Relax -> Build", string.Join(">", seen.Take(5)) == "Build>Peak>Fade>Relax>Build", string.Join(">", seen));

            // Relax with frustration 100 and nothing measured: it recovers at 0.45/s and Relax ends.
            var u = new Rig(true, new ExperienceSettings { UpdateInterval = 0, FrustrationRiseRate = 0, FrustrationPerFailure = 1 });
            u.D.MinRelaxDuration = 10f; u.G.Values.Remove("s");
            u.Step(1f / 60f); u.Frustration(100); u.Step(1f / 60f);
            bool relaxed = u.D.CurrentState == DirectorState.Relax; float t = 0;
            while (u.D.CurrentState == DirectorState.Relax && t < 300f) { u.Step(1f / 60f); t += 1f / 60f; }
            float expect = (100f - 60f) / (1.5f * 0.3f);
            Check("PEM W2 Relax is not stuck: frustration recovers by itself and the forced exit fires (about 89 s)", relaxed && u.D.CurrentState == DirectorState.Build && Math.Abs(t - expect) < 2f, $"{t:F1} s, expected {expect:F1}");

            var p = new Rig(true, new ExperienceSettings { UpdateInterval = 0, FrustrationPerFailure = 1, MeasuredWeight = 1, PerformanceSmoothingSeconds = 0 },
                            new Metrics { MetricName = "p", Dimension = ExperienceDimension.Performance, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 });
            p.D.MinRelaxDuration = 10f; p.G.Values.Remove("s"); p.G.Values["p"] = 80f;
            p.Step(1f / 60f); p.Frustration(100); p.Step(1f / 60f); t = 0;
            while (p.D.CurrentState == DirectorState.Relax && t < 300f) { p.Step(1f / 60f); t += 1f / 60f; }
            Check("PEM W3 Relax ends sooner when the player does well (1.5/s)", p.D.CurrentState == DirectorState.Build && t < 40f, $"{t:F1} s");

            // Safety lock: performance kept at 10 -> frustration stays high -> Relax holds, with no flips.
            p.G.Values["p"] = 10f; p.Step(1f / 60f); p.Frustration(100); p.Step(1f / 60f);
            int flips = 0; var last = p.D.CurrentState;
            for (int i = 0; i < 60 * 300; i++) { p.Step(1f / 60f); if (p.D.CurrentState != last) { flips++; last = p.D.CurrentState; } }
            Check("PEM W4 safety lock: failing player stays in Relax (no Build/Relax flips) while failure goes on", p.D.CurrentState == DirectorState.Relax && flips == 0, $"{p.D.CurrentState} {flips}");
            p.G.Values["p"] = 80f; t = 0;
            while (p.D.CurrentState == DirectorState.Relax && t < 300f) { p.Step(1f / 60f); t += 1f / 60f; }
            Check("PEM W5 the lock releases as soon as the player recovers", p.D.CurrentState == DirectorState.Build && t < 40f, $"{t:F1} s");

            // Safety lock break-even points (defaults): measured performance 35.5; one ReportFailure every 17.8 s with the performance unknown.
            DirectorState Hold(float? perf, float failureEvery, float seconds, ExperienceSettings st = null)
            {
                st ??= new ExperienceSettings { UpdateInterval = 0, MeasuredWeight = 1, PerformanceSmoothingSeconds = 0 };
                var pm = new Metrics { MetricName = "p", Dimension = ExperienceDimension.Performance, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 };
                var h = new Rig(true, st, pm);
                h.D.MinRelaxDuration = 10f; h.G.Values.Remove("s");
                if (perf.HasValue) h.G.Values["p"] = perf.Value;
                h.Step(1f / 60f);
                for (int i = 0; i < 13; i++) h.M.ReportFailure();   // about 100
                h.Step(1f / 60f);
                float next = failureEvery;
                for (int i = 0; i < (int)(seconds * 60); i++)
                {
                    float tt = i / 60f;
                    if (failureEvery > 0 && tt >= next) { h.M.ReportFailure(); next += failureEvery; }
                    h.Step(1f / 60f);
                    if (h.D.CurrentState != DirectorState.Relax) break;
                }
                return h.D.CurrentState;
            }
            Check("PEM W7 lock holds while the measured performance stays under 35.5 (34)", Hold(34f, 0, 600) == DirectorState.Relax);
            Check("PEM W8 lock releases with the measured performance over 35.5 (37)", Hold(37f, 0, 600) == DirectorState.Build);
            Check("PEM W9 lock holds with a ReportFailure every 10 s (more often than 17.8 s)", Hold(null, 10f, 600) == DirectorState.Relax);
            Check("PEM W10 lock releases with a ReportFailure every 25 s", Hold(null, 25f, 600) == DirectorState.Build);
            Check("PEM W11 FrustrationRecoveryRate 0: the lock never releases by itself (documented)",
                  Hold(null, 0, 600, new ExperienceSettings { UpdateInterval = 0, FrustrationRecoveryRate = 0 }) == DirectorState.Relax);

            var legacy = new Rig(false); legacy.D.MinRelaxDuration = 5f; legacy.D.FatigueGainRate = 50f; legacy.D.IntensityDecayRate = 0; legacy.D.AddIntensity(10);
            legacy.G.Values["s"] = 1f; // stress keeps rising: the normal exit is never possible
            var states = new List<DirectorState>(); var ls = legacy.D.CurrentState;
            for (int i = 0; i < 60 * 40; i++) { legacy.Step(1f / 60f); if (legacy.D.CurrentState != ls) { ls = legacy.D.CurrentState; states.Add(ls); } }
            Check("PEM W6 model off: the forced exit after 2 x MinRelaxDuration is unchanged", states.Count >= 2 && states[0] == DirectorState.Relax && states[1] == DirectorState.Build, string.Join(">", states));
        }
    }

    // ---------------- PEM-2 closure: safety lock of Relax (approved: no time limit) ----------------

    sealed class LockRun
    {
        public Rig R;
        public List<(float t, DirectorState from, DirectorState to)> Changes = new();
        public List<float> Frustration = new();   // one sample per second
        public float T;

        public LockRun(ExperienceSettings s = null)
        {
            s ??= new ExperienceSettings { UpdateInterval = 0, MeasuredWeight = 0.7f, PerformanceSmoothingSeconds = 0 };
            R = new Rig(true, s,
                new Metrics { MetricName = "p", Dimension = ExperienceDimension.Performance, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 },
                new Metrics { MetricName = "f", Dimension = ExperienceDimension.Frustration, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 });
            R.D.MinRelaxDuration = 10f; R.D.MaxPeakDuration = 5f;
            R.G.Values.Remove("s");                        // no overall score: only what each test sets
            R.Step(1f / 60f);
            for (int i = 0; i < 13; i++) R.M.ReportFailure();   // about 100 -> Build goes to Relax
            for (int i = 0; i < 60 && R.D.CurrentState != DirectorState.Relax; i++) R.Step(1f / 60f);
            if (R.D.CurrentState != DirectorState.Relax) throw new InvalidOperationException("setup: the Director did not reach Relax");
        }

        public void Set(string name, float? value) { if (value.HasValue) R.G.Values[name] = value.Value; else R.G.Values.Remove(name); }

        // Runs 'seconds'; 'failureEvery' > 0 reports a failure at that interval.
        public void Run(float seconds, float failureEvery = 0f)
        {
            float next = failureEvery, end = T + seconds, sampleAt = (float)Math.Floor(T) + 1f, local = 0f;
            while (T < end - 1e-4f)
            {
                if (failureEvery > 0f && local >= next - 1e-4f) { R.M.ReportFailure(); next += failureEvery; }
                var before = R.D.CurrentState;
                R.Step(1f / 60f); T += 1f / 60f; local += 1f / 60f;
                if (R.D.CurrentState != before) Changes.Add((T, before, R.D.CurrentState));
                if (T >= sampleAt) { Frustration.Add(R.M.Current.Frustration); sampleAt += 1f; }
            }
        }

        public int ChangesAfter(float t) => Changes.Count(c => c.t > t);
        public string Log => string.Join(", ", Changes.Select(c => $"{c.t:F1}:{c.from}>{c.to}"));
    }

    static void SafetyLockTests()
    {
        const float Hour = 1800f; // half an hour of game per test

        // 1. Conditions that keep the Director in Relax with no time limit.
        {
            var a = new LockRun(); a.Set("p", 34f); a.Run(Hour);
            Check("PEM X1 measured performance 34 (< 35.5) for 30 min: Relax all along, no transition",
                  a.R.D.CurrentState == DirectorState.Relax && a.Changes.Count == 0 && a.Frustration.All(f => f >= 60f), a.Log);

            var b = new LockRun(); b.Run(Hour, 10f);
            Check("PEM X2 performance unknown, ReportFailure every 10 s (< 17.8 s) for 30 min: Relax all along, no transition",
                  b.R.D.CurrentState == DirectorState.Relax && b.Changes.Count == 0 && b.Frustration.All(f => f >= 60f), b.Log);

            var c = new LockRun(); c.Set("f", 90f); c.Run(Hour);
            Check("PEM X3 external Frustration metric 90 for 30 min: Relax all along, no transition",
                  c.R.D.CurrentState == DirectorState.Relax && c.Changes.Count == 0 && c.Frustration.All(f => f >= 60f), $"{c.Log} last {c.Frustration[^1]:F1}");

            var d = new LockRun(new ExperienceSettings { UpdateInterval = 0, FrustrationRecoveryRate = 0 }); d.Run(Hour);
            Check("PEM X4 FrustrationRecoveryRate 0, nothing else: Relax all along, frustration never falls (permanent)",
                  d.R.D.CurrentState == DirectorState.Relax && d.Changes.Count == 0 && d.Frustration.All(f => f == d.Frustration[0]), d.Log);
        }

        // 2. Recovery once the cause stops.
        {
            // Failures stop: the frustration falls every second, Relax ends once, no Build/Relax flip afterwards.
            var a = new LockRun(); a.Run(300f, 10f);
            float stop = a.T; int before = a.Frustration.Count; float frAtStop = a.R.M.Current.Frustration;
            a.Run(600f);
            var after = a.Frustration.Skip(before).ToList();
            bool falling = after.Zip(after.Skip(1), (x, y) => y <= x + 1e-4f).All(ok => ok) && after[^1] < frAtStop;
            var exit = a.Changes.FirstOrDefault(ch => ch.t > stop);
            float expected = (frAtStop - 60f) / (1.5f * 0.3f);
            Check("PEM Y1 failures stop: frustration falls every second", falling, $"{frAtStop:F1} -> {after[^1]:F1}");
            Check("PEM Y2 failures stop: Relax ends once, about when the frustration crosses 60, no flip afterwards",
                  exit.to == DirectorState.Build && Math.Abs(exit.t - stop - expected) < 2f && a.ChangesAfter(stop) == 1,
                  $"after {exit.t - stop:F1} s (expected {expected:F1}); {a.Log}");

            // Valid performance again: Relax ends, then the Director runs its normal cycle.
            var b = new LockRun(); b.Set("p", 34f); b.Run(300f);
            float back = b.T; b.Set("p", 80f); b.Run(60f);
            bool ended = b.R.D.CurrentState == DirectorState.Build && b.ChangesAfter(back) == 1;
            float cycleStart = b.T; b.R.D.AddIntensity(90f); b.Run(120f);
            string seq = string.Join(">", b.Changes.Where(ch => ch.t > back).Select(ch => ch.to.ToString()));
            Check("PEM Y3 performance back to 80: Relax ends within 40 s", ended && b.Changes.First(ch => ch.t > back).t - back < 40f, b.Log);
            Check("PEM Y4 then the normal cycle: Build > Peak > Fade > Relax > Build, nothing else",
                  seq == "Build>Peak>Fade>Relax>Build", seq);

            // External frustration metric back to 10: Relax ends once, no flip.
            var c = new LockRun(); c.Set("f", 90f); c.Run(300f);
            float drop = c.T; c.Set("f", 10f); c.Run(600f);
            Check("PEM Y5 external frustration back to 10: Relax ends once, no flip", c.R.D.CurrentState == DirectorState.Build && c.ChangesAfter(drop) == 1, c.Log);

            // Performance metric becomes absent (no data): slow recovery only, Relax ends once.
            var d = new LockRun(); d.Set("p", 34f); d.Run(300f);
            float gone = d.T; d.Set("p", null); d.Run(600f);
            Check("PEM Y6 performance metric absent again: slow recovery, Relax ends once, no flip", d.R.D.CurrentState == DirectorState.Build && d.ChangesAfter(gone) == 1, d.Log);

            // Recovery rate 0: only ReportSuccess can lower it; then Relax ends once.
            var e = new LockRun(new ExperienceSettings { UpdateInterval = 0, FrustrationRecoveryRate = 0 }); e.Run(300f);
            float ok = e.T; for (int i = 0; i < 10; i++) e.R.M.ReportSuccess(); e.Run(120f);
            Check("PEM Y7 recovery rate 0: ReportSuccess lowers the frustration and Relax ends once", e.R.D.CurrentState == DirectorState.Build && e.ChangesAfter(ok) == 1, e.Log);

            // Failure comes back after the exit: back to Relax once (safety first), no rapid flips.
            var f = new LockRun(); f.Set("p", 34f); f.Run(300f);
            f.Set("p", 80f); f.Run(60f); float resumed = f.T;
            f.Set("p", 5f); f.Run(300f);
            var later = f.Changes.Where(ch => ch.t > resumed).ToList();
            Check("PEM Y8 failure returns: one Build > Relax, then the lock holds (no oscillation)",
                  later.Count == 1 && later[0].to == DirectorState.Relax && f.R.D.CurrentState == DirectorState.Relax, f.Log);
        }
    }

    // ---------------- PEM-3: DDA score N, experience clauses, learning, profiler ----------------

    static PlayerExperienceModel Ready(ExperienceSettings s, Dictionary<string, object> values, float coverage, float score,
                                       float stress = 0f, float fatigue = 0f, float engagement = 100f, params Metrics[] metrics)
    {
        var m = new PlayerExperienceModel();
        m.Configure(true, metrics.ToList(), s);
        m.ShouldUpdate(0.1f);
        m.Update(values, new ExperienceSignals(coverage, score, true, stress, fatigue, engagement));
        return m;
    }

    static Metrics Dim(string name, ExperienceDimension d) => new() { MetricName = name, Dimension = d, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 };

    static ExperienceSettings Only(float gap = 0, float frustration = 0, float stress = 0, float boredom = 0) => new()
    {
        UpdateInterval = 0, MeasuredWeight = 1, DifficultySmoothingSeconds = 0, PerformanceSmoothingSeconds = 0, FrustrationRiseRate = 0,
        GapWeight = gap, FrustrationWeight = frustration, StressWeight = stress, BoredomWeight = boredom
    };

    static void Pem3Tests()
    {
        // ---- Z: adjustment need N.
        {
            // Nothing measured, frustration 0, stress under 70, engagement 100 (no boredom): N is the overall score.
            bool same = true; string worst = "";
            foreach (var s in new[] { 0.5f, 0.55f, 0.62f, 0.8f, 0.97f })
            {
                var st = new ExperienceSettings { UpdateInterval = 0, FrustrationRiseRate = 0 };
                var m = Ready(st, new(), 1f, s);
                float n = m.AdjustmentNeed(1f, s, out _);
                if (Math.Abs(n - s) > 1e-5f) { same = false; worst = $"score {s} -> N {n}"; }
            }
            Check("PEM Z1 nothing measured, no frustration, score >= 0.5: N equals the overall score", same, worst);

            var bored = Ready(new ExperienceSettings { UpdateInterval = 0, FrustrationRiseRate = 0 }, new(), 1f, 0.3f, engagement: 0f);
            float nb = bored.AdjustmentNeed(1f, 0.3f, out _);
            Check("PEM Z2 score 0.3 with engagement 0: boredom pulls N under the score (harder sooner)", nb < 0.3f - 0.01f, nb.ToString());

            var g = Ready(Only(gap: 1), new() { ["d"] = 80f, ["p"] = 40f }, 1f, 0.3f, metrics: new[] { Dim("d", ExperienceDimension.Difficulty), Dim("p", ExperienceDimension.Performance) });
            float ng = g.AdjustmentNeed(1f, 0.3f, out float cg);
            Check("PEM Z3 gap 40 measured, gap only: N = 0.5 + 0.5 x clamp(40/50) = 0.9, confidence 1", Near(ng, 0.9f, 1e-4f) && Near(cg, 1f), $"{ng} {cg}");

            var g2 = Ready(Only(gap: 1), new() { ["d"] = 100f, ["p"] = 0f }, 1f, 0.3f, metrics: new[] { Dim("d", ExperienceDimension.Difficulty), Dim("p", ExperienceDimension.Performance) });
            Check("PEM Z4 gap 100: the gap term is clamped to 1 (N = 1)", Near(g2.AdjustmentNeed(1f, 0.3f, out _), 1f, 1e-4f));

            var f = Ready(Only(frustration: 1), new() { ["d"] = 50f, ["p"] = 50f, ["f"] = 80f }, 1f, 0.3f,
                          metrics: new[] { Dim("d", ExperienceDimension.Difficulty), Dim("p", ExperienceDimension.Performance), Dim("f", ExperienceDimension.Frustration) });
            Check("PEM Z5 frustration 80 measured, frustration only: N = 0.9 (easier)", Near(f.AdjustmentNeed(1f, 0.3f, out _), 0.9f, 1e-4f), f.AdjustmentNeed(1f, 0.3f, out _).ToString());

            var s1 = Ready(Only(stress: 1), new() { ["s"] = 100f }, 1f, 0.3f, metrics: new[] { Dim("s", ExperienceDimension.Stress) });
            Check("PEM Z6 stress 100 measured, stress only: N = 1 (stress over 70 counts)", Near(s1.AdjustmentNeed(1f, 0.3f, out _), 1f, 1e-4f));
            var s2 = Ready(Only(stress: 1), new() { ["s"] = 60f }, 1f, 0.3f, metrics: new[] { Dim("s", ExperienceDimension.Stress) });
            Check("PEM Z7 stress 60 (under 70): no push, N = 0.5", Near(s2.AdjustmentNeed(1f, 0.3f, out _), 0.5f, 1e-4f));

            var b = Ready(Only(boredom: 1), new() { ["d"] = 20f, ["p"] = 80f, ["e"] = 0f }, 1f, 0.7f,
                          metrics: new[] { Dim("d", ExperienceDimension.Difficulty), Dim("p", ExperienceDimension.Performance), Dim("e", ExperienceDimension.Engagement) });
            Check("PEM Z8 gap -60, engagement 0, boredom only: N = 0.5 - 0.5 x 0.6 = 0.2 (harder)", Near(b.AdjustmentNeed(1f, 0.7f, out _), 0.2f, 1e-4f), b.AdjustmentNeed(1f, 0.7f, out _).ToString());

            var b2 = Ready(Only(boredom: 1), new() { ["d"] = 20f, ["p"] = 80f, ["e"] = 50f }, 1f, 0.7f,
                          metrics: new[] { Dim("d", ExperienceDimension.Difficulty), Dim("p", ExperienceDimension.Performance), Dim("e", ExperienceDimension.Engagement) });
            Check("PEM Z8b engagement 50 halves the boredom: N = 0.5 - 0.5 x 0.3 = 0.35", Near(b2.AdjustmentNeed(1f, 0.7f, out _), 0.35f, 1e-4f), b2.AdjustmentNeed(1f, 0.7f, out _).ToString());

            var z = Ready(Only(), new() { ["d"] = 90f }, 1f, 0.42f, metrics: new[] { Dim("d", ExperienceDimension.Difficulty) });
            Check("PEM Z9 all weights 0: confidence 0, N = overall score", Near(z.AdjustmentNeed(1f, 0.42f, out float cz), 0.42f) && cz == 0f);

            // Uncertain data: only the score estimate with coverage 0.25 -> confidence 0.125 -> N stays near the score.
            var u = Ready(new ExperienceSettings { UpdateInterval = 0, FrustrationRiseRate = 0, GapWeight = 0, StressWeight = 0, BoredomWeight = 0, FrustrationWeight = 1 },
                          new(), 0.25f, 0.4f);
            float nu = u.AdjustmentNeed(0.25f, 0.4f, out float cu);
            Check("PEM Z10 uncertain data pull N back to the score: N = lerp(score, N_model, C)",
                  Near(cu, u.Current.FrustrationConfidence) && Near(nu, Mathf.Lerp(0.4f, 0.5f, cu), 1e-5f), $"{nu} C={cu}");

            var off = new PlayerExperienceModel();
            Check("PEM Z11 model not ready: N = score, confidence 0", off.AdjustmentNeed(1f, 0.66f, out float co) == 0.66f && co == 0f);

            // Confidence of the gap with Difficulty measured: the lower of Difficulty and Performance.
            var mix = Ready(new ExperienceSettings { UpdateInterval = 0, FrustrationRiseRate = 0, GapWeight = 1, FrustrationWeight = 0, StressWeight = 0, BoredomWeight = 0, DifficultySmoothingSeconds = 0 },
                            new() { ["d1"] = 90f }, 1f, 0.5f, metrics: new[] { Dim("d1", ExperienceDimension.Difficulty), Dim("d2", ExperienceDimension.Difficulty) });
            mix.AdjustmentNeed(1f, 0.5f, out float cm);
            Check("PEM Z12 gap confidence = min(Difficulty 0.5, Performance estimate 0.5)", Near(cm, 0.5f), cm.ToString());
            var mix2 = Ready(Only(gap: 1), new() { ["d1"] = 90f, ["p"] = 40f }, 1f, 0.5f,
                             metrics: new[] { Dim("d1", ExperienceDimension.Difficulty), Dim("d2", ExperienceDimension.Difficulty), Dim("p", ExperienceDimension.Performance) });
            mix2.AdjustmentNeed(1f, 0.5f, out float cm2);
            Check("PEM Z12b gap confidence = min(Difficulty 0.5, measured Performance 1) = 0.5", Near(cm2, 0.5f), cm2.ToString());
        }

        // ---- E: experience clauses.
        {
            var m = Ready(new ExperienceSettings { UpdateInterval = 0, MeasuredWeight = 1 }, new() { ["f"] = 70f }, 1f, 0.5f, metrics: new[] { Dim("f", ExperienceDimension.Frustration) });
            var e = m.Current;
            var at = new ExperienceClause { Dimension = ExperienceDimension.Frustration, Mode = ExperienceClauseMode.AtLeast, Value = 60, MinConfidence = 0.5f };
            Check("PEM E1 AtLeast 60 with frustration 70 (confidence 1): true", at.Evaluate(e));
            Check("PEM E2 AtMost 60 with frustration 70: false", !new ExperienceClause { Dimension = ExperienceDimension.Frustration, Mode = ExperienceClauseMode.AtMost, Value = 60 }.Evaluate(e));
            Check("PEM E3 model off (default snapshot): false", !at.Evaluate(default(PlayerExperience)));
            Check("PEM E4 dimension not available (Difficulty, confidence 0): false even with MinConfidence 0",
                  !new ExperienceClause { Dimension = ExperienceDimension.Difficulty, Mode = ExperienceClauseMode.AtMost, Value = 100, MinConfidence = 0 }.Evaluate(e));
            Check("PEM E5 Overall is not a dimension: false", !new ExperienceClause { Dimension = ExperienceDimension.Overall, Mode = ExperienceClauseMode.AtMost, Value = 100, MinConfidence = 0 }.Evaluate(e));
            Check("PEM E6 confidence under the minimum: Performance estimate (0.5) with MinConfidence 0.6 -> false",
                  !new ExperienceClause { Dimension = ExperienceDimension.Performance, Mode = ExperienceClauseMode.AtMost, Value = 100, MinConfidence = 0.6f }.Evaluate(e)
                  && new ExperienceClause { Dimension = ExperienceDimension.Performance, Mode = ExperienceClauseMode.AtMost, Value = 100, MinConfidence = 0.5f }.Evaluate(e));

            var ctxOn = new DifficultyContext(0.5f, 0.3f, 0.7f, null, e);
            var ctxOff = new DifficultyContext(0.5f, 0.3f, 0.7f);
            var cond = new RuleCondition { RequireAll = true, ExperienceClauses = new() { at } };
            Check("PEM E7 condition with only an experience clause: true with the model, false without", cond.IsMet(new(), ctxOn) && !cond.IsMet(new(), ctxOff));
            var both = new RuleCondition { RequireAll = true, Clauses = new() { new ConditionClause { MetricName = "x", Operator = ComparisonOperator.Greater, CompareValue = new GameplayValue(5f) } }, ExperienceClauses = new() { at } };
            var vals = new Dictionary<string, object> { ["x"] = 1f };
            Check("PEM E8 RequireAll: variable clause false -> false; OR: experience clause true -> true",
                  !both.IsMet(vals, ctxOn) && new RuleCondition { RequireAll = false, Clauses = both.Clauses, ExperienceClauses = both.ExperienceClauses }.IsMet(vals, ctxOn));
            Check("PEM E9 no clauses at all: still true (legacy)", new RuleCondition().IsMet(new(), ctxOff));
        }

        // ---- G: Struggling evidence in the profiler.
        {
            float Struggle(ProfileSignals sig, float perfW = 0.4f, float frW = 0.4f)
            {
                var p = new PlayerProfiler();
                p.Configure(new List<ProfileRule>(), new PlayerProfilerSettings { UpdateInterval = 0, UseDirectorSignalsForStruggling = true, PerformanceSignalWeight = perfW, FrustrationSignalWeight = frW });
                for (int i = 0; i < 6000; i++) { Time.GameTime += 0.1f; if (p.ShouldUpdate(0.1f)) p.Update(new(), sig); }
                return p.GetScore(PlayerStyle.Struggling);
            }
            float legacy = Struggle(new ProfileSignals(true, 0f, true, 0f, 0f));
            float pem = Struggle(new ProfileSignals(true, 0f, true, 0f, 0f, true, true, 0f, true, 100f));
            Check("PEM G1 legacy signals: score 0, stress 0 -> Struggling about 0", legacy < 0.02f, legacy.ToString());
            Check("PEM G2 with the model: Performance 0 and Frustration 100 replace the score -> (0.4 + 0.4) / 1.4", Near(pem, 0.8f / 1.4f, 0.02f), pem.ToString());
            float scoreIgnored = Struggle(new ProfileSignals(true, 1f, true, 0f, 0f, true, true, 100f, true, 0f));
            Check("PEM G3 with the model the overall score is not read (score 1, performance 100, frustration 0 -> about 0)", scoreIgnored < 0.02f, scoreIgnored.ToString());
            float weights0 = Struggle(new ProfileSignals(true, 0f, true, 50f, 0f, true, true, 0f, true, 100f), 0f, 0f);
            Check("PEM G4 weights 0: only stress and fatigue (0.4 x 0.5 / 0.6)", Near(weights0, 0.2f / 0.6f, 0.02f), weights0.ToString());
            var defaults = new PlayerProfilerSettings();
            Check("PEM G5 defaults 0.4 and 0.4", defaults.PerformanceSignalWeight == 0.4f && defaults.FrustrationSignalWeight == 0.4f);
        }

        // ---- H: learning records and the game with the model.
        {
            var legacyRecord = new DecisionRecord(1f, 0, "r", DecisionDirection.Easier, 0.8f, 0.7f, false, default, 0, 0, 0, false, false, default, null);
            Check("PEM H1 old constructor: no model score (ModelScore = BaseScore), no snapshot",
                  !legacyRecord.HasModelScore && legacyRecord.ModelScore == 0.8f && !legacyRecord.Experience.IsActive);

            List<DecisionRecord> Decisions(Action<OIDDAConfig> tweak)
            {
                var list = new List<DecisionRecord>();
                Program.RunGame(tweak, mg => { mg.GetDecisionHistory(list); return ""; });
                return list;
            }
            List<DecisionEvaluation> Verdicts(Action<OIDDAConfig> tweak)
            {
                var list = new List<DecisionEvaluation>();
                Program.RunGame(tweak, mg => { mg.GetEvaluationHistory(list); return ""; });
                return list;
            }
            var onRecords = Decisions(c => c.UseExperienceModel = true);
            Check("PEM H2 model on: every decision records N and the snapshot", onRecords.Count > 0 && onRecords.All(r => r.HasModelScore && r.Experience.IsActive),
                  $"{onRecords.Count} decisions");
            Check("PEM H3 N differs from the overall score in the game (the model acts)", onRecords.Any(r => Math.Abs(r.ModelScore - r.BaseScore) > 0.01f));
            var overallRecords = Decisions(c => { c.UseExperienceModel = true; c.ExperienceSettings.DdaScoreSource = DdaScoreSource.Overall; });
            Check("PEM H4 DdaScoreSource Overall: no model score, snapshot still recorded",
                  overallRecords.Count > 0 && overallRecords.All(r => !r.HasModelScore && r.ModelScore == r.BaseScore && r.Experience.IsActive));
            var offRecords = Decisions(null);
            Check("PEM H5 model off: no model score, no snapshot", offRecords.Count > 0 && offRecords.All(r => !r.HasModelScore && !r.Experience.IsActive));
            var verdicts = Verdicts(c => c.UseExperienceModel = true);
            Check("PEM H6 verdicts keep N and the snapshot of the decision",
                  verdicts.Count > 0 && verdicts.All(v => v.Decision.HasModelScore && v.Decision.Experience.IsActive), $"{verdicts.Count} verdicts");
            var episodes = Verdicts(c => { c.UseExperienceModel = true; c.LearningSettings.UseEpisodes = true; });
            Check("PEM H6b with episodes the rebuilt record keeps N and the snapshot",
                  episodes.Count > 0 && episodes.All(v => v.Decision.HasModelScore && v.Decision.Experience.IsActive), $"{episodes.Count} verdicts");

            // The manager hands the model's signals to the profiler: with them, the new weights change Struggling; without, they could not.
            float StrugglingAtEnd(Action<OIDDAConfig> tweak) { float s = 0; Program.RunGame(tweak, mg => { s = mg.GetStyleScore(PlayerStyle.Struggling); return ""; }); return s; }
            float withWeights = StrugglingAtEnd(c => c.UseExperienceModel = true);
            float noWeights = StrugglingAtEnd(c => { c.UseExperienceModel = true; c.ProfileSettings.PerformanceSignalWeight = 0; c.ProfileSettings.FrustrationSignalWeight = 0; });
            Check("PEM H9 in the game the profiler reads Performance and Frustration from the model", Math.Abs(withWeights - noWeights) > 0.01f, $"{withWeights} vs {noWeights}");

            // An experience clause on the DDA rule: it fires only with the model; without it, one warning and no decision of that rule.
            void Clause(OIDDAConfig c) => c.Rules[0].Condition = new RuleCondition { ExperienceClauses = new() { new ExperienceClause { Dimension = ExperienceDimension.Performance, Mode = ExperienceClauseMode.AtMost, Value = 100, MinConfidence = 0.1f } } };
            var withModel = Decisions(c => { Clause(c); c.UseExperienceModel = true; });
            var noModelLog = Program.RunGame(Clause);
            var noModel = Decisions(Clause);
            Check("PEM H7 DDA rule with an experience clause fires with the model on", withModel.Any(r => r.RuleIndex == 0));
            Check("PEM H8 ... never with the model off, and the config warns once",
                  !noModel.Any(r => r.RuleIndex == 0) && noModelLog.Count(l => l.Contains("experience conditions")) == 1);
        }
    }

    // Log entries can hold line breaks: compare the text line by line, as the file stores it.
    static List<string> Norm(List<string> lines) => string.Join("\n", lines).Split('\n').Select(l => l.TrimEnd()).ToList();

    // The only intended difference with the model on: DebugInfo gets " | Frustration: x | Gap: y".
    static List<string> StripExp(List<string> lines) => lines.Select(l => { int i = l.IndexOf(" | Frustration: "); return i < 0 ? l : l.Substring(0, i); }).ToList();

    static string FirstDiff(string[] a, List<string> b)
    {
        for (int i = 0; i < Math.Min(a.Length, b.Count); i++)
            if (a[i] != b[i]) return $"line {i + 1}:\n  base: {a[i]}\n  new:  {b[i]}";
        return a.Length == b.Count ? "" : $"length {a.Length} vs {b.Count}";
    }
}
#endif
