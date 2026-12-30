using FlaxEngine;
using OIDDA.Data;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Metrics Aggregator
/// </summary>
public static class MetricsAggregator
{
    // A metric that is not filled in yet, or has no name, is not there.
    static bool Counts(Metrics metric) => metric != null && !string.IsNullOrEmpty(metric.MetricName) && metric.CountsInOverallScore;

    public static float CalculateOverallScore(List<Metrics> metrics, Dictionary<string, object> currentValues)
    {
        if (metrics == null || metrics.Count == 0) return 0.5f;

        var totalWeightedScore = 0f;
        var totalWeight = 0f;

        foreach (var metric in metrics)
        {
            // Metrics of a Player Experience Model dimension stay out unless they ask to count (all metrics of older configs are Overall).
            if (!Counts(metric)) continue;

            if (currentValues.TryGetValue(metric.MetricName, out object value))
            {
                totalWeightedScore += metric.CalculateWeightedScore(value);
                totalWeight += metric.Weight;
            }
        }

        if (totalWeight > 0) return Mathf.Saturate(totalWeightedScore / totalWeight);

        return 0.5f;
    }

    /// <summary>
    /// True when at least one metric of the overall score has a value that is not null: only then is the overall score evidence
    /// (with none, <see cref="CalculateOverallScore"/> returns a made-up 0.5). A null value is no data, as in the Player Experience Model.
    /// </summary>
    public static bool HasOverallData(List<Metrics> metrics, Dictionary<string, object> currentValues)
    {
        if (metrics == null || currentValues == null) return false;

        foreach (var metric in metrics)
        {
            if (!Counts(metric)) continue;
            if (currentValues.TryGetValue(metric.MetricName, out var value) && value != null) return true;
        }

        return false;
    }

    /// <summary>
    /// Legacy check of the learning and the profiler: true when at least one metric of the overall score is in the values, even with a null value.
    /// Kept so that, with the Player Experience Model off, nothing changes; <see cref="HasOverallData"/> is the check that treats null as no data.
    /// </summary>
    internal static bool HasOverallKey(List<Metrics> metrics, Dictionary<string, object> currentValues)
    {
        if (metrics == null || currentValues == null) return false;

        foreach (var metric in metrics)
        {
            if (!Counts(metric)) continue;
            if (currentValues.ContainsKey(metric.MetricName)) return true;
        }

        return false;
    }

    /// <summary>
    /// Share (0-1) of the weight of the overall-score metrics whose value is there and not null: how much of the overall score is real data.
    /// 0 when no such metric has a positive weight.
    /// </summary>
    internal static float OverallCoverage(List<Metrics> metrics, Dictionary<string, object> currentValues)
    {
        if (metrics == null || currentValues == null) return 0f;

        float total = 0f, used = 0f;
        foreach (var metric in metrics)
        {
            if (!Counts(metric) || metric.Weight <= 0f) continue;

            total += metric.Weight;
            if (currentValues.TryGetValue(metric.MetricName, out var value) && value != null) used += metric.Weight;
        }

        return total > 0f ? Mathf.Saturate(used / total) : 0f;
    }

    public static MetricsAnalysis Analyze(List<Metrics> metrics, Dictionary<string, object> currentValues,
        float easyThreshold = OIDDADefaults.EasyThreshold, float difficultThreshold = OIDDADefaults.DifficultThreshold)
    {
        var analysis = new MetricsAnalysis
        {
            OverallScore = CalculateOverallScore(metrics, currentValues),
            MetricInfos = new List<MetricInfo>()
        };

        foreach (var metric in metrics)
        {
            if (!Counts(metric)) continue;
            if (!currentValues.TryGetValue(metric.MetricName, out var value)) continue;
            analysis.MetricInfos.Add(metric.GetInfo(value));
        }

        return analysis with
        {
            OverallState = DetermineOverallState(analysis.OverallScore, easyThreshold, difficultThreshold)
        };
    }

    public static List<MetricInfo> GetProblematicMetrics(List<Metrics> metrics, Dictionary<string, object> currentValues, float threshold = OIDDADefaults.DifficultThreshold)
    {
        var problematic = new List<MetricInfo>();

        foreach (var metric in metrics)
        {
            if (!Counts(metric)) continue;
            if (!currentValues.TryGetValue(metric.MetricName, out var currentValue)) continue;

            if (metric.IndicatesDifficulty(currentValue, threshold))
            {
                problematic.Add(metric.GetInfo(currentValue));
            }
        }

        problematic.Sort((a, b) => b.NormalizedScore.CompareTo(a.NormalizedScore));
        
        return problematic;
    }

    private static DifficultyState DetermineOverallState(float score, float easyThreshold, float difficultThreshold) => score switch
    {
        var s when s > difficultThreshold => DifficultyState.TooDifficult,
        var s when s < easyThreshold => DifficultyState.TooEasy,
        _ => DifficultyState.Balanced
    };
}

public struct MetricsAnalysis
{
    public float OverallScore;              
    public DifficultyState OverallState;
    public List<MetricInfo> MetricInfos;
}