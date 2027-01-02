#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// The level of challenge and skill in the flow, not only their difference.
static partial class PemTests
{
    static void FlowLevelTests()
    {
        var dm = new Metrics { MetricName = "d", Dimension = ExperienceDimension.Difficulty, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 };
        var pm = new Metrics { MetricName = "p", Dimension = ExperienceDimension.Performance, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 };

        // A settled game at a given difficulty, with a skill known with a given uncertainty (25 = not at all).
        Rig Play(float d, float skill, float uncertainty, float weight, bool estimate = true, bool measured = true, float reference = 50f, float performance = 50f)
        {
            var s = new ExperienceSettings { UpdateInterval = 0, MeasuredWeight = 1, DifficultySmoothingSeconds = 0, PerformanceSmoothingSeconds = 0, FrustrationRiseRate = 0,
                UseSkillEstimate = estimate, SkillUncertaintyGrowth = 0, FlowLevelWeight = weight, FlowLevelReference = reference };
            var rig = measured ? new Rig(true, s, dm, pm) : new Rig(true, s, pm);
            rig.G.Values["d"] = d; rig.G.Values["p"] = performance;
            if (uncertainty < 25f) rig.M.Skill.Restore(skill, uncertainty, 100, 0f);
            rig.Run(15f, 30f);
            return rig;
        }
        const float Sure = 0.001f;

        // ---- The values of the plan.
        foreach (var (level, target, flow) in new[] { (80f, 100f, true), (50f, 100f, true), (38f, 88f, true), (20f, 70f, false), (10f, 60f, false) })
        {
            var on = Play(level, level, Sure, 0.5f).D; var off = Play(level, level, Sure, 0f).D;
            Check($"LEVEL A {level}/{level}: engagement {target}, in flow {flow}; 100 and in flow without the option", Near(on.EngagementLevel, target, 0.1f) && on.IsInFlowState == flow && Near(off.EngagementLevel, 100f, 0.1f) && off.IsInFlowState, $"{on.EngagementLevel} {on.IsInFlowState}");
        }

        // ---- Shape.
        {
            bool rising = true, bounded = true;
            foreach (var gap in new[] { -20f, 0f, 20f })
            {
                float last = -1f;
                for (float level = 10f; level <= 90f; level += 10f)
                {
                    var rig = Play(level + gap / 2f, level - gap / 2f, Sure, 1f); float f = rig.M.FlowLevelFactor;
                    rising &= f >= last - 1e-5f; bounded &= f >= 0f && f <= 1f; last = f;
                }
            }
            Check("LEVEL B1 at the same gap the flow never drops when the level rises, and the factor stays in 0-1", rising && bounded);
            Check("LEVEL B2 the reference is where the drop starts", Play(50, 50, Sure, 1f).M.FlowLevelFactor == 1f && Near(Play(50, 50, Sure, 1f, reference: 100f).M.FlowLevelFactor, 0.5f));
            var by = new[] { 20f, 15f, 10f, 5f, Sure }.Select(u => Play(20, 20, u, 0.5f)).ToList();
            Console.WriteLine("     level 20, weight 0.5: factor by confidence of the skill: " + string.Join(", ", by.Select(r => $"{r.M.Current.SkillConfidence:F2}: {r.M.FlowLevelFactor:F2}")));
            Check("LEVEL B3 it comes in gradually with the confidence", by.Zip(by.Skip(1), (a, b) => a.M.FlowLevelFactor > b.M.FlowLevelFactor).All(x => x));
        }

        // ---- What is not known changes nothing.
        {
            string Same(Func<float, Rig> play) { var a = play(1f); var b = play(0f); return a.M.FlowLevelFactor == 1f && a.D.EngagementLevel == b.D.EngagementLevel ? "" : $"{a.M.FlowLevelFactor} {a.D.EngagementLevel} {b.D.EngagementLevel}"; }
            Check("LEVEL C1 no estimate, difficulty and performance both low: nothing, a low performance is not a low skill", Same(w => Play(15, 0, 25f, w, estimate: false, performance: 15f)) == "");
            Check("LEVEL C2 estimate on, no attempt: nothing", Same(w => Play(15, 0, 25f, w, performance: 15f)) == "");
            Check("LEVEL C3 difficulty not measured: nothing", Same(w => Play(0, 10, Sure, w, measured: false)) == "");
            Check("LEVEL C4 not a number as the weight: nothing", Play(10, 10, Sure, float.NaN).M.FlowLevelFactor == 1f);
        }

        // ---- The DDA: how much the adjustment need moves.
        {
            float Need(float d, float skill, float w) => Play(d, skill, Sure, w).M.AdjustmentNeed(1f, 0.5f, out _);
            var rows = new[] { (10f, 10f), (10f, 30f), (20f, 40f), (30f, 10f), (70f, 90f) }.Select(x => (x, off: Need(x.Item1, x.Item2, 0f), on: Need(x.Item1, x.Item2, 0.5f))).ToList();
            Console.WriteLine("     adjustment need (0 harder, 1 easier), weight 0 and 0.5: " + string.Join("; ", rows.Select(r => $"{r.x.Item1}/{r.x.Item2}: {r.off:F3} {r.on:F3}")));
            Check("LEVEL D1 balanced or too hard: the need is the same; too easy and low: a little harder; high: the same",
                Near(rows[0].off, rows[0].on, 1e-5f) && rows[1].on < rows[1].off && rows[2].on < rows[2].off && rows[1].off - rows[1].on < 0.1f && Near(rows[3].off, rows[3].on, 1e-5f) && Near(rows[4].off, rows[4].on, 1e-5f));
        }

        // ---- In the game.
        {
            (float engagement, float flow, int decisions, float confidence, List<string> trace) Game(float w, float skill)
            {
                float e = 0, c = 0; int f = 0, n = 0, dec = 0; var r = new Random(4);
                var trace = Program.RunGame(cfg =>
                {
                    cfg.UseExperienceModel = true; cfg.ExperienceSettings.UseSkillEstimate = true; cfg.ExperienceSettings.FlowLevelWeight = w;
                    cfg.Metrics.Add(new Metrics { MetricName = "EnemyDamage", Dimension = ExperienceDimension.Difficulty, Weight = 1, ThresholdMin = 0, ThresholdMax = 50 });
                }, m =>
                {
                    if (n++ % 10 == 0) m.ReportAttempt(Wins(r, skill, m.Experience.Difficulty));
                    e += m.Director.EngagementLevel; if (m.IsInFlowState) f++; dec = m.DecisionCount; c = m.Experience.SkillConfidence; return "";
                });
                return (e / n, 100f * f / n, dec, c, trace);
            }
            foreach (var skill in new[] { 15f, 60f })
            {
                var off = Game(0f, skill); var on = Game(0.5f, skill); var full = Game(1f, skill);
                Console.WriteLine($"     game of 4 minutes, player of skill {skill}, weight 0 / 0.5 / 1: engagement {off.engagement:F1} / {on.engagement:F1} / {full.engagement:F1}, time in flow {off.flow:F0}% / {on.flow:F0}% / {full.flow:F0}%, " +
                                  $"DDA decisions {off.decisions} / {on.decisions} / {full.decisions}, final confidence of the skill {on.confidence:F2}");
            }
            var baseline = Norm(Program.RunGame(null));
            Check("LEVEL E1 weight on without the model: the same game, with one warning", Norm(Program.RunGame(c => c.ExperienceSettings.FlowLevelWeight = 1f)).Where(l => !l.Contains("FlowLevelWeight") && !l.StartsWith("LOG ")).SequenceEqual(baseline.Where(l => !l.StartsWith("LOG "))) && Warnings("FlowLevelWeight is over 0") == 1);
            Check("LEVEL E2 off by default", new ExperienceSettings().FlowLevelWeight == 0f && new ExperienceSettings().FlowLevelReference == 50f);
        }

        // ---- The saved holdouts.
        {
            string Print(DdaScoreSource source, Action<ExperienceSettings> tweak = null)
            {
                var c = new OIDDAConfig { UseExperienceModel = true }; c.ExperienceSettings.DdaScoreSource = source; tweak?.Invoke(c.ExperienceSettings);
                return ConfigFingerprint.OfRule(new Rule { RuleName = "r" }, c, 0.3f, 0.7f, 30f, 60f);
            }
            var model = DdaScoreSource.Model; var plain = Print(model);
            Check("LEVEL F1 what makes the score of the model is in the fingerprint", new[] { Print(model, s => s.GapWeight = 2f), Print(model, s => s.BoredomWeight = 1f), Print(model, s => s.FrustrationWeight = 1f), Print(model, s => s.StressWeight = 1f),
                Print(model, s => s.MeasuredWeight = 1f), Print(model, s => s.UseSkillEstimate = true), Print(model, s => s.FlowLevelWeight = 0.5f), plain }.Distinct().Count() == 8);
            string Of(RuleType type, bool director) => ConfigFingerprint.OfRule(new Rule { RuleName = "r", Type = type }, new OIDDAConfig { UseDirector = director }, 0.3f, 0.7f, 30f, 60f);
            Check("HOLD D12 only for a rule of both systems the Director being on is in the fingerprint", Of(RuleType.All, true) != Of(RuleType.All, false) && Of(RuleType.DDA, true) == Of(RuleType.DDA, false));
            // The emotion moves the score the Director gives a rule: it decides when it fires there, and nothing in the DDA.
            string Felt(RuleType type, EmotionType emotion, bool director = true) => ConfigFingerprint.OfRule(new Rule { RuleName = "r", Type = type, Emotion = emotion }, new OIDDAConfig { UseDirector = director }, 0.3f, 0.7f, 30f, 60f);
            Check("HOLD D13 Type All, Director on: another Emotion is another fingerprint", Felt(RuleType.All, EmotionType.Stress) != Felt(RuleType.All, EmotionType.Fatigue));
            Check("HOLD D14 Type DDA, or Director off: the Emotion is not read, so the fingerprint is the same",
                Felt(RuleType.DDA, EmotionType.Stress) == Felt(RuleType.DDA, EmotionType.Fatigue) && Felt(RuleType.All, EmotionType.Stress, false) == Felt(RuleType.All, EmotionType.Fatigue, false));
            Check("HOLD D15 rules of the DDA alone keep the fingerprint they had at cfa0110", Felt(RuleType.DDA, EmotionType.Stress) == "a252b83bb7eaec9d" && plain == "fc789939e26cc8a0", Felt(RuleType.DDA, EmotionType.Stress) + " " + plain);

            // Every setting of the Director, one at a time.
            string With(RuleType type, bool on, Action<OIDDAConfig, DirectorManager> change)
            {
                var c = new OIDDAConfig { UseDirector = on, UseDDASmoothing = false, UseDirectorSmoothing = false, UseExperienceModel = true, DirectorUpdateInterval = 0f }; c.ExperienceSettings.DdaScoreSource = DdaScoreSource.Overall;
                var d = new DirectorManager(); change?.Invoke(c, d);
                return ConfigFingerprint.OfRule(new Rule { RuleName = "r", Type = type }, c, 0.3f, 0.7f, 30f, 60f, d);
            }
            var counted = new Dictionary<string, Action<OIDDAConfig, DirectorManager>>
            {
                ["Director smoothing"] = (c, d) => c.UseDirectorSmoothing = true, ["DirectorSmoothingSpeed, when used"] = (c, d) => { c.UseDirectorSmoothing = c.OverrideDirectorSmoothing = true; c.DirectorSmoothingSpeed = 0.5f; }, ["DirectorUpdateInterval"] = (c, d) => c.DirectorUpdateInterval = 1f,
                ["StressRiseRate"] = (c, d) => d.StressRiseRate *= 2f, ["StressDecayRate"] = (c, d) => d.StressDecayRate *= 2f, ["FatigueGainRate"] = (c, d) => d.FatigueGainRate *= 2f, ["FatigueRecoveryRate"] = (c, d) => d.FatigueRecoveryRate *= 2f,
                ["IntensityDecayRate"] = (c, d) => d.IntensityDecayRate *= 2f, ["IntensityFromMetrics"] = (c, d) => d.IntensityFromMetrics = true, ["IntensityRiseRate, when used"] = (c, d) => { d.IntensityFromMetrics = true; d.IntensityRiseRate *= 2f; },
                ["PeakThreshold"] = (c, d) => d.PeakThreshold = 60f, ["RelaxThreshold"] = (c, d) => d.RelaxThreshold = 40f, ["MinRelaxDuration"] = (c, d) => d.MinRelaxDuration *= 3f, ["MaxPeakDuration"] = (c, d) => d.MaxPeakDuration *= 3f,
                ["UseExperienceModel"] = (c, d) => c.UseExperienceModel = false, ["MeasuredWeight"] = (c, d) => c.ExperienceSettings.MeasuredWeight = 0.1f, ["UseSkillEstimate"] = (c, d) => c.ExperienceSettings.UseSkillEstimate = true,
                ["PeakFrustrationLimit"] = (c, d) => c.ExperienceSettings.PeakFrustrationLimit = 30f, ["RelaxFrustrationThreshold"] = (c, d) => c.ExperienceSettings.RelaxFrustrationThreshold = 30f, ["RelaxExitFrustration"] = (c, d) => c.ExperienceSettings.RelaxExitFrustration = 10f
            };
            var prints = counted.Values.Select(x => With(RuleType.All, true, x)).Append(With(RuleType.All, true, null)).ToList();
            Check($"HOLD D16 Type All, Director on: each of {counted.Count} settings gives another fingerprint", prints.Distinct().Count() == prints.Count, string.Join(", ", counted.Keys.Where(k => With(RuleType.All, true, counted[k]) == With(RuleType.All, true, null))));
            Check("HOLD D17 ... and none does for a rule of the DDA alone, nor with the Director off", counted.Values.All(x => With(RuleType.DDA, true, x) == With(RuleType.DDA, true, null) && With(RuleType.All, false, x) == With(RuleType.All, false, null)));
            Check("HOLD D18 what is not used does not count: the rate with IntensityFromMetrics off, the smoothing speed with no smoothing, the speed of the Director without its smoothing",
                new Action<OIDDAConfig, DirectorManager>[] { (c, d) => d.IntensityRiseRate *= 2f, (c, d) => c.SmoothingSpeed = 0.5f, (c, d) => { c.OverrideDirectorSmoothing = true; c.DirectorSmoothingSpeed = 0.5f; }, (c, d) => d.DebugMode = true }.All(x => With(RuleType.All, true, x) == With(RuleType.All, true, null)));

            // Through the manager: a state saved with one Director, read with another.
            World Game(RuleType type, Action<OIDDAManager> before = null) { var w = new World(3, 0.5f, 0f) { Period = 45f }; w.Config.UseDirector = true; w.Config.Rules[0].Type = type; return w.Start(30f, before); }
            (int kept, int warned) Import(RuleType type, Action<OIDDAManager> before)
            {
                var saved = Game(type).Run(1800f).Manager.ExportLearningState(); var w = Game(type, before); Debug.Lines.Clear(); w.Manager.ImportLearningState(saved);
                return (w.Effects.Count, Warnings("were discarded"));
            }
            var sameAll = Import(RuleType.All, null); var changedAll = Import(RuleType.All, m => m.Director.MinRelaxDuration = 30f); var changedDda = Import(RuleType.DDA, m => m.Director.MinRelaxDuration = 30f);
            Check("HOLD D19 the saved cases of a rule of both systems are discarded when the Director changes, those of a DDA rule are kept", sameAll.kept > 0 && sameAll.warned == 0 && changedAll == (0, 1) && changedDda.kept > 0 && changedDda.warned == 0, $"{sameAll} {changedAll} {changedDda}");
            Check("LEVEL F2 ... only when the rules read it, and the reference only when it is used", Print(DdaScoreSource.Overall) == Print(DdaScoreSource.Overall, s => s.GapWeight = 2f) && plain == Print(model, s => s.FlowLevelReference = 70f) &&
                Print(model, s => s.FlowLevelWeight = 0.5f) != Print(model, s => { s.FlowLevelWeight = 0.5f; s.FlowLevelReference = 70f; }));
        }
    }
}
#endif
