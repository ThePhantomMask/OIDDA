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
    }
}
#endif
