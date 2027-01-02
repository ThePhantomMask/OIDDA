#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// Directors made by the game on top of DDEE: each function replaced alone, the Director of the manager replaced, and what that does to the saved learning.
static partial class PemTests
{
    sealed class PlainDirector : DDEE { }

    // No Fade: from Peak straight to Relax. Nothing else changes.
    sealed class NoFadeDirector : DDEE
    {
        public readonly List<(DirectorState from, DirectorState to)> Changes = new();
        protected override DirectorState NextState() { var next = base.NextState(); return next == DirectorState.Fade ? DirectorState.Relax : next; }
        protected override void OnStateChanged(DirectorState oldState, DirectorState newState) => Changes.Add((oldState, newState));
    }

    // One replaced function each.
    sealed class CalmDirector : DDEE { protected override void UpdateStress(float load, float deltaTime) => StressLevel = 10f; }
    sealed class TirelessDirector : DDEE { protected override float CalculateFatigueScore(float time) => 0f; }
    sealed class ColdDirector : DDEE { public ColdDirector() => UseEmotions = false; }
    // Reads the play styles in its emotions.
    sealed class StyleDirector : DDEE { protected override void UpdateStress(float load, float deltaTime) => StressLevel = Profile == null ? 1f : Profile.IsStyle(PlayerStyle.Struggling) ? 90f : 5f; }
    sealed class Struggler : IPlayerProfile
    {
        public float GetScore(PlayerStyle style) => 1f;
        public float GetConfidence(PlayerStyle style) => 1f;
        public bool IsStyle(PlayerStyle style) => style == PlayerStyle.Struggling;
    }
    sealed class GenerousDirector : DDEE { protected override float EncounterProbability() => 1f; }
    sealed class ScriptedDirector : DDEE
    {
        public float Setting = 1f; public int Evaluations;
        public override float DifficultyMultiplier => 1f;
        protected override void GetRuleThresholds(out float easy, out float difficult) { easy = 0f; difficult = 0.5f; }
        protected override void Evaluate(float deltaTime, Dictionary<string, object> values) { Evaluations++; base.Evaluate(deltaTime, values); }
        protected internal override string LearningFingerprint => FormattableString.Invariant($"{Setting}");
    }

    // Something at every frame, and an intensity cut in half.
    sealed class FrameDirector : DDEE
    {
        public int Frames, Evaluations;
        public override void OnDirectorUpdate(float deltaTime, GameplayGlobals values) { Frames++; base.OnDirectorUpdate(deltaTime, values); }
        protected override void Evaluate(float deltaTime, Dictionary<string, object> values) { Evaluations++; base.Evaluate(deltaTime, values); }
        public override void AddIntensity(float amount, string reason = "") => base.AddIntensity(amount * 0.5f, reason);
    }

    static void CustomDirectorTests()
    {
        static List<string> Trace(DDEE director, bool model)
        {
            var r = new Rig(director, model); r.D.IntensityFromMetrics = true; r.D.MaxPeakDuration = 8f; r.D.MinRelaxDuration = 3f; r.D.IntensityDecayRate = 4f;
            var trace = new List<string>();
            for (int i = 0; i < 240; i++)
            {
                r.G.Values["s"] = 0.5f + 0.5f * (float)Math.Sin(i * 0.15f); if (i % 40 == 0) r.D.AddIntensity(60f);
                r.Run(0.5f); var s = r.D.Statistics;
                trace.Add($"{s.CurrentState} {s.CurrentIntensity:R} {s.StressLevel:R} {s.FatigueLevel:R} {s.EngagementLevel:R} {s.TimeSinceLastPeak:R} {r.D.DifficultyMultiplier:R}");
            }
            return trace;
        }

        // ---- Each function on its own.
        foreach (var model in new[] { false, true })
        {
            var standard = Trace(new DirectorManager(), model);
            Check($"DDEE A1 a Director that overrides nothing is the standard one (model {model})", standard.SequenceEqual(Trace(new PlainDirector(), model)) &&
                standard.Select(x => x.Split(' ')[0]).Distinct().Count() == 4);
            string Part(string line, int i) => line.Split(' ')[i];
            var calm = Trace(new CalmDirector(), model);
            Check($"DDEE A2 only the stress replaced (model {model})", calm.All(x => Part(x, 2) == "10") && standard.Any(x => Part(x, 2) != "10"));
            var tireless = Trace(new TirelessDirector(), model);
            Check($"DDEE A3 only the fatigue replaced: the stress is the standard one (model {model})", tireless.All(x => Part(x, 3) == "0") && tireless.Select(x => Part(x, 2)).SequenceEqual(standard.Select(x => Part(x, 2))));
            var cycle = new NoFadeDirector(); Trace(cycle, model);
            Check($"DDEE A4 only the pacing cycle replaced: Peak goes to Relax, never through Fade (model {model})", cycle.Changes.Contains((DirectorState.Peak, DirectorState.Relax)) &&
                cycle.Changes.All(c => c.from != DirectorState.Fade && c.to != DirectorState.Fade), string.Join(" ", cycle.Changes));
        }
        {
            var r = new Rig(new NoFadeDirector(), false); r.D.AddIntensity(100f); r.Run(5f); bool peak = r.D.CurrentState == DirectorState.Peak;
            r.D.AddIntensity(-90f); r.Step(1f / 60f);
            Check("DDEE A5 leaving Peak for any state starts the time since the last peak", peak && r.D.CurrentState == DirectorState.Relax && r.D.TimeSinceLastPeak == 0f && r.D.StateTimer == 0f, $"{r.D.CurrentState} {r.D.TimeSinceLastPeak}");
            var g = new Rig(new GenerousDirector(), false); bool build = Enumerable.Range(0, 100).All(_ => g.D.ShouldSpawnEncounter());
            g.D.AddIntensity(100f); g.Step(1f / 60f);
            Check("DDEE A6 the probability of an encounter replaced alone: the safety limits still hold", build && g.D.CurrentState == DirectorState.Peak && !Enumerable.Range(0, 100).Any(_ => g.D.ShouldSpawnEncounter()));
        }

        // ---- Emotions and play styles: two parts that the Director uses or not.
        foreach (var model in new[] { false, true })
        {
            var off = Trace(new DirectorManager { UseEmotions = false }, model); var none = Trace(new ColdDirector(), model);
            Check($"DDEE D1 without emotions the levels are 0 and the pacing cycle goes on (model {model})", off.SequenceEqual(none) && off.All(x => x.Split(' ')[2] == "0" && x.Split(' ')[3] == "0" && x.Split(' ')[4] == "0") &&
                off.Select(x => x.Split(' ')[0]).Distinct().Count() == 4, string.Join(",", off.Select(x => x.Split(' ')[0]).Distinct()));
        }
        {
            // A Director rule that takes 1 from v when the game is too hard, at three scores.
            float Taken(float score, bool emotions)
            {
                var (x, g, c) = Game(1000f, 5f, RuleOn("v", new GameplayValue(1f), type: RuleType.Director)); c.UseDirector = true; g.Values["s"] = score;
                x.Of(x.Load(null)).Director = new DirectorManager { UseEmotions = emotions, StressRiseRate = 0f, FatigueGainRate = 0f }; x.Run(1f);
                return 1000f - Convert.ToSingle(g.Values["v"]);
            }
            Check("DDEE D2 without emotions the Director rules use the default thresholds, not 0", Taken(0.5f, false) == 0f && Taken(0.95f, false) > 0f && Taken(0.5f, true) > 0f, $"{Taken(0.5f, false)} {Taken(0.95f, false)} {Taken(0.5f, true)}");

            var y = new Rig(new StyleDirector(), false); y.D.Profile = new Struggler(); y.Step(0.1f); float read = y.D.StressLevel; y.D.UsePlayerProfile = false; y.Step(0.1f); float ignored = y.D.StressLevel;
            y.D.UsePlayerProfile = true; y.Step(0.1f);
            Check("DDEE D3 the emotions of a custom Director can read the play styles, and the Director can leave them out", read == 90f && ignored == 1f && y.D.StressLevel == 90f, $"{read} {ignored}");

            PlayerExperience Read(bool emotions)
            {
                var (x, g, c) = Game(100f, 5f); c.UseDirector = c.UseExperienceModel = true; var m = x.Of(x.Load(null)); m.Director.UseEmotions = emotions; x.Run(5f); return m.Experience;
            }
            var with = Read(true); var without = Read(false);
            Check("DDEE D4 the model does not take the missing emotions for a calm player", with.StressConfidence > 0f && without.StressConfidence == 0f && without.FatigueConfidence == 0f && without.EngagementConfidence == 0f,
                $"{with.StressConfidence} {without.StressConfidence}");
        }

        // ---- In the manager.
        {
            var m = new OIDDAManager(); var first = m.Director; m.Director = null;
            Check("DDEE B1 the manager starts with the standard Director, and null puts it back", first is DirectorManager && m.Director is DirectorManager);
            m.Director = new ScriptedDirector(); m.Director = null;
            Check("DDEE B2 ... also after a custom one", m.Director is DirectorManager);

            // In the editor, outside play mode, it can be empty: Flax shows the list of the types only then.
            var e = new Levels(GlobalType.Single); e.Plugin.Settings.Global = Levels.Variables(); e.Plugin.Settings.Config = new JsonAssetReference<OIDDAConfig> { Instance = Levels.Config(1f) };
            Engine.IsPlayMode = false; m.Director = null; bool empty = m.Director == null; m.Director = new ScriptedDirector(); bool chosen = m.Director is ScriptedDirector; m.Director = null; Engine.IsPlayMode = true;
            m.OnEnable();
            Check("DDEE B7 empty in the editor: another can be chosen, and the game starts with the standard one", empty && chosen && m.Director is DirectorManager);

            // The rule of the Director takes 1 from v at every evaluation: the score (0.95) is over the threshold of the custom Director.
            (Levels x, GameplayGlobals g, OIDDAConfig c) Play(bool smoothing = false)
            {
                var (x, g, c) = Game(1000f, 5f, RuleOn("v", new GameplayValue(1f), type: RuleType.Director)); c.UseDirector = true; c.UseDirectorSmoothing = smoothing; return (x, g, c);
            }
            var (y, h, k) = Play(); var level = y.Load(null); var manager = y.Of(level); y.Run(2f);
            var old = manager.Director; manager.AddDirectorIntensity(50f);
            var custom = new ScriptedDirector(); k.DirectorUpdateInterval = 0.5f; manager.Director = custom;
            Check("DDEE B3 replaced while playing: it gets the config, and starts from its own state", custom.currentConfig == k && custom.CurrentIntensity == 0f && manager.Intensity == 0f);
            float before = Convert.ToSingle(h.Values["v"]); int threw = y.Run(5f); float moved = before - Convert.ToSingle(h.Values["v"]);
            Check("DDEE B4 ... it runs in place of the old one, with its interval and its thresholds", threw == 0 && custom.Evaluations is >= 9 and <= 11 && Math.Abs(moved - custom.Evaluations) < 0.01f, $"{custom.Evaluations} {moved} {threw}");

            var (z, q, w) = Play(true); var slow = z.Of(z.Load(null)); z.Run(1f); w.DirectorUpdateInterval = 1000f; slow.Director = new ScriptedDirector();
            float still = Convert.ToSingle(q.Values["v"]); z.Run(5f);
            Check("DDEE B5 the smoothing of the replaced Director stops", still < 1000f && Convert.ToSingle(q.Values["v"]) == still, $"{still} {q.Values["v"]}");

            var world = new World(3, 0.5f, 0f) { Period = 45f }; world.Config.UseDirector = true; world.Config.Rules[0].Type = RuleType.All; world.Start(30f);
            var held = world.Manager.Director.IsHeldOut; world.Manager.Director = new ScriptedDirector();
            Check("DDEE B6 the holdouts stop the rules in the new Director too", held != null && world.Manager.Director.IsHeldOut == held && world.Manager.Director.Experience != null);
        }

        {
            var (x, g, c) = Game(100f, 5f); c.UseDirector = true; c.DirectorUpdateInterval = 0.5f; var m = x.Of(x.Load(null)); var d = new FrameDirector { IntensityDecayRate = 0f }; m.Director = d; x.Run(5f); m.AddDirectorIntensity(40f);
            Check("DDEE B8 OnDirectorUpdate replaced: called at every frame, and the evaluations keep their interval", d.Frames > d.Evaluations * 5 && d.Evaluations is >= 9 and <= 11, $"{d.Frames} {d.Evaluations}");
            Check("DDEE B9 AddIntensity replaced: the game goes through it", m.Intensity == 20f, $"{m.Intensity}");
        }

        // ---- The Director group of the config: UseDirector is its switch, and the interval starts from the value of the settings.
        {
            // Evaluations in 5 s (50 frames), with this interval in the settings and this change in the config.
            int Count(float settings, Action<OIDDAConfig> change = null)
            {
                var (x, _, c) = Game(100f, 5f); c.UseDirector = true; c.DirectorUpdateInterval = new OIDDAConfig().DirectorUpdateInterval; change?.Invoke(c); x.Plugin.Settings.UpdateInterval = settings;
                var m = x.Of(x.Load(null)); var d = new FrameDirector(); m.Director = d; x.Run(5f); return d.Evaluations;
            }
            int plainCount = Count(1f), faster = Count(0.5f);
            Check("DDEE E1 the interval of the Director starts from the initial value of that of the OIDDASettings, and is not 0", new OIDDAConfig().DirectorUpdateInterval == new OIDDASettings().UpdateInterval && new OIDDASettings().UpdateInterval == 1f && plainCount is >= 4 and <= 5, $"{new OIDDAConfig().DirectorUpdateInterval} {plainCount}");
            int own = Count(1f, c => c.DirectorUpdateInterval = 0.5f), frame = Count(1f, c => c.DirectorUpdateInterval = 0f);
            Check("DDEE E2 ... then it is its own: only the config changes it, also to 0 = every frame", faster == plainCount && own is >= 9 and <= 11 && frame >= 50, $"{faster} {own} {frame}");

            float Saved(string json) => FlaxEngine.Json.JsonSerializer.Deserialize<OIDDAConfig>(json).DirectorUpdateInterval;
            Check("DDEE E3 a config saved with an interval keeps it, also 0; one saved without it takes the initial value", Saved("{\"DirectorUpdateInterval\": 0.5}") == 0.5f && Saved("{\"DirectorUpdateInterval\": 0.0}") == 0f && Saved("{\"UseDirector\": true}") == 1f);

            // Everything of the group changed, with UseDirector off: the same game as without touching it.
            (string trace, int frames, string print) Off(Action<OIDDAConfig> change)
            {
                var (x, g, c) = Game(1000f, 5f, RuleOn("v", new GameplayValue(1f), type: RuleType.All), RuleOn("v", new GameplayValue(100f), type: RuleType.Director)); c.UseDirector = false; c.UseDDASmoothing = true; change?.Invoke(c);
                var m = x.Of(x.Load(null)); var d = new FrameDirector(); m.Director = d; var trace = new List<string>();
                for (int i = 0; i < 60; i++) { m.AddDirectorIntensity(50f); m.ReportCombat(); x.Run(0.5f); trace.Add($"{g.Values["v"]} {m.Intensity} {m.DirectorState} {m.IsShouldSpawnEncounter} {m.IsInFlowState}"); }
                return (string.Join("|", trace), d.Frames, ConfigFingerprint.OfRule(c.Rules[0], c, 0.3f, 0.7f, 30f, 60f, d));
            }
            var plain = Off(null); var touched = Off(c => { c.UseDirectorSmoothing = false; c.OverrideDirectorSmoothing = true; c.DirectorSmoothingSpeed = 0.9f; c.DirectorUpdateInterval = 0.1f; });
            Check("DDEE E4 UseDirector off: the Director never runs, and its settings change nothing", plain == touched && plain.frames == 0 && plain.trace.Contains("Build") && !plain.trace.EndsWith("1000 0 Build True False"), $"{plain.frames} {touched.frames}");

            // What the editor shows cannot be tried here, only the conditions it reads.
            const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            bool Shown(OIDDAConfig c, string name)
            {
                var condition = (string)typeof(OIDDAConfig).GetField(name).GetCustomAttributesData().Single(a => a.AttributeType == typeof(VisibleIfAttribute)).ConstructorArguments[0].Value;
                return (bool)(typeof(OIDDAConfig).GetField(condition, any)?.GetValue(c) ?? typeof(OIDDAConfig).GetProperty(condition, any).GetValue(c));
            }
            string Show(bool director, bool smoothing, bool over)
            {
                var c = new OIDDAConfig { UseDirector = director, UseDirectorSmoothing = smoothing, OverrideDirectorSmoothing = over };
                return string.Concat(new[] { "UseDirectorSmoothing", "OverrideDirectorSmoothing", "DirectorSmoothingSpeed", "DirectorUpdateInterval" }.Select(n => Shown(c, n) ? '1' : '0'));
            }
            Check("DDEE E5 the other settings of the Director are shown only with UseDirector on", Show(false, true, true) == "0000" && Show(true, true, true) == "1111" && Show(true, true, false) == "1101" && Show(true, false, true) == "1001",
                $"{Show(false, true, true)} {Show(true, true, true)} {Show(true, true, false)} {Show(true, false, true)}");
        }

        // ---- Saved learning.
        {
            string Print(DDEE d, RuleType type = RuleType.All) => ConfigFingerprint.OfRule(new Rule { RuleName = "r", Type = type }, new OIDDAConfig { DirectorUpdateInterval = 0f }, 0.3f, 0.7f, 30f, 60f, d);
            Check("DDEE C1 the standard Director keeps the fingerprint it had before DDEE: old saves are still good", Print(new DirectorManager()) == "2efd40442f618c95", Print(new DirectorManager()));
            Check("DDEE C2 a custom Director has its own, and another when its settings change", new[] { Print(new DirectorManager()), Print(new PlainDirector()), Print(new ScriptedDirector()), Print(new ScriptedDirector { Setting = 2f }) }.Distinct().Count() == 4);
            Check("DDEE C4 the emotions and the play styles in use count too", new[] { Print(new DirectorManager()), Print(new DirectorManager { UseEmotions = false }), Print(new DirectorManager { UsePlayerProfile = false }), Print(new CalmDirector()), Print(new TirelessDirector()) }.Distinct().Count() == 5);
            Check("DDEE C3 ... but not for a rule of the DDA alone", Print(new DirectorManager(), RuleType.DDA) == Print(new ScriptedDirector(), RuleType.DDA));
        }
    }
}
#endif
