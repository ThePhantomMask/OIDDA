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
        public readonly OIDDAConfig Config = new() { DirectorUpdateInterval = 0f }; // at every frame, whatever the default is
        public readonly GameplayGlobals Globals = new();
        public OIDDAManager Manager;
        public float[] Push;
        public float Period = 90f, Noise = 0.02f, Recovery = 20f, Peak = 0.4f;
        /// <summary> Seconds the score takes to climb to a peak (time constant). 0: it jumps. </summary>
        public float Rise = 0f;
        public bool ScoreMissing;
        /// <summary> Peaks between Peak - PeakSpread and Peak + PeakSpread. 0: all the same. </summary>
        public float PeakSpread;
        /// <summary> Over 0: a Frustration metric that follows the score, this many points for each point of score over 0.5, with 10 s of delay. </summary>
        public float FrustrationGain;
        float _follow;
        public readonly List<(float t, int rule)> Firings = new();
        Random _r; float[] _effect, _last; float _peak, _climb, _next, _t;

        /// <summary> Improvement one firing causes in the second half of a 30 s window: the mean of the fading push from 15 to 30 s. </summary>
        public static float Truth(float push) => -push * Decay / 15f * (MathF.Exp(-15f / Decay) - MathF.Exp(-30f / Decay));

        public World(int seed, float probability, params float[] push)
        {
            Push = push; _r = new Random(seed); _effect = new float[push.Length]; _last = new float[push.Length];
            Config.UseDirector = false; Config.UseDDASmoothing = Config.UseDirectorSmoothing = false; Config.UseExperienceModel = true; Config.UseAdaptiveLearning = true;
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

        /// <summary> After changing the number of rules. </summary>
        public void Resize() { _effect = new float[Push.Length]; _last = new float[Push.Length]; }

        public World Start(float cooldown = 60f, Action<OIDDAManager> before = null)
        {
            Time.GameTime = 0f; Debug.Lines.Clear();
            var plugin = (OIDDAPlugin)Activator.CreateInstance(typeof(OIDDAPlugin));
            typeof(OIDDAPlugin).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, plugin);
            plugin.Settings = new OIDDASettings { UpdateInterval = 0.5f, Delay = 0f };
            plugin.CurrentGlobals = Globals; plugin.CurrentOIDDAConfig = new JsonAssetReference<OIDDAConfig> { Instance = Config };
            Manager = new OIDDAManager { AdjustmentCooldown = cooldown }; plugin.Manager = Manager;
            before?.Invoke(Manager);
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
                if (_t >= _next) { _peak = PeakSpread > 0f ? Peak + PeakSpread * (2f * (float)_r.NextDouble() - 1f) : Peak; _next += Period + 10f * ((float)_r.NextDouble() - 0.5f); }
                _peak *= MathF.Exp(-dt / Recovery);
                _climb = Rise > 0f ? _climb + (_peak - _climb) * (1f - MathF.Exp(-dt / Rise)) : _peak;
                float s = 0.5f + _climb + Noise * (float)(_r.NextDouble() + _r.NextDouble() + _r.NextDouble() - 1.5) * 2f;
                for (int i = 0; i < Push.Length; i++) { _effect[i] *= MathF.Exp(-dt / Decay); s += _effect[i]; }
                Globals.Values["s"] = ScoreMissing ? null : Math.Clamp(s, 0f, 1f);
                if (ScoreMissing) Globals.Values.Remove("s");
                if (FrustrationGain > 0f)
                {
                    _follow += (Math.Clamp(s, 0f, 1f) - 0.5f - _follow) * (1f - MathF.Exp(-dt / 10f));
                    Globals.Values["f"] = Math.Clamp(FrustrationGain * _follow, 0f, 100f);
                }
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

        // ---- Rules the Director runs too (Type = All): a holdout must stop both parts.
        {
            World Both(RuleType type, float push = 0f, Action<World> tweak = null)
            {
                var w = new World(3, 0.5f, push) { Period = 45f };
                w.Config.UseDirector = true; w.Config.Rules[0].Type = type;
                tweak?.Invoke(w);
                w.Start(30f); w.Config.DirectorUpdateInterval = 5f;
                // Its thresholds are the stress and the fatigue: at 0 the Director always finds the game difficult, and eases it.
                w.Manager.Director.StressRiseRate = w.Manager.Director.FatigueGainRate = 0f;
                return w.Run(7200f);
            }
            // Strictly after the draw: in its frame the Director has already run, whatever the draw says.
            (int acted, int held) Acted(World w, int rule = 0)
            {
                var held = w.Cases.Where(c => !c.Applied && c.RuleIndex == 0 && c.Status != HoldoutCaseStatus.Watching).ToList();
                return (held.Count(c => w.Firings.Any(f => f.rule == rule && f.t > c.Time && f.t < c.Time + 30f)), held.Count);
            }
            var all = Both(RuleType.All); var dda = Both(RuleType.DDA); var a = Acted(all); var d = Acted(dda);
            int free = all.Cases.Count(c => c.Applied && c.Status == HoldoutCaseStatus.Measured && all.Firings.Count(f => f.t > c.Time && f.t < c.Time + 30f) > 1);
            Console.WriteLine($"     a held-out rule acted in {a.acted} of {a.held} holdouts with Type All, {d.acted} of {d.held} with Type DDA; applied, the Director used the All one in {free} windows");
            Check("HOLD D7 Type All: a held-out rule does not act through the Director either", a.held > 20 && a.acted == 0 && d.held > 20 && d.acted == 0, $"{a} {d}");
            Check("HOLD D8 ... and when it is applied the Director goes on using it", free > 20, free.ToString());

            var other = Both(RuleType.All, 0f, w =>
            {
                w.Push = new[] { 0f, 0f }; w.Globals.Values["v1"] = 0f; w.Resize();
                w.Config.Rules.Add(new Rule { RuleName = "r1", Type = RuleType.Director, Values = new() { new RuleValue { TargetGlobal = "v1", Value = new GameplayValue(1f), Operator = AdjustmentOperator.Subtract } } });
            });
            var o = Acted(other, 1);
            Check("HOLD D9 a rule of the Director alone is never held out, nor stopped by the holdout of another", o.held > 20 && o.acted == o.held && Acted(other).acted == 0 && other.Cases.All(c => c.RuleIndex == 0), $"{o}");

            var useful = Both(RuleType.All, -0.01f).Effects.Where(e => e.IsSufficient).ToList();
            Console.WriteLine("     effect of a useful rule of Type All: " + string.Join(", ", useful.DefaultIfEmpty().Select(e => $"{e.DirectorState} {e.Effect:F3} (standard error {e.StandardError:F3}, {e.AppliedCount} + {e.HeldOutCount} cases)")));
            // 0.008 when the holdout stopped the DDA part alone.
            Check("HOLD D10 the effect of a useful rule of Type All is that of both its parts", useful.Count > 0 && useful.Any(e => e.Effect > 0.02f && e.Effect > 3f * e.StandardError));

            // Harder for the DDA says nothing about what the Director does with it: without a known frustration it is not safe to skip.
            void Harder(World w) { w.Peak = -0.4f; w.Config.UseExperienceModel = false; w.Config.Rules[0].Values[0].Operator = AdjustmentOperator.Add; }
            var unsafeAll = Both(RuleType.All, 0f, Harder); var safeDda = Both(RuleType.DDA, 0f, Harder);
            Check("HOLD D11 frustration unknown: a rule the Director runs too is never held out, even if the DDA makes the game harder with it", unsafeAll.Cases.Count == 0 && unsafeAll.Firings.Count > 20 && safeDda.Cases.Any(c => !c.Applied), $"{unsafeAll.Cases.Count} {safeDda.Cases.Count}");
        }

        // ---- The frustration goes over the limit during a holdout.
        {
            // The higher the peak, the more the frustration: only the worst moments are interrupted, so what is done with them can falsify the comparison.
            World Upset(int seed, float push, bool ends = true, Action<World> tweak = null)
            {
                var w = new World(seed, 0.5f, push) { Peak = 0.35f, PeakSpread = 0.14f, FrustrationGain = ends ? 300f : 0f };
                w.Config.Metrics.Add(new Metrics { MetricName = "f", Dimension = ExperienceDimension.Frustration, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 });
                w.Config.ExperienceSettings.MeasuredWeight = 1f; w.Globals.Values["f"] = 0f;
                tweak?.Invoke(w);
                return w;
            }
            var one = Upset(1, -0.15f).Start().Run(7200f);
            var held = one.Cases.Where(c => !c.Applied && c.Status == HoldoutCaseStatus.Measured).ToList(); var cut = held.Where(c => c.Interrupted).ToList(); var whole = held.Where(c => !c.Interrupted).ToList();
            bool FiredIn(HoldoutCase c) => one.Firings.Any(f => f.t >= c.Time && f.t < c.Time + 30f);
            Check("HOLD I1 frustration over the limit during a holdout: the rule gets its firing back, though the cooldown (60 s) is longer than the window", cut.Count > 5 && whole.Count > 5 && cut.All(FiredIn), $"{cut.Count(FiredIn)}/{cut.Count} {whole.Count}");
            Check("HOLD I2 frustration under the limit: blocked to the end, as before", !whole.Any(FiredIn));
            Check("HOLD I3 once for each interruption, and applied cases are never interrupted", cut.All(c => one.Firings.Count(f => f.t >= c.Time && f.t < c.Time + 30f) == 1) && !one.Cases.Any(c => c.Applied && c.Interrupted));
            Check("HOLD I4 interrupted cases stay among the held out, and are counted", one.Effects.Sum(e => e.HeldOutCount) == held.Count && one.Effects.Sum(e => e.InterruptedCount) == cut.Count);
            var early = Upset(1, -0.15f, true, w => w.Config.LearningSettings.HoldoutMaxFrustration = 100f).Start().Run(7200f);
            Check("HOLD I5 with the limit at 100 nothing is interrupted", early.Cases.Any(c => !c.Applied) && !early.Cases.Any(c => c.Interrupted));

            // Is the comparison still fair? A rule that does nothing must have no effect. Dropping the interrupted cases would give it one.
            (float effect, float alarms, float dropped, float droppedAlarms, float share, float games) Fair(float push, int games, float limit = 50f)
            {
                float e = 0, d = 0; int alarm = 0, dAlarm = 0, n = 0, heldOut = 0, interrupted = 0;
                for (int g = 0; g < games; g++)
                {
                    var w = Upset(100 + g, push, true, z => z.Config.LearningSettings.HoldoutMaxFrustration = limit).Start().Run(7200f); var x = w.Effects.OrderByDescending(k => k.HeldOutCount).First(); if (!x.IsSufficient) continue;
                    var mine = w.Cases.Where(c => c.Status == HoldoutCaseStatus.Measured && c.Direction == x.Direction).ToList();
                    var on = new SampleStats(); var off = new SampleStats(); foreach (var c in mine) if (c.Applied) on.Add(c.Improvement); else if (!c.Interrupted) off.Add(c.Improvement);
                    double naive = on.Mean - off.Mean, naiveSe = Math.Sqrt(on.Variance / on.Count + off.Variance / off.Count);
                    n++; e += x.Effect; d += (float)naive; if (Math.Abs(x.Effect) > 2 * x.StandardError) alarm++; if (Math.Abs(naive) > 2 * naiveSe) dAlarm++;
                    heldOut += x.HeldOutCount; interrupted += x.InterruptedCount;
                }
                return (e / n, 100f * alarm / n, d / n, 100f * dAlarm / n, 100f * interrupted / heldOut, n);
            }
            var idle = Fair(0f, 60); var good = Fair(-0.15f, 30); var bad = Fair(0.15f, 30);
            var goodWhole = Fair(-0.15f, 30, 100f); var badWhole = Fair(0.15f, 30, 100f);
            Console.WriteLine($"     {idle.share:F0}% of the holdouts interrupted. Useless rule: effect {idle.effect:F3}, told from zero in {idle.alarms:F0}% of the games (false alarms); dropping the interrupted ones it would be {idle.dropped:F3} and {idle.droppedAlarms:F0}%");
            Console.WriteLine($"     useful rule {good.effect:F3} ({good.share:F0}% interrupted), told from zero in {good.alarms:F0}% of the games; the same with no interruption {goodWhole.effect:F3}, {goodWhole.alarms:F0}%. Harmful rule {bad.effect:F3} ({bad.share:F0}%), {bad.alarms:F0}%; with no interruption {badWhole.effect:F3}, {badWhole.alarms:F0}%");
            Check("HOLD I6 the comparison stays fair: a useless rule has no effect", idle.games > 50 && idle.share > 20f && Math.Abs(idle.effect) < 0.01f && idle.alarms <= 12f, idle.ToString());
            Check("HOLD I7 ... dropping the interrupted cases would falsify it", Math.Abs(idle.dropped) > 0.02f && idle.droppedAlarms > 50f, idle.ToString());
            Check("HOLD I8 a useful and a harmful rule keep their sign, with a smaller effect", good.effect > 0.015f && good.effect < goodWhole.effect && bad.effect < -0.015f && bad.effect > badWhole.effect, $"{good} {bad}");

            // Rules that make the game harder.
            void Harder(World w) { w.Peak = -0.35f; w.Config.Rules[0].Values[0].Operator = AdjustmentOperator.Add; }
            var hard = Upset(1, 0f, false, Harder).Start(); int k = 0;
            hard.Run(3600f, () => hard.Globals.Values["f"] = ++k % 400 < 200 ? 0f : 90f);
            Check("HOLD I9 a rule that only makes the game harder is not given back to a frustrated player", hard.Cases.Count(c => !c.Applied) > 5 && !hard.Cases.Any(c => c.Interrupted));

            var x = new HoldoutExperiment(); x.Configure(true, 0.5f, 11); int rule = 0; while (x.Allow(rule, "r", DecisionDirection.Easier, false, default, 1f, 0f, 0.9f, 0.9f, 0.3f, 0.7f, true)) rule++;
            bool blocked = x.IsBlocked(rule, 5f); x.Interrupt(5f); bool owed = x.IsPostponed(rule, 5f) && !x.IsBlocked(rule, 5f) && x.Allow(rule, "r", DecisionDirection.Easier, false, default, 1f, 6f, 0.9f, 0.9f, 0.3f, 0.7f, true);
            x.NoteFired(rule, 6f); x.Interrupt(7f);
            Check("HOLD I10 free until the end of the window, owed one firing only, no new draw", blocked && owed && !x.HasPostponed(7f) && !x.IsBlocked(rule, 7f));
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
