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

    // Settings of its own (a field, a property, a private one that Flax saves, one it does not), and a state of its own.
    sealed class PartyDirector : DDEE
    {
        public float Setting = 1f; public string Name { get; set; } = "a"; [Serialize] float _hidden = 1f; [NoSerialize] public int Evaluations; public int Groups;
        public float Hidden => _hidden; public PartyDirector Hide(float value) { _hidden = value; return this; }
        protected override void Evaluate(float deltaTime, Dictionary<string, object> values) { Evaluations++; base.Evaluate(deltaTime, values); }
        protected override void EvaluateGroup(float deltaTime, Dictionary<string, object> values, GroupInputs inputs) { Seen = inputs; GroupEvaluations++; base.EvaluateGroup(deltaTime, values, inputs); }
        [NoSerialize] public GroupInputs Seen; [NoSerialize] public int GroupEvaluations;
        protected override float CalculateFatigueScore(float time) => 0f;
    }
    sealed class NeedyDirector : DDEE { public NeedyDirector(int x) { IntensityDecayRate = x; } }

    static void CustomDirectorMultiplayerTests()
    {
        World Party(Action<OIDDAManager> before, List<Rule> groupRules = null)
        {
            var w = new World(5, 0f, 0f) { Period = 45f }; w.Config.UseDirector = true;
            return w.Start(30f, m => { m.GroupConfig = new JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { JoinWarmupSeconds = 0f, GroupRules = groupRules ?? new() } }; before(m); });
        }

        // ---- Each player and each group.
        {
            var mine = new PartyDirector { Setting = 7f, Name = "b", MinRelaxDuration = 4f, UsePlayerProfile = false }.Hide(3f); var group = new PartyDirector { Setting = 9f, PeakThreshold = 55f };
            var w = Party(m => { m.Director = mine; m.GroupDirector = group; }); w.Run(2f); var m = w.Manager;
            var p1 = m.RegisterPlayer(1); var p2 = m.RegisterPlayer(2); m.SetPlayerGroup(2, 5);
            Check("DDEE M1 every player has a Director of the chosen type, and not the same one", p1.Director is PartyDirector && p2.Director is PartyDirector && p1.Director != p2.Director && p1.Director != mine);
            var d = (PartyDirector)p1.Director;
            Check("DDEE M2 ... with all its settings, also those added by the game, and not its state", d.Setting == 7f && d.Name == "b" && d.Hidden == 3f && d.MinRelaxDuration == 4f && !d.UsePlayerProfile && d.Evaluations == 0 && mine.Evaluations > 0,
                $"{d.Setting} {d.Name} {d.Hidden} {d.MinRelaxDuration} {d.Evaluations} {mine.Evaluations}");
            var five = m.GetGroup(5)?.Director as PartyDirector;
            Check("DDEE M3 the groups have the type and the settings of GroupDirector", m.Group.Director == group && five != null && five != group && five.Setting == 9f && five.PeakThreshold == 55f && five.GroupEvaluations == 0);
            p1.AddDirectorIntensity(80f); w.Run(3f);
            Check("DDEE M4 each one runs on its own: the personal ones with Evaluate, those of the groups with EvaluateGroup", d.Evaluations > 0 && d.GroupEvaluations == 0 && five.GroupEvaluations > 0 && five.Evaluations == 0 &&
                p1.Intensity > 50f && p2.Intensity == 0f && p1.PlayerFatigue == 0f, $"{d.Evaluations} {five.GroupEvaluations} {p1.Intensity} {p2.Intensity}");
            var parked = m.ParkPlayer(1);
            Check("DDEE M5 a player who reconnects finds the same Director", m.ResumePlayer(8, parked).Director == d);

            var data = OIDDAProfile.Capture(parked); var p9 = m.RegisterPlayer(9); bool restored = OIDDAProfile.TryRestore(p9, data);
            Check("DDEE M6 a saved profile goes back into a custom Director", restored && p9.Director is PartyDirector && Math.Abs(p9.Intensity - parked.Intensity) < 0.01f && p9.DirectorState == parked.DirectorState);

            var next = new PartyDirector { Setting = 2f }; m.Director = next; m.GroupDirector = new PartyDirector { Setting = 3f }; int threw = 0; try { w.Run(2f); } catch { threw++; }
            Check("DDEE M7 replaced while playing: the default player and group 0 use the new ones, the others keep theirs", threw == 0 && m.DefaultContext.Director == next && next.Evaluations > 0 && m.Group.Director == m.GroupDirector &&
                ((PartyDirector)m.GroupDirector).GroupEvaluations > 0 && p2.Director is PartyDirector { Setting: 7f } && m.GetGroup(5).Director == five && ((PartyDirector)m.RegisterPlayer(10).Director).Setting == 2f);
        }
        {
            Debug.Lines.Clear(); var w = Party(m => m.Director = new NeedyDirector(1)); var p = w.Manager.RegisterPlayer(1);
            Check("DDEE M8 no constructor without parameters: the player gets the standard Director with the common settings, with a warning", p.Director is DirectorManager && p.Director.IntensityDecayRate == 1f && Warnings("NeedyDirector") == 1);
        }

        // ---- A group whose rules are still those of a group after GroupDirector is replaced: a rule of Type DDA runs in it.
        {
            var rule = RuleOn("v0", new GameplayValue(1f)); rule.IgnoreScoreFilter = true; rule.Type = RuleType.DDA;
            var w = Party(_ => { }, new() { rule }); w.Manager.GroupConfig.Instance.UseSmoothing = false; w.Run(1f); w.Manager.GroupDirector = new PartyDirector(); w.Run(0.5f);
            float before = w.Manager.Group.GetValue<float>("v0"); w.Run(3f);
            Check("DDEE M9 a replaced group Director goes on running the group rules, whatever their Type", w.Manager.Group.GetValue<float>("v0") < before, $"{before} {w.Manager.Group.GetValue<float>("v0")}");
        }

        {
            var w = Party(m => { m.Director = new FrameDirector { IntensityDecayRate = 0f }; m.GroupDirector = new FrameDirector { IntensityDecayRate = 0f }; }); w.Config.DirectorUpdateInterval = 1f; var m = w.Manager; var p = m.RegisterPlayer(1);
            w.Run(10f); var d = (FrameDirector)p.Director; int frames = d.Frames, evaluations = d.Evaluations; p.AddDirectorIntensity(40f); float personal = p.Intensity; p.ExcludedFromGroup = true; m.Group.AddIntensity(40f); w.Run(1f);
            Check("DDEE M11 OnDirectorUpdate and AddIntensity replaced: they work for every player", frames > evaluations * 3 && evaluations is >= 9 and <= 11 && personal == 20f, $"{frames} {evaluations} {personal}");
            Check("DDEE M12 AddGroupBoost replaced: the group goes through it", m.Group.Intensity == 10f, $"{m.Group.Intensity}");
        }

        {
            // 10 s, with this interval in the config of the group and that one in the config of the players.
            int Evaluations(float group, float players)
            {
                var w = Party(m => m.GroupDirector = new PartyDirector()); w.Manager.GroupConfig.Instance.UpdateInterval = group; w.Config.DirectorUpdateInterval = players; w.Run(10f);
                return ((PartyDirector)w.Manager.GroupDirector).GroupEvaluations;
            }
            int quarter = Evaluations(0.25f, 1f), half = Evaluations(0.5f, 1f), apart = Evaluations(0.5f, 5f);
            Check("DDEE M13 a group is evaluated at its own interval, whatever the one of the players is", quarter is >= 38 and <= 42 && half is >= 18 and <= 22 && apart == half, $"{quarter} {half} {apart}");
        }

        // ---- Emotions off in every player: the group must not take the zeros for calm players.
        {
            (float taken, bool known) Group(bool emotions)
            {
                var w = Party(m => { m.Director = new DirectorManager { UseEmotions = emotions, StressRiseRate = 0f, FatigueGainRate = 0f }; m.GroupDirector = new PartyDirector(); }, new() { RuleOn("v0", new GameplayValue(1f), type: RuleType.All) });
                w.Manager.GroupConfig.Instance.UseSmoothing = false; w.Period = 1e6f; w.Manager.RegisterPlayer(1); float start = w.Manager.Group.GetValue<float>("v0"); w.Run(5f);
                return (start - w.Manager.Group.GetValue<float>("v0"), ((PartyDirector)w.Manager.GroupDirector).Seen.HasEmotions);
            }
            var on = Group(true); var off = Group(false);
            Check("DDEE M10 players without emotions: the group knows it, and its rules use the default thresholds", on.known && !off.known && on.taken > 0f && off.taken == 0f, $"{on} {off}");
        }
    }

    // Something at every frame, and an intensity cut in half.
    sealed class FrameDirector : DDEE
    {
        [NoSerialize] public int Frames, Evaluations;
        public override void OnDirectorUpdate(float deltaTime, IValueStore store) { Frames++; base.OnDirectorUpdate(deltaTime, store); }
        protected override void Evaluate(float deltaTime, Dictionary<string, object> values) { Evaluations++; base.Evaluate(deltaTime, values); }
        public override void AddIntensity(float amount, string reason = "") => base.AddIntensity(amount * 0.5f, reason);
        public override void AddGroupBoost(float amount, string reason = "") => base.AddGroupBoost(amount * 0.25f, reason);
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
