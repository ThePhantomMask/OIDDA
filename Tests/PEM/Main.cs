using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

static partial class Program
{
    // A scripted game: health, enemies, deaths change over time; the rules change EnemyDamage. Trace everything observable.
    // An Overall metric whose value is always null: legacy treats it as "no data = difficult" in the score, and as present for the learning and the profiler.
    public static void NullMetric(OIDDAConfig c)
    {
        c.Metrics.Add(new Metrics { MetricName = "Ghost", Weight = 0.3f, ThresholdMin = 0, ThresholdMax = 1 });
        // The Director rule would write Enemies back during the null period: point it at a variable that is not a metric.
        c.Rules[1].Values[0].TargetGlobal = "Spare";
        NullValue = true;
    }
    public static bool NullValue;

    public static List<string> RunGame(Action<OIDDAConfig> tweak, Func<OIDDAManager, string> extra = null)
    {
        Time.GameTime = 0f; Debug.Lines.Clear(); FlaxEngine.Utilities.RandomUtil.Random = new Random(7);
        var globals = new GameplayGlobals();
        globals.Values["Health"] = 100f; globals.Values["Enemies"] = 2; globals.Values["Deaths"] = 0; globals.Values["EnemyDamage"] = 10f;
        globals.Values["Score"] = 0f; globals.Values["Spare"] = 5;

        var config = new OIDDAConfig();
        config.Metrics.Add(new Metrics { MetricName = "Health", Weight = 0.8f, ThresholdMin = 0, ThresholdMax = 100, InverseLogic = true });
        config.Metrics.Add(new Metrics { MetricName = "Enemies", Weight = 0.5f, ThresholdMin = 0, ThresholdMax = 10 });
        config.Metrics.Add(new Metrics { MetricName = "Deaths", Weight = 0.6f, ThresholdMin = 0, ThresholdMax = 5 });
        config.Rules.Add(new Rule { RuleName = "dmg", Type = RuleType.DDA, Values = new() {
            new RuleValue { TargetGlobal = "EnemyDamage", Value = new GameplayValue(2f), Operator = AdjustmentOperator.Subtract, MinValue = new GameplayValue(1f), MaxValue = new GameplayValue(50f) },
            new RuleValue { TargetGlobal = "EnemyDamage", Value = new GameplayValue(1.5f), Operator = AdjustmentOperator.Add, MinValue = new GameplayValue(1f), MaxValue = new GameplayValue(50f) } } });
        config.Rules.Add(new Rule { RuleName = "dir", Type = RuleType.Director, Emotion = EmotionType.Stress, Values = new() {
            new RuleValue { TargetGlobal = "Enemies", Value = new GameplayValue(1), Operator = AdjustmentOperator.Subtract, MinValue = new GameplayValue(0), MaxValue = new GameplayValue(10) } } });
        config.UseProfiling = true;
        config.ProfileSettings.UseDirectorSignalsForStruggling = true;
        config.ProfileSettings.UpdateInterval = 0.5f;
        config.ProfileRules.Add(new ProfileRule { Style = PlayerStyle.Aggressive, VariableName = "Score", InputMax = 100f, Weight = 1f });
        config.UseAdaptiveLearning = true;
        config.LearningSettings.ApplyLearning = true;
        config.LearningSettings.OutcomeVariables.Add(new OutcomeVariable { VariableName = "Health" });
#if PEM
        // The traces of master come from a Director that ran at every frame, then the default.
        config.DirectorUpdateInterval = 0f;
#endif
        NullValue = false;
        tweak?.Invoke(config);
        if (NullValue) globals.Values["Ghost"] = null;

        var plugin = (OIDDAPlugin)Activator.CreateInstance(typeof(OIDDAPlugin));
        typeof(OIDDAPlugin).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, plugin);
        plugin.Settings = new OIDDASettings { UpdateInterval = 0.5f, Delay = 0f };
        plugin.CurrentGlobals = globals;
        plugin.CurrentConfig = config;
        var manager = new OIDDAManager { DebugMode = true };
        plugin.Manager = manager;
        manager.Director.IntensityFromMetrics = true;
        manager.OnEnable(); manager.OnStart();

        var trace = new List<string>();
        float dt = 1f / 60f;
        for (int frame = 0; frame < 60 * 240; frame++)
        {
            Time.DeltaTime = dt; Time.GameTime += dt;
            float t = Time.GameTime;
            // Phases: struggling (0-60 s), coping (60-120 s), dominating (120-180 s), mixed (180-240 s).
            float dmg = (float)globals.Values["EnemyDamage"];
            float health = t < 60 ? 100 - (t % 20) * 4.5f * dmg / 10f : t < 120 ? 70 - 10 * MathF.Sin(t) : t < 180 ? 95 : 50 + 40 * MathF.Sin(t * 0.3f);
            globals.Values["Health"] = Math.Clamp(health, 0f, 100f);
            if (frame % 600 == 0 && t < 60 && globals.Values["Deaths"] is int deaths) globals.Values["Deaths"] = deaths + 1;
            // Null scenario: for 20 s every Overall metric is null (only the learning and the profiler can tell a key from a value).
            if (NullValue && t >= 20f && t < 40f) { globals.Values["Health"] = null; globals.Values["Enemies"] = null; globals.Values["Deaths"] = null; }
            if (NullValue && t >= 40f && globals.Values["Deaths"] == null) { globals.Values["Enemies"] = 2; globals.Values["Deaths"] = 3; }
            if (frame % 300 == 0 && !(NullValue && t >= 20f && t < 40f)) globals.Values["Enemies"] = t < 120 ? 7 : 2;
            globals.Values["Score"] = t * 0.4f;
            if (frame % 1200 == 0) manager.AddDirectorIntensity(30f, "event");
            manager.OnUpdate();

            if (frame % 30 == 0)
            {
                var s = manager.Director.Statistics;
                trace.Add($"{t:F3} {manager.DirectorState} I={manager.Intensity:F4} S={manager.PlayerStress:F4} F={manager.PlayerFatigue:F4} E={s.EngagementLevel:F4} " +
                          $"flow={manager.IsInFlowState} dmg={globals.Values["EnemyDamage"]} en={globals.Values["Enemies"]} dec={manager.DecisionCount} ev={manager.EvaluationCount} " +
                          $"agg={manager.GetStyleScore(PlayerStyle.Aggressive):F4} str={manager.GetStyleScore(PlayerStyle.Struggling):F4} mul={manager.Director.DifficultyMultiplier:F4}" +
                          (extra != null ? " " + extra(manager) : ""));
            }
        }
        trace.Add("LOG " + Debug.Lines.Count);
        trace.AddRange(Debug.Lines);
        manager.OnDisable();
        return trace;
    }

    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--dump") { Dump(args[1]); return 0; }
        if (args.Length > 0 && args[0] == "--dump-null") { File.WriteAllLines(args[1], RunGame(NullMetric)); return 0; }
        if (args.Length > 0 && args[0] == "--golden-null")
        {
            File.WriteAllLines(args[1], RunGame(NullMetric));
            Console.WriteLine("golden written: " + args[1]);
            return 0;
        }
        if (args.Length > 0 && args[0] == "--golden")
        {
            File.WriteAllLines(args[1], RunGame(null));
            Console.WriteLine("golden written: " + args[1]);
            return 0;
        }
#if PEM
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        // The two traces of master 92849e1, copied next to the program.
        var traces = new[] { "--compare", Path.Combine(AppContext.BaseDirectory, "golden-master-92849e1.txt"),
                             Path.Combine(AppContext.BaseDirectory, "golden-master-92849e1-null.txt") };
        if (args.Length > 0 && args[0].StartsWith("--net-")) return PemTests.NetTool(args);
        if (args.Length > 0 && args[0] == "--parallel") return PemTests.RunParallel(args.Length > 1 ? int.Parse(args[1]) : 4);
        if (args.Length > 1 && args[0] == "--only") return PemTests.RunOnly(args[1], traces);
        // No arguments: every test.
        return PemTests.Run(args.Length == 0 ? traces : args);
#else
        Console.WriteLine("Built without PEM: use --golden / --golden-null to write the traces of this source tree.");
        return 0;
#endif
    }
}
static partial class Program { public static void Dump(string path) => File.WriteAllLines(path, RunGame(null)); }
