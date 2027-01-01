#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// The intensity held during a fight (DDEE.CombatHoldSeconds) and the forecast of a shortfall (OIDDAConfig.Forecasts).
static partial class PemTests
{
    static void ForecastTests()
    {
        // ---- Combat hold.
        {
            Rig Fight(float hold, float interval = 0f) { var r = new Rig(new DirectorManager { CombatHoldSeconds = hold, IntensityDecayRate = 2f }, false); r.C.DirectorUpdateInterval = interval; r.D.AddIntensity(50f); return r; }

            var off = Fight(0f); var plain = Fight(0f);
            for (int i = 0; i < 10; i++) { off.D.ReportCombat(); off.Run(1f); plain.Run(1f); }
            Check("COMBAT A1 off by default: the reports change nothing", new DirectorManager().CombatHoldSeconds == 0f && !off.D.InCombat && off.D.CurrentIntensity == plain.D.CurrentIntensity && Near(off.D.CurrentIntensity, 30f, 0.05f), $"{off.D.CurrentIntensity} {plain.D.CurrentIntensity}");

            foreach (var interval in new[] { 0f, 0.5f, 2f })
            {
                var r = Fight(3f, interval);
                for (int i = 0; i < 20; i++) { r.D.ReportCombat(); r.Run(1f); }
                bool held = r.D.InCombat && r.D.CurrentIntensity == 50f;
                r.Run(12.4f); // about 2 s are left of the hold, then 10 s of decay; the last evaluation can come up to one interval before the end
                Check($"COMBAT A2 held during the fight, then it decays after the hold (interval {interval})", held && !r.D.InCombat && Near(r.D.CurrentIntensity, 29.7f, 0.65f), $"{held} {r.D.CurrentIntensity}");
            }

            var odd = Fight(0.75f, 2f); odd.D.ReportCombat(); odd.Run(2.1f);
            Check("COMBAT A3 only the time in combat is taken off a long evaluation", Near(odd.D.CurrentIntensity, 50f - 2f * 1.25f, 0.1f), $"{odd.D.CurrentIntensity}");

            var fade = new Rig(new DirectorManager { CombatHoldSeconds = 2f, IntensityDecayRate = 10f, MaxPeakDuration = 3f }, false); fade.D.AddIntensity(95f);
            for (int i = 0; i < 60; i++) { fade.D.ReportCombat(); fade.Run(1f); }
            bool waits = fade.D.CurrentState == DirectorState.Fade; fade.Run(10f);
            Check("COMBAT A4 the Peak still ends by its time, and the rest waits for the end of the fight", waits && fade.D.CurrentState == DirectorState.Relax, $"{waits} {fade.D.CurrentState}");

            var (x, _, c) = Game(100f, 5f); c.UseDirector = true; var m = x.Of(x.Load(null)); m.Director.CombatHoldSeconds = 3f; m.Director.IntensityDecayRate = 2f; ORS.Instance.AddDirectorIntensity(50f);
            for (int i = 0; i < 5; i++) { ORS.Instance.ReportCombat(); x.Run(1f); }
            Check("COMBAT A5 from the ORS", m.Director.InCombat && m.Intensity == 50f, $"{m.Intensity}");
        }

        // ---- The estimator.
        {
            Check("FORECAST A1 normal distribution", Math.Abs(ShortfallEstimator.NormalCdf(0) - 0.5) < 1e-6 && Math.Abs(ShortfallEstimator.NormalCdf(1) - 0.8413447) < 1e-6 &&
                Math.Abs(ShortfallEstimator.NormalCdf(1.959964) - 0.975) < 1e-6 && Math.Abs(ShortfallEstimator.NormalCdf(-1.959964) - 0.025) < 1e-6);

            // A player with "level" left who loses "loss" per second, for "seconds"; kept at the same level by what is found.
            ShortfallEstimator Losing(float level, float loss, int seconds, float horizon = 10f, int fps = 10)
            {
                var e = new ShortfallEstimator(0f, horizon, 20f, 10f);
                for (int i = 0; i < seconds * fps; i++) { e.Update(level + loss / fps, 0.5f / fps); e.Update(level, 0.5f / fps); }
                return e;
            }
            var early = Losing(5f, 5f, 8); var later = Losing(5f, 5f, 12);
            Check("FORECAST A2 not known until it has watched long enough", !early.IsKnown && early.Risk == 0f && later.IsKnown && later.Risk > 0.99f, $"{early.Risk} {later.Risk}");
            Check("FORECAST A3 steady losses: certain when they reach the level in time, none when they do not", Losing(40f, 5f, 60).Risk > 0.99f && Losing(70f, 5f, 60).Risk < 0.01f, $"{Losing(40f, 5f, 60).Risk} {Losing(70f, 5f, 60).Risk}");
            Check("FORECAST A4 a longer horizon, more risk", Losing(70f, 5f, 60, 20f).Risk > 0.99f);
            Check("FORECAST A5 what is found is not a loss, and nothing lost is no risk, also when empty", Losing(1f, 0f, 60).Risk == 0f && Losing(0f, 0f, 60).Risk == 0f);

            var calm = Losing(40f, 5f, 60); float risky = calm.Risk; for (int i = 0; i < 1200; i++) calm.Update(40f, 0.1f);
            Check("FORECAST A6 after the fight the risk goes away", risky > 0.99f && calm.Risk < 0.01f, $"{risky} {calm.Risk}");
            calm.Update(0f, 0.1f);
            Check("FORECAST A7 run out: 1", calm.Risk == 1f);

            var gap = Losing(100f, 0f, 20); gap.Update(float.NaN, 0.1f); bool unknown = !gap.IsKnown; for (int i = 0; i < 20; i++) gap.Update(1f, 0.1f);
            Check("FORECAST A8 a gap in the values is not a loss", unknown && gap.IsKnown && gap.Risk == 0f, $"{gap.Risk}");
            var strange = new ShortfallEstimator(0f, float.NaN, -5f, float.NaN); for (int i = 0; i < 300; i++) strange.Update(50f - i * 0.1f, 0.1f);
            Check("FORECAST A9 settings out of range never give a number out of 0-1", strange.Risk is >= 0f and <= 1f, $"{strange.Risk}");

            // Losses at random (a hit of 10 one second out of four): the forecast against what then happens, for several levels.
            var random = new Random(11); var worst = 0.0; var text = "";
            foreach (var level in new[] { 15f, 25f, 35f, 45f })
            {
                double forecast = 0; int ranOut = 0; const int games = 4000;
                for (int g = 0; g < games; g++)
                {
                    var e = new ShortfallEstimator(0f, 10f, 60f, 10f);
                    for (int s = 0; s < 120; s++) { bool hit = random.NextDouble() < 0.25; e.Update(hit ? level + 10f : level, 0.5f); e.Update(level, 0.5f); }
                    forecast += e.Risk;
                    float left = level; for (int s = 0; s < 10; s++) if (random.NextDouble() < 0.25) left -= 10f;
                    if (left <= 0f) ranOut++;
                }
                double f = forecast / games, o = ranOut / (double)games; worst = Math.Max(worst, Math.Abs(f - o)); text += $"level {level}: forecast {f:F3}, happened {o:F3}; ";
            }
            Check("FORECAST A10 on random hits the forecast is close to what happens", worst < 0.08, text);
        }

        // ---- In the game: health goes down by 4 a second from 100, and is found again at 60.
        {
            (Levels x, GameplayGlobals g, OIDDAConfig c) Play(bool on, string output = "risk", object start = null)
            {
                // The score stays in the band, so only the condition on the risk can make the rule act.
                var rule = RuleOn("v", new GameplayValue(1f)); rule.IgnoreScoreFilter = true;
                rule.Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = "risk", Operator = ComparisonOperator.Greater, CompareValue = new GameplayValue(0.6f) } } };
                var (x, g, c) = Game(100f, 2f, rule); g.Values["s"] = 0.5f; g.Values["health"] = 100f; g.Values["risk"] = start ?? 0f;
                c.UseForecast = on; c.Forecasts.Add(new ResourceForecast { VariableName = "health", OutputVariable = output });
                return (x, g, c);
            }
            void Hurt(Levels x, GameplayGlobals g, float seconds) { for (float t = 0f; t < seconds; t += 0.1f) { g.Values["health"] = Math.Max(0f, (float)g.Values["health"] - 0.4f); x.Run(0.05f); } }

            var (x, g, _) = Play(true); var m = x.Of(x.Load(null)); Hurt(x, g, 12f);
            bool known = ORS.Instance.TryGetShortfallRisk("health", out var safe); float untouched = (float)g.Values["v"]; Hurt(x, g, 6f);
            ORS.Instance.TryGetShortfallRisk("health", out var risk);
            Check("FORECAST B1 a rule acts on the risk before the health is over", known && safe < 0.01f && untouched == 100f && risk > 0.6f && (float)g.Values["risk"] == risk && (float)g.Values["v"] < 100f && (float)g.Values["health"] > 20f, $"{safe} {risk} health {g.Values["health"]} v {g.Values["v"]}");
            Check("FORECAST B2 a variable with no forecast is not known", !ORS.Instance.TryGetShortfallRisk("v", out var none) && none == 0f);

            var (y, h, _) = Play(false); y.Load(null); Hurt(y, h, 18f);
            Check("FORECAST B3 off: nothing is known, written or changed", !new OIDDAConfig().UseForecast && !ORS.Instance.TryGetShortfallRisk("health", out _) && (float)h.Values["risk"] == 0f && (float)h.Values["v"] == 100f);

            var (z, i, k) = Play(true, "risk", 3); k.Forecasts.Add(new ResourceForecast { VariableName = "nothing" }); k.Forecasts.Add(null); k.Forecasts.Add(new ResourceForecast());
            z.Load(null); Hurt(z, i, 18f);
            Check("FORECAST B4 an output that is not a Float is left alone, with a warning: the ORS still has the risk", i.Values["risk"] is 3 && Warnings("cannot be written in 'risk'") == 1 && ORS.Instance.TryGetShortfallRisk("health", out var r4) && r4 > 0.6f);
            Check("FORECAST B5 a forecast of a variable that does not exist is left out, with a warning", Warnings("'nothing' does not exist") == 1 && Warnings("'' does not exist") == 1);

            var (w, j, _) = Play(true); var level = w.Load(null); Hurt(w, j, 18f); w.Unload(level); w.Load(null); w.Run(1f);
            Check("FORECAST B6 the next level starts from zero", !ORS.Instance.TryGetShortfallRisk("health", out _));
        }

        // ---- Saved learning.
        {
            string Print(Action<OIDDAConfig> change, bool reads = true, DDEE d = null)
            {
                var rule = new Rule { RuleName = "r", Type = RuleType.All }; if (reads) rule.Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = "risk" } } };
                var c = new OIDDAConfig(); change(c); return ConfigFingerprint.OfRule(rule, c, 0.3f, 0.7f, 30f, 60f, d);
            }
            Action<OIDDAConfig> With(float horizon) => c => { c.UseForecast = true; c.Forecasts.Add(new ResourceForecast { VariableName = "health", OutputVariable = "risk", HorizonSeconds = horizon }); };
            Check("FORECAST C1 the settings of a forecast count for a rule that reads it, and only for it", new[] { Print(_ => { }), Print(With(10f)), Print(With(20f)) }.Distinct().Count() == 3 && Print(_ => { }, false) == Print(With(10f), false));
            Check("COMBAT C1 the hold counts when it is on", Print(_ => { }, false, new DirectorManager()) != Print(_ => { }, false, new DirectorManager { CombatHoldSeconds = 3f }));
        }
    }
}
#endif
