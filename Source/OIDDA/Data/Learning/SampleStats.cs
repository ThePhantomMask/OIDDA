using System;

namespace OIDDA;

/// <summary> Count, mean and spread of a set of numbers, without keeping them (Welford). Two sets can be put together. </summary>
internal struct SampleStats
{
    public int Count;
    public double Mean, SquaredDeviations;

    public static SampleStats From(int count, double mean, double variance) =>
        new() { Count = count, Mean = mean, SquaredDeviations = count > 1 ? variance * (count - 1) : 0.0 };

    public void Add(double value)
    {
        Count++;
        var delta = value - Mean;
        Mean += delta / Count;
        SquaredDeviations += delta * (value - Mean);
    }

    public void Add(in SampleStats other)
    {
        if (other.Count == 0) return;
        if (Count == 0) { this = other; return; }

        var total = Count + other.Count;
        var delta = other.Mean - Mean;
        SquaredDeviations += other.SquaredDeviations + delta * delta * Count * other.Count / total;
        Mean += delta * other.Count / total;
        Count = total;
    }

    /// <summary> Sample variance: 0 with fewer than two numbers. </summary>
    public readonly double Variance => Count > 1 ? Math.Max(0.0, SquaredDeviations) / (Count - 1) : 0.0;
}
