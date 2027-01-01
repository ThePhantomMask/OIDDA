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

    sealed class RemoteClient : IOIDDAStateProvider
    {
        public bool IsAuthority => false;
        public uint LocalPlayerId => 1;
        public bool TryGetPlayerState(uint playerId, out OIDDAStateSnapshot snapshot) { snapshot = default; return false; }
        public bool TryGetGroupState(out OIDDAStateSnapshot snapshot) { snapshot = default; return false; }
        public bool TryReportMetric(string name, object value) => false;
    }

    // The same two functions with several players: each one apart, and what the group takes from them.
    static void ForecastMultiplayerTests()
    {
        World Party(float playerHold, float groupHold, bool forecast = true, List<Rule> groupRules = null, float warmup = 0f)
        {
            var w = new World(5, 0f, 0f) { Peak = 0f }; w.Config.UseDirector = true; w.Globals.Values["health"] = 100f; w.Globals.Values["risk"] = 0f;
            w.Config.UseForecast = forecast; w.Config.Forecasts.Add(new ResourceForecast { VariableName = "health", OutputVariable = "risk" });
            return w.Start(30f, m =>
            {
                m.Director.CombatHoldSeconds = playerHold; m.GroupDirector.CombatHoldSeconds = groupHold; m.Director.IntensityDecayRate = m.GroupDirector.IntensityDecayRate = 2f;
                m.GroupConfig = new JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { Aggregation = GroupAggregation.Max, JoinWarmupSeconds = warmup, UseSmoothing = false, GroupRules = groupRules ?? new() } };
            });
        }
        // Loses 4 a second: from 100, the health is over in 25 s.
        void Hurt(OIDDAContext p) => p.SetGlobal("health", Math.Max(0f, p.QuickReceiver<float>("health") - 1f));
        float Risk(uint id) => ORS.Instance.TryGetShortfallRisk(id, "health", out var r) ? r : -1f;

        // ---- Combat.
        {
            var w = Party(3f, 0f); var m = w.Manager; var p1 = m.RegisterPlayer(1); var p2 = m.RegisterPlayer(2);
            ORS.Instance.AddDirectorIntensity(1, 50f); ORS.Instance.AddDirectorIntensity(2, 50f); ORS.Instance.AddDirectorIntensity(50f); ORS.Instance.ReportCombat(1);
            w.Run(10f, () => ORS.Instance.ReportCombat(1));
            Check("COMBAT M1 the fight of a player holds only their intensity", p1.Intensity == 50f && Near(p2.Intensity, 30f, 0.6f) && Near(m.Intensity, 30f, 0.6f) && p1.Director.InCombat && !p2.Director.InCombat, $"{p1.Intensity} {p2.Intensity} {m.Intensity}");
            ORS.Instance.ReportCombat(77);
            Check("COMBAT M2 a player who is not registered: ignored", !m.HasPlayer(77));
        }
        foreach (var interval in new[] { 0f, 0.25f, 2f })
        {
            float Left(float hold, bool fight, bool excluded = false)
            {
                var w = Party(3f, hold); var m = w.Manager; m.GroupConfig.Instance.UpdateInterval = interval; m.RegisterPlayer(1); var p2 = m.RegisterPlayer(2); p2.ExcludedFromGroup = excluded; w.Run(2f); m.Group.AddIntensity(50f); if (fight) ORS.Instance.ReportCombat(2);
                w.Run(10f, () => { if (fight) ORS.Instance.ReportCombat(2); }); return m.Group.Intensity;
            }
            Check($"COMBAT M3 the intensity of the group itself is held while any of its players fights (interval {interval})", Near(Left(0.1f, true), 50f, 0.01f) && Near(Left(0.1f, false), 30f, 1f), $"{Left(0.1f, true)} {Left(0.1f, false)}");
            Check($"COMBAT M4 ... not when it is off in the Director of the group, nor for a player left out of it (interval {interval})", Near(Left(0f, true), 30f, 1f) && Near(Left(0.1f, true, true), 30f, 1f), $"{Left(0f, true)} {Left(0.1f, true, true)}");
        }

        // ---- Forecast.
        {
            var help = RuleOn("help", new GameplayValue(1f), AdjustmentOperator.Set); help.IgnoreScoreFilter = true;
            help.Condition = new RuleCondition { Clauses = new() { new ConditionClause { MetricName = "Group.Risk.health", Operator = ComparisonOperator.Greater, CompareValue = new GameplayValue(0.6f) } } };
            var w = Party(0f, 0f, groupRules: new() { help }); w.Globals.Values["help"] = 0f; var m = w.Manager; var p1 = m.RegisterPlayer(1); var p2 = m.RegisterPlayer(2); m.Group.SetValue("help", 0f);
            w.Run(8f, () => Hurt(p1)); bool early = Risk(1) == -1f && !m.Group.TryGetShortfallRisk("health", out _);
            float before = m.Group.GetValue<float>("help"); w.Run(10f, () => Hurt(p1));
            Check("FORECAST M1 each player has their own risk, also in their own variable", early && Risk(1) > 0.6f && Risk(2) == 0f && Risk(0) == 0f && p1.QuickReceiver<float>("risk") == Risk(1) && p2.QuickReceiver<float>("risk") == 0f, $"{Risk(1)} {Risk(2)} {Risk(0)}");
            Check("FORECAST M2 a player who is not registered is not known", Risk(77) == -1f);
            m.Group.TryGetShortfallRisk("health", out var group); w.Run(0.5f);
            Check("FORECAST M3 the group has the highest one, and its rules can read it", group > 0.6f && before == 0f && m.Group.GetValue<float>("help") == 1f && m.Group.GetValue<float>("Group.Risk.health") > 0.6f, $"{group} {before} {m.Group.GetValue<float>("help")}");
            m.SetPlayerGroup(1, 5); w.Run(0.5f);
            Check("FORECAST M4 a player who changes group takes it along", m.Group.TryGetShortfallRisk("health", out var left) && left == 0f && m.GetGroup(5).TryGetShortfallRisk("health", out var five) && five > 0.6f);

            // Leaves and comes back: the time away is not in the forecast.
            float away = Risk(1); var parked = m.ParkPlayer(1); w.Run(120f); m.ResumePlayer(3, parked);
            Check("FORECAST M5 a parked player finds the risk as it was", Near(Risk(3), away), $"{away} {Risk(3)}");

            // A saved profile with little health, in a player who had it full and was watched for a while.
            var data = OIDDAProfile.Capture(parked); w.Run(15f); bool known = Risk(2) == 0f, restored = OIDDAProfile.TryRestore(p2, data); w.Run(0.25f); bool again = Risk(2) == -1f; float written = p2.QuickReceiver<float>("risk"); w.Run(15f);
            Check("FORECAST M6 a restored profile is not a loss: the forecast starts again", known && restored && again && written == 0f && p2.QuickReceiver<float>("health") < 50f && Risk(2) == 0f, $"{known} {restored} {again} {written} {Risk(2)}");
        }
        {
            var w = Party(0f, 0f, forecast: false); var m = w.Manager; m.RegisterPlayer(1); w.Run(15f);
            Check("FORECAST M7 off: no variable of the group", m.Group.GetValue<object>("Group.Risk.health") == null && !m.Group.TryGetShortfallRisk("health", out _));
            var late = Party(0f, 0f, warmup: 100f); var q = late.Manager.RegisterPlayer(1); late.Run(18f, () => Hurt(q));
            Check("FORECAST M8 a player in the warm-up of the group does not count", Risk(1) > 0.6f && !late.Manager.Group.TryGetShortfallRisk("health", out _));
            var x = new World(5, 0f, 0f); x.Config.UseForecast = true; x.Config.Forecasts.Add(new ResourceForecast { VariableName = "nothing" }); x.Start(); for (uint i = 1; i < 4; i++) x.Manager.RegisterPlayer(i);
            Check("FORECAST M9 a wrong name is said once, not once for each player", Warnings("'nothing' does not exist") == 1, $"{Warnings("'nothing' does not exist")}");
        }

        // ---- A remote client.
        {
            var w = Party(3f, 0f); w.Manager.RegisterPlayer(1); w.Run(15f); bool server = Risk(1) == 0f;
            try
            {
                ORS.StateProvider = new RemoteClient(); ORS.Instance.ReportCombat(); ORS.Instance.ReportCombat(1);
                Check("FORECAST M10 on a remote client that received nothing the risk is not known, and the fight is ignored, with one warning", server && Risk(1) == -1f && !ORS.Instance.TryGetShortfallRisk("health", out _) && Warnings("ReportCombat is ignored") == 1 && !w.Manager.Director.InCombat);
            }
            finally { ORS.StateProvider = null; }
        }
    }
}
#endif
