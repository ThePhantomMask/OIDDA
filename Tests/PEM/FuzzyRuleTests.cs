#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// Fuzzy logic: what the DDA does with a condition that is met in part.
static partial class PemTests
{
    /// <summary> Met over 50, in part from 40 to 60 with a margin of 10: at 45 the degree is 0.25, at 50 0.5, at 55 0.75. </summary>
    static RuleCondition Over50(string variable, float margin = 10f) => new()
    {
        Clauses = new() { new ConditionClause { MetricName = variable, Operator = ComparisonOperator.Greater, CompareValue = new GameplayValue(50f), FuzzyMargin = margin } }
    };

    /// <summary> One level with fuzzy logic and one rule on v, met over 50 of x: what v is after the seconds (6: one firing), and how many times the rule fired. </summary>
    static (object v, int fired) Partly(object start, float x, GameplayValue value, AdjustmentOperator op = AdjustmentOperator.Subtract, Action<Rule, OIDDAConfig, GameplayGlobals> change = null,
        float seconds = 6f, bool debug = false)
    {
        var r = RuleOn("v", value, op); r.Condition = Over50("x"); var (l, g, c) = Game(start, 5f, r); g.Values["x"] = x;
        c.UseFuzzyLogic = c.UseAdaptiveLearning = true; change?.Invoke(r, c, g);
        var m = l.Of(l.Load(null)); m.DebugMode = debug; l.Run(seconds);
        return (g.Values["v"], m.DecisionCount);
    }

    static void FuzzyRuleTests()
    {
        GameplayValue F(float v) => new(v);
        GameplayValue I(int v) => new(v);

        // ---- The rule acts in proportion.
        {
            var at = new[] { (30f, 0f), (40f, 0f), (42f, 0.1f), (45f, 0.25f), (50f, 0.5f), (55f, 0.75f), (60f, 1f), (90f, 1f) };
            var plain = at.Select(a => 100f - (float)Partly(100f, a.Item1, F(10f)).v).ToArray();
            Check("FUZZY R1 a float moves in proportion to the degree", at.Zip(plain, (a, d) => Near(d, 10f * a.Item2)).All(ok => ok), string.Join(" ", plain));
            var smooth = at.Select(a =>
            {
                var r = RuleOn("v", F(10f)); r.Condition = Over50("x"); var (l, g, c) = Game(100f, 5f, r); g.Values["x"] = a.Item1; c.UseFuzzyLogic = c.UseDDASmoothing = true; c.SmoothingSpeed = 0.5f;
                l.Load(null); l.Run(5.6f); float soon = 100f - V(g); g.Values["s"] = 0.5f; l.Run(30f); return (soon, end: 100f - V(g));
            }).ToArray();
            Check("FUZZY R2 ... with the smoothing too, a little at a time", at.Zip(smooth, (a, d) => Near(d.end, 10f * a.Item2, 0.1f) && (a.Item2 == 0f ? d.soon == 0f : d.soon > 0f && d.soon < 9f * a.Item2)).All(ok => ok), string.Join(" ", smooth));

            var under = Partly(100f, 45f, F(10f)); var sharp = Partly(100f, 45f, F(10f), change: (r, c, g) => c.UseFuzzyLogic = false); var margin0 = Partly(100f, 45f, F(10f), change: (r, c, g) => r.Condition = Over50("x", 0f));
            Check("FUZZY R3 under the threshold the rule acts already: not without fuzzy logic, nor without a margin", under is (97.5f, 1) && sharp is (100f, 0) && margin0 is (100f, 0), $"{under} {sharp} {margin0}");
            var always = Partly(100f, 0f, F(10f), change: (r, c, g) => r.Condition = null);
            Check("FUZZY R4 a rule with no condition acts in full", always is (90f, 1), $"{always}");
        }

        // ---- The example of Docs/FuzzyLogic.md.
        {
            object Example(bool all, bool fuzzy = true) => Partly(20f, 0f, F(10f), change: (r, c, g) =>
            {
                g.Values["Health"] = 38f; g.Values["Ammo"] = 12; c.UseFuzzyLogic = fuzzy;
                r.Condition = new RuleCondition { RequireAll = all, Clauses = new() { new ConditionClause { MetricName = "Health", Operator = ComparisonOperator.Less, CompareValue = F(40f), FuzzyMargin = 10f },
                    new ConditionClause { MetricName = "Ammo", Operator = ComparisonOperator.LessOrEqual, CompareValue = I(10), FuzzyMargin = 5f } } };
            }).v;
            Check("FUZZY R5 the example of the document: 17 with AND, 14 with OR, 20 without fuzzy logic", Near((float)Example(true), 17f) && Near((float)Example(false), 14f) && Example(true, false) is 20f, $"{Example(true)} {Example(false)} {Example(true, false)}");
        }

        // ---- Degree 0: the rule has not fired.
        {
            (float v, float w, int fired) Wait(float x)
            {
                var first = RuleOn("v", F(10f)); first.Condition = Over50("x"); var second = RuleOn("w", F(1f)); second.Condition = Over50("go", 0f);
                var (l, g, c) = Game(100f, 30f, first, second); g.Values["x"] = x; g.Values["w"] = 100f; g.Values["go"] = 0f; c.UseFuzzyLogic = c.UseAdaptiveLearning = c.LearningSettings.ApplyLearning = true;
                var m = l.Of(l.Load(null)); l.Run(95f); int fired = m.DecisionCount; g.Values["go"] = 100f; l.Run(1f); return (V(g), (float)g.Values["w"], fired);
            }
            var none = Wait(40f); var little = Wait(42f);
            Check("FUZZY R6 degree 0: no decision, and the cooldown stays free for the other rules", none is (100f, 99f, 0), $"{none}");
            Check("FUZZY R7 ... a low degree is a firing like any other: the others wait", little.v < 100f && little.w == 100f && little.fired == 3, $"{little}");
        }

        // ---- How each type moves.
        {
            int Go(int from, int to, float degree) => StrengthScaler.ScaleByDegree(I(from), I(to), degree).IntValue;
            var half = MathF.BitDecrement(0.5f);
            Check("FUZZY R8 a change of 1 happens from degree 0.5 up, in both directions", Go(10, 11, 0.01f) == 10 && Go(10, 11, half) == 10 && Go(10, 11, 0.5f) == 11 && Go(10, 9, 0.01f) == 10 && Go(10, 9, half) == 10 && Go(10, 9, 0.5f) == 9);
            Check("FUZZY R9 a larger one is rounded to the nearest, halves away from zero", Go(10, 15, 0.5f) == 13 && Go(10, 5, 0.5f) == 7 && Go(-10, -15, 0.5f) == -13 && Go(0, 9, 0.5f) == 5 && Go(0, -9, 0.5f) == -5 && Go(0, 10, 0.26f) == 3 && Go(0, 10, 0.24f) == 2 && Go(0, 10, 0.04f) == 0);
            Check("FUZZY R10 large ints: exact, and no overflow", Go(int.MinValue, int.MaxValue, 0.5f) == 0 && Go(int.MaxValue, int.MinValue, 0.5f) == -1 && Go(2_000_000_001, 2_000_000_003, 0.5f) == 2_000_000_002 && Go(0, 2_000_000_003, 0.5f) == 1_000_000_002 &&
                Go(int.MinValue, int.MaxValue, 1f) == int.MaxValue && Go(int.MaxValue - 1, int.MaxValue, 0.25f) == int.MaxValue - 1, $"{Go(int.MinValue, int.MaxValue, 0.5f)} {Go(int.MaxValue, int.MinValue, 0.5f)}");
            Check("FUZZY R11 the learned strength still moves an int by 1 at least", StrengthScaler.Scale(I(10), I(11), 0.01f).IntValue == 11 && StrengthScaler.Scale(I(10), I(9), 0.01f).IntValue == 9);

            var apart = new (GameplayValue from, GameplayValue to)[] { (new(false), new(true)), (new("a"), new("b")), (new(new BoundingBox()), new(new BoundingBox { Maximum = new Vector3(1, 1, 1) })),
                (new(new BoundingSphere()), new(new BoundingSphere { Radius = 1f })), (new(new Rectangle()), new(new Rectangle { Size = new Vector2(1, 1) })), (new(new Texture()), new(new Texture())), (new(new CubeTexture()), new(new CubeTexture())) };
            Check("FUZZY R12 bool, string, box, sphere, rectangle and textures: nothing under 0.5, all from 0.5 up", apart.All(p => Equals(StrengthScaler.ScaleByDegree(p.from, p.to, half).Value, p.from.Value) && Equals(StrengthScaler.ScaleByDegree(p.from, p.to, 0.5f).Value, p.to.Value)),
                string.Join(" ", apart.Where(p => !Equals(StrengthScaler.ScaleByDegree(p.from, p.to, half).Value, p.from.Value) || !Equals(StrengthScaler.ScaleByDegree(p.from, p.to, 0.5f).Value, p.to.Value)).Select(p => p.to.Type)));
            var blended = new (GameplayValue from, GameplayValue to)[] { (F(1f), F(3f)), (new(new Vector2(1, 2)), new(new Vector2(3, 4))), (new(new Vector3(1, 2, 3)), new(new Vector3(3, 4, 5))), (new(new Vector4(1, 2, 3, 4)), new(new Vector4(3, 4, 5, 6))),
                (new(new Color(0, 0, 0)), new(new Color(1, 1, 1))), (new(Quaternion.Identity), new(new Quaternion(1, 0, 0, 0))), (new(Transform.Default), new(new Transform { Translation = new Vector3(4, 0, 0), Orientation = Quaternion.Identity, Scale = new Vector3(1, 1, 1) })),
                (new(new Matrix()), new(new Matrix { TranslationVector = new Float3(1, 0, 0) })) };
            Check("FUZZY R13 float, vectors, color, quaternion, transform and matrix are blended, on both sides of 0.5", blended.All(p => new[] { 0.25f, 0.75f }.All(d => Equals(StrengthScaler.ScaleByDegree(p.from, p.to, d).Value, GameplayValueOperations.Lerp(p.from, p.to, d).Value) &&
                !Equals(StrengthScaler.ScaleByDegree(p.from, p.to, d).Value, p.to.Value))) && StrengthScaler.ScaleByDegree(F(1f), F(3f), 0.25f).FloatValue == 1.5f);
            var every = apart.Concat(blended).Append((from: I(10), to: I(11))).ToList();
            Check("FUZZY R14 every type: degree 0, NaN or under 0 changes nothing, 1 is the rule as it is", every.Count == 16 && every.All(p => new[] { 0f, -1f, float.NaN }.All(d => Equals(StrengthScaler.ScaleByDegree(p.from, p.to, d).Value, p.from.Value)) &&
                new[] { 1f, 2f }.All(d => Equals(StrengthScaler.ScaleByDegree(p.from, p.to, d).Value, p.to.Value))));

            var low = Partly(10, 42f, I(1)); var mid = Partly(10, 50f, I(1)); var three = Partly(10, 45f, I(6)); var up = Partly(10, 45f, I(6), AdjustmentOperator.Add, (r, c, g) => g.Values["s"] = 0.05f);
            Check("FUZZY R15 in the game, an int that would move by 0 has not fired", low is (10, 0) && mid is (9, 1) && three is (8, 1) && up is (14, 2), $"{low} {mid} {three} {up}");
            var no = Partly(true, 49f, new(false), AdjustmentOperator.Set); var yes = Partly(true, 50f, new(false), AdjustmentOperator.Set);
            Check("FUZZY R16 ... nor a bool under 0.5", no is (true, 0) && yes is (false, 1), $"{no} {yes}");
            var text = Partly("a", 49f, new("b"), AdjustmentOperator.Set); var text2 = Partly("a", 50f, new("b"), AdjustmentOperator.Set); var box = new BoundingBox { Maximum = new Vector3(1, 1, 1) };
            var box1 = Partly(new BoundingBox(), 49f, new(box), AdjustmentOperator.Set); var box2 = Partly(new BoundingBox(), 50f, new(box), AdjustmentOperator.Set);
            Check("FUZZY R17 ... nor a string or a box", text is ("a", 0) && text2 is ("b", 1) && box1.fired == 0 && box1.v.Equals(new BoundingBox()) && box2.fired == 1 && box2.v.Equals(box), $"{text} {text2} {box1.fired} {box2.fired}");
            void Free(Rule r, OIDDAConfig c, GameplayGlobals g) => r.IgnoreScoreFilter = true;
            var t0 = Partly(true, 49f, new(true), AdjustmentOperator.Toggle, Free, 11f); var t1 = Partly(true, 50f, new(true), AdjustmentOperator.Toggle, Free, 6f); var t2 = Partly(true, 50f, new(true), AdjustmentOperator.Toggle, Free, 11f);
            Check("FUZZY R18 Toggle: from 0.5 up, each firing turns it", t0 is (true, 0) && t1 is (false, 1) && t2 is (true, 2), $"{t0} {t1} {t2}");

            void Both(Rule r, OIDDAConfig c, GameplayGlobals g) { g.Values["b"] = true; r.Values.Add(new RuleValue { TargetGlobal = "b", Value = new(false), Operator = AdjustmentOperator.Set }); }
            GameplayGlobals seen = null; var mixed = Partly(100f, 45f, F(10f), change: (r, c, g) => { Both(r, c, g); seen = g; });
            Check("FUZZY R19 a rule with a float and a bool: each value goes its own way", mixed is (97.5f, 1) && seen.Values["b"] is true, $"{mixed} {seen.Values["b"]}");
        }

        // ---- The limits, and a value reached a step at a time.
        {
            void Limits(Rule r, OIDDAConfig c, GameplayGlobals g) { r.Values[0].MinValue = F(0f); r.Values[0].MaxValue = F(100f); }
            var inside = Partly(3f, 45f, F(10f), change: Limits); var cut = Partly(3f, 50f, F(10f), change: Limits); var still = Partly(0f, 50f, F(10f), change: Limits, seconds: 60f);
            Check("FUZZY R20 the limits of the rule hold, and at the limit it does not fire", inside is (0.5f, 1) && cut is (0f, 1) && still is (0f, 0), $"{inside} {cut} {still}");
            var outside0 = Partly(120f, 40f, F(10f), change: Limits); var outside = Partly(120f, 42f, F(10f), change: Limits);
            Check("FUZZY R21 out of its limits, a value goes back to them as soon as the rule fires: with degree 0 it does not", outside0 is (120f, 0) && outside is (100f, 1), $"{outside0} {outside}");
            var once = Partly(100f, 50f, F(20f), AdjustmentOperator.Set); var twice = Partly(100f, 50f, F(20f), AdjustmentOperator.Set, seconds: 11f); var later = Partly(100f, 50f, F(20f), AdjustmentOperator.Set, seconds: 101f);
            Check("FUZZY R22 a Set at half degree goes half of what is left at each firing", once.v is 60f && twice.v is 40f && Near((float)later.v, 20f, 0.01f) && later.fired >= 15, $"{once} {twice} {later}");
            var stop = Partly(10, 45f, I(0), AdjustmentOperator.Set, seconds: 200f); var end = Partly(10, 50f, I(0), AdjustmentOperator.Set, seconds: 200f);
            Check("FUZZY R23 ... an int stops short of its value under 0.5, and reaches it from 0.5 up", stop.v is 1 && end.v is 0, $"{stop} {end}");
        }

        // ---- The learned strength and the degree are two things.
        {
            float To(float strength, float degree) { new RuleValue { Value = F(10f), Operator = AdjustmentOperator.Subtract }.TryChange(F(100f), strength, out var to, degree); return to.FloatValue; }
            Check("FUZZY R24 strength times degree, with a strength under and over 1", To(0.5f, 0.5f) == 97.5f && To(2f, 0.5f) == 90f && To(2f, 0.25f) == 95f && To(2f, 1f) == 80f && To(1f, 0.25f) == 97.5f, $"{To(0.5f, 0.5f)} {To(2f, 0.5f)} {To(2f, 0.25f)}");
            bool Moves(float degree, out int to) { bool moved = new RuleValue { Value = I(1), Operator = AdjustmentOperator.Subtract }.TryChange(I(10), 0.25f, out var v, degree); to = v.IntValue; return moved; }
            Check("FUZZY R25 an int: the strength keeps its minimum of 1, and the degree is applied to that", !Moves(0.4f, out var a) && a == 10 && Moves(0.5f, out var b) && b == 9 && Moves(1f, out var d) && d == 9);

            // The score does not read v: whatever the rule does, the verdicts are the same, so the learning must go the same way.
            (List<float> strengths, List<float> moves) Learn(float x, bool worse)
            {
                var r = RuleOn("v", F(8f)); r.Condition = Over50("x"); var (l, g, c) = Game(4096f, 40f, r); g.Values["x"] = x; c.UseFuzzyLogic = c.UseAdaptiveLearning = c.LearningSettings.ApplyLearning = true;
                var m = l.Of(l.Load(null)); var moves = new List<float>(); float last = 4096f; if (worse) g.Values["s"] = 0.71f;
                while (Time.GameTime < 900f) { l.Run(0.1f); if (V(g) == last) continue; moves.Add(last - V(g)); last = V(g); if (worse) g.Values["s"] = MathF.Min(1f, (float)g.Values["s"] + 0.07f); }
                var h = new List<DecisionRecord>(); m.GetDecisionHistory(h); return (h.Select(k => k.Strength).ToList(), moves);
            }
            foreach (var worse in new[] { false, true })
            {
                var part = Learn(45f, worse); var full = Learn(90f, worse); string how = worse ? "a rule that gets weaker" : "a rule that gets stronger";
                Check($"FUZZY R26 {how}: the decisions keep the learned strength, without the degree", part.strengths.Count > 5 && part.strengths.SequenceEqual(full.strengths) && (worse ? part.strengths.Min() < 0.6f : part.strengths.Max() > 1.4f),
                    string.Join(" ", part.strengths) + " / " + string.Join(" ", full.strengths));
                Check($"FUZZY R27 ... and it moves the value by strength times degree", part.moves.Count == part.strengths.Count && part.moves.Zip(part.strengths, (v, s) => Near(v, 8f * s * 0.25f, 0.01f)).All(ok => ok), string.Join(" ", part.moves));
            }
        }

        // ---- The holdouts.
        {
            var types = new (object start, GameplayValue value, AdjustmentOperator op)[] { (100f, F(10f), AdjustmentOperator.Subtract), (10, I(1), AdjustmentOperator.Subtract), (10, I(5), AdjustmentOperator.Set), (true, new(false), AdjustmentOperator.Set), ("a", new("b"), AdjustmentOperator.Set) };
            int yes = 0, no = 0; var wrong = new List<string>();
            foreach (var (start, value, op) in types)
            {
                var r = RuleOn("v", value, op); r.Condition = Over50("x"); var (l, g, _) = Game(start, 1e6f, r); l.Load(null); var ctx = new DifficultyContext(0.95f, 0.3f, 0.7f);
                foreach (var smoothing in new[] { false, true }) foreach (var strength in new[] { 0.25f, 1f, 2f })
                    for (float x = 38f; x <= 62f; x += 0.5f)
                    {
                        g.Values["v"] = start; g.Values["x"] = x; var s = new SmoothingManager();
                        bool would = RuleApplier.WouldFire(r, g.Values, ctx, smoothing, null, s, strength, true), does = RuleApplier.ApplyRule(r, g.Values, ctx, smoothing, null, s, 1f, false, null, strength, useFuzzyLogic: true);
                        if (would) yes++; else no++;
                        if (would != does || !smoothing && does != !Equals(g.Values["v"], start)) wrong.Add($"{value.Type} {op} {smoothing} {strength} {x}: {would} {does}");
                    }
            }
            Check("FUZZY R28 WouldFire says what ApplyRule does, at every degree", wrong.Count == 0 && yes > 300 && no > 300, $"{yes} {no} " + string.Join(", ", wrong.Take(5)));

            World Draw(float x, Action<World> change = null) { var w = new World(3, 0.5f, 0f) { Period = 45f }; w.Config.UseFuzzyLogic = true; w.Config.Rules[0].Condition = Over50("x"); w.Globals.Values["x"] = x; change?.Invoke(w); return w.Start(30f).Run(3600f); }
            void Flip(World w) { w.Globals.Values["b"] = true; w.Config.Rules[0].IgnoreScoreFilter = true; w.Config.Rules[0].Context = RuleApplicationContext.WhenTooDifficult; w.Config.Rules[0].Values[0] = new RuleValue { TargetGlobal = "b", Operator = AdjustmentOperator.Toggle }; }
            var never = Draw(40f); var part = Draw(45f); var flat = Draw(49f, Flip); var flips = Draw(50f, Flip);
            Check("FUZZY R29 a rule with degree 0, or with a change of nothing, is not drawn for the holdouts", never.Cases.Count == 0 && flat.Cases.Count == 0 && flips.Cases.Any(c => c.Applied) && flips.Cases.Any(c => !c.Applied), $"{never.Cases.Count} {flat.Cases.Count} {flips.Cases.Count}");
            Check("FUZZY R30 a rule met in part is drawn as usual, with its learned strength and not the degree", part.Cases.Count(c => c.Applied) > 5 && part.Cases.Count(c => !c.Applied) > 5 && part.Cases.All(c => c.Strength == 1f) && Near((float)part.Globals.Values["v0"], -0.25f * part.Firings.Count),
                $"{part.Cases.Count} cases, {part.Firings.Count} firings, v {part.Globals.Values["v0"]}");
        }

        // ---- The exceptions.
        {
            (object v, int fired) Except(float x, float y, bool debug = false) => Partly(100f, x, F(10f), debug: debug, change: (r, c, g) =>
            {
                g.Values["y"] = y; r.RuleExceptions = new() { new RuleException { Condition = Over50("y"), Values = new() { new RuleValue { TargetGlobal = "v", Value = F(4f), Operator = AdjustmentOperator.Subtract } } } };
            });
            var under = Except(45f, 49f); var over = Except(45f, 51f); var alone = Except(30f, 51f); var neither = Except(30f, 49f);
            Check("FUZZY R31 an exception is sharp, whatever its margin, and acts in full; under its threshold the rule acts, at its own degree", under is (97.5f, 1) && over is (96f, 1) && alone is (96f, 1) && neither is (100f, 0), $"{under} {over} {alone} {neither}");
            Except(45f, 51f, true); bool whole = Debug.Lines.Any(l => l.Contains("Decision: ") && l.Contains(", strength 1.00, degree 1.00")); Except(45f, 49f, true); bool quarter = Debug.Lines.Any(l => l.Contains("Decision: ") && l.Contains(", strength 1.00, degree 0.25"));
            Check("FUZZY R32 the log of a decision says the degree: 1 for an exception", whole && quarter, $"{whole} {quarter}");
            Partly(100f, 90f, F(10f), change: (r, c, g) => c.UseFuzzyLogic = false, debug: true);
            Check("FUZZY R33 ... and nothing with fuzzy logic off", Debug.Lines.Any(l => l.Contains("Decision: ")) && !Debug.Lines.Any(l => l.Contains("degree")));
        }

        // ---- What stays as it was: the Director, the score filter, the context.
        {
            List<float> Directed(float x, bool fuzzy, float cooldown, float seconds = 30f)
            {
                var r = RuleOn("v", F(10f), type: RuleType.All); r.Condition = Over50("x"); var (l, g, c) = Game(10000f, cooldown, r); g.Values["x"] = x; c.UseDirector = true; c.DirectorUpdateInterval = 1f; c.UseFuzzyLogic = fuzzy;
                var d = l.Of(l.Load(null)).Director; d.StressRiseRate = d.StressDecayRate = d.FatigueGainRate = 0f; // the Director always finds the game difficult
                var moves = new List<float>(); float last = 10000f; for (float t = 0f; t < seconds; t += 0.1f) { l.Run(0.1f); if (V(g) != last) moves.Add(last - V(g)); last = V(g); }
                return moves;
            }
            // With this cooldown the DDA never comes to act.
            var below = Directed(49f, true, 1e6f); var above = Directed(51f, true, 1e6f); var off = Directed(51f, false, 1e6f); var both = Directed(45f, true, 5f);
            Check("FUZZY R34 a rule of both systems: the Director keeps its sharp condition and acts in full", below.Count == 0 && above.Count > 10 && above.All(v => v == 10f) && above.SequenceEqual(off), $"{below.Count} {above.Count} {off.Count}");
            Check("FUZZY R35 ... while the DDA acts with it in part", both.Count >= 2 && both.All(v => v == 2.5f), string.Join(" ", both));

            (object, int) At(float score, AdjustmentOperator op, Action<Rule> change = null) => Partly(100f, 45f, F(10f), op, (r, c, g) => { g.Values["s"] = score; change?.Invoke(r); });
            Check("FUZZY R36 the score filter is the same: in part or not, only the operators that fit the score", At(0.5f, AdjustmentOperator.Subtract) is (100f, 0) && At(0.95f, AdjustmentOperator.Add) is (100f, 0) && At(0.05f, AdjustmentOperator.Subtract) is (100f, 0) && At(0.05f, AdjustmentOperator.Add).Item1 is > 100f);
            Check("FUZZY R37 ... and so is the context", At(0.95f, AdjustmentOperator.Subtract, r => r.Context = RuleApplicationContext.WhenTooEasy) is (100f, 0) && At(0.95f, AdjustmentOperator.Subtract, r => r.Context = RuleApplicationContext.WhenTooDifficult) is (97.5f, 1) &&
                At(0.5f, AdjustmentOperator.Subtract, r => { r.Context = RuleApplicationContext.WhenBalanced; r.IgnoreScoreFilter = true; }) is (97.5f, 1));
        }

        // ---- The saved holdouts.
        {
            string Print(bool fuzzy, Action<Rule> change = null)
            {
                var r = new Rule { RuleName = "r", Values = new() { new RuleValue { TargetGlobal = "v", Value = F(1f), Operator = AdjustmentOperator.Subtract } }, Condition = new RuleCondition
                {
                    Clauses = new() { new ConditionClause { MetricName = "a", Operator = ComparisonOperator.Greater, CompareValue = F(5f) }, new ConditionClause { MetricName = "b", Operator = ComparisonOperator.Less, CompareValue = I(5) }, new ConditionClause { MetricName = "c", CompareValue = new(true) } },
                    ExperienceClauses = new() { new ExperienceClause { Value = 60f } }
                }, RuleExceptions = new() { new RuleException { Condition = Over50("y", 0f) } } };
                change?.Invoke(r); return ConfigFingerprint.OfRule(r, new OIDDAConfig { UseFuzzyLogic = fuzzy }, 0.3f, 0.7f, 30f, 60f);
            }
            void All(Rule r) { foreach (var x in r.Condition.Clauses) x.FuzzyMargin = 2f; r.Condition.ExperienceClauses[0].FuzzyMargin = 2f; }
            var before = Print(false);
            Check("FUZZY R38 off, with or without margins, the fingerprint is that of cb66ac1", before == "c752db7277679410" && Print(false, All) == before, before);
            Check("FUZZY R39 on with every margin at 0: the same too", Print(true) == before);
            Check("FUZZY R40 margins with no effect do not count: not over 0, not finite, on a bool, in an exception", new Action<Rule>[] { r => r.Condition.Clauses[0].FuzzyMargin = -1f, r => r.Condition.Clauses[0].FuzzyMargin = float.NaN, r => r.Condition.Clauses[1].FuzzyMargin = float.PositiveInfinity,
                r => r.Condition.Clauses[2].FuzzyMargin = 2f, r => r.Condition.ExperienceClauses[0].FuzzyMargin = -1f, r => r.RuleExceptions[0].Condition.Clauses[0].FuzzyMargin = 2f }.All(x => Print(true, x) == before) &&
                Print(true, All) == Print(true, r => { All(r); r.Condition.Clauses[2].FuzzyMargin = 3f; r.RuleExceptions[0].Condition.Clauses[0].FuzzyMargin = 2f; }));
            var each = new Action<Rule>[] { null, All, r => r.Condition.Clauses[0].FuzzyMargin = 2f, r => r.Condition.Clauses[0].FuzzyMargin = 3f, r => r.Condition.Clauses[1].FuzzyMargin = 2f, r => r.Condition.ExperienceClauses[0].FuzzyMargin = 2f, r => r.Condition.ExperienceClauses[0].FuzzyMargin = 3f }.Select(x => Print(true, x)).ToList();
            Check("FUZZY R41 each margin of a number or of a dimension gives another fingerprint", each.Distinct().Count() == each.Count, string.Join(" ", each));
            Check("FUZZY R42 a rule with no condition has no margins", Print(true, r => r.Condition = null) == Print(false, r => r.Condition = null) && Print(true, r => r.Condition.Clauses = null) == Print(false, r => r.Condition.Clauses = null));

            World Play(bool fuzzy, float margin) { var w = new World(3, 0.5f, 0f) { Period = 45f }; w.Config.UseFuzzyLogic = fuzzy; w.Config.Rules[0].Condition = Over50("x", margin); w.Globals.Values["x"] = 90f; return w.Start(30f); }
            (int kept, int warned) Import((bool, float) old, (bool, float) now)
            {
                var saved = Play(old.Item1, old.Item2).Run(1800f).Manager.ExportLearningState(); var w = Play(now.Item1, now.Item2); Debug.Lines.Clear(); w.Manager.ImportLearningState(saved); return (w.Effects.Count, Warnings("were discarded"));
            }
            var turned = Import((false, 10f), (true, 10f)); var wider = Import((true, 10f), (true, 20f)); var same = Import((true, 10f), (true, 10f)); var flat = Import((false, 10f), (true, 0f));
            Check("FUZZY R43 through a save: the cases are discarded when the margins in use change, and kept otherwise", turned == (0, 1) && wider == (0, 1) && same == (1, 0) && flat == (1, 0), $"{turned} {wider} {same} {flat}");
        }

        // ---- Off, or with no margins: nothing changes.
        {
            void Conditions(OIDDAConfig c, float margin, bool more)
            {
                ConditionClause On(string name, ComparisonOperator op, GameplayValue value) => new() { MetricName = name, Operator = op, CompareValue = value, FuzzyMargin = margin };
                c.Rules[0].Condition = new RuleCondition { RequireAll = false, Clauses = new() { On("Health", ComparisonOperator.Less, F(70f)), On("Enemies", ComparisonOperator.LessOrEqual, I(3)) }, ExperienceClauses = new() { new ExperienceClause { Value = 30f, MinConfidence = 0.1f, FuzzyMargin = margin } } };
                c.Rules[0].RuleExceptions = new() { new RuleException { Condition = new RuleCondition { Clauses = new() { On("Health", ComparisonOperator.Less, F(20f)) } }, Values = new() { new RuleValue { TargetGlobal = "EnemyDamage", Value = F(0.5f), Operator = AdjustmentOperator.Multiply } } } };
                c.Rules[1].Condition = new RuleCondition { Clauses = new() { On("Health", ComparisonOperator.Less, F(80f)) } };
                if (!more) return;
                c.Rules[0].Type = RuleType.All; c.UseExperienceModel = c.LearningSettings.UseHoldouts = true; c.LearningSettings.HoldoutProbability = 0.3f; c.LearningSettings.HoldoutSeed = 5; c.UseDDASmoothing = false;
            }
            List<string> Trace(bool fuzzy, float margin, bool more) => Norm(Program.RunGame(c => { Conditions(c, margin, more); c.UseFuzzyLogic = fuzzy; }));
            foreach (var more in new[] { false, true })
            {
                string how = more ? "with the experience model, holdouts and a rule of both systems" : "with smoothing and adaptive learning";
                var off = Trace(false, 0f, more); var on = Trace(true, 0f, more); var unused = Trace(false, 10f, more); var used = Trace(true, 10f, more);
                int said = on.Count(l => l.Contains(", degree 1.00")); on = on.Select(l => l.Replace(", degree 1.00", "")).ToList();
                Check($"FUZZY R44 on with every margin at 0: the same game, {how}", said > 3 && off.SequenceEqual(on), $"{said} " + FirstDiff(off.ToArray(), on));
                Check($"FUZZY R45 off with the margins set: the same game and the same log, {how}", off.SequenceEqual(unused), FirstDiff(off.ToArray(), unused));
                Check($"FUZZY R46 ... on with the margins set it is another game, {how}", used.Any(l => l.Contains(", degree 0.")) && !off.SequenceEqual(used) && !used.Any(l => l.StartsWith("E ")));
            }
        }

        // ---- The variable is already going, or has already gone, where the rule takes it in full.
        {
            (Levels l, GameplayGlobals g, OIDDAManager m) Smooth(RuleType type, float x)
            {
                var r = RuleOn("v", F(20f), AdjustmentOperator.Set, type); r.IgnoreScoreFilter = true; r.Condition = Over50("x"); var (l, g, c) = Game(100f, 5f, r); g.Values["x"] = x;
                c.UseFuzzyLogic = c.UseAdaptiveLearning = c.UseDDASmoothing = c.UseDirectorSmoothing = true; c.UseDirector = type == RuleType.All; c.SmoothingSpeed = 0.5f; c.DirectorUpdateInterval = 0f;
                return (l, g, l.Of(l.Load(null)));
            }
            var (both, bothG, bothM) = Smooth(RuleType.All, 52f); both.Run(30f);
            Check("FUZZY R48 a rule of both systems: while the Director takes the variable all the way, the DDA does not take it away to go part of it", bothM.DecisionCount == 0 && Near(V(bothG), 20f, 0.5f), $"{bothM.DecisionCount} {V(bothG)}");
            var (one, oneG, oneM) = Smooth(RuleType.DDA, 90f); one.Run(40f); int fired = oneM.DecisionCount; float there = V(oneG); oneG.Values["x"] = 45f; one.Run(40f);
            Check("FUZZY R49 a change done in full is done: with a lower degree the rule does not fire for the little the smoothing left", fired == 1 && oneM.DecisionCount == 1 && V(oneG) == there && there != 20f, $"{fired} {oneM.DecisionCount} {there} {V(oneG)}");
            var (part, partG, partM) = Smooth(RuleType.DDA, 50f); part.Run(6f); partG.Values["x"] = 90f; part.Run(40f);
            Check("FUZZY R50 ... from part of the way it still goes on to the end when the degree rises", partM.DecisionCount >= 2 && Near(V(partG), 20f, 0.5f), $"{partM.DecisionCount} {V(partG)}");
        }
        // ---- Nothing more to collect at every cycle.
        {
            var r = RuleOn("v", F(10f)); r.Condition = Over50("x"); var (l, g, _) = Game(100f, 1e6f, r); g.Values["x"] = 55f; l.Load(null); var ctx = new DifficultyContext(0.95f, 0.3f, 0.7f);
            long Used(bool fuzzy) { RuleApplier.WouldFire(r, g.Values, ctx, useFuzzyLogic: fuzzy); long from = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 1000; i++) RuleApplier.WouldFire(r, g.Values, ctx, useFuzzyLogic: fuzzy); return GC.GetAllocatedBytesForCurrentThread() - from; }
            long off = Used(false), on = Used(true);
            Check("FUZZY R47 fuzzy logic allocates nothing more", on <= off, $"{off} {on}");
        }
    }

    // Fuzzy logic with several players: each one has their own values, so their own degree.
    static void FuzzyMultiplayerTests()
    {
        // ---- One rule, one config, a degree for each player.
        {
            var r = RuleOn("v", new GameplayValue(10f)); r.Condition = Over50("x"); var (l, g, c) = Game(100f, 5f, r); g.Values["x"] = 45f; c.UseFuzzyLogic = c.UseAdaptiveLearning = true;
            var m = l.Of(l.Load(null)); m.DebugMode = true;
            var ps = new[] { 55f, 40f, 90f }.Select((x, i) => { var p = m.RegisterPlayer((uint)i + 1); p.QuickSender("x", x); return p; }).ToArray();
            l.Run(6f);
            var v = ps.Select(p => p.QuickReceiver<float>("v")).ToArray();
            Check("FUZZY M1 each player at their own degree: 0.25, 0.75, 0 and 1", V(g) == 97.5f && v.SequenceEqual(new[] { 92.5f, 100f, 90f }), $"{V(g)} {string.Join(" ", v)}");
            Check("FUZZY M2 ... degree 0 is not a decision, for that player alone", m.DecisionCount == 1 && ps.Select(p => p.DecisionCount).SequenceEqual(new[] { 1, 0, 1 }), $"{m.DecisionCount} {string.Join(" ", ps.Select(p => p.DecisionCount))}");
            Check("FUZZY M3 ... and the log says the degree of each", new[] { "0.25", "0.75", "1.00" }.All(d => Debug.Lines.Count(s => s.Contains("Decision: ") && s.Contains(", degree " + d)) == 1) && !Debug.Lines.Any(s => s.Contains("degree 0.00")));

            m.ResumePlayer(9, m.ParkPlayer(1)); var back = m.GetContext(9); float before = back.QuickReceiver<float>("v"); int fired = back.DecisionCount; l.Run(30f);
            float moved = before - back.QuickReceiver<float>("v"); int more = back.DecisionCount - fired;
            Check("FUZZY M4 a player parked and resumed goes on at their degree", more > 0 && moved == 7.5f * more, $"{moved} in {more}");
        }

        // ---- Off: the margins of the config do nothing, for any player.
        {
            var r = RuleOn("v", new GameplayValue(10f)); r.Condition = Over50("x"); var (l, g, _) = Game(100f, 5f, r); g.Values["x"] = 45f; var m = l.Of(l.Load(null));
            var p1 = m.RegisterPlayer(1); p1.QuickSender("x", 55f); l.Run(6f);
            Check("FUZZY M5 off: all or nothing for every player", V(g) == 100f && p1.QuickReceiver<float>("v") == 90f, $"{V(g)} {p1.QuickReceiver<float>("v")}");
        }

        // ---- The holdouts of a player, and their save.
        {
            (World w, OIDDAContext p) Play(float margin, float x)
            {
                var w = new World(3, 0.5f, 0f); w.Config.UseFuzzyLogic = true; w.Config.Rules[0].Condition = Over50("x", margin); w.Globals.Values["x"] = 0f; w.Start(30f);
                var p = w.Manager.RegisterPlayer(1); p.QuickSender("x", x); p.QuickSender("s", 0.95f); return (w, p);
            }
            List<HoldoutCase> Cases(OIDDAContext p) { var list = new List<HoldoutCase>(); p.GetHoldoutCases(list); return list; }
            var (one, p1) = Play(10f, 45f); one.Run(3600f); var cases = Cases(p1); float v = p1.QuickReceiver<float>("v0");
            Check("FUZZY M6 a rule met in part is drawn for that player, with the learned strength and not the degree", cases.Count(k => k.Applied) > 5 && cases.Count(k => !k.Applied) > 5 && cases.All(k => k.Strength == 1f) && Near(v, -0.25f * p1.DecisionCount, 0.01f) && Cases(one.Manager.DefaultContext).Count == 0,
                $"{cases.Count} cases, {p1.DecisionCount} decisions, v {v}, default {Cases(one.Manager.DefaultContext).Count}");
            var (none, p0) = Play(10f, 40f); none.Run(1200f);
            Check("FUZZY M7 ... and not at degree 0", Cases(p0).Count == 0);

            var saved = one.Manager.ExportLearningState(1);
            (int kept, int warned) Import(float margin) { var (w, p) = Play(margin, 45f); Debug.Lines.Clear(); w.Manager.ImportLearningState(1, saved); var e = new List<HoldoutEffect>(); p.GetHoldoutEffects(e); return (e.Count, Warnings("were discarded")); }
            var same = Import(10f); var other = Import(20f);
            Check("FUZZY M8 the save of a player: kept with the same margins, its holdouts discarded with others", same == (1, 0) && other == (0, 1), $"{same} {other}");
        }

        // ---- The group: a Director, so its rules stay sharp. What it publishes can have a margin in the rules of the players.
        {
            (float group, float player) Grouped(float gx, float margin, bool fuzzy = true)
            {
                var rule = RuleOn("v0", new GameplayValue(1f)); rule.IgnoreScoreFilter = true; rule.Condition = Over50("gx", margin);
                var w = new World(5, 0f, 0f); w.Config.UseFuzzyLogic = fuzzy; w.Config.UseDirector = true; w.Globals.Values["gx"] = gx;
                w.Config.Rules[0].Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = OIDDAGroupVariables.PlayerCount, Operator = ComparisonOperator.Greater, CompareValue = new GameplayValue(3), FuzzyMargin = 2f } } };
                w.Start(30f, m => m.GroupConfig = new FlaxEngine.JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { UpdateInterval = 1f, UseSmoothing = false, GroupRules = new() { rule } } });
                var p = w.Manager.RegisterPlayer(1); p.QuickSender("s", 0.95f); w.Run(40f); return (w.Manager.Group.GetValue<float>("v0"), p.DecisionCount == 0 ? 0f : p.QuickReceiver<float>("v0") / p.DecisionCount);
            }
            var under = Grouped(49f, 10f); var over = Grouped(51f, 10f); var sharp = Grouped(51f, 0f); var off = Grouped(51f, 10f, false);
            Check("FUZZY M9 the rules of a group stay sharp, whatever their margin", under.group == 0f && over.group < 0f && over.group == MathF.Round(over.group) && over.group == sharp.group && over.group == off.group, $"{under} {over} {sharp} {off}");
            Check("FUZZY M10 a rule of a player can be met in part by a variable of the group: 2 players, over 3 with a margin of 2", over.player == -0.25f && off.player == 0f, $"{over} {off}");
        }
    }
}
#endif
