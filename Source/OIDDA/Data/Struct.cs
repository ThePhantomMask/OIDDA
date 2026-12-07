namespace OIDDA.Data;

public struct MetricInfo
{
    public string MetricName;
    public object CurrentValue;
    public float NormalizedScore;    // 0-1
    public float WeightedScore;      // Score * Weight
    public float Weight;
    public bool IsOutOfBounds;
    public MetricState State;
}

/// <summary>
/// Evidence the manager can hand to the profiler besides the game variables.
/// </summary>
public readonly struct ProfileSignals
{
    public readonly bool HasOverallScore;
    /// <summary> Difficulty score of the metrics, 0-1 (high = the player is struggling). </summary>
    public readonly float OverallScore;
    public readonly bool HasDirector;
    /// <summary> Director stress, 0-100. </summary>
    public readonly float Stress;
    /// <summary> Director fatigue, 0-100. </summary>
    public readonly float Fatigue;

    public ProfileSignals(bool hasOverallScore, float overallScore, bool hasDirector, float stress, float fatigue)
    {
        HasOverallScore = hasOverallScore;
        OverallScore = overallScore;
        HasDirector = hasDirector;
        Stress = stress;
        Fatigue = fatigue;
    }

    public static ProfileSignals None => default;
}