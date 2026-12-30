using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Puts together the holdout cases of several sessions of the same player.
/// </summary>
/// <remarks>
/// Cases of one session look like each other (same day, same mood, same part of the game), so ten cases of one session say less than ten cases of ten.
/// The session is therefore the unit of the error (cluster-robust variance of a difference of means): each session gives one number, how far it pulls the effect
/// from the common one, and the error comes from how much those numbers differ. With few sessions that is unreliable and tends to be too small, so the error is never
/// under the one that treats the cases as independent. With one session only the latter exists.
/// </remarks>
internal static class SessionPool
{
    /// <summary> The cases of one session. Weight: how much the session counts (its age). Probability: that of a holdout in it. </summary>
    internal struct Entry
    {
        public double Weight, Probability;
        public SampleStats Applied, HeldOut;
    }

    /// <summary> One group of cases over all the sessions. </summary>
    internal struct Arm
    {
        public int Count;
        public double Mean, Variance, EffectiveCount, Total;
        /// <summary> The cases, each counted for the age of its session: what is left of them. A new case always adds to it. </summary>
        public double Remaining;
    }

    // Sessions with another probability of a holdout must not weigh differently in the two groups: each case counts the inverse of its probability.
    static double AppliedWeight(in Entry e) => e.Weight / (1.0 - e.Probability);
    static double HeldOutWeight(in Entry e) => e.Weight / e.Probability;

    public static Arm Applied(List<Entry> entries) => Pool(entries, true);
    public static Arm HeldOut(List<Entry> entries) => Pool(entries, false);

    static Arm Pool(List<Entry> entries, bool applied)
    {
        var arm = new Arm();
        double sum = 0, squares = 0;
        foreach (var e in entries)
        {
            var s = applied ? e.Applied : e.HeldOut;
            var w = applied ? AppliedWeight(e) : HeldOutWeight(e);
            arm.Count += s.Count;
            arm.Remaining += e.Weight * s.Count;
            arm.Total += w * s.Count;
            squares += w * w * s.Count;
            sum += w * s.Count * s.Mean;
        }
        if (arm.Total <= 0) return arm;

        arm.Mean = sum / arm.Total;
        arm.EffectiveCount = arm.Total * arm.Total / squares; // how many cases of the same weight they are worth

        double deviations = 0;
        foreach (var e in entries)
        {
            var s = applied ? e.Applied : e.HeldOut;
            var w = applied ? AppliedWeight(e) : HeldOutWeight(e);
            var d = s.Mean - arm.Mean;
            deviations += w * (s.SquaredDeviations + s.Count * d * d);
        }
        arm.Variance = arm.EffectiveCount > 1.0 + 1e-9 ? deviations / (arm.Total * (1.0 - 1.0 / arm.EffectiveCount)) : 0.0;
        return arm;
    }

    /// <summary> Standard error of applied minus held out. Both groups must have cases. </summary>
    public static double StandardError(List<Entry> entries, in Arm applied, in Arm heldOut)
    {
        var independent = applied.Variance / applied.EffectiveCount + heldOut.Variance / heldOut.EffectiveCount;

        int sessions = 0;
        double between = 0;
        foreach (var e in entries)
        {
            if (e.Applied.Count + e.HeldOut.Count == 0) continue;
            sessions++;
            var pull = AppliedWeight(e) * e.Applied.Count * (e.Applied.Mean - applied.Mean) / applied.Total
                       - HeldOutWeight(e) * e.HeldOut.Count * (e.HeldOut.Mean - heldOut.Mean) / heldOut.Total;
            between += pull * pull;
        }
        if (sessions > 1) between *= sessions / (sessions - 1.0);

        return Math.Sqrt(Math.Max(independent, between));
    }
}
