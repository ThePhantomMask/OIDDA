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
    /// <summary>
    /// Conditions on the dimensions of the Player Experience Model. They are combined with the others by <see cref="RequireAll"/>.
    /// </summary>
    public List<ExperienceClause> ExperienceClauses = new();
    public bool RequireAll = true;  // true = AND, false = OR

    /// <summary>
    /// Evaluates the variable clauses. Style clauses need the profile carried by a <see cref="DifficultyContext"/>,
    /// so here they are never met: use <see cref="IsMet(Dictionary{string, object}, in DifficultyContext)"/> to include them.
    /// </summary>
    public bool IsMet(Dictionary<string, object> metrics) => IsMet(metrics, default);

    public bool IsMet(Dictionary<string, object> metrics, in DifficultyContext ctx)
    {
        if ((Clauses == null || Clauses.Count == 0) && (StyleClauses == null || StyleClauses.Count == 0) &&
            (ExperienceClauses == null || ExperienceClauses.Count == 0)) return true;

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

            if (ExperienceClauses != null)
            {
                foreach (var clause in ExperienceClauses)
                {
                    if (clause != null && !clause.Evaluate(ctx.Experience))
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

        if (ExperienceClauses != null)
        {
            foreach (var clause in ExperienceClauses)
            {
                if (clause != null && clause.Evaluate(ctx.Experience))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// How much the condition is met, from 0 (not at all) to 1 (fully): the lowest degree of its clauses with <see cref="RequireAll"/>, otherwise the highest.
    /// Style clauses are met or not met, never in part. With every margin at 0 it is 1 when <see cref="IsMet(Dictionary{string, object}, in DifficultyContext)"/>
    /// is true and 0 when it is false. It does not read <see cref="OIDDAConfig.UseFuzzyLogic"/>: who calls it does.
    /// </summary>
    public float Degree(Dictionary<string, object> metrics, in DifficultyContext ctx)
    {
        if ((Clauses == null || Clauses.Count == 0) && (StyleClauses == null || StyleClauses.Count == 0) &&
            (ExperienceClauses == null || ExperienceClauses.Count == 0)) return 1f;

        // Once the degree is at its last value, no other clause can change it.
        float degree = RequireAll ? 1f : 0f, last = 1f - degree;

        if (Clauses != null)
        {
            foreach (var clause in Clauses)
            {
                if (clause == null) continue;
                degree = Combine(degree, clause.Degree(metrics));
                if (degree == last) return degree;
            }
        }

        if (StyleClauses != null)
        {
            foreach (var clause in StyleClauses)
            {
                if (clause == null) continue;
                degree = Combine(degree, clause.Evaluate(ctx.Profile) ? 1f : 0f);
                if (degree == last) return degree;
            }
        }

        if (ExperienceClauses != null)
        {
            foreach (var clause in ExperienceClauses)
            {
                if (clause == null) continue;
                degree = Combine(degree, clause.Degree(ctx.Experience));
                if (degree == last) return degree;
            }
        }

        return degree;
    }

    float Combine(float a, float b) => RequireAll ? Math.Min(a, b) : Math.Max(a, b);
}

/// <summary>
/// The degrees of the clauses with a margin. They take the distance of the value from the one it is compared with, as a double: no difference of two int or float overflows.
/// </summary>
static class FuzzyThreshold
{
    /// <summary> False when the margin asks for a sharp threshold: 0, negative or not finite. </summary>
    internal static bool IsFuzzy(float margin) => margin > 0f && float.IsFinite(margin);

    /// <summary> 0 from a margin under the value, 0.5 at the value, 1 from a margin over it. </summary>
    internal static float Above(double distance, float margin) => (float)Math.Clamp(0.5 + distance / (2.0 * margin), 0.0, 1.0);

    /// <summary> 1 from a margin under the value, 0.5 at the value, 0 from a margin over it. </summary>
    internal static float Below(double distance, float margin) => Above(-distance, margin);

    /// <summary> 1 at the value, 0 from a margin away from it, on each side. </summary>
    internal static float Close(double distance, float margin) => (float)Math.Max(0.0, 1.0 - Math.Abs(distance) / margin);
}

[Serializable]
public class ConditionClause
{
    private bool isNumeric => CompareValue.Type is ValueType.Float or ValueType.Int;

    public string MetricName;
    public ComparisonOperator Operator;
    public GameplayValue CompareValue;

    /// <summary>
    /// Used only with <see cref="OIDDAConfig.UseFuzzyLogic"/>, and only for numbers (Float, Int). How far from <see cref="CompareValue"/>, on each side, the clause is
    /// partly met, in the unit of the variable: its degree goes from 0 to 1 across that distance, and is 0.5 at the value. With Equal it is 1 at the value and 0 from that
    /// distance on, with NotEqual the opposite. 0: met or not met, as without fuzzy logic.
    /// </summary>
    [VisibleIf(nameof(isNumeric)), Tooltip("Only with UseFuzzyLogic. Distance from the value, on each side, over which the clause goes from not met to met, in the unit of the variable. 0: a sharp threshold.")]
    public float FuzzyMargin = 0f;

    /// <summary>
    /// How much the clause is met, from 0 to 1. It is <see cref="Evaluate"/>, as 1 or 0, with <see cref="FuzzyMargin"/> at 0 (or negative, or not finite), and for all that
    /// is not a Float compared with a Float, or an Int with an Int, both finite.
    /// </summary>
    public float Degree(Dictionary<string, object> metrics)
    {
        bool met = Evaluate(metrics);
        if (FuzzyThreshold.IsFuzzy(FuzzyMargin) && TryGetDistance(metrics, out double distance))
        {
            switch (Operator)
            {
                case ComparisonOperator.Greater:
                case ComparisonOperator.GreaterOrEqual:
                    return FuzzyThreshold.Above(distance, FuzzyMargin);
                case ComparisonOperator.Less:
                case ComparisonOperator.LessOrEqual:
                    return FuzzyThreshold.Below(distance, FuzzyMargin);
                // What Evaluate takes as equal is fully equal, however small the margin is.
                case ComparisonOperator.Equal:
                    return met ? 1f : FuzzyThreshold.Close(distance, FuzzyMargin);
                case ComparisonOperator.NotEqual:
                    return met ? 1f - FuzzyThreshold.Close(distance, FuzzyMargin) : 0f;
            }
        }

        return met ? 1f : 0f;
    }

    // How far the variable is from CompareValue. It reads the type of the variable itself: ConvertObject turns null and the types it does not know into a Float 0.
    bool TryGetDistance(Dictionary<string, object> metrics, out double distance)
    {
        distance = 0.0;
        if (string.IsNullOrEmpty(MetricName) || !metrics.TryGetValue(MetricName, out var rawValue)) return false;

        if (rawValue is float number && CompareValue.Type == ValueType.Float) distance = (double)number - CompareValue.FloatValue;
        else if (rawValue is int count && CompareValue.Type == ValueType.Int) distance = (double)count - CompareValue.IntValue;
        else return false;

        return double.IsFinite(distance);
    }

    public bool Evaluate(Dictionary<string, object> metrics)
    {
        if (string.IsNullOrEmpty(MetricName) || !metrics.TryGetValue(MetricName, out var rawValue)) return false;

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
    /// <summary>
    /// The style score (0-1) is greater than or equal to <see cref="StyleClause.Value"/> (score >= Value).
    /// Example: with Value 0.6 it is true at 0.6 and at 0.8, false at 0.59.
    /// Always false while the style is not known: profiling off, or confidence under <see cref="StyleClause.MinConfidence"/>.
    /// </summary>
    ScoreAtLeast,
    /// <summary>
    /// The style score (0-1) is less than or equal to <see cref="StyleClause.Value"/> (score &lt;= Value).
    /// Example: with Value 0.3 it is true at 0.3 and at 0.1, false at 0.31.
    /// Always false while the style is not known: profiling off, or confidence under <see cref="StyleClause.MinConfidence"/>.
    /// With MinConfidence 0 a style with no data yet counts as known, with score 0: keep it over 0 here.
    /// </summary>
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

/// <summary>
/// What an <see cref="ExperienceClause"/> asks about a dimension.
/// </summary>
public enum ExperienceClauseMode
{
    /// <summary>
    /// The dimension (0-100) is greater than or equal to <see cref="ExperienceClause.Value"/> (dimension >= Value).
    /// Example: Frustration with Value 60 is true at 60 and at 85, false at 59.
    /// Always false while the dimension is not known: model off, no data (confidence 0), or confidence under <see cref="ExperienceClause.MinConfidence"/>.
    /// </summary>
    AtLeast,
    /// <summary>
    /// The dimension (0-100) is less than or equal to <see cref="ExperienceClause.Value"/> (dimension &lt;= Value).
    /// Example: Engagement with Value 30 is true at 30 and at 10, false at 31.
    /// Always false while the dimension is not known: model off, no data (confidence 0), or confidence under <see cref="ExperienceClause.MinConfidence"/>.
    /// An unknown dimension is not a low one.
    /// </summary>
    AtMost
}

/// <summary>
/// A condition on a dimension of the Player Experience Model (0-100). What is not known never matches: the clause is false while the
/// model is off or has no snapshot yet, for <see cref="ExperienceDimension.Overall"/>, while the dimension has no data (confidence 0),
/// and while its confidence is under <see cref="MinConfidence"/>.
/// </summary>
[Serializable]
public class ExperienceClause
{
    public ExperienceDimension Dimension = ExperienceDimension.Frustration;
    public ExperienceClauseMode Mode = ExperienceClauseMode.AtLeast;

    [Range(0, 100), Tooltip("Value (0-100) to compare the dimension with.")]
    public float Value = 50f;

    [Range(0, 1), Tooltip("Confidence the dimension needs before this clause can be true. An estimate is worth at most 0.5.")]
    public float MinConfidence = 0.5f;

    /// <summary>
    /// Used only with <see cref="OIDDAConfig.UseFuzzyLogic"/>. Points, on each side of <see cref="Value"/>, over which the degree of the clause goes from 0 to 1 (0.5 at the value).
    /// 0: met or not met, as without fuzzy logic. What is not known is never met, not even in part: <see cref="MinConfidence"/> stays a sharp limit.
    /// </summary>
    [Range(0, 100), Tooltip("Only with UseFuzzyLogic. Points, on each side of Value, over which the clause goes from not met to met. 0: a sharp threshold.")]
    public float FuzzyMargin = 0f;

    /// <summary>
    /// How much the clause is met, from 0 to 1. It is <see cref="Evaluate"/>, as 1 or 0, with <see cref="FuzzyMargin"/> at 0 (or negative, or not finite).
    /// What is not known is 0, whatever the margin.
    /// </summary>
    internal float Degree(in PlayerExperience experience)
    {
        if (!TryGetKnown(experience, out float value)) return 0f;

        double distance = (double)value - Value;
        if (!FuzzyThreshold.IsFuzzy(FuzzyMargin) || !double.IsFinite(distance)) return IsMetBy(value) ? 1f : 0f;

        return Mode switch
        {
            ExperienceClauseMode.AtLeast => FuzzyThreshold.Above(distance, FuzzyMargin),
            ExperienceClauseMode.AtMost => FuzzyThreshold.Below(distance, FuzzyMargin),
            _ => 0f
        };
    }

    internal bool Evaluate(in PlayerExperience experience) => TryGetKnown(experience, out float value) && IsMetBy(value);

    // The value of the dimension. False while it is not known.
    bool TryGetKnown(in PlayerExperience experience, out float value)
    {
        value = 0f;
        if (!experience.IsActive || Dimension == ExperienceDimension.Overall) return false;

        float confidence = experience.GetConfidence(Dimension);
        if (confidence <= 0f || confidence < MinConfidence) return false;

        value = experience.Get(Dimension);
        return true;
    }

    bool IsMetBy(float value) => Mode switch
    {
        ExperienceClauseMode.AtLeast => value >= Value,
        ExperienceClauseMode.AtMost => value <= Value,
        _ => false
    };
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

    /// <summary>
    /// Converts a game value to a float through <see cref="OIDDAValue"/> (vectors and transforms by length, colors by sum of channels,
    /// bool as 1 or 0; 0 for other types and for numbers that are not finite).
    /// </summary>
    internal static float ToFloat(object value)
    {
        float number = OIDDAValue.ToFloat(value);
        return !float.IsNaN(number) && !float.IsInfinity(number) ? number : 0f;
    }

    protected static MetricState DetermineState(float score) => score switch
    {
        > OIDDADefaults.DifficultThreshold => MetricState.Critical,
        > OIDDADefaults.WarningThreshold => MetricState.Warning,
        > OIDDADefaults.EasyThreshold => MetricState.Normal,
        _ => MetricState.Good
    };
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
    public GameplayValue ClampResult(in GameplayValue value) => HasClamp ? GameplayValueOperations.Clamp(value, MinValue, MaxValue) : value;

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
        if (string.IsNullOrEmpty(TargetGlobal)) return;

        var raw = store != null ? store.GetValue<object>(TargetGlobal) : ORS.Instance.QuickReceiver<object>(TargetGlobal);
        if (!TryRead(raw, out var from) || !TryChange(from, strength, out var to)) return;

        // Internal write: must not trigger a new analysis while rules are being applied.
        if (store != null) store.SetValue(TargetGlobal, to.Value);
        else ORS.Instance.WriteValue(TargetGlobal, to.Value);
    }

    /// <summary> The value of the variable, as this rule value can use it. False, with a warning, when it cannot. </summary>
    internal bool TryRead(object raw, out GameplayValue current)
    {
        if (!GameplayValue.TryConvert(raw, Value.Type, out current))
            WarnOnce(TargetGlobal, raw == null ? "it has no value, or it does not exist" : $"its type ({raw.GetType().Name}) is not supported");
        else if (Operator != AdjustmentOperator.Toggle && current.Type != Value.Type)
            WarnOnce(TargetGlobal, $"it is {current.Type}, but the value of the rule is {Value.Type}");
        else return true;
        return false;
    }

    /// <summary> Where this rule value moves the variable to. False when it would stay as it is (already at its limit, for example). </summary>
    /// <param name="degree">How much the condition of the rule is met (0 to 1), with fuzzy logic. It is not the learned <paramref name="strength"/>: the two are kept apart.</param>
    internal bool TryChange(in GameplayValue from, float strength, out GameplayValue to, float degree = 1f)
    {
        to = GameplayValueOperations.Apply(from, Value, Operator);
        if (strength != 1f) to = StrengthScaler.Scale(from, to, strength);
        if (degree != 1f) to = StrengthScaler.ScaleByDegree(from, to, degree);
        to = ClampResult(to);
        return !Equals(from.Value, to.Value);
    }

    static readonly HashSet<string> _warned = new();

    // A rule that cannot act is asked again at every analysis: the reason is said once.
    static void WarnOnce(string variable, string reason)
    {
        if (_warned.Add(variable + "|" + reason)) Debug.LogWarning($"[OIDDA] The variable '{variable}' was not changed: {reason}.");
    }

    internal static void ForgetWarnings() => _warned.Clear();
}

public readonly struct DifficultyContext
{
    public readonly float Score, EasyThreshold, DifficultThreshold;

    /// <summary> Player profile for the style clauses of conditions. Null when profiling is off. </summary>
    internal readonly IPlayerProfile Profile;

    /// <summary> Snapshot of the Player Experience Model for the experience clauses. Default (not active) when the model is off. </summary>
    internal readonly PlayerExperience Experience;

    public DifficultyContext(float score, float easyThreshold, float difficultThreshold) : this(score, easyThreshold, difficultThreshold, null)
    {
    }

    internal DifficultyContext(float score, float easyThreshold, float difficultThreshold, IPlayerProfile profile)
        : this(score, easyThreshold, difficultThreshold, profile, default)
    {
    }

    internal DifficultyContext(float score, float easyThreshold, float difficultThreshold, IPlayerProfile profile, in PlayerExperience experience)
    {
        Score = score;
        EasyThreshold = easyThreshold;
        DifficultThreshold = difficultThreshold;
        Profile = profile;
        Experience = experience;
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