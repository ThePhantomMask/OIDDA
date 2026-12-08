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

/// <summary>
/// One value a decision changed: a copy of the rule value, so later edits of the config do not alter the history.
/// </summary>
public readonly struct DecisionChange
{
    public readonly string Target;
    public readonly AdjustmentOperator Operator;
    public readonly GameplayValue Value;

    public DecisionChange(string target, AdjustmentOperator op, GameplayValue value)
    {
        Target = target;
        Operator = op;
        Value = value;
    }
}

/// <summary>
/// What the DDA decided at one moment (one rule that fired) and in which situation. It stores the situation only:
/// nothing here changes the game.
/// </summary>
public readonly struct DecisionRecord
{
    /// <summary> Game time (seconds) of the decision. </summary>
    public readonly float Time;
    /// <summary> Position of the rule in <c>OIDDAConfig.Rules</c>. </summary>
    public readonly int RuleIndex;
    /// <summary> Name of the rule (can be empty). </summary>
    public readonly string RuleName;
    public readonly DecisionDirection Direction;
    /// <summary> Overall score of the metrics before the Director influence. </summary>
    public readonly float BaseScore;
    /// <summary> Score after the Director influence: the one the rules saw. </summary>
    public readonly float AdjustedScore;
    /// <summary> True when the Director was on: the fields below are then valid. </summary>
    public readonly bool HasDirector;
    public readonly DirectorState DirectorState;
    public readonly float Stress;
    public readonly float Fatigue;
    public readonly float Engagement;
    public readonly bool IsInFlowState;
    /// <summary> True when profiling was on and a style counted as the player's: <see cref="LeadingStyle"/> is then valid. </summary>
    public readonly bool HasStyle;
    public readonly PlayerStyle LeadingStyle;
    /// <summary> The values the rule changed. </summary>
    public readonly DecisionChange[] Changes;

    public DecisionRecord(float time, int ruleIndex, string ruleName, DecisionDirection direction, float baseScore, float adjustedScore,
        bool hasDirector, DirectorState directorState, float stress, float fatigue, float engagement, bool isInFlowState,
        bool hasStyle, PlayerStyle leadingStyle, DecisionChange[] changes)
    {
        Time = time;
        RuleIndex = ruleIndex;
        RuleName = ruleName;
        Direction = direction;
        BaseScore = baseScore;
        AdjustedScore = adjustedScore;
        HasDirector = hasDirector;
        DirectorState = directorState;
        Stress = stress;
        Fatigue = fatigue;
        Engagement = engagement;
        IsInFlowState = isInFlowState;
        HasStyle = hasStyle;
        LeadingStyle = leadingStyle;
        Changes = changes ?? System.Array.Empty<DecisionChange>();
    }
}