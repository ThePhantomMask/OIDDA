using FlaxEngine;
using System;
using System.Collections.Generic;

namespace OIDDA.Data;

public abstract class ConditionBase
{
    public List<ConditionClause> Clauses;
    /// <summary>
    /// Conditions on the player's play style (profiling). They are combined with <see cref="Clauses"/> by <see cref="RequireAll"/>.
    /// </summary>
    public List<StyleClause> StyleClauses = new();
    public bool RequireAll = true;  // true = AND, false = OR

    /// <summary>
    /// Evaluates the variable clauses. Style clauses need the profile carried by a <see cref="DifficultyContext"/>,
    /// so here they are never met: use <see cref="IsMet(Dictionary{string, object}, in DifficultyContext)"/> to include them.
    /// </summary>
    public bool IsMet(Dictionary<string, object> metrics) => IsMet(metrics, default);

    public bool IsMet(Dictionary<string, object> metrics, in DifficultyContext ctx)
    {
        if ((Clauses == null || Clauses.Count == 0) && (StyleClauses == null || StyleClauses.Count == 0)) return true;

        if (RequireAll)
        {
            if (Clauses != null)
            {
                foreach (var clause in Clauses)
                {
                    if (clause != null && !clause.Evaluate(metrics))
                        return false;
                }
            }

            if (StyleClauses != null)
            {
                foreach (var clause in StyleClauses)
                {
                    if (clause != null && !clause.Evaluate(ctx.Profile))
                        return false;
                }
            }

            return true;
        }

        if (Clauses != null)
        {
            foreach (var clause in Clauses)
            {
                if (clause != null && clause.Evaluate(metrics))
                    return true;
            }
        }

        if (StyleClauses != null)
        {
            foreach (var clause in StyleClauses)
            {
                if (clause != null && clause.Evaluate(ctx.Profile))
                    return true;
            }
        }

        return false;
    }
}

[Serializable]
public class ConditionClause
{
    public string MetricName;
    public ComparisonOperator Operator;
    public GameplayValue CompareValue;

    public bool Evaluate(Dictionary<string, object> metrics)
    {
        if (!metrics.TryGetValue(MetricName, out var rawValue)) return false;

        var metricValue = GameplayValue.ConvertObject(rawValue);
        return GameplayValueOperations.Compare(metricValue, CompareValue, Operator);
    }
}

/// <summary>
/// What a <see cref="StyleClause"/> asks about a play style.
/// </summary>
public enum StyleClauseMode
{
    /// <summary> The style counts as the player's (score and confidence over the profile thresholds). </summary>
    IsStyle,
    /// <summary> The style is known not to count as the player's. </summary>
    IsNotStyle,
    /// <summary> The style score is at least <see cref="StyleClause.Value"/>. </summary>
    ScoreAtLeast,
    /// <summary> The style score is at most <see cref="StyleClause.Value"/>. </summary>
    ScoreAtMost
}

/// <summary>
/// A condition on the player's play style, read from the player profiling. What is not known never matches:
/// while the confidence of the style is under <see cref="MinConfidence"/>, or while profiling is off, the clause is false.
/// </summary>
[Serializable]
public class StyleClause
{
    private bool usesValue => Mode == StyleClauseMode.ScoreAtLeast || Mode == StyleClauseMode.ScoreAtMost;

    public PlayerStyle Style = PlayerStyle.Aggressive;
    public StyleClauseMode Mode = StyleClauseMode.IsStyle;

    [VisibleIf(nameof(usesValue)), Range(0, 1), Tooltip("Score to compare with (ScoreAtLeast, ScoreAtMost).")]
    public float Value = 0.5f;

    [Range(0, 1), Tooltip("Confidence the style needs before this clause can be true, whatever the mode.")]
    public float MinConfidence = 0.5f;

    internal bool Evaluate(IPlayerProfile profile)
    {
        if (profile == null) return false;
        if (profile.GetConfidence(Style) < MinConfidence) return false;

        return Mode switch
        {
            StyleClauseMode.IsStyle => profile.IsStyle(Style),
            StyleClauseMode.IsNotStyle => !profile.IsStyle(Style),
            StyleClauseMode.ScoreAtLeast => profile.GetScore(Style) >= Value,
            StyleClauseMode.ScoreAtMost => profile.GetScore(Style) <= Value,
            _ => false
        };
    }
}

public abstract class MetricBase
{
    protected const float NoDataScore = 1f;

    public string MetricName;
    [Range(0, 1)] public float Weight = 0.5f;
    public float ThresholdMin;
    public float ThresholdMax;
    public bool InverseLogic;

    public float CalculateScore(object currentValue) =>
        currentValue is null ? NoDataScore : Normalize(ConvertToFloat(currentValue));

    public float CalculateWeightedScore(object currentValue) => CalculateScore(currentValue) * Weight;

    public bool IsOutOfBounds(object currentValue)
    {
        if (currentValue == null)
            return false;

        float value = ConvertToFloat(currentValue);
        return InverseLogic ? value < ThresholdMin : value > ThresholdMax;
    }

    public MetricInfo GetInfo(object currentValue)
    {
        float score = CalculateScore(currentValue);

        return new MetricInfo
        {
            MetricName = MetricName,
            CurrentValue = currentValue,
            NormalizedScore = score,
            WeightedScore = score * Weight,
            Weight = Weight,
            IsOutOfBounds = IsOutOfBounds(currentValue),
            State = DetermineState(score)
        };
    }

    protected float Normalize(float value)
    {
        var range = ThresholdMax - ThresholdMin;

        if (range <= 0f)
        {
            float step = value > ThresholdMin ? 1f : 0f;
            return InverseLogic ? 1f - step : step;
        }

        float t = Mathf.Saturate((value - ThresholdMin) / range);
        return InverseLogic ? 1f - t : t;
    }

    protected float ConvertToFloat(object value) => ToFloat(value);

    internal static float ToFloat(object value) => OIDDAValue.ToFloat(value);

    protected static MetricState DetermineState(float score) => score switch
    {
        > OIDDADefaults.DifficultThreshold => MetricState.Critical,
        > OIDDADefaults.WarningThreshold => MetricState.Warning,
        > OIDDADefaults.EasyThreshold => MetricState.Normal,
        _ => MetricState.Good
    };
}

public abstract class RuleBase<TCondition, TException>
    where TCondition : ConditionBase
    where TException : RuleBase<TCondition, TException>
{
    protected bool isNotException => this is not TException;
    protected virtual bool showEmotion => false;

    [VisibleIf(nameof(isNotException))] public string RuleName;
    public List<RuleValue> Values = new();
    public RuleApplicationContext Context = RuleApplicationContext.Always;
    public TCondition Condition;
    [VisibleIf(nameof(showEmotion))] public EmotionType Emotion = EmotionType.Stress;
    [VisibleIf(nameof(isNotException))] public virtual List<TException> RuleExceptions { get; set; }

    protected virtual bool FilterValuesByScore => true;

    /// <summary>
    /// By default a rule value only fires for the operators that fit the current score (Add/Multiply when too easy,
    /// Subtract/Set when too difficult). Enable this to skip that filter and let <see cref="Context"/> alone decide,
    /// which also makes Divide, Toggle, Append and the WhenBalanced context usable.
    /// </summary>
    [VisibleIf(nameof(isNotException))] public bool IgnoreScoreFilter = false;

    protected bool IsConditionMet(TCondition condition, Dictionary<string, object> metrics) => condition.IsMet(metrics);

    protected bool IsConditionMet(TCondition condition, Dictionary<string, object> metrics, in DifficultyContext ctx) => condition.IsMet(metrics, ctx);

    public virtual bool IsContextSatisfied(in DifficultyContext ctx) => ctx.Matches(Context);

    public IEnumerable<RuleValue> GetValuesToApply(Dictionary<string, object> metrics, DifficultyContext ctx)
    {
        if (TryGetActiveException(metrics, ctx, out var exception))
            return exception.GetOwnValues(ctx);

        if (Condition != null && !IsConditionMet(Condition, metrics, ctx)) return Array.Empty<RuleValue>();
        if (!IsContextSatisfied(ctx)) return Array.Empty<RuleValue>();

        return GetOwnValues(ctx);
    }

    protected internal IEnumerable<RuleValue> GetOwnValues(DifficultyContext ctx)
    {
        if (Values == null) yield break;

        foreach (var v in Values)
        {
            if (v == null) continue;
            if (FilterValuesByScore && !IgnoreScoreFilter && !v.MatchesScore(ctx)) continue;
            yield return v;
        }
    }
    /// <summary>
    /// Determines whether there is an active exception that satisfies the specified conditions based on the provided metrics.
    /// </summary>
    /// <param name="metrics">A dictionary containing key-value pairs representing metrics used to evaluate exception conditions, cannot be null.</param>
    /// <param name="ctx"></param>
    /// <param name="activeException">When the exception is true, this output parameter contains the active exception that met the condition./>.</param>
    protected bool TryGetActiveException(Dictionary<string, object> metrics, in DifficultyContext ctx, out TException activeException)
    {
        activeException = null;

        if (RuleExceptions == null) return false;

        foreach (var e in RuleExceptions)
        {
            if (e?.Condition != null && IsConditionMet(e.Condition, metrics, ctx) && e.IsContextSatisfied(ctx))
            {
                activeException = e;
                return true;
            }
        }

        return false;
    }
}


/// <summary>
/// OIDDA Rule Values
/// </summary>
public class RuleValue
{
    public string TargetGlobal;
    public GameplayValue Value;
    public GameplayValue MinValue;
    public GameplayValue MaxValue;
    public AdjustmentOperator Operator;


    public bool MatchesScore(in DifficultyContext ctx) =>
        ctx.Score > ctx.DifficultThreshold ? Operator == AdjustmentOperator.Subtract || Operator == AdjustmentOperator.Set :
        ctx.Score < ctx.EasyThreshold ? Operator == AdjustmentOperator.Add || Operator == AdjustmentOperator.Multiply :
        false;

    /// <summary>
    /// True when Min/Max were set. Both left at their default (Float 0, 0) means "no clamp": otherwise a Float result would always be forced to 0.
    /// </summary>
    public bool HasClamp => !(MinValue.Type == ValueType.Float && MaxValue.Type == ValueType.Float &&
                              MinValue.FloatValue == 0f && MaxValue.FloatValue == 0f);

    /// <summary>
    /// Clamps a result to Min/Max, unless no limits were set.
    /// </summary>
    public GameplayValue ClampResult(GameplayValue value) => HasClamp ? GameplayValueOperations.Clamp(value, MinValue, MaxValue) : value;

    /// <summary>
    /// Applies the specified gameplay value operation to the global variables.
    /// </summary>
    public void ApplyToGlobals() => ApplyToGlobals(null, 1f);

    /// <summary>
    /// Applies the operation to the given store. With a null store the default ORS (single-player behaviour) is used.
    /// </summary>
    public void ApplyToGlobals(IValueStore store) => ApplyToGlobals(store, 1f);

    /// <summary>
    /// Applies the operation at the given strength, using the default ORS store.
    /// </summary>
    /// <param name="strength">How far the rule moves the value, as a multiple of normal (1 = as the rule says).</param>
    public void ApplyToGlobals(float strength) => ApplyToGlobals(null, strength);

    /// <summary>
    /// Applies the operation to the given store at the specified strength.
    /// </summary>
    /// <param name="store">The store to update, or null to use the default ORS store.</param>
    /// <param name="strength">How far the rule moves the value, as a multiple of normal (1 = as the rule says).</param>
    public void ApplyToGlobals(IValueStore store, float strength)
    {
        var current = store != null ? store.GetValue<object>(TargetGlobal) : ORS.Instance.QuickReceiver<object>(TargetGlobal);
        var currentValue = GameplayValue.ConvertObject(current);
        var newValue = GameplayValueOperations.Apply(currentValue, Value, Operator);
        if (strength != 1f) newValue = StrengthScaler.Scale(currentValue, newValue, strength);
        newValue = ClampResult(newValue);

        // Internal write: must not trigger a new analysis while rules are being applied.
        if (store != null) store.SetValue(TargetGlobal, newValue.Value);
        else ORS.Instance.WriteValue(TargetGlobal, newValue.Value);
    }
}

public readonly struct DifficultyContext
{
    public readonly float Score, EasyThreshold, DifficultThreshold;

    /// <summary> Player profile for the style clauses of conditions. Null when profiling is off. </summary>
    internal readonly IPlayerProfile Profile;

    public DifficultyContext(float score, float easyThreshold, float difficultThreshold) : this(score, easyThreshold, difficultThreshold, null)
    {
    }

    internal DifficultyContext(float score, float easyThreshold, float difficultThreshold, IPlayerProfile profile)
    {
        Score = score;
        EasyThreshold = easyThreshold;
        DifficultThreshold = difficultThreshold;
        Profile = profile;
    }

    public bool Matches(RuleApplicationContext context) => context switch
    {
        RuleApplicationContext.Always => true,
        RuleApplicationContext.WhenTooDifficult => Score > DifficultThreshold,
        RuleApplicationContext.WhenTooEasy => Score < EasyThreshold,
        RuleApplicationContext.WhenBalanced => Score >= EasyThreshold && Score <= DifficultThreshold,
        _ => false,
    };
}