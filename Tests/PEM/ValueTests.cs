#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// What a rule writes in the variables of the game: the types of the engine, and the smoothing.
static partial class PemTests
{
    static Rule RuleOn(string target, GameplayValue value, AdjustmentOperator op = AdjustmentOperator.Subtract, RuleType type = RuleType.DDA) =>
        new Rule { RuleName = "r" + target + op, Type = type, Values = new() { new RuleValue { TargetGlobal = target, Value = value, Operator = op } } };

    /// <summary> One level. The score is too hard until the test changes it. </summary>
    static (Levels x, GameplayGlobals g, OIDDAConfig c) Game(object start, float cooldown, params Rule[] rules)
    {
        var x = new Levels(GlobalType.Single); var g = Levels.Variables(); g.Values["v"] = start; g.Values["s"] = 0.95f;
        var c = Levels.Config(1f); c.Rules.Clear(); c.Rules.AddRange(rules);
        x.Plugin.Settings.Global = g; x.Plugin.Settings.Config = new JsonAssetReference<OIDDAConfig> { Instance = c };
        x.Cooldown = cooldown;
        return (x, g, c);
    }

    static void ValueTests()
    {
        // ---- Vectors: the engine gives Float or Double ones.
        {
            var one = new GameplayValue(new Vector3(1, 1, 1));
            object After(object start, GameplayValue v, bool smoothing = false) { var (x, g, c) = Game(start, 5f, RuleOn("v", v)); c.UseDDASmoothing = smoothing; c.SmoothingSpeed = 1f; x.Load(null); x.Run(6f); return g.Values["v"]; }
            Check("VALUE A1 a rule on a Float3", After(new Float3(5, 6, 7), one) is Float3 { X: 4, Y: 5, Z: 6 }, After(new Float3(5, 6, 7), one).ToString());
            Check("VALUE A2 ... with smoothing", After(new Float3(5, 6, 7), one, true) is Float3 { X: 4, Y: 5, Z: 6 });
            Check("VALUE A3 a Double3 stays a Double3", After(new Double3(5, 6, 7), one) is Double3 { X: 4, Y: 5, Z: 6 });
            Check("VALUE A4 with two and four components", After(new Float2(5, 6), new GameplayValue(new Vector2(1, 1))) is Float2 { X: 4, Y: 5 } && After(new Double4(5, 6, 7, 8), new GameplayValue(new Vector4(1, 1, 1, 1))) is Double4 { W: 7 });
            Check("VALUE A5 a variable of a type OIDDA does not know is left as it is", After(5u, new GameplayValue(1f)) is 5u && After(5u, new GameplayValue(1f), true) is 5u && Debug.Lines.Any(l => l.StartsWith("W ") && l.Contains("UInt32")));
            Check("VALUE A6 a text with nothing in it yet can be set", SetNull() is "x");
            object SetNull() { var (x, g, c) = Game(null, 5f, RuleOn("v", new GameplayValue("x"), AdjustmentOperator.Set)); x.Load(null); x.Run(6f); return g.Values["v"]; }

            var (y, h, _) = Game(new Float3(1, 2, 3), 5f); y.Load(null); var ors = ORS.Instance;
            Check("VALUE A7 the game reads a Vector3, whatever the engine keeps", ors.QuickReceiver<Vector3>("v") == new Vector3(1, 2, 3) && ors.QuickReceiver<Float3>("v").Z == 3 && ors.QuickReceiver<Double3>("v").Z == 3 && ors.QuickReceiver<float>("v") == 0f);
            h.Values["v"] = new Double3(1, 2, 3); ors.QuickSender("v", new Vector3(4, 5, 6));
            Check("VALUE A8 ... and what it sends does not change the type of the variable", h.Values["v"] is Double3 { X: 4, Z: 6 });
            Check("VALUE A9 a metric reads the length, as for a Vector3", OIDDAValue.ToFloat(new Float3(3, 4, 0)) == 5f && OIDDAValue.ToFloat(new Double2(3, 4)) == 5f && OIDDAValue.ToFloat(new Float4(0, 3, 4, 0)) == 5f);
        }

        // ---- Smoothing: how much of a change gets done.
        {
            float Done(float start, float change, float speed = 0.5f, float seconds = 30f)
            {
                var (x, g, c) = Game(start, 5f, RuleOn("v", new GameplayValue(change))); c.UseDDASmoothing = true; c.SmoothingSpeed = speed;
                x.Load(null); while (!Moved(g, start) && Time.GameTime < 20f) x.Run(0.1f);
                g.Values["s"] = 0.5f; x.Run(seconds); return (start - V(g)) / change;
            }
            static bool Moved(GameplayGlobals g, float start) => V(g) != start;
            var parts = new[] { Done(100f, 5f), Done(0.5f, 0.05f), Done(0.05f, 0.005f), Done(0.001f, 0.0001f) };
            Check("VALUE B1 a change is done to 99% at least, however small", parts.All(p => p > 0.985f && p < 1.001f), string.Join(", ", parts.Select(p => p.ToString("P1"))));
            var quick = Done(0.05f, 0.005f, 0.1f, 1f);
            Check("VALUE B2 ... and still a little at a time", quick > 0.02f && quick < 0.5f, quick.ToString("P1"));
            var speeds = new[] { 1f, 1.5f, 5f, float.PositiveInfinity }.Select(s => Done(100f, 5f, s, 1f)).ToArray();
            Check("VALUE B3 a speed of 1 or more is at once, never NaN", speeds.All(p => MathF.Abs(p - 1f) < 1e-4f), string.Join(", ", speeds));
            var still = new[] { 0f, -1f }.Select(s => { var (x, g, c) = Game(100f, 5f, RuleOn("v", new GameplayValue(5f))); c.UseDDASmoothing = true; c.SmoothingSpeed = s; x.Load(null); x.Run(10f); return V(g); }).ToArray();
            Check("VALUE B4 a speed of 0 or less does not move", still.All(v => v == 100f), string.Join(", ", still));
        }

        // ---- Several rules on one variable.
        {
            float Together(bool smoothing, params Rule[] rules)
            {
                var (x, g, c) = Game(100f, 30f, rules); c.UseDDASmoothing = smoothing; c.SmoothingSpeed = 0.9f;
                x.Load(null); x.Run(31f); g.Values["s"] = 0.5f; x.Run(20f); return V(g);
            }
            Rule Take(float v) => RuleOn("v", new GameplayValue(v));
            var two = Take(5f); two.Values.Add(new RuleValue { TargetGlobal = "v", Value = new GameplayValue(3f), Operator = AdjustmentOperator.Subtract });
            float plain = Together(false, Take(5f), Take(3f)), smooth = Together(true, Take(5f), Take(3f)), inOne = Together(true, two);
            Check("VALUE C1 two rules on one variable add up, with and without smoothing", plain == 92f && MathF.Abs(smooth - 92f) < 0.1f, $"{plain} {smooth}");
            Check("VALUE C2 ... also two values of one rule", MathF.Abs(inOne - 92f) < 0.1f, inOne.ToString());

            // DDA and Director on the same variable, then nothing acts any more and the game writes it.
            float Write(bool director)
            {
                var (x, g, c) = Game(100f, 5f, RuleOn("v", new GameplayValue(5f), type: RuleType.All)); c.UseDDASmoothing = c.UseDirector = true; c.SmoothingSpeed = 0.5f;
                c.UseDirectorSmoothing = director;
                var s = x.Load(null); var d = x.Of(s).Director; d.StressRiseRate = d.StressDecayRate = d.FatigueGainRate = 0f;
                x.Run(12f); c.Rules[0].Type = RuleType.None; g.Values["s"] = 0.5f; x.Run(60f); g.Values["v"] = 50f; x.Run(60f); return V(g);
            }
            float both = Write(true), one = Write(false);
            Check("VALUE C3 a rule of both systems: once it stops, the variable belongs to the game again", both == 50f && one == 50f, $"{both} {one}");

            var (y, h, k) = Game(100f, 5f, RuleOn("v", new GameplayValue(5f)), RuleOn("v", new GameplayValue(1f), type: RuleType.Director)); k.UseDDASmoothing = k.UseDirector = true; k.SmoothingSpeed = 0.1f;
            k.UseDirectorSmoothing = false; k.Rules[1].Type = RuleType.None;
            var level = y.Load(null); var dir = y.Of(level).Director; dir.StressRiseRate = dir.StressDecayRate = dir.FatigueGainRate = 0f; k.DirectorUpdateInterval = 1f;
            y.Run(5.5f); h.Values["s"] = 0.95f; k.Rules[0].Type = RuleType.None; k.Rules[1].Type = RuleType.Director; y.Run(10f); float down = V(h); k.Rules[1].Type = RuleType.None; y.Run(60f);
            Check("VALUE C4 a change the Director made at once is not taken back by an old smoothing", V(h) == down && down < 92f, $"{down} -> {V(h)}");

            // The Director alone moves the variable: its smoothing is its own, its speed too when it overrides the common one.
            float Directed(bool dda, bool director, bool over, float speed)
            {
                var (x, g, c) = Game(100f, 5f, RuleOn("v", new GameplayValue(5f), type: RuleType.Director)); c.UseDirector = true; c.UseDDASmoothing = dda; c.SmoothingSpeed = 0.1f;
                c.UseDirectorSmoothing = director; c.OverrideDirectorSmoothing = over; c.DirectorSmoothingSpeed = speed;
                var s = x.Load(null); var d = x.Of(s).Director; d.StressRiseRate = d.StressDecayRate = d.FatigueGainRate = 0f; c.DirectorUpdateInterval = 1f;
                x.Run(5f); return V(g);
            }
            float common = Directed(true, true, false, 0.9f), own = Directed(true, true, true, 0.9f), atOnce = Directed(true, false, true, 0.9f);
            Check("VALUE C5 the Director uses its own speed only with the override, and none without its smoothing", atOnce < own && own < common && common < 100f, $"{atOnce} {own} {common}");
            Check("VALUE C6 the smoothing of the DDA does not change that of the Director", Directed(false, true, false, 0.9f) == common && Directed(false, false, false, 0.9f) == atOnce);
        }

        // ---- Matrices: position, rotation and scale are blended apart, or an object that turns would shrink on the way.
        {
            static Quaternion Turn(float degrees, float x = 0f, float y = 0f, float z = 1f) { var (s, c) = MathF.SinCos(degrees * MathF.PI / 360f); return new(x * s, y * s, z * s, c); }
            static Matrix Place(Float3 scale, Quaternion rotation, Float3 position) => Matrix.Transformation(scale, rotation, position);
            static Matrix Blend(Matrix a, Matrix b, float t) => GameplayValueOperations.Lerp(new(a), new(b), t).MatrixValue;
            static float[] Lengths(Matrix m) => new[] { new Float3(m.M11, m.M12, m.M13).Length, new Float3(m.M21, m.M22, m.M23).Length, new Float3(m.M31, m.M32, m.M33).Length };
            static float Angle(Matrix m) => MathF.Atan2(m.M12, m.M11) * 180f / MathF.PI;
            static bool Same(Matrix a, Matrix b, float tolerance) => GameplayValueOperations.IsNearTarget(new(a), new(b), tolerance);
            var one = new Float3(1, 1, 1); var steps = new[] { 0.1f, 0.25f, 0.5f, 0.75f, 0.9f };

            var turned = new[] { 30f, 90f, 150f, 180f }.SelectMany(d => steps.Select(t => Blend(Matrix.Identity, Place(one, Turn(d), new Float3(0, 200, 0)), t))).ToList();
            Check("VALUE D1 a matrix that turns keeps its size, up to half a turn", turned.All(m => Lengths(m).All(l => MathF.Abs(l - 1f) < 1e-4f)), string.Join(" ", turned.Select(m => Lengths(m)[0].ToString("F2"))));
            var quarter = Place(one, Turn(90f), new Float3(0, 200, 0));
            var half = Blend(Matrix.Identity, quarter, 0.5f); var angles = steps.Select(t => MathF.Abs(Angle(Blend(Matrix.Identity, quarter, t)))).ToArray();
            Check("VALUE D2 ... half way it has done half of the turn and of the way", MathF.Abs(MathF.Abs(Angle(half)) - 45f) < 0.01f && MathF.Abs(half.M42 - 100f) < 0.01f && angles.Zip(angles.Skip(1)).All(a => a.First < a.Second), string.Join(" ", angles));
            var big = Blend(Place(new Float3(1, 2, 3), Turn(20f, 1f, 0f, 0f), new Float3(1, 2, 3)), Place(new Float3(3, 4, 7), Turn(80f, 0f, 1f, 0f), new Float3(5, 6, 7)), 0.5f);
            Check("VALUE D3 ... and the scale goes from one to the other", Lengths(big).Zip(new[] { 2f, 3f, 5f }).All(l => MathF.Abs(l.First - l.Second) < 1e-3f) && MathF.Abs(big.M43 - 5f) < 1e-3f, string.Join(" ", Lengths(big)));
            Check("VALUE D4 at 0 and at 1 it is exactly the start and the target", Blend(half, big, 0f) == half && Blend(half, big, 1f) == big && Blend(big, big, 0.3f) == big);

            // No rotation, or not a position, a rotation and a scale: element by element, as before.
            var flat = Place(new Float3(2, 2, 2), Quaternion.Identity, new Float3(4, 0, 0)); var mirror = Place(new Float3(-1, 1, 1), Turn(40f), default);
            var skewed = quarter; skewed.M22 += 0.5f; var projection = quarter; projection.M34 = 1f; projection.M44 = 0f; var broken = quarter; broken.M22 = float.NaN;
            Check("VALUE D5 no rotation, mirrored, skewed, projection, zero: element by element", new[] { flat, mirror, skewed, projection, Matrix.Zero }.All(m => Blend(Matrix.Identity, m, 0.25f) == Matrix.Lerp(Matrix.Identity, m, 0.25f) && Blend(m, quarter, 0.25f) == (m == flat ? Blend(flat, quarter, 0.25f) : Matrix.Lerp(m, quarter, 0.25f))));
            Check("VALUE D6 NaN does not spread to the rest of the matrix", float.IsNaN(Blend(Matrix.Identity, broken, 0.5f).M22) && Blend(Matrix.Identity, broken, 0.5f).M42 == 100f);

            // In the game: smoothing, and a partial degree repeated at each analysis. Both get there, and then stop.
            var (x, g, c) = Game(Matrix.Identity, 5f, RuleOn("v", new GameplayValue(quarter), AdjustmentOperator.Set)); c.UseDDASmoothing = true; c.SmoothingSpeed = 0.5f;
            x.Load(null); float smallest = 1f; for (int i = 0; i < 300; i++) { x.Run(0.1f); smallest = MathF.Min(smallest, Lengths((Matrix)g.Values["v"]).Min()); }
            Check("VALUE D7 the smoothing of a matrix keeps its size all the way, and arrives", smallest > 0.999f && Same((Matrix)g.Values["v"], quarter, 2.5f), $"{smallest} {((Matrix)g.Values["v"]).M42}");
            var now = new GameplayValue(Matrix.Identity); var to = new GameplayValue(quarter); int moves = 0;
            for (int i = 0; i < 500; i++) { var next = StrengthScaler.ScaleByDegree(now, to, 0.25f); if (!Equals(next.Value, now.Value)) moves++; now = next; }
            Check("VALUE D8 a partial degree gets to the target and then has nothing more to change", moves < 200 && Same(now.MatrixValue, quarter, 1e-3f), $"{moves} moves");
        }    }
}
#endif
