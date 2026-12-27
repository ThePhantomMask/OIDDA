#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// Phase 2: random holdouts, in a simulated world where the true effect of each rule is known.
static partial class PemTests
{
    /// <summary>
    /// The real manager in a made-up world: every 90 s the score jumps to 0.9 and comes back by itself (time constant 20 s). Each rule writes its own variable;
    /// a firing of rule i adds Push[i] x strength to the score, which fades with a time constant of 40 s.
    /// </summary>
    sealed class World
    {
        public const float Decay = 40f;
        public readonly OIDDAConfig Config = new();
        public readonly GameplayGlobals Globals = new();
        public OIDDAManager Manager;
        public float[] Push;
        public float Period = 90f, Noise = 0.02f, Recovery = 20f, Peak = 0.4f;
        /// <summary> Seconds the score takes to climb to a peak (time constant). 0: it jumps. </summary>
        public float Rise = 0f;
        public bool ScoreMissing;
        public readonly List<(float t, int rule)> Firings = new();
        Random _r; float[] _effect, _last; float _peak, _climb, _next, _t;

        /// <summary> Improvement one firing causes in the second half of a 30 s window: the mean of the fading push from 15 to 30 s. </summary>
        public static float Truth(float push) => -push * Decay / 15f * (MathF.Exp(-15f / Decay) - MathF.Exp(-30f / Decay));

        public World(int seed, float probability, params float[] push)
        {
            Push = push; _r = new Random(seed); _effect = new float[push.Length]; _last = new float[push.Length];
            Config.UseDirector = false; Config.UseDDASmoothing = false; Config.UseExperienceModel = true; Config.UseAdaptiveLearning = true;
            Config.ExperienceSettings.DdaScoreSource = DdaScoreSource.Overall; Config.ExperienceSettings.FrustrationRiseRate = 0;
            Config.LearningSettings.DecisionLogSize = 1000;
            Config.LearningSettings.UseHoldouts = probability > 0; Config.LearningSettings.HoldoutProbability = probability; Config.LearningSettings.HoldoutSeed = seed + 1;
            Config.Metrics.Add(new Metrics { MetricName = "s", Weight = 1, ThresholdMin = 0, ThresholdMax = 1 });
            Globals.Values["s"] = 0.5f;
            for (int i = 0; i < push.Length; i++)
            {
                Globals.Values["v" + i] = 0f;
                Config.Rules.Add(new Rule { RuleName = "r" + i, Values = new() { new RuleValue { TargetGlobal = "v" + i, Value = new GameplayValue(1f), Operator = AdjustmentOperator.Subtract } } });
            }
        }

        public World Start(float cooldown = 60f)
        {
            Time.GameTime = 0f; Debug.Lines.Clear();
            var plugin = (OIDDAPlugin)Activator.CreateInstance(typeof(OIDDAPlugin));
            typeof(OIDDAPlugin).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, plugin);
            plugin.Settings = new OIDDASettings { UpdateInterval = 0.5f, Delay = 0f };
            plugin.CurrentGlobals = Globals; plugin.CurrentOIDDAConfig = new JsonAssetReference<OIDDAConfig> { Instance = Config };
            Manager = new OIDDAManager { AdjustmentCooldown = cooldown }; plugin.Manager = Manager;
            Manager.OnEnable(); Manager.OnStart();
            _next = 45f;
            return this;
        }

        public World Run(float seconds, Action each = null)
        {
            const float dt = 0.25f;
            for (float end = _t + seconds; _t < end;)
            {
                _t += dt; Time.DeltaTime = dt; Time.GameTime = _t;
                if (_t >= _next) { _peak = Peak; _next += Period + 10f * ((float)_r.NextDouble() - 0.5f); }
                _peak *= MathF.Exp(-dt / Recovery);
                _climb = Rise > 0f ? _climb + (_peak - _climb) * (1f - MathF.Exp(-dt / Rise)) : _peak;
                float s = 0.5f + _climb + Noise * (float)(_r.NextDouble() + _r.NextDouble() + _r.NextDouble() - 1.5) * 2f;
                for (int i = 0; i < Push.Length; i++) { _effect[i] *= MathF.Exp(-dt / Decay); s += _effect[i]; }
                Globals.Values["s"] = ScoreMissing ? null : Math.Clamp(s, 0f, 1f);
                if (ScoreMissing) Globals.Values.Remove("s");
                Manager.OnUpdate();
                for (int i = 0; i < Push.Length; i++)
                {
                    float v = (float)Globals.Values["v" + i];
                    if (v == _last[i]) continue;
                    _effect[i] += Push[i] * (_last[i] - v); _last[i] = v; Firings.Add((_t, i));
                }
                each?.Invoke();
            }
            return this;
        }

        public List<HoldoutEffect> Effects { get { var l = new List<HoldoutEffect>(); Manager.GetHoldoutEffects(l); return l; } }
        public List<HoldoutCase> Cases { get { var l = new List<HoldoutCase>(); Manager.GetHoldoutCases(l); return l; } }
        public List<DecisionEvaluation> Verdicts { get { var l = new List<DecisionEvaluation>(); Manager.GetEvaluationHistory(l); return l; } }
    }

    /// <summary> Many independent one-rule-set games: how the estimate of one rule behaves against the truth. </summary>
    static (float mean, float se, float coverage, float significant, int n) Repeat(int games, float hours, float p, int rule, float truth, float cooldown, params float[] push)
    {
        var e = new List<float>(); var se = new List<float>(); int cover = 0, sig = 0;
        for (int g = 0; g < games; g++)
        {
            var w = new World(g, p, push).Start(cooldown).Run(hours * 3600f);
            var x = w.Effects.FirstOrDefault(k => k.RuleIndex == rule && k.IsSufficient);
            if (!x.IsSufficient) continue;
            e.Add(x.Effect); se.Add(x.StandardError);
            if (Math.Abs(x.Effect - truth) <= 2f * x.StandardError) cover++;
            if (Math.Abs(x.Effect) > 2f * x.StandardError) sig++;
        }
        return e.Count == 0 ? default : (e.Average(), se.Average(), 100f * cover / e.Count, 100f * sig / e.Count, e.Count);
    }

    static void HoldoutTests()
    {
        // ---- Known truth: useless, useful and harmful rule on a peak that comes back by itself.
        {
            foreach (var (name, push) in new[] { ("useless", 0f), ("useful", -0.15f), ("harmful", 0.15f) })
            {
                float truth = World.Truth(push);
                var r = Repeat(100, 1f, 0.5f, 0, truth, 60f, push);
                Console.WriteLine($"     {name} rule, 1 h, probability 0.5: truth {truth:F3}, mean effect {r.mean:F3}, standard error {r.se:F4}, truth within 2 SE {r.coverage:F0}%, told from zero {r.significant:F0}% ({r.n} of 100 games sufficient)");
                Check($"HOLD A {name} rule: unbiased and honest about its error", r.n > 90 && Math.Abs(r.mean - truth) < 0.01f && r.coverage >= 88f && (push == 0f ? r.significant <= 12f : r.significant >= 95f), r.ToString());
            }

            // The verdicts, on peaks the score climbs to in a few seconds and leaves quickly (a jump makes the line before the decision meaningless).
            int eff = 0, all = 0;
            for (int g = 0; g < 20; g++) foreach (var v in (new World(g, 0f, 0f) { Rise = 2f, Recovery = 10f }).Start().Run(3600f).Verdicts) { all++; if (v.Outcome == DecisionOutcome.Effective) eff++; }
            int effH = 0, allH = 0, src = 0;
            for (int g = 0; g < 20; g++) foreach (var v in (new World(g, 0.3f, 0f) { Rise = 2f, Recovery = 10f }).Start().Run(7200f).Verdicts.Where(v => v.BaselineSource == BaselineSource.Holdout)) { allH++; src++; if (v.Outcome == DecisionOutcome.Effective) effH++; }
            Console.WriteLine($"     verdicts on the useless rule: Effective {100f * eff / all:F0}% without holdouts, {100f * effH / Math.Max(1, allH):F0}% with holdouts as the baseline ({allH} verdicts)");
            Check("HOLD A4 as a baseline, holdouts stop crediting the useless rule", allH > 100 && 100f * eff / all > 70f && 100f * effH / allH < 5f, $"{eff}/{all} {effH}/{allH}");

            int useful = 0, usefulAll = 0, action = 0, harm = 0, harmAll = 0;
            for (int g = 0; g < 20; g++) foreach (var v in (new World(g, 0.3f, -0.3f) { Rise = 2f, Recovery = 10f }).Start().Run(7200f).Verdicts.Where(v => v.BaselineSource == BaselineSource.Holdout)) { usefulAll++; if (v.Outcome == DecisionOutcome.Effective) { useful++; if (v.IsActionable) action++; } }
            for (int g = 0; g < 20; g++) foreach (var v in (new World(g, 0.3f, 0.45f) { Rise = 2f, Recovery = 10f }).Start().Run(7200f).Verdicts.Where(v => v.BaselineSource == BaselineSource.Holdout)) { harmAll++; if (v.Outcome == DecisionOutcome.Counterproductive) harm++; }
            Console.WriteLine($"     with holdouts as the baseline: a useful rule (true effect {World.Truth(-0.3f):F2}) is Effective {100f * useful / usefulAll:F0}% of the times, and actionable in {100f * action / Math.Max(1, useful):F0}% of those; " +
                              $"a harmful one ({World.Truth(0.45f):F2}) is Counterproductive {100f * harm / harmAll:F0}%");
            Check("HOLD A5 a useful rule is still Effective, and now actionable without controls", 100f * useful / usefulAll > 90f && action > 0.9f * useful, $"{useful}/{usefulAll} {action}");
        }

        // ---- Two rules that always fire together.
        {
            float truth = World.Truth(-0.15f);
            var good = Repeat(100, 1f, 0.5f, 0, truth, 60f, -0.15f, 0f);
            var idle = Repeat(100, 1f, 0.5f, 1, 0f, 60f, -0.15f, 0f);
            Console.WriteLine($"     fired together: useful {good.mean:F3} (truth {truth:F3}, told from zero {good.significant:F0}%), useless {idle.mean:F3} (truth 0, {idle.significant:F0}%)");
            Check("HOLD B1 a useful and a useless rule that fire together are told apart", Math.Abs(good.mean - truth) < 0.01f && Math.Abs(idle.mean) < 0.01f && good.significant >= 90f && idle.significant <= 12f, $"{good} {idle}");

            // The case of the reference document: a harmful rule hidden by a good one, firing every 10 s, with episodes.
            int harmful = 0, cases = 0, games = 40, verdictHarm = 0, verdictAll = 0, seen = 0;
            for (int g = 0; g < games; g++)
            {
                var w = new World(g, 0.5f, -0.2f, 0.1f); w.Config.LearningSettings.UseEpisodes = true; w.Start(10f).Run(7200f);
                var h = w.Effects.FirstOrDefault(x => x.RuleIndex == 1 && x.IsSufficient);
                if (h.IsSufficient) { cases++; if (h.Effect < -2f * h.StandardError) harmful++; }
                foreach (var v in w.Verdicts.Where(v => v.Decision.RuleIndex == 1)) { verdictAll++; if (v.Outcome == DecisionOutcome.Counterproductive) verdictHarm++; if (v.IsActionable) seen++; }
            }
            Console.WriteLine($"     harmful rule hidden by a good one (episodes on, a firing every 10 s, 2 h): the effect says harmful in {harmful} of {cases} games; its verdicts say Counterproductive {100f * verdictHarm / Math.Max(1, verdictAll):F0}% of the times ({verdictAll} verdicts, {seen} actionable)");
            Check("HOLD B2 the holdouts find a harmful rule hidden by a good one, also with episodes", cases >= games * 0.9 && harmful >= 0.8 * cases, $"{harmful}/{cases}");
        }

        // ---- The same pair, judged by the verdicts: the baseline of a rule is the score with that rule held out.
        {
            (float effective, float credited, float harmful, int n) Share(float p)
            {
                int n = 0, e = 0, a = 0, c = 0;
                for (int g = 0; g < 15; g++)
                    foreach (var v in (new World(g, p, -0.2f, 0.1f) { Rise = 2f, Recovery = 10f }).Start().Run(10800f).Verdicts.Where(v => v.Decision.RuleIndex == 1 && (p == 0f || v.BaselineSource == BaselineSource.Holdout)))
                    { n++; if (v.Outcome == DecisionOutcome.Effective) { e++; if (v.IsActionable) a++; } if (v.Outcome == DecisionOutcome.Counterproductive) c++; }
                return (100f * e / n, 100f * a / n, 100f * c / n, n);
            }
            var without = Share(0f); var with = Share(0.1f);
            Console.WriteLine($"     verdicts on the harmful rule that fires with a good one: Effective {without.effective:F0}% without holdouts, {with.effective:F0}% against its own holdouts, where Counterproductive is {with.harmful:F0}% (the rest is Neutral: the learner does not act on it)");
            Check("HOLD B3 against its own holdouts a harmful rule no longer takes the credit of the good one", without.effective > 90f && with.effective < 5f && with.n > 100, $"{without} {with}");
        }

        // ---- How long it takes with the default probability (reported, not judged).
        foreach (var hours in new[] { 1f, 3f, 6f })
        {
            var r = Repeat(30, hours, 0.1f, 0, World.Truth(-0.15f), 60f, -0.15f);
            Console.WriteLine($"     probability 0.1, a case every 90 s, {hours} h: sufficient in {r.n} of 30 games{(r.n > 0 ? $", standard error {r.se:F3}, useful rule told from zero {r.significant:F0}%" : "")}");
        }

        // ---- Same seed, same result.
        {
            string Trace(int seed, int hs) { var w = new World(seed, 0.3f, -0.15f, 0f); w.Config.LearningSettings.HoldoutSeed = hs; w.Start(10f).Run(3600f); return string.Join("|", w.Cases.Select(c => $"{c.Time} {c.RuleIndex} {c.Applied} {c.Improvement}")); }
            Check("HOLD C1 same seed: same holdouts and same result", Trace(4, 99) == Trace(4, 99));
            Check("HOLD C2 another seed: other holdouts", Trace(4, 99) != Trace(4, 100));
            Check("HOLD C3 seed 0: different every time", Trace(4, 0) != Trace(4, 0));
            var x = new HoldoutExperiment(); x.Configure(true, 0.1f, 7); int held = 0;
            for (int i = 0; i < 20000; i++) if (!x.Allow(i, "r", DecisionDirection.Harder, false, default, 1f, 0f, 0.2f, 0.2f, 0.3f, 0.7f, true)) held++;
            Check("HOLD C4 the share held out is the probability", Math.Abs(held / 20000f - 0.1f) < 0.007f, (held / 20000f).ToString());
        }

        // ---- What a holdout does to the rule and to the others.
        {
            var w = new World(1, 0.5f, 0f, 0f) { Period = 25f, Recovery = 200f, Peak = 0.4f }.Start(10f); // the score stays high: the rules would fire at every cooldown
            w.Run(1800f);
            var cases = w.Cases.Where(c => c.Status != HoldoutCaseStatus.Watching).ToList();
            bool blocked = cases.Where(c => !c.Applied).All(c => !w.Firings.Any(f => f.rule == c.RuleIndex && f.t >= c.Time && f.t < c.Time + 30f));
            bool refire = cases.Where(c => c.Applied).Any(c => w.Firings.Count(f => f.rule == c.RuleIndex && f.t >= c.Time && f.t < c.Time + 30f) > 1);
            bool apart = Enumerable.Range(0, 2).All(i => { var t = cases.Where(c => c.RuleIndex == i).Select(c => c.Time).ToList(); return t.Zip(t.Skip(1), (a, b) => b - a).All(d => d >= 30f); });
            Check("HOLD D1 held out: the rule never acts for the whole window", cases.Count(c => !c.Applied) > 10 && blocked);
            Check("HOLD D2 applied: it may fire again in the window, without a new draw", refire && apart);
            var times = w.Firings.Select(f => f.t).Concat(cases.Select(c => c.Time)).Distinct().OrderBy(t => t).ToList();
            Check("HOLD D3 a holdout starts the common cooldown, as a firing does", times.Zip(times.Skip(1), (a, b) => b - a).All(d => d >= 10f), times.Zip(times.Skip(1), (a, b) => b - a).Min().ToString());
            Check("HOLD D4 each rule has its own draw", cases.GroupBy(c => c.Time).Any(g => g.Count() == 2 && g.Select(c => c.Applied).Distinct().Count() == 2));
            Check("HOLD D5 a case knows the other rules that fired in its cycle, and its probability",
                cases.Any(c => c.OtherRules.Length == 1 && c.OtherRules[0] == 1 - c.RuleIndex) && cases.Any(c => c.OtherRules.Length == 0) && cases.All(c => c.HoldoutProbability == 0.5f && c.Strength == 1f && c.Direction == DecisionDirection.Easier) &&
                cases.All(c => c.OtherRules.All(o => w.Firings.Any(f => f.rule == o && f.t == c.Time))));
            var rule = w.Config.Rules[0]; var values = new Dictionary<string, object>(w.Globals.Values); var before = values.ToDictionary(k => k.Key, k => k.Value);
            bool would = RuleApplier.WouldFire(rule, values, new DifficultyContext(0.9f, 0.3f, 0.7f)), wouldNot = RuleApplier.WouldFire(rule, values, new DifficultyContext(0.5f, 0.3f, 0.7f));
            Check("HOLD D6 WouldFire answers without changing any value", would && !wouldNot && before.All(k => Equals(values[k.Key], k.Value) && Equals(w.Globals.Values[k.Key], k.Value)));
        }

        // ---- Safety.
        {
            var high = new World(1, 0.5f, -0.15f); high.Config.Metrics.Add(new Metrics { MetricName = "f", Dimension = ExperienceDimension.Frustration, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 }); high.Globals.Values["f"] = 90f;
            high.Start().Run(3600f);
            Check("HOLD E1 frustration over the limit: an easing rule is never held out, and those cases are in neither group", high.Firings.Count > 30 && high.Cases.Count == 0 && high.Effects.Count == 0, $"{high.Firings.Count} {high.Cases.Count}");
            var low = new World(1, 0.5f, -0.15f); low.Config.Metrics.Add(new Metrics { MetricName = "f", Dimension = ExperienceDimension.Frustration, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 }); low.Globals.Values["f"] = 20f;
            low.Start().Run(3600f);
            Check("HOLD E2 frustration under the limit: held out as usual", low.Cases.Any(c => !c.Applied));
            var off = new World(1, 0.5f, -0.15f); off.Config.UseExperienceModel = false; off.Start().Run(3600f);
            Check("HOLD E3 frustration unknown (model off): easing rules are never held out, with one warning", off.Cases.Count == 0 && off.Firings.Count > 30 && Debug.Lines.Count(l => l.Contains("frustration is not known")) == 1);
            var hard = new World(1, 0.5f, 0f) { Peak = -0.4f }; hard.Config.UseExperienceModel = false; hard.Config.Rules[0].Values[0].Operator = AdjustmentOperator.Add; hard.Start().Run(3600f);
            Check("HOLD E4 ... rules that make the game harder still are", hard.Cases.Any(c => !c.Applied) && hard.Cases.All(c => c.Direction == DecisionDirection.Harder));
        }

        // ---- The experiment on its own.
        {
            HoldoutExperiment X(int min = 3) { var x = new HoldoutExperiment(); x.Configure(true, 0.5f, 11, 30f, min); return x; }
            float t = 0;
            void One(HoldoutExperiment x, float after, float strength = 1f, DirectorState state = DirectorState.Build, DecisionDirection dir = DecisionDirection.Easier, int samples = 31, bool update = true)
            {
                x.Allow(0, "r", dir, true, state, strength, t, 0.9f, 0.9f, 0.3f, 0.7f, true); x.EndCycle(new List<int>());
                for (int i = 0; i < samples; i++) x.Sample(t + i, after);
                if (update) x.Update(t + 30f);
                t += 40f;
            }
            var list = new List<HoldoutEffect>(); var cases = new List<HoldoutCase>();
            var a = X(); One(a, 0.6f); a.GetEffects(list);
            Check("HOLD F1 too few cases: declared not sufficient, no number", list.Count == 1 && !list[0].IsSufficient && float.IsNaN(list[0].Effect) && float.IsNaN(list[0].StandardError) && !a.TryGetBaseline(0, DecisionDirection.Easier, true, DirectorState.Build, out _));
            for (int i = 0; i < 40; i++) One(a, 0.6f); a.GetEffects(list);
            Check("HOLD F2 no difference between the two: effect 0", list[0].IsSufficient && Near(list[0].Effect, 0f) && Near(list[0].AppliedMean, 0.3f) && list[0].AppliedCount + list[0].HeldOutCount == 41);
            Check("HOLD F3 the baseline is the change of the score with the rule held out", a.TryGetBaseline(0, DecisionDirection.Easier, true, DirectorState.Build, out var b) && b.Source == BaselineSource.Holdout && Near(b.MeanChange, -0.3f) && b.Count == list[0].HeldOutCount);
            for (int i = 0; i < 10; i++) { One(a, 0.6f, 1f, DirectorState.Peak); One(a, 0.6f, 2f); One(a, 0.6f, 1f, DirectorState.Build, DecisionDirection.Harder); }
            a.GetEffects(list);
            Check("HOLD F4 one group for each direction, Director state and class of strength", list.Count == 4, string.Join(" ", list.Select(e => $"{e.Direction}/{e.DirectorState}/{e.Strength}")));
            var m = X(); One(m, 0.6f, samples: 10); m.GetCases(cases); m.GetEffects(list);
            Check("HOLD F5 no samples in the judged half: missing, not counted", cases[0].Status == HoldoutCaseStatus.Missing && float.IsNaN(cases[0].Improvement) && list.Count == 0 && m.MissingCount == 1);
            var c0 = X(); One(c0, 0.6f, update: false); c0.Clear(); c0.Update(1e6f); c0.GetEffects(list);
            Check("HOLD F6 a reset drops the cases being watched", list.Count == 0 && !c0.NeedsSamples);

            var gone = new World(1, 0.5f, 0f).Start().Run(300f); int n0 = gone.Cases.Count; gone.ScoreMissing = true; gone.Run(120f);
            Check("HOLD F7 the score disappears: no case stays open for ever", n0 > 0 && gone.Cases.All(c => c.Status != HoldoutCaseStatus.Watching));
        }

        // ---- Off: nothing changes.
        {
            var baseline = Norm(Program.RunGame(null));
            var zero = Norm(Program.RunGame(c => { c.LearningSettings.UseHoldouts = true; c.LearningSettings.HoldoutProbability = 0f; }));
            Check("HOLD G1 probability 0: the game is identical", baseline.SequenceEqual(zero), FirstDiff(baseline.ToArray(), zero));
            Program.RunGame(c => { c.UseAdaptiveLearning = false; c.LearningSettings.UseHoldouts = true; });
            Check("HOLD G2 without adaptive learning: one warning, nothing held out", Debug.Lines.Count(l => l.Contains("UseHoldouts is on, but UseAdaptiveLearning is off")) == 1 && !Debug.Lines.Any(l => l.Contains("skipped at random")));
            var s = new LearningSettings();
            Check("HOLD G3 off by default, probability 0.1", !s.UseHoldouts && s.HoldoutProbability == 0.1f && s.HoldoutSeed == 0 && s.MinHoldoutCases == 8 && s.HoldoutMaxFrustration == 50f);
            Check("HOLD G4 the values of BaselineSource that existed keep their number", (int)BaselineSource.Controls == 4 && (int)BaselineSource.Holdout == 5);
        }
    }
}
#endif
