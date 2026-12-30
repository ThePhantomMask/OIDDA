#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// Phase 1: the skill estimate. The players are simulated from the same Rasch model the estimate uses, with a known skill.
static partial class PemTests
{
    static bool Wins(Random r, float skill, float difficulty, float scale = 15f) => r.NextDouble() < 1.0 / (1.0 + Math.Exp(-(skill - difficulty) / scale));

    static SkillEstimator Est(float scale = 15f, float sigma = 25f, float growth = 3f) { var e = new SkillEstimator(); e.Configure(scale, sigma, growth); return e; }

    static float SkillMean(IEnumerable<float> v) => v.Average();

    static void SkillTests()
    {
        // ---- The estimate against a known skill.
        {
            foreach (var truth in new[] { 25f, 50f, 75f })
            {
                var err = new List<float>(); var abs = new List<float>(); int covered = 0;
                for (int seed = 0; seed < 300; seed++)
                {
                    var r = new Random(seed); var e = Est();
                    for (int i = 0; i < 150; i++) { float d = 10f + 80f * (float)r.NextDouble(); e.AddAttempt(Wins(r, truth, d), d); e.Advance(30); }
                    err.Add(e.Skill - truth); abs.Add(Math.Abs(e.Skill - truth));
                    if (Math.Abs(e.Skill - truth) <= 2f * e.Uncertainty) covered++;
                }
                Console.WriteLine($"     skill {truth}: 150 attempts, 300 players: bias {SkillMean(err):F2}, mean error {SkillMean(abs):F2} points, within 2 sigma {covered / 3f:F1}%");
                Check($"SKILL A1 converges to a known skill of {truth}", Math.Abs(SkillMean(err)) < 2f && SkillMean(abs) < 9f && covered >= 270, $"bias {SkillMean(err)}, error {SkillMean(abs)}, covered {covered}/300");
            }

            var steady = Est(growth: 0f); var rs = new Random(5);
            for (int i = 0; i < 3000; i++) { float d = 60f * (float)rs.NextDouble() + 20f; steady.AddAttempt(Wins(rs, 62f, d), d); }
            Check("SKILL A2 without drift the error keeps shrinking with the attempts", Math.Abs(steady.Skill - 62f) < 2.5f && steady.Uncertainty < 1.5f, $"{steady.Skill} +/- {steady.Uncertainty}");
        }

        // ---- The difficulty changes, the skill does not.
        {
            var easy = new List<float>(); var hard = new List<float>(); var perfEasy = new List<float>(); var perfHard = new List<float>();
            for (int seed = 0; seed < 300; seed++)
            {
                var r = new Random(1000 + seed); var e = Est();
                int w = 0;
                for (int i = 0; i < 150; i++) { bool win = Wins(r, 55f, 40f); if (i >= 50 && win) w++; e.AddAttempt(win, 40f); e.Advance(30); }
                easy.Add(e.Skill); perfEasy.Add(w);
                w = 0;
                for (int i = 0; i < 150; i++) { bool win = Wins(r, 55f, 70f); if (i >= 50 && win) w++; e.AddAttempt(win, 70f); e.Advance(30); }
                hard.Add(e.Skill); perfHard.Add(w);
            }
            Console.WriteLine($"     skill 55: estimated {SkillMean(easy):F1} at difficulty 40 and {SkillMean(hard):F1} at 70; success rate {SkillMean(perfEasy):F0}% and {SkillMean(perfHard):F0}%");
            Check("SKILL B1 difficulty 40 -> 70 with the same skill: the estimate stays (the success rate does not)",
                Math.Abs(SkillMean(hard) - SkillMean(easy)) < 4f && Math.Abs(SkillMean(hard) - 55f) < 3f && SkillMean(perfEasy) - SkillMean(perfHard) > 30f,
                $"{SkillMean(easy)} -> {SkillMean(hard)}");
        }

        // ---- A player who improves.
        {
            var lag = new List<float>(); var mid = new List<float>();
            for (int seed = 0; seed < 300; seed++)
            {
                var r = new Random(2000 + seed); var e = Est();
                for (int i = 0; i < 120; i++) // one hour, an attempt every 30 s, skill 30 -> 70
                {
                    float truth = 30f + 40f * i / 119f, d = Math.Clamp(e.Skill + 20f * ((float)r.NextDouble() - 0.5f), 0f, 100f);
                    e.AddAttempt(Wins(r, truth, d), d); e.Advance(30);
                    if (i == 60) mid.Add(e.Skill - truth);
                }
                lag.Add(e.Skill - 70f);
            }
            Console.WriteLine($"     skill 30 -> 70 in one hour: mean error {SkillMean(mid):F1} half way, {SkillMean(lag):F1} at the end (negative: behind the player)");
            Check("SKILL C1 follows a player who improves (behind by less than 8 points)", SkillMean(lag) < 0f && SkillMean(lag) > -8f, SkillMean(lag).ToString());
        }

        // ---- Uncertainty, K and confidence.
        {
            var e = Est();
            Check("SKILL D1 before any attempt: 50, uncertainty 25, confidence 0", e.Skill == 50f && Near(e.Uncertainty, 25f) && e.Confidence == 0f);
            bool falls = true; float last = e.Uncertainty; float first = 0, tenth = 0;
            for (int i = 0; i < 40; i++)
            {
                float s0 = e.Skill; e.AddAttempt(i % 2 == 0, 50f);
                if (i == 0) first = Math.Abs(e.Skill - s0); if (i == 30) tenth = Math.Abs(e.Skill - s0);
                falls &= e.Uncertainty < last; last = e.Uncertainty;
            }
            Check("SKILL D2 every attempt lowers the uncertainty, and with it the step (K)", falls && first > 3f * tenth, $"{first} {tenth}");
            Check("SKILL D3 confidence in 0-1 and rising with the evidence", e.Confidence > 0.7f && e.Confidence < 1f, e.Confidence.ToString());
            float c0 = e.Confidence, sk = e.Skill; e.Advance(1800);
            Check("SKILL D4 time raises the uncertainty and lowers the confidence, not the skill", e.Confidence < c0 && e.Skill == sk);
            e.Advance(1e9);
            Check("SKILL D5 never over the initial uncertainty (confidence 0)", Near(e.Uncertainty, 25f) && e.Confidence == 0f);

            var sure = Est(); float u0 = sure.Uncertainty; for (int i = 0; i < 1; i++) sure.AddAttempt(true, 0f);
            var open = Est(); open.AddAttempt(true, 50f);
            Check("SKILL D6 an expected win teaches less than an open one", u0 - sure.Uncertainty < u0 - open.Uncertainty && sure.Skill < open.Skill);
            Check("SKILL D7 P(success): 0.5 at the skill, 0.731 one logit under it", Near(Est().SuccessProbability(50f), 0.5f) && Near(Est().SuccessProbability(35f), 0.7311f));
            float before = open.Skill;
            Check("SKILL D8 a difficulty that is not a number teaches nothing", !open.AddAttempt(true, float.NaN) && open.Skill == before && open.AttemptCount == 1);
            var one = Est(); for (int i = 0; i < 500; i++) one.AddAttempt(true, 50f);
            Console.WriteLine($"     a player of skill 50 whose failures are never reported is estimated at {one.Skill:F0}");
            Check("SKILL D9 only successes reported: the estimate is wrong (documented), but stays in 0-100", one.Skill > 75f && one.Skill <= 100f, one.Skill.ToString());
        }

        // ---- Attempts: counted once, abandoned ones not at all.
        {
            var e = Est();
            e.BeginAttempt("boss", 60f);
            bool a = e.EndAttempt("boss", true, out _); float s = e.Skill, u = e.Uncertainty;
            bool b = e.EndAttempt("boss", true, out bool open2);
            Check("SKILL E1 EndAttempt twice counts once", a && !b && !open2 && e.Skill == s && e.Uncertainty == u && e.AttemptCount == 1);
            e.BeginAttempt("x", 60f); e.CancelAttempt("x");
            Check("SKILL E2 a cancelled attempt does not count, nor does its end", !e.EndAttempt("x", false, out _) && e.Skill == s && e.AttemptCount == 1);
            Check("SKILL E3 EndAttempt without BeginAttempt is ignored", !e.EndAttempt("never", false, out bool w) && !w && e.Skill == s);
            e.BeginAttempt("y", 60f); e.BeginAttempt("y", 30f); e.EndAttempt("y", false, out _);
            var direct = Est(); direct.AddAttempt(true, 60f); direct.AddAttempt(false, 30f);
            Check("SKILL E4 started again: the first is abandoned, the second counts with its own difficulty", e.AttemptCount == 2 && Near(e.Skill, direct.Skill));
            e.BeginAttempt("p", 50f); e.BeginAttempt("q", 50f);
            Check("SKILL E5 several challenges open at once", e.OpenCount == 2 && e.EndAttempt("p", true, out _) && e.OpenCount == 1);
            e.Reset();
            Check("SKILL E6 reset: open attempts dropped, not failed", e.OpenCount == 0 && e.AttemptCount == 0 && e.Skill == 50f && !e.EndAttempt("q", false, out _));
        }

        // ---- In the model.
        {
            var ms = M(("d", ExperienceDimension.Difficulty, 1, 0, 100, false), ("p", ExperienceDimension.Performance, 1, 0, 100, false));
            ExperienceSettings S(bool skill) => new() { UpdateInterval = 0, MeasuredWeight = 1, DifficultySmoothingSeconds = 0, PerformanceSmoothingSeconds = 0, UseSkillEstimate = skill, SkillUncertaintyGrowth = 0 };
            void Tick(PlayerExperienceModel m, float d, float p) { m.ShouldUpdate(0.1f); m.Update(new() { ["d"] = d, ["p"] = p }, new ExperienceSignals(1f, 0.5f, true, 0, 0, 50)); }

            var off = Model(ms, S(false)); off.ReportAttempt(true, 50f); off.BeginAttempt("a"); off.EndAttempt("a", true); Tick(off, 60, 20);
            Check("SKILL F1 option off: attempts ignored, gap = Difficulty - Performance, Skill 0", off.Current.ChallengeGap == off.Current.Difficulty - off.Current.Performance && Near(off.Current.ChallengeGap, 40f) && off.Current.Skill == 0f && off.Skill.AttemptCount == 0);

            var on = Model(ms, S(true)); Tick(on, 60, 20);
            Check("SKILL F2 on, no attempt: same gap, load and need as today",
                on.Current.ChallengeGap == off.Current.ChallengeGap && on.StressLoad(1f, 0.5f) == off.StressLoad(1f, 0.5f) && on.AdjustmentNeed(1f, 0.5f, out var c1) == off.AdjustmentNeed(1f, 0.5f, out var c2) && c1 == c2);

            // A player of skill 60 whose Performance reads 20: the gap goes from 40 toward 0, step by step.
            bool gradual = true; float prev = 40f; var gaps = new List<string>(); var r = new Random(3);
            for (int i = 0; i < 200; i++)
            {
                on.ReportAttempt(Wins(r, 60f, 60f), 60f); Tick(on, 60, 20);
                float expect = 60f - (20f + (on.Skill.Skill - 20f) * on.Skill.Confidence);
                gradual &= Near(on.Current.ChallengeGap, expect, 0.01f);
                if (i is 0 or 4 or 19 or 199) gaps.Add($"{i + 1}: {on.Current.ChallengeGap:F1} (conf {on.Current.SkillConfidence:F2})");
                if (i == 0) gradual &= on.Current.ChallengeGap > 20f;
                prev = on.Current.ChallengeGap;
            }
            Console.WriteLine("     gap after N attempts, Difficulty 60, Performance 20, true skill 60: " + string.Join(", ", gaps));
            Check("SKILL F3 the gap moves from Difficulty - Performance to Difficulty - Skill with the confidence", gradual && Math.Abs(prev) < 10f, prev.ToString());
            Check("SKILL F4 StressLoad reads the same gap", Near(on.StressLoad(1f, 0.5f), on.Current.ChallengeGap / 50f));
            float need = on.AdjustmentNeed(1f, 0.5f, out _), needOff = off.AdjustmentNeed(1f, 0.5f, out _);
            Check("SKILL F5 AdjustmentNeed reads it too (less easing than with Performance)", need < needOff - 0.1f && Near(need, 0.5f, 0.12f), $"{need} vs {needOff}");
            Check("SKILL F6 Performance is still the measured one, and feeds the frustration", on.Current.Performance == 20f && on.Current.Frustration > 0f);

            float fr = on.Current.Frustration, sk = on.Skill.Skill; int n = on.Skill.AttemptCount;
            on.ReportFailure(); on.ReportFailure(); on.ReportSuccess(); on.ShouldUpdate(0.001f); on.Update(new() { ["d"] = 60f, ["p"] = 20f }, default);
            Check("SKILL F7 ReportFailure/ReportSuccess move the frustration, not the skill", on.Current.Frustration > fr + 5f && on.Skill.Skill == sk && on.Skill.AttemptCount == n);
            fr = on.Current.Frustration; on.ReportAttempt(false, 60f); on.ShouldUpdate(0.0001f); on.Update(new() { ["d"] = 60f, ["p"] = 20f }, default);
            Check("SKILL F8 a lost attempt does not add frustration by itself", Near(on.Current.Frustration, fr, 0.01f));

            // The difficulty at the start counts, not the one at the end.
            var m1 = Model(ms, S(true)); Tick(m1, 80, 50); m1.BeginAttempt("f"); Tick(m1, 20, 50); m1.EndAttempt("f", true);
            var exp80 = Est(growth: 0f); exp80.AddAttempt(true, 80f);
            Check("SKILL F9 EndAttempt uses the difficulty of BeginAttempt", Near(m1.Skill.Skill, exp80.Skill), $"{m1.Skill.Skill} {exp80.Skill}");

            // No measured Difficulty.
            var nod = Model(M(("p", ExperienceDimension.Performance, 1, 0, 100, false)), S(true));
            nod.ShouldUpdate(0.1f); nod.Update(new() { ["p"] = 20f }, default);
            var res = nod.ReportAttempt(true, null); nod.BeginAttempt("z"); var res2 = nod.EndAttempt("z", true);
            Check("SKILL F10 no difficulty at all: nothing learned", res == PlayerExperienceModel.AttemptResult.NoDifficulty && res2 == res && nod.Skill.AttemptCount == 0);
            nod.ReportAttempt(true, 40f); nod.ShouldUpdate(0.1f); nod.Update(new() { ["p"] = 20f }, default);
            Check("SKILL F11 explicit difficulty: learned, but the gap keeps Performance while the Difficulty of now is unknown", nod.Skill.AttemptCount == 1 && nod.Current.ChallengeGap == 30f);
        }

        // ---- In the Director: engagement and flow.
        {
            var dm = new Metrics { MetricName = "d", Dimension = ExperienceDimension.Difficulty, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 };
            var pm = new Metrics { MetricName = "p", Dimension = ExperienceDimension.Performance, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 };
            (float e, bool flow) Play(bool skill)
            {
                var rig = new Rig(true, new ExperienceSettings { UpdateInterval = 0, MeasuredWeight = 1, PerformanceSmoothingSeconds = 0, FrustrationRiseRate = 0, UseSkillEstimate = skill }, dm, pm);
                rig.G.Values["d"] = 60f; rig.G.Values["p"] = 10f; rig.Step(1f / 60f);
                for (int i = 0; i < 100; i++) rig.M.ReportAttempt(i % 2 == 0, null);
                rig.Run(20f);
                return (rig.D.EngagementLevel, rig.D.IsInFlowState);
            }
            var a = Play(false); var b = Play(true);
            Check("SKILL G1 engagement and IsInFlowState follow the new gap", a.e < 5f && !a.flow && b.e > 70f && b.flow, $"{a} {b}");
        }

        // ---- In the game, through the manager.
        {
            void On(OIDDAConfig c) => c.UseExperienceModel = true;
            void OnSkill(OIDDAConfig c) { c.UseExperienceModel = true; c.ExperienceSettings.UseSkillEstimate = true; }
            var plain = Norm(Program.RunGame(On));
            var silent = Norm(Program.RunGame(OnSkill));
            var warnings = silent.Where(l => l.Contains("has not reported any attempt")).ToList();
            var rest = silent.Where(l => !l.Contains("has not reported any attempt") && !l.StartsWith("LOG ")).ToList();
            var plainRest = plain.Where(l => !l.StartsWith("LOG ")).ToList();
            Check("SKILL H1 on without attempts: the game is identical to today", plainRest.SequenceEqual(rest), FirstDiff(plainRest.ToArray(), rest));
            Check("SKILL H2 ... with one warning only", warnings.Count == 1, warnings.Count.ToString());

            // Off: calling the attempt methods changes nothing.
            var baseline = Norm(Program.RunGame(null));
            var called = Norm(Program.RunGame(null, mg => { mg.BeginAttempt("a"); mg.EndAttempt("a", false); mg.ReportAttempt(true, 40f); mg.CancelAttempt("a"); return ""; }));
            Check("SKILL H3 off: the attempt methods change nothing", baseline.SequenceEqual(called), FirstDiff(baseline.ToArray(), called));

            int count = 0; float skill = 0; bool stray = false;
            Program.RunGame(c => { OnSkill(c); c.Metrics.Add(new Metrics { MetricName = "EnemyDamage", Dimension = ExperienceDimension.Difficulty, Weight = 1, ThresholdMin = 0, ThresholdMax = 20 }); },
                mg => { count++; if (count > 5) { ORS.Instance.BeginAttempt("fight"); ORS.Instance.EndAttempt("fight", count % 2 == 0); ORS.Instance.EndAttempt("fight", count % 2 == 0); } skill = ORS.Instance.Experience.SkillConfidence; return ""; });
            stray = Debug.Lines.Any(l => l.Contains("no such attempt is open"));
            Check("SKILL H4 through the ORS: the skill is estimated; a second EndAttempt warns in DebugMode", skill > 0.5f && stray, skill.ToString());

            Program.RunGame(OnSkill, mg => { mg.ReportAttempt(true); return ""; });
            Check("SKILL H5 attempts without any difficulty: one warning", Debug.Lines.Count(l => l.Contains("no measured Difficulty")) == 1);
            Program.RunGame(c => c.ExperienceSettings.UseSkillEstimate = true);
            Check("SKILL H6 estimate on with the model off: one warning", Debug.Lines.Count(l => l.Contains("UseExperienceModel is off: the skill")) == 1);
            Check("SKILL H7 off by default", !new OIDDAConfig().ExperienceSettings.UseSkillEstimate);
        }
    }
}
#endif
