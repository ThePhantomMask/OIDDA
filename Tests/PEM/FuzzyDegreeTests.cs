#if PEM
using System;
using System.Collections.Generic;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// Fuzzy logic: how much a condition is met.
static partial class PemTests
{
    // A profile in which the player is only aggressive.
    sealed class AggressiveOnly : IPlayerProfile
    {
        public float GetScore(PlayerStyle style) => style == PlayerStyle.Aggressive ? 0.8f : 0.1f;
        public float GetConfidence(PlayerStyle style) => 1f;
        public bool IsStyle(PlayerStyle style) => style == PlayerStyle.Aggressive;
    }

    static void FuzzyDegreeTests()
    {
        Check("FUZZY A1 off by default, with sharp thresholds", !new OIDDAConfig().UseFuzzyLogic && new ConditionClause().FuzzyMargin == 0f && new ExperienceClause().FuzzyMargin == 0f);

        const ComparisonOperator Greater = ComparisonOperator.Greater, GreaterEq = ComparisonOperator.GreaterOrEqual, Less = ComparisonOperator.Less, LessEq = ComparisonOperator.LessOrEqual,
            Equal = ComparisonOperator.Equal, NotEqual = ComparisonOperator.NotEqual, Contains = ComparisonOperator.Contains;
        var operators = new[] { Greater, GreaterEq, Less, LessEq, Equal, NotEqual, Contains };
        float noMargin = float.NaN, endless = float.PositiveInfinity;

        static ConditionClause Clause(ComparisonOperator op, GameplayValue compare, float margin, string name = "x") => new() { MetricName = name, Operator = op, CompareValue = compare, FuzzyMargin = margin };
        static float Degree(ConditionClause clause, object value) => clause.Degree(new() { ["x"] = value });
        static float Of(ComparisonOperator op, object value, object compare, float margin) => Degree(Clause(op, GameplayValue.ConvertObject(compare), margin), value);
        // The degrees of one operator at some values, against the expected ones.
        static (bool ok, string text) Ramp(ComparisonOperator op, object compare, float margin, params (object v, float degree)[] points)
        {
            bool ok = true; string text = "";
            foreach (var (v, degree) in points) { float d = Of(op, v, compare, margin); ok &= Near(d, degree, 1e-5f); text += $"{op}({v})={d} "; }
            return (ok, text);
        }
        // The same as Evaluate, and exactly 0 or 1.
        static bool Sharp(ConditionClause clause, object value) => Degree(clause, value) == (clause.Evaluate(new() { ["x"] = value }) ? 1f : 0f);

        // ---- B: a clause on a variable.
        {
            void Check2(string name, params (bool ok, string text)[] ramps) { bool ok = true; string text = ""; foreach (var r in ramps) { ok &= r.ok; text += r.text; } Check(name, ok, text); }

            (object, float)[] rise = { (5f, 0f), (7.9f, 0f), (8f, 0f), (8.5f, 0.125f), (9f, 0.25f), (10f, 0.5f), (11f, 0.75f), (12f, 1f), (12.1f, 1f), (50f, 1f) };
            (object, float)[] fall = Array.ConvertAll(rise, p => (p.Item1, 1f - p.Item2));
            Check2("FUZZY B1 Float, Greater and GreaterOrEqual: 0 at a margin under the value, 0.5 at it, 1 at a margin over it", Ramp(Greater, 10f, 2f, rise), Ramp(GreaterEq, 10f, 2f, rise));
            Check2("FUZZY B2 ... Less and LessOrEqual: the opposite", Ramp(Less, 10f, 2f, fall), Ramp(LessEq, 10f, 2f, fall));
            (object, float)[] tent = { (7f, 0f), (8f, 0f), (8.5f, 0.25f), (9f, 0.5f), (10f, 1f), (10.0005f, 1f), (11f, 0.5f), (11.5f, 0.25f), (12f, 0f), (13f, 0f) };
            Check2("FUZZY B3 ... Equal: 1 at the value, 0 from a margin away on each side; NotEqual the opposite", Ramp(Equal, 10f, 2f, tent), Ramp(NotEqual, 10f, 2f, Array.ConvertAll(tent, p => (p.Item1, 1f - p.Item2))));

            (object, float)[] riseInt = { (0, 0f), (6, 0f), (7, 0.125f), (9, 0.375f), (10, 0.5f), (11, 0.625f), (14, 1f), (20, 1f) };
            (object, float)[] tentInt = { (5, 0f), (6, 0f), (7, 0.25f), (9, 0.75f), (10, 1f), (12, 0.5f), (14, 0f), (15, 0f) };
            Check2("FUZZY B4 Int, every operator", Ramp(Greater, 10, 4f, riseInt), Ramp(GreaterEq, 10, 4f, riseInt), Ramp(Less, 10, 4f, Array.ConvertAll(riseInt, p => (p.Item1, 1f - p.Item2))),
                Ramp(LessEq, 10, 4f, Array.ConvertAll(riseInt, p => (p.Item1, 1f - p.Item2))), Ramp(Equal, 10, 4f, tentInt), Ramp(NotEqual, 10, 4f, Array.ConvertAll(tentInt, p => (p.Item1, 1f - p.Item2))));
            Check2("FUZZY B5 values and a compare value under 0, and a margin under 1 for an Int", Ramp(Greater, -5f, 1f, (-6f, 0f), (-5.5f, 0.25f), (-5f, 0.5f), (-4f, 1f)), Ramp(Less, -3, 0.5f, (-4, 1f), (-3, 0.5f), (-2, 0f)), Ramp(Equal, -3, 0.5f, (-4, 0f), (-3, 1f), (-2, 0f)));

            Check("FUZZY B6 Equal: all that Evaluate takes as equal is 1, even with a margin smaller than its tolerance", Of(Equal, 1.0009f, 1f, 0.0005f) == 1f && Of(NotEqual, 1.0009f, 1f, 0.0005f) == 0f &&
                Of(Equal, 1.0009f, 1f, 1f) == 1f && Of(Equal, 1.002f, 1f, 0.0005f) == 0f && Of(NotEqual, 1.002f, 1f, 0.0005f) == 1f);

            bool sharp = true; string where = "";
            foreach (var op in operators)
                foreach (float margin in new[] { 0f, -0f, -3f, noMargin, endless, float.NegativeInfinity })
                    foreach (var (v, c) in new (object, object)[] { (9f, 10f), (10f, 10f), (11f, 10f), (9, 10), (10, 10), (11, 10) })
                        if (!Sharp(Clause(op, GameplayValue.ConvertObject(c), margin), v)) { sharp = false; where += $"{op} {v} {c} {margin}; "; }
            Check("FUZZY B7 a margin of 0, negative or not finite: sharp, as Evaluate", sharp && Of(GreaterEq, 10f, 10f, 0f) == 1f && Of(Greater, 10f, 10f, 0f) == 0f && Of(GreaterEq, 11f, 10f, noMargin) == 1f && Of(GreaterEq, 9f, 10f, endless) == 0f, where);

            sharp = true; where = "";
            foreach (var op in operators)
                foreach (float odd in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
                    foreach (var (v, c) in new[] { (odd, 10f), (10f, odd), (odd, odd) })
                        if (!Sharp(Clause(op, new GameplayValue(c), 2f), v)) { sharp = false; where += $"{op} {v} {c}; "; }
            Check("FUZZY B8 a value or a compare value that is not finite: sharp", sharp && Of(Greater, float.PositiveInfinity, 10f, 2f) == 1f && Of(Less, float.NaN, 10f, 2f) == 0f && Of(NotEqual, float.NaN, 10f, 2f) == 0f, where);

            Check("FUZZY B9 the ends of Int do not overflow", Of(Greater, int.MaxValue, int.MinValue, 1f) == 1f && Of(Greater, int.MinValue, int.MaxValue, 1f) == 0f && Of(Less, int.MinValue, int.MaxValue, 1f) == 1f &&
                Of(Equal, int.MinValue, int.MaxValue, 1000f) == 0f && Of(NotEqual, int.MaxValue, int.MinValue, 1000f) == 1f && Of(Greater, int.MaxValue, int.MaxValue - 1, 2f) == 0.75f &&
                Near(Of(Greater, int.MaxValue, int.MinValue, 4294967296f), 1f) && Near(Of(Equal, 0, int.MinValue, 4294967296f), 0.5f));
            Check("FUZZY B10 very small and very large margins and values: no NaN", Of(Greater, 10f, 10f, float.Epsilon) == 0.5f && Of(Greater, 11f, 10f, float.Epsilon) == 1f && Of(Less, 11f, 10f, float.Epsilon) == 0f && Of(Equal, 10f, 10f, float.Epsilon) == 1f &&
                Of(Greater, 11f, 10f, float.MaxValue) == 0.5f && Of(Greater, float.MaxValue, -float.MaxValue, float.MaxValue) == 1f && Of(Less, float.MaxValue, -float.MaxValue, float.Epsilon) == 0f &&
                Of(Equal, float.MaxValue, -float.MaxValue, float.Epsilon) == 0f && Near(Of(Greater, float.MaxValue, 0f, float.MaxValue), 1f) && Near(Of(Less, float.MaxValue / 2f, 0f, float.MaxValue), 0.25f));

            sharp = true; where = "";
            var others = new (object v, object c)[] { (9, 10f), (9.5f, 10), (true, 1f), (true, 1), (true, true), (true, false), ("a", "a"), ("a", "b"), ("9", 10f), (9.5, 10f), (9L, 10), (null, 1f), (null, 1), (null, ""),
                (new Vector2(1, 1), new Vector2(1, 2)), (new Vector3(1, 1, 1), new Vector3(1, 1, 2)), (new Vector4(1, 1, 1, 1), new Vector4(1, 1, 1, 1)), (new Color(0.5f, 0.5f, 0.5f), new Color(0.5f, 0.5f, 0.6f)), (Quaternion.Identity, Quaternion.Identity), (new Vector3(1, 1, 1), 3f) };
            foreach (var op in operators)
                foreach (var (v, c) in others)
                    if (!Sharp(Clause(op, GameplayValue.ConvertObject(c), 2f), v)) { sharp = false; where += $"{op} {v ?? "null"} {c}; "; }
            Check("FUZZY B11 other types, mixed types and null: sharp, whatever the margin", sharp, where);
            Check("FUZZY B12 ... null, double and long read as 0, as in Evaluate, but never in part", Of(Less, null, 1f, 2f) == 1f && Of(Greater, null, 1f, 2f) == 0f && Of(Equal, null, 1f, 2f) == 0f && Of(Less, 9.5, 10f, 20f) == 1f);
            Check("FUZZY B13 Contains: sharp on texts, never met on numbers", Of(Contains, "boss fight", "boss", 2f) == 1f && Of(Contains, "fight", "boss", 2f) == 0f && Of(Contains, 10f, 10f, 2f) == 0f && Of(Contains, 10, 10, 2f) == 0f);
            Check("FUZZY B14 a variable that is missing, or a clause with no name: 0", Clause(Less, new GameplayValue(10f), 2f, "y").Degree(new() { ["x"] = 1f }) == 0f && Clause(NotEqual, new GameplayValue(10), 2f, "y").Degree(new()) == 0f &&
                Clause(Less, new GameplayValue(10f), 2f, null).Degree(new() { ["x"] = 1f }) == 0f && Clause(Less, new GameplayValue(10f), 2f, "").Degree(new() { [""] = 1f }) == 0f);
            Check("FUZZY B15 Evaluate does not read the margin", !Clause(Greater, new GameplayValue(10f), 5f).Evaluate(new() { ["x"] = 9f }) && Clause(Greater, new GameplayValue(10f), 5f).Evaluate(new() { ["x"] = 10.1f }) && !Clause(Equal, new GameplayValue(10), 5f).Evaluate(new() { ["x"] = 9 }));
        }

        // ---- C: a clause on the experience.
        // Frustration 70 with confidence 0.6, stress 20 with confidence 1, no data for fatigue.
        static PlayerExperience Snapshot(float frustration = 70f) => new(50f, 1f, 50f, 1f, 20f, 1f, 50f, 1f, 50f, 0f, frustration, 0.6f);
        static ExperienceClause Feels(ExperienceClauseMode mode, float value, float margin, ExperienceDimension dimension = ExperienceDimension.Frustration, float confidence = 0.5f) =>
            new() { Dimension = dimension, Mode = mode, Value = value, FuzzyMargin = margin, MinConfidence = confidence };
        const ExperienceClauseMode AtLeast = ExperienceClauseMode.AtLeast, AtMost = ExperienceClauseMode.AtMost;
        {
            bool ok = true; string text = "";
            foreach (var (value, degree) in new[] { (0f, 0f), (49f, 0f), (50f, 0f), (55f, 0.25f), (60f, 0.5f), (65f, 0.75f), (70f, 1f), (71f, 1f), (100f, 1f) })
            {
                float up = Feels(AtLeast, 60f, 10f).Degree(Snapshot(value)), down = Feels(AtMost, 60f, 10f).Degree(Snapshot(value));
                ok &= Near(up, degree, 1e-5f) && Near(down, 1f - degree, 1e-5f); text += $"{value}: {up} {down}; ";
            }
            Check("FUZZY C1 AtLeast rises around the value, AtMost falls", ok, text);
            Check("FUZZY C2 it reads its own dimension", Near(Feels(AtMost, 25f, 10f, ExperienceDimension.Stress).Degree(Snapshot()), 0.75f));

            ok = true; text = "";
            foreach (var mode in new[] { AtLeast, AtMost })
                foreach (float margin in new[] { 0f, 10f, 1000f })
                {
                    float off = Feels(mode, 50f, margin, confidence: 0f).Degree(default), overall = Feels(mode, 0f, margin, ExperienceDimension.Overall, 0f).Degree(Snapshot()),
                        noData = Feels(mode, 50f, margin, ExperienceDimension.Fatigue, 0f).Degree(Snapshot()), unsure = Feels(mode, 70f, margin, confidence: 0.61f).Degree(Snapshot());
                    ok &= off == 0f && overall == 0f && noData == 0f && unsure == 0f; text += $"{mode} {margin}: {off} {overall} {noData} {unsure}; ";
                }
            Check("FUZZY C3 not known is 0 whatever the margin: model off, Overall, no data, confidence under the minimum", ok, text);
            Check("FUZZY C4 ... and the minimum itself is enough, with no part of its own", Feels(AtLeast, 70f, 10f, confidence: 0.6f).Degree(Snapshot()) == 0.5f);

            ok = true; text = "";
            foreach (var mode in new[] { AtLeast, AtMost })
                foreach (var (value, compare, margin) in new[] { (59f, 60f, 0f), (60f, 60f, 0f), (61f, 60f, 0f), (59f, 60f, -5f), (60f, 60f, noMargin), (61f, 60f, endless), (float.NaN, 60f, 10f), (float.PositiveInfinity, 60f, 10f), (60f, float.NaN, 10f), (60f, float.NegativeInfinity, 10f) })
                {
                    var clause = Feels(mode, compare, margin); float d = clause.Degree(Snapshot(value));
                    if (d != (clause.Evaluate(Snapshot(value)) ? 1f : 0f)) { ok = false; text += $"{mode} {value} {compare} {margin}: {d}; "; }
                }
            Check("FUZZY C5 a margin of 0, negative or not finite, or a value that is not finite: sharp, as Evaluate", ok && Feels(AtLeast, 60f, 0f).Degree(Snapshot(60f)) == 1f && Feels(AtLeast, 60f, noMargin).Degree(Snapshot(59f)) == 0f && Feels(AtMost, 60f, 10f).Degree(Snapshot(float.NaN)) == 0f, text);
            Check("FUZZY C6 Evaluate does not read the margin", !Feels(AtLeast, 60f, 10f).Evaluate(Snapshot(59f)) && Feels(AtLeast, 60f, 10f).Evaluate(Snapshot(60f)) && Feels(AtMost, 60f, 10f).Evaluate(Snapshot(60f)) && !Feels(AtMost, 60f, 10f).Evaluate(Snapshot(61f)));
            Check("FUZZY C7 a mode that does not exist is never met", Feels((ExperienceClauseMode)9, 60f, 10f).Degree(Snapshot(60f)) == 0f);
        }

        // ---- D: a whole condition.
        {
            var values = new Dictionary<string, object> { ["x"] = 10f, ["n"] = 10, ["boss"] = true };
            var ctx = new DifficultyContext(0.5f, 0.3f, 0.7f, new AggressiveOnly(), Snapshot()); var nothing = new DifficultyContext(0.5f, 0.3f, 0.7f);
            // Met by 0.25, 0.5, 0.75, 0 and 1, and a style that is there and one that is not.
            var quarter = Clause(Greater, new GameplayValue(11f), 2f); var half = Clause(Less, new GameplayValue(10), 3f, "n"); var most = Clause(GreaterEq, new GameplayValue(9f), 2f);
            var none = Clause(Greater, new GameplayValue(20f), 2f); var full = Clause(Equal, new GameplayValue(true), 2f, "boss"); var upset = Feels(AtLeast, 72f, 10f);
            StyleClause Style(PlayerStyle s) => new() { Style = s }; var isStyle = Style(PlayerStyle.Aggressive); var notStyle = Style(PlayerStyle.Defensive);

            static RuleCondition All(bool and, List<ConditionClause> clauses, List<StyleClause> styles = null, List<ExperienceClause> feelings = null) => new() { RequireAll = and, Clauses = clauses, StyleClauses = styles, ExperienceClauses = feelings };
            bool Is(float expected, RuleCondition c) => Near(c.Degree(values, ctx), expected, 1e-5f);

            Check("FUZZY D1 no clauses at all, empty or null lists: 1", new RuleCondition().Degree(values, nothing) == 1f && All(false, null).Degree(values, ctx) == 1f && All(true, null).Degree(values, ctx) == 1f &&
                All(false, new(), new(), new()).Degree(values, ctx) == 1f && All(true, new(), null, new()).Degree(values, ctx) == 1f);
            Check("FUZZY D2 RequireAll is the lowest degree, in any order", Is(0.25f, All(true, new() { most, quarter, half })) && Is(0.25f, All(true, new() { quarter, half, most })) && Is(0.5f, All(true, new() { full, most, half })) && Is(0f, All(true, new() { full, none, most })) && Is(1f, All(true, new() { full, full })));
            Check("FUZZY D3 otherwise the highest", Is(0.75f, All(false, new() { most, quarter, half })) && Is(0.75f, All(false, new() { quarter, half, most })) && Is(0.5f, All(false, new() { none, half, quarter })) && Is(1f, All(false, new() { quarter, full, none })) && Is(0f, All(false, new() { none, none })));
            Check("FUZZY D4 a style clause is 0 or 1 among the others", Is(0.5f, All(true, new() { half }, new() { isStyle })) && Is(0f, All(true, new() { half }, new() { notStyle })) && Is(1f, All(false, new() { half }, new() { isStyle })) && Is(0.5f, All(false, new() { half }, new() { notStyle })));
            Check("FUZZY D5 ... and not met without a profile", All(true, new() { half }, new() { isStyle }).Degree(values, nothing) == 0f && All(false, new() { half }, new() { isStyle }).Degree(values, nothing) == 0.5f);
            Check("FUZZY D6 an experience clause counts in part, and as 0 with the model off", Is(0.4f, All(true, new() { half }, null, new() { upset })) && Is(0.4f, All(false, new() { quarter }, new() { notStyle }, new() { upset })) && Is(0.25f, All(true, new() { quarter }, new() { isStyle }, new() { upset })) &&
                All(true, new() { half }, null, new() { upset }).Degree(values, nothing) == 0f && All(false, new() { half }, null, new() { upset }).Degree(values, nothing) == 0.5f);
            Check("FUZZY D7 null clauses are skipped", Is(0.5f, All(true, new() { null, half, null }, new() { null }, new() { null })) && Is(0.5f, All(false, new() { null, half }, new() { null }, new() { null })) && Is(0.4f, All(true, new() { null }, new() { null, isStyle }, new() { null, upset })));
            Check("FUZZY D8 ... only null clauses: 1 with RequireAll, otherwise 0", Is(1f, All(true, new() { null }, new() { null }, new() { null })) && Is(0f, All(false, new() { null }, new() { null }, new() { null })) && Is(0f, All(false, new(), null, new() { null })));

            var large = All(true, new() { full, most, half }, new() { isStyle }, new() { upset }); var either = All(false, new() { none, quarter, half }, new() { notStyle }, new() { upset });
            float sum = large.Degree(values, ctx) + either.Degree(values, ctx); long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++) sum += large.Degree(values, ctx) + either.Degree(values, ctx);
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            Check("FUZZY D9 no allocations", used == 0 && Near(sum / 2001f, 0.9f), $"{used} {sum / 2001f}");
        }

        // ---- E: conditions at random.
        {
            var random = new Random(17); var ops = new[] { Greater, GreaterEq, Less, LessEq, Equal, NotEqual };
            // Few different values, so that the thresholds are often hit.
            object Number() => random.Next(8) switch { 0 => null, 1 => random.Next(2) == 0, 2 => $"{random.Next(3)}", 3 or 4 => random.Next(6), _ => random.Next(12) * 0.5f };
            RuleCondition Any(float margin)
            {
                T Maybe<T>(T clause) where T : class => random.Next(8) == 0 ? null : clause;
                float Margin() => margin * random.Next(1, 7);
                var c = new RuleCondition { RequireAll = random.Next(2) == 0, Clauses = new(), StyleClauses = random.Next(4) == 0 ? null : new(), ExperienceClauses = new() };
                for (int i = random.Next(4); i > 0; i--) c.Clauses.Add(Maybe(Clause(ops[random.Next(ops.Length)], GameplayValue.ConvertObject(Number()), Margin(), "abcd"[random.Next(4)].ToString())));
                if (c.StyleClauses != null && random.Next(3) == 0) c.StyleClauses.Add(Maybe(new StyleClause { Style = (PlayerStyle)random.Next(7), Mode = (StyleClauseMode)random.Next(4) }));
                for (int i = random.Next(3); i > 0; i--) c.ExperienceClauses.Add(Maybe(Feels(random.Next(2) == 0 ? AtLeast : AtMost, random.Next(5) * 20f, Margin() * 10f, (ExperienceDimension)random.Next(7), random.Next(3) * 0.5f)));
                return c;
            }
            (Dictionary<string, object>, DifficultyContext) State() => (new() { ["a"] = Number(), ["b"] = Number(), ["c"] = Number() },
                new DifficultyContext(0.5f, 0.3f, 0.7f, random.Next(3) == 0 ? null : new AggressiveOnly(), random.Next(4) == 0 ? default : Snapshot(random.Next(6) * 20f)));

            int met = 0, wrong = 0, partly = 0, outside = 0, split = 0; const int Count = 20000;
            for (int i = 0; i < Count; i++)
            {
                var c = Any(0f); var (v, ctx) = State(); bool isMet = c.IsMet(v, ctx);
                if (isMet) met++; if (c.Degree(v, ctx) != (isMet ? 1f : 0f)) wrong++;
            }
            Check("FUZZY E1 with every margin at 0 the degree is IsMet, for 20000 conditions at random", wrong == 0 && met > Count / 10 && met < Count * 9 / 10, $"{wrong} wrong, {met} met");

            for (int i = 0; i < Count; i++)
            {
                var c = Any(0.5f); var (v, ctx) = State(); float d = c.Degree(v, ctx), expected = c.RequireAll ? 1f : 0f; int clauses = 0;
                if (!(d >= 0f && d <= 1f)) outside++; if (d > 0f && d < 1f) partly++;
                void Add(float one) => expected = c.RequireAll ? Math.Min(expected, one) : Math.Max(expected, one);
                foreach (var x in c.Clauses) { clauses++; if (x != null) Add(x.Degree(v)); }
                foreach (var x in c.StyleClauses ?? new()) { clauses++; if (x != null) Add(x.Evaluate(ctx.Profile) ? 1f : 0f); }
                foreach (var x in c.ExperienceClauses) { clauses++; if (x != null) Add(x.Degree(ctx.Experience)); }
                if (d != (clauses == 0 ? 1f : expected)) split++;
            }
            Check("FUZZY E2 with margins it is always from 0 to 1, and the lowest or the highest of its clauses", outside == 0 && split == 0 && partly > Count / 20, $"{outside} outside, {split} different, {partly} in part");

            int back = 0, between = 0; outside = 0;
            for (int i = 0; i < 2000; i++)
            {
                bool whole = random.Next(2) == 0; float compare = random.Next(-50, 50), margin = (float)Math.Pow(10.0, random.NextDouble() * 6.0 - 3.0); var c = whole ? new GameplayValue((int)compare) : new GameplayValue(compare);
                float previous = -1f, step = Math.Max(margin / 7f, whole ? 1f : 0.0001f);
                for (int s = -10; s <= 10; s++)
                {
                    float at = compare + s * step; object v = whole ? (object)(int)MathF.Round(at) : at; float up = Degree(Clause(Greater, c, margin), v), down = Degree(Clause(LessEq, c, margin), v), feel = Feels(AtLeast, compare, margin).Degree(Snapshot(at));
                    float same = Degree(Clause(Equal, c, margin), v), other = Degree(Clause(NotEqual, c, margin), v);
                    if (up < previous || !Near(up + down, 1f, 1e-6f) || !Near(same + other, 1f, 1e-6f) || (!whole && up != feel)) back++;
                    foreach (float d in new[] { up, down, same, other, feel }) if (!(d >= 0f && d <= 1f)) outside++;
                    if (up > 0f && up < 1f) between++; previous = up;
                }
            }
            Check("FUZZY E3 a larger value never lowers Greater, and the opposite operators add up to 1", back == 0 && outside == 0 && between > 2000, $"{back} wrong, {outside} outside, {between} in part");
        }
    }
}
#endif
