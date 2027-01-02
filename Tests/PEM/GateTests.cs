#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Network;

// The settings of the client metrics, and the arithmetic of the limits: nothing that is set up wrong may open a metric or turn a limit off.
static partial class PemTests
{
    static void GateTests()
    {
        static AllowedClientMetric M(float min = 0f, float max = 1f, float perSecond = 5f, string name = "m") => new() { Name = name, Min = min, Max = max, MaxPerSecond = perSecond };
        static OIDDAMetricGate Gate(int rate, params AllowedClientMetric[] metrics) { Debug.Lines.Clear(); return new OIDDAMetricGate(metrics, rate); }
        static int Burst(OIDDAMetricGate g, int times, float now = 1f, uint id = 1, string name = "m") { int n = 0; for (int i = 0; i < times; i++) if (g.TryAccept(id, name, 0.5f, now, out _)) n++; return n; }
        float nan = float.NaN, inf = float.PositiveInfinity, ninf = float.NegativeInfinity, max = float.MaxValue;

        // ---- Good settings.
        foreach (var (a, b) in new[] { (0f, 1f), (-5f, 5f), (3f, 3f), (float.MinValue, max), (-0f, 0f), (float.Epsilon, 1f) })
        {
            var g = Gate(10, M(a, b)); bool low = g.TryAccept(1, "m", float.MinValue, 1f, out var x), high = g.TryAccept(1, "m", max, 1f, out var y); Check($"GATE A1 Min {a}, Max {b}: open, and every value is brought inside", g.IsAllowed("m") && low && high && x == a && y == b && g.Misconfigured.Count == 0 && Debug.Lines.Count == 0, $"{x} {y}");
        }

        // ---- Settings that make no sense close the metric, are in the log, and are not put right.
        foreach (var (what, metric) in new[] { ("Min above Max", M(2f, 1f)), ("Min NaN", M(nan)), ("Max NaN", M(0f, nan)), ("Min -infinity", M(ninf)), ("Min +infinity", M(inf, inf)), ("Max +infinity", M(0f, inf)), ("Max -infinity", M(ninf, ninf)), ("rate NaN", M(perSecond: nan)), ("rate +infinity", M(perSecond: inf)), ("rate -infinity", M(perSecond: ninf)), ("rate 0", M(perSecond: 0f)), ("rate -0", M(perSecond: -0f)), ("rate negative", M(perSecond: -1f)) })
        {
            var g = Gate(1000, metric, M(name: "good")); int n = Burst(g, 2000); var verdict = g.Check(2, "m", 0.5f, 1f, out _);
            Check($"GATE B1 {what}: nobody can report it, it is an error in the log, and the others work", !g.IsAllowed("m") && n == 0 && verdict == OIDDAMetricVerdict.Invalid && g.Misconfigured.SequenceEqual(new[] { "m" }) && Debug.Lines.Count(l => l.StartsWith("E ") && l.Contains("'m'")) == 1 && g.TryAccept(3, "good", 0.5f, 1f, out _), $"{n} {verdict}");
        }
        {
            var g = Gate(10, M(), M(max: inf)); bool later = g.IsAllowed("m"); g = Gate(10, M(max: inf), M()); Check("GATE B2 the same name twice, one of them wrong: closed, whatever the order", !later && !g.IsAllowed("m"));
            g = Gate(10, M(max: 5f), M(max: 2f)); g.TryAccept(1, "m", 9f, 1f, out var v); Check("GATE B3 ... both good: the last one, with a warning", v == 2f && Debug.Lines.Count(l => l.StartsWith("W ")) == 1);
            g = Gate(10, M(name: new string('n', 65)), M(name: ""), null, M(name: null)); Check("GATE B4 a name that is too long is said, an empty line of the list is not", g.Misconfigured.Count == 1 && Debug.Lines.Count == 1);
            g = new OIDDAMetricGate(new[] { M(nan) }, 10, new[] { "m" }); Check("GATE B5 wrong and server-only at once", !g.IsAllowed("m"));
        }

        // ---- The bucket under load.
        {
            var g = Gate(1000, M(perSecond: 7f)); int first = Burst(g, 5000), half = Burst(g, 5000, 1.5f), full = Burst(g, 5000, 100f); Check("GATE C1 7 per second: 7 at once, half a second gives 3, and a long wait never more than 7", first == 7 && half == 3 && full == 7, $"{first} {half} {full}");
            g = Gate(1000, M(perSecond: 7f)); int taken = 0; for (int i = 0; i < 60000; i++) if (g.TryAccept(1, "m", 0.5f, 1f + i / 1000f, out _)) taken++; Check("GATE C2 a report every millisecond for a minute: 7 per second and not one more", taken is >= 7 * 60 and <= 7 * 60 + 7, $"{taken}");
            g = Gate(20, M(perSecond: 1000f), M(perSecond: 1000f, name: "b")); int both = Burst(g, 100) + Burst(g, 100, 1f, 1, "b"); Check("GATE C3 a high limit of its own does not lift the common one", both == 20, $"{both}");
            g = Gate(1000, M(perSecond: 0.1f)); int one = Burst(g, 100), soon = Burst(g, 100, 10f), then = Burst(g, 100, 11.5f); Check("GATE C4 one every 10 seconds", one == 1 && soon == 0 && then == 1, $"{one} {soon} {then}");
            g = Gate(5, M(perSecond: 5f)); int bad = 0; for (int i = 0; i < 100; i++) if (g.Check(1, "m", nan, 1f, out _) == OIDDAMetricVerdict.Invalid) bad++; Check("GATE C5 reports that are not valid use the limit up like the others", bad == 5 && Burst(g, 10) == 0, $"{bad}");
            g = Gate(5, M(perSecond: 1f)); g.TryAccept(1, "m", 0.5f, 1f, out _); var second = g.Check(1, "m", 0.5f, 1f, out _); Check("GATE C6 too fast is not the same as not valid", second == OIDDAMetricVerdict.RateLimited);
        }

        // ---- Extreme values: no overflow, and no limit that stops counting.
        foreach (var (what, common, own) in new[] { ("the own limit as high as a float goes", 50, max), ("the common limit as high as an int goes", int.MaxValue, 50f), ("20 million, where a float can no longer count", 20_000_000, 50f) })
        {
            var g = Gate(common, M(perSecond: own)); int n = Burst(g, 200000); Check($"GATE D1 {what}: the other limit still holds", n == 50, $"{n}");
        }
        {
            var g = Gate(int.MaxValue, M(perSecond: max)); int n = Burst(g, 200000); Check("GATE D2 both as high as they go: there is still a limit", n == OIDDAMetricGate.HighestRate, $"{n}");
            g = Gate(0, M()); int zero = Burst(g, 10); g = Gate(int.MinValue, M()); Check("GATE D3 a common limit of 0 or less lets nothing through", zero == 0 && Burst(g, 10) == 0);
            g = Gate(1000, M(perSecond: float.Epsilon)); Check("GATE D4 the smallest limit: one, and then never again", Burst(g, 10) == 1 && Burst(g, 10, max) == 0);
            bool ok = true; foreach (float t in new[] { 0f, -1f, max, float.MinValue, 1e9f }) { g = Gate(3, M(perSecond: 3f)); ok &= Burst(g, 100, t) == 3; } Check("GATE D5 any time the clock may start from", ok);
        }

        // ---- A clock that is wrong gives nothing away.
        {
            var g = Gate(2, M(perSecond: 2f)); int n = 0; for (int i = 0; i < 1000; i++) if (g.TryAccept(1, "m", 0.5f, i % 2 == 0 ? 0f : 1000f, out _)) n++; Check("GATE E1 time that goes back and forth does not fill the limit again and again", n <= 4, $"{n}");
            g = Gate(2, M(perSecond: 2f)); bool any = false; foreach (float t in new[] { nan, inf, ninf }) any |= Burst(g, 10, t) > 0; Check("GATE E2 a time that is not a number lets nothing through, and does no harm afterwards", !any && Burst(g, 10, 1f) == 2 && Burst(g, 10, 2f) == 2);
            float late = 400000f; g = Gate(10, M(perSecond: 10f)); int over = 0; for (int i = 0; i < 6000; i++) if (g.TryAccept(1, "m", 0.5f, late + i / 100f, out _)) over++; Check("GATE E3 after 4 days the time has steps of 0.03 s: still 10 per second", over is >= 590 and <= 620, $"{over}");
        }

        // ---- Nothing is left behind.
        {
            var b = new OIDDATokenBuckets<uint>(); for (uint i = 0; i < 1000; i++) b.TryTake(i, 1, 5, 0); b.Purge(1, 5, 0.5); int early = b.Count; b.Purge(1, 5, 2); Check("GATE F1 what is full again is the same as new, and is forgotten", early == 1000 && b.Count == 0);
            b.TryTake(1, 1, 5, 0); for (int i = 0; i < 50; i++) b.GiveBack(1, 5); int n = 0; for (int i = 0; i < 50; i++) if (b.TryTake(1, 1, 5, 0)) n++; b.GiveBack(99, 5); Check("GATE F2 giving back never goes over the limit, and makes no key", n == 5 && b.Count == 1, $"{n}");
            bool any = false; foreach (var (rate, burst, now) in new[] { (double.NaN, 5.0, 0.0), (0, 5, 0), (-1, 5, 0), (1, double.NaN, 0), (1, 0, 0), (1, 0.5, 0), (1, 5, double.NaN), (1, 5, double.PositiveInfinity) }) any |= new OIDDATokenBuckets<int>().TryTake(0, rate, burst, now); Check("GATE F3 in doubt the bucket says no", !any);
        }
    }
}
#endif
