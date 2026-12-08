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
    /// <summary> How strongly the rule acted, as a multiple of its normal strength (1 unless the learning changed it). </summary>
    public readonly float Strength;

    public DecisionRecord(float time, int ruleIndex, string ruleName, DecisionDirection direction, float baseScore, float adjustedScore,
        bool hasDirector, DirectorState directorState, float stress, float fatigue, float engagement, bool isInFlowState,
        bool hasStyle, PlayerStyle leadingStyle, DecisionChange[] changes, float strength = 1f)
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
        Strength = strength;
    }
}

/// <summary>
/// How a decision turned out: the verdict of its observation window. Judgement only: nothing here changes the game.
/// </summary>
public readonly struct DecisionEvaluation
{
    /// <summary> The decision that was judged. </summary>
    public readonly DecisionRecord Decision;
    public readonly DecisionOutcome Outcome;
    /// <summary> Combined effect, -1 (much worse) to +1 (much better): the score and the outcome variables together. </summary>
    public readonly float Effect;
    /// <summary> Distance of the base score from the balanced band before the decision (0 = inside the band). </summary>
    public readonly float DistanceBefore;
    /// <summary> Distance of the base score from the balanced band after the decision, averaged over the second half of the window. </summary>
    public readonly float DistanceAfter;
    /// <summary> Base score after the decision, averaged over the second half of the window. </summary>
    public readonly float BaseScoreAfter;
    /// <summary> How many outcome variables were part of the judgement. </summary>
    public readonly int VariablesUsed;
    /// <summary> True when the window was cut short by a newer decision. </summary>
    public readonly bool IsPartial;
    /// <summary> How much this verdict counts: 1, or less when it is partial. </summary>
    public readonly float Weight;
    /// <summary> Game time (seconds) when the verdict was made. </summary>
    public readonly float EvaluatedAt;

    public DecisionEvaluation(DecisionRecord decision, DecisionOutcome outcome, float effect, float distanceBefore, float distanceAfter,
        float baseScoreAfter, int variablesUsed, bool isPartial, float weight, float evaluatedAt)
    {
        Decision = decision;
        Outcome = outcome;
        Effect = effect;
        DistanceBefore = distanceBefore;
        DistanceAfter = distanceAfter;
        BaseScoreAfter = baseScoreAfter;
        VariablesUsed = variablesUsed;
        IsPartial = isPartial;
        Weight = weight;
        EvaluatedAt = evaluatedAt;
    }
}

/// <summary>
/// What the learning knows about one situation of a rule (the rule, the direction of the decision and the Director state).
/// </summary>
public readonly struct RuleTrust
{
    public readonly int RuleIndex;
    public readonly DecisionDirection Direction;
    /// <summary> True when the Director was on: <see cref="DirectorState"/> is then valid. </summary>
    public readonly bool HasDirector;
    public readonly DirectorState DirectorState;
    /// <summary> How strongly the rule acts now, as a multiple of its normal strength. </summary>
    public readonly float Strength;
    /// <summary> How much longer than normal the cooldown of the rule is now (1 = normal). </summary>
    public readonly float CooldownFactor;
    /// <summary> 0 to 1: how well the decisions of this rule turned out. 0.5 when unknown. </summary>
    public readonly float Trust;
    /// <summary> Weight of the verdicts behind it (older ones count less). </summary>
    public readonly float Evidence;
    /// <summary> True when the rule fires less often because it keeps failing. </summary>
    public readonly bool IsLowTrust;
    public readonly int EffectiveCount, NeutralCount, IneffectiveCount, CounterproductiveCount;

    public RuleTrust(int ruleIndex, DecisionDirection direction, bool hasDirector, DirectorState directorState, float strength,
        float cooldownFactor, float trust, float evidence, bool isLowTrust, int effectiveCount, int neutralCount, int ineffectiveCount,
        int counterproductiveCount)
    {
        RuleIndex = ruleIndex;
        Direction = direction;
        HasDirector = hasDirector;
        DirectorState = directorState;
        Strength = strength;
        CooldownFactor = cooldownFactor;
        Trust = trust;
        Evidence = evidence;
        IsLowTrust = isLowTrust;
        EffectiveCount = effectiveCount;
        NeutralCount = neutralCount;
        IneffectiveCount = ineffectiveCount;
        CounterproductiveCount = counterproductiveCount;
    }
}