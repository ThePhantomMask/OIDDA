#if PEM
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

// Which groups of tests run, and where: all of them one after the other, some of them, or each in its own process (they share static state, so not in threads).
static partial class PemTests
{
    static readonly (string Name, Action<string[]> Run)[] Groups =
    {
        ("Trace", TraceTests),
        ("Model", _ => ModelTests()),
        ("Director", _ => DirectorTests()),
        ("Review", _ => ReviewTests()),
        ("SafetyLock", _ => SafetyLockTests()),
        ("Pem3", _ => Pem3Tests()),
        ("Skill", _ => SkillTests()),
        ("Holdout", _ => HoldoutTests()),
        ("State", _ => StateTests()),
        ("FlowLevel", _ => FlowLevelTests()),
        ("Scene", _ => SceneTests()),
        ("Value", _ => ValueTests()),
        ("Rule", _ => RuleTests()),
        ("Multiplayer", _ => MultiplayerTests()),
        ("Server", _ => ServerTests()),
        ("CustomDirector", _ => CustomDirectorTests()),
        ("CustomDirectorMultiplayer", _ => CustomDirectorMultiplayerTests()),
        ("Forecast", _ => ForecastTests()),
        ("ForecastMultiplayer", _ => ForecastMultiplayerTests()),
        ("SegmentMultiplayer", _ => SegmentMultiplayerTests()),
        ("Codec", _ => CodecTests()),
        ("FuzzyDegree", _ => FuzzyDegreeTests()),
        ("FuzzyRule", _ => FuzzyRuleTests()),
        ("FuzzyMultiplayer", _ => FuzzyMultiplayerTests()),
        ("Profile", _ => ProfileTests()),
        ("Restore", _ => RestoreTests()),
        ("Auth", _ => AuthTests()),
        ("Login", _ => LoginTests()),
        ("Tls", _ => TlsTests()),
        ("Gate", _ => GateTests()),
        ("Metric", _ => MetricTests()),
        ("Trust", _ => TrustTests()),
        ("Integrity", _ => IntegrityTests()),
        ("Origin", _ => OriginTests()),
        ("Competitive", _ => CompetitiveTests()),
        ("Visibility", _ => VisibilityTests()),
        ("Provider", _ => ProviderTests()),
        ("Fuzz", _ => FuzzTests()),
        ("Thread", _ => ThreadTests()),
        ("Queue", _ => QueueTests()),
        ("Stress", _ => StressTests()),
    };

    /// <summary> Seed of the tests with random damage: the same every time, or the value of OIDDA_FUZZ_SEED. </summary>
    static readonly int FuzzSeed = int.TryParse(Environment.GetEnvironmentVariable("OIDDA_FUZZ_SEED"), out int seed) ? seed : 20270102;

    public static int Run(string[] args)
    {
        foreach (var (name, run) in Groups) RunGroup(name, run, args);
        return Summary();
    }

    /// <summary> Only the groups with these names, separated by commas. </summary>
    public static int RunOnly(string names, string[] args)
    {
        foreach (var name in names.Split(','))
        {
            var (found, run) = Groups.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
            if (run == null)
            {
                Console.WriteLine($"There is no group '{name}'. The groups: {string.Join(", ", Groups.Select(g => g.Name))}");
                return 2;
            }
            RunGroup(found, run, args);
        }
        return Summary();
    }

    /// <summary> Every group in a process of its own, some at a time. The output of a group is printed when it ends. </summary>
    public static int RunParallel(int processes)
    {
        int pass = 0, fail = 0, broken = 0;
        var gate = new object();
        var clock = Stopwatch.StartNew();
        // The stress tests measure times: alone, after the others.
        foreach (var batch in new[] { Groups.Where(g => g.Name != "Stress").ToArray(), Groups.Where(g => g.Name == "Stress").ToArray() })
            Parallel.ForEach(batch, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, processes) }, group =>
            {
                var start = new ProcessStartInfo(Environment.ProcessPath) { RedirectStandardOutput = true, UseShellExecute = false, StandardOutputEncoding = System.Text.Encoding.UTF8 };
                if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") start.ArgumentList.Add(typeof(PemTests).Assembly.Location);
                start.ArgumentList.Add("--only"); start.ArgumentList.Add(group.Name);
                using var p = Process.Start(start);
                var output = p.StandardOutput.ReadToEnd(); p.WaitForExit();
                var total = output.TrimEnd().Split('\n')[^1].Split(' ');
                lock (gate)
                {
                    Console.Write(output);
                    // A group that did not get to its last line has failed, whatever it printed.
                    if (total.Length == 4 && total[1] == "passed," && int.TryParse(total[0], out int ok) && int.TryParse(total[2], out int bad)) { pass += ok; fail += bad; if (p.ExitCode != 0 && bad == 0) broken++; }
                    else broken++;
                }
            });
        Console.WriteLine($"\nALL GROUPS: {pass} passed, {fail} failed, {broken} groups did not end, {clock.Elapsed.TotalSeconds:F1} s");
        return fail == 0 && broken == 0 ? 0 : 1;
    }

    static void RunGroup(string name, Action<string[]> run, string[] args)
    {
        var clock = Stopwatch.StartNew();
        try { run(args); }
        catch (Exception e) { Check($"GROUP {name} ends without an exception", false, e.ToString()); }
        Console.WriteLine($"---- {name}: {clock.Elapsed.TotalSeconds:F1} s");
    }

    static int Summary()
    {
        Console.WriteLine($"\n{_pass} passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }
}
#endif
