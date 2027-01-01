#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// When a rule counts as fired, configs that are not finished yet, and a game that acts while OIDDA tells it something.
static partial class PemTests
{
    static void RuleTests()
    {
        static List<DecisionRecord> Decisions(OIDDAManager m) { var l = new List<DecisionRecord>(); m.GetDecisionHistory(l); return l; }

        // ---- Operators that the score filter never lets through.
        {
            int Warned(Action<Rule> change)
            {
                var r = RuleOn("v", new GameplayValue(2f), AdjustmentOperator.Divide); change(r); var (x, _, _) = Game(10f, 5f, r); x.Load(null); x.Run(1f);
                return Warnings("IgnoreScoreFilter");
            }
            Check("RULE A1 Divide without IgnoreScoreFilter never acts: said once", Warned(r => { }) == 1);
            Check("RULE A2 ... Toggle and Append too", Warned(r => r.Values[0].Operator = AdjustmentOperator.Toggle) == 1 && Warned(r => r.Values[0].Operator = AdjustmentOperator.Append) == 1);
            Check("RULE A3 ... not when it can act: IgnoreScoreFilter, in an exception, another operator, or a rule turned off", Warned(r => r.IgnoreScoreFilter = true) == 0 && Warned(r => r.Values[0].Operator = AdjustmentOperator.Subtract) == 0 &&
                Warned(r => { r.RuleExceptions = new() { new RuleException { Values = r.Values } }; r.Values = new(); }) == 0 && Warned(r => r.Type = RuleType.None) == 0);
        }

        // ---- A rule that changes nothing has not fired.
        {
            (int decisions, float strength, object v) Play(object start, GameplayValue value, bool smoothing, Action<RuleValue> change = null, float seconds = 600f)
            {
                var r = RuleOn("v", value); change?.Invoke(r.Values[0]); var (x, g, c) = Game(start, 40f, r); c.UseDDASmoothing = smoothing; c.SmoothingSpeed = 0.5f; c.UseAdaptiveLearning = true; c.LearningSettings.ApplyLearning = true;
                var m = x.Of(x.Load(null)); x.Run(seconds); var trust = new List<RuleTrust>(); m.GetRuleTrust(trust);
                return (m.DecisionCount, trust.Count > 0 ? trust[0].Strength : 1f, g.Values["v"]);
            }
            void Limits(RuleValue v) { v.MinValue = new GameplayValue(0f); v.MaxValue = new GameplayValue(10f); }
            foreach (var smoothing in new[] { false, true })
            {
                string how = smoothing ? "with smoothing" : "without smoothing";
                var limit = Play(0f, new GameplayValue(1f), smoothing, Limits); var type = Play(10, new GameplayValue(1f), smoothing); var moves = Play(100f, new GameplayValue(1f), smoothing);
                Check($"RULE B1 already at its limit, {how}: no decision, and the learning does not make it stronger", limit.decisions == 0 && limit.strength == 1f, limit.ToString());
                Check($"RULE B2 the value has another type than the variable, {how}: no decision", type.decisions == 0 && type.v is 10, type.ToString());
                Check($"RULE B3 ... said once, not at every analysis", Warnings("'v'") <= 1);
                Check($"RULE B4 a rule that moves it counts as before, {how}", moves.decisions > 5, moves.ToString());
                var reach = Play(3f, new GameplayValue(1f), smoothing, Limits, 1200f);
                Check($"RULE B5 it counts until the limit is reached, then no more, {how}", reach.decisions >= 2 && reach.decisions <= 4 && Convert.ToSingle(reach.v) < 0.05f, reach.ToString());
            }

            var (y, h, k) = Game(100f, 30f, RuleOn("v", new GameplayValue(5f), AdjustmentOperator.Set), RuleOn("w", new GameplayValue(1f))); h.Values["w"] = 100f; k.Rules[1].Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = "go", Operator = ComparisonOperator.Equal, CompareValue = new GameplayValue(1f) } } };
            h.Values["go"] = 0f; y.Load(null); y.Run(95f); h.Values["go"] = 1f; y.Run(1f);
            Check("RULE B6 a rule with nothing to do does not keep the cooldown busy for the others", (float)h.Values["w"] == 99f, $"{h.Values["w"]}");

            var (z, i, _) = Game(100f, 5f, RuleOn("missing", new GameplayValue(1f))); var level = z.Load(null); z.Run(20f);
            Check("RULE B7 a variable that does not exist: said once, nothing else", !i.Values.ContainsKey("missing") && Warnings("'missing'") == 1, $"{Warnings("'missing'")}");

            var hold = RuleOn("v", new GameplayValue(1), type: RuleType.Director); hold.IgnoreScoreFilter = true; hold.Values[0].MinValue = new GameplayValue(0); hold.Values[0].MaxValue = new GameplayValue(10);
            var (o, p, q) = Game(3, 5f, hold); q.UseDirector = q.UseDDASmoothing = q.UseDirectorSmoothing = true; o.Load(null); o.Run(20f); bool atLimit = p.Values["v"] is 0; p.Values["v"] = 7; o.Run(0.05f);
            Check("RULE B9 the Director still holds a variable at its limit: moved by the game, it goes back at once", atLimit && p.Values["v"] is int back && back < 7, $"{atLimit} {p.Values["v"]}");

            var w = new World(5, 0.5f, 0f); w.Config.Rules[0].Values[0].MinValue = new GameplayValue(-1f); w.Config.Rules[0].Values[0].MaxValue = new GameplayValue(1f); w.Start().Run(7200f);
            Check("RULE B8 at its limit it is not drawn for the holdouts either, so the two groups stay comparable", w.Firings.Count == 1 && w.Cases.Count(c => c.Applied) == 1 && w.Cases.Count <= 8, $"{w.Firings.Count} firings, {w.Cases.Count(c => c.Applied)} applied, {w.Cases.Count(c => !c.Applied)} held out");
        }

        // ---- The game acts while it is told of a verdict.
        {
            (OIDDAManager m, Levels x, GameplayGlobals g) Two()
            {
                var (x, g, c) = Game(100f, 10f, RuleOn("v", new GameplayValue(1f)), RuleOn("w", new GameplayValue(1f))); g.Values["w"] = 100f; c.UseAdaptiveLearning = c.LearningSettings.ApplyLearning = true;
                return (x.Of(x.Load(null)), x, g);
            }
            var (m, x, g) = Two(); int told = 0, thrown;
            m.OnDecisionEvaluated += e => { told++; ORS.Instance.QuickSender("s", 0.95f); };
            x.Run(11f); g.Values["s"] = 0.5f; thrown = x.Run(60f);
            Check("RULE C1 the handler sends a value that makes a rule fire: no verdict is lost", thrown == 0 && told == m.EvaluationCount && told > 2, $"{thrown} exceptions, told {told}, kept {m.EvaluationCount}, decisions {m.DecisionCount}");

            (m, x, g) = Two(); told = 0; m.OnDecisionEvaluated += e => { if (++told == 1) ORS.Instance.ClearLearningState(); };
            x.Run(11f); g.Values["s"] = 0.5f; thrown = x.Run(60f); var trust = new List<RuleTrust>(); m.GetRuleTrust(trust);
            Check("RULE C2 the handler clears the learning: the verdicts of before are told, but nothing is kept of them", thrown == 0 && told == 2 && m.EvaluationCount == 0 && trust.Count == 0, $"{thrown} exceptions, told {told}, kept {m.EvaluationCount}, trust {trust.Count}");
            g.Values["s"] = 0.95f; x.Run(11f); g.Values["s"] = 0.5f; x.Run(60f);
            Check("RULE C3 ... and the learning goes on after it", m.EvaluationCount > 0 && told > 2);

            (m, x, g) = Two(); told = 0; m.OnDecisionEvaluated += e => { if (++told == 1) { m.OnDisable(); m.OnEnable(); } };
            x.Run(11f); g.Values["s"] = 0.5f; thrown = x.Run(60f);
            Check("RULE C4 the handler turns the manager off and on", thrown == 0 && told >= 2, $"{thrown} exceptions, told {told}");
        }

        // ---- A config that is not finished yet.
        {
            (int thrown, GameplayGlobals g, float score) With(Action<OIDDAConfig> change, bool debug = false)
            {
                var (x, g, c) = Game(100f, 5f, RuleOn("v", new GameplayValue(1f))); c.UseAdaptiveLearning = c.UseExperienceModel = c.UseProfiling = c.UseDirector = true; c.ProfileSettings.UseDirectorSignalsForStruggling = true; change(c);
                x.Of(x.Load(null)).DebugMode = debug; return (x.Run(6f), g, MetricsAggregator.CalculateOverallScore(c.Metrics, g.Values));
            }
            var metric = With(c => { c.Metrics.Add(new Metrics()); c.Metrics.Add(null); }); int said = Warnings("no name");
            var metricDebug = With(c => { c.Metrics.Insert(0, new Metrics()); c.Metrics.Add(null); }, true);
            Check("RULE D1 a metric with no name, or none at all: left out, the rest works", metric.thrown == 0 && V(metric.g) < 100f && metric.score == 0.95f && metricDebug.thrown == 0, $"{metric.thrown} {metricDebug.thrown} exceptions, v {V(metric.g)}");
            Check("RULE D2 ... said once", said == 1, $"{said}");
            var clause = With(c => c.Rules[0].Condition = new RuleCondition { Clauses = new() { new ConditionClause() } });
            Check("RULE D3 a condition with no name is not met", clause.thrown == 0 && V(clause.g) == 100f && Warnings("no name") == 1, $"{clause.thrown} exceptions, v {V(clause.g)}");
            foreach (var smoothing in new[] { false, true })
            {
                var target = With(c => { c.UseDDASmoothing = c.UseDirectorSmoothing = smoothing; c.Rules.Insert(0, RuleOn(null, new GameplayValue(1f), type: RuleType.All)); });
                Check($"RULE D4 a value with no variable: the other rules work (smoothing {smoothing})", target.thrown == 0 && V(target.g) < 100f && Warnings("no name") == 1, $"{target.thrown} exceptions, v {V(target.g)}, said {Warnings("no name")}");
            }
        }
    }
}
#endif
