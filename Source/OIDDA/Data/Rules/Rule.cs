using FlaxEngine;
using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// OIDDA Rule. One rule type for every system: <see cref="Type"/> says which systems run it
/// (the DDA, the Director or both), so DDA and Director rules share the same data and the same logic.
/// </summary>
[Category(name: "OIDDA Data")]
public class Rule
{
    protected bool isNotException => this is not RuleException;
    bool showEmotion => isNotException && RunsIn(RuleType.Director);

    [VisibleIf(nameof(isNotException))] public string RuleName;

    /// <summary>
    /// Which systems run this rule. <see cref="RuleType.DDA"/> (default): the DDA manager, with adaptive learning.
    /// <see cref="RuleType.Director"/>: the Director pacing, with the score moved by <see cref="Emotion"/>.
    /// <see cref="RuleType.All"/>: both. <see cref="RuleType.None"/>: the rule is off.
    /// Exceptions follow the rule they belong to.
    /// </summary>
    [VisibleIf(nameof(isNotException)), Tooltip("Which systems run this rule: DDA, Director or both (All). None turns it off.")]
    public RuleType Type = RuleType.DDA;

    public List<RuleValue> Values = new();
    public RuleApplicationContext Context = RuleApplicationContext.Always;
    public RuleCondition Condition;

    /// <summary> Emotion that moves the score the Director gives this rule. Used only when <see cref="Type"/> includes the Director. </summary>
    [VisibleIf(nameof(showEmotion))] public EmotionType Emotion = EmotionType.Stress;

    [VisibleIf(nameof(isNotException))] public virtual List<RuleException> RuleExceptions { get; set; }

    protected virtual bool FilterValuesByScore => true;

    /// <summary>
    /// By default a rule value only fires for the operators that fit the current score (Add/Multiply when too easy,
    /// Subtract/Set when too difficult). Enable this to skip that filter and let <see cref="Context"/> alone decide,
    /// which also makes Divide, Toggle, Append and the WhenBalanced context usable.
    /// </summary>
    [VisibleIf(nameof(isNotException))] public bool IgnoreScoreFilter = false;

    /// <summary>
    /// True when <paramref name="system"/> runs this rule (any of its flags is in <see cref="Type"/>).
    /// </summary>
    public bool RunsIn(RuleType system) => (Type & system) != 0;

    protected static bool IsConditionMet(RuleCondition condition, Dictionary<string, object> metrics) => condition.IsMet(metrics);

    protected static bool IsConditionMet(RuleCondition condition, Dictionary<string, object> metrics, in DifficultyContext ctx) => condition.IsMet(metrics, ctx);

    public virtual bool IsContextSatisfied(in DifficultyContext ctx) => ctx.Matches(Context);

    /// <summary>
    /// The values of the rule that count now, with sharp conditions, as the Director reads them. With <see cref="OIDDAConfig.UseFuzzyLogic"/> the DDA also applies, in part, a rule
    /// whose condition is met only in part: that one is not here (see <see cref="ConditionBase.Degree"/>).
    /// </summary>
    public IEnumerable<RuleValue> GetValuesToApply(Dictionary<string, object> metrics, DifficultyContext ctx)
    {
        var source = GetActiveRule(metrics, ctx);
        return source != null ? source.GetOwnValues(ctx) : Array.Empty<RuleValue>();
    }

    /// <summary>
    /// The rule whose values count now: the active exception, this rule, or null when none of them acts. With <see cref="Applies"/> it gives the same
    /// values as <see cref="GetValuesToApply"/> without allocating: the Director asks at every frame.
    /// </summary>
    internal Rule GetActiveRule(Dictionary<string, object> metrics, in DifficultyContext ctx)
    {
        if (TryGetActiveException(metrics, ctx, out var exception)) return exception;
        if (Condition != null && !IsConditionMet(Condition, metrics, ctx)) return null;
        return IsContextSatisfied(ctx) ? this : null;
    }

    /// <summary>
    /// As <see cref="GetActiveRule(Dictionary{string, object}, in DifficultyContext)"/>, for the DDA. With fuzzy logic this rule counts also where its condition is met
    /// only in part. The exceptions stay sharp: an active one replaces the rule, and acts in full.
    /// </summary>
    /// <param name="degree">How much the values of the rule count, over 0 and up to 1. Always 1 without fuzzy logic and for an exception; 0 when none of them acts.</param>
    internal Rule GetActiveRule(Dictionary<string, object> metrics, in DifficultyContext ctx, bool useFuzzyLogic, out float degree)
    {
        degree = 1f;
        Rule active;
        if (!useFuzzyLogic) active = GetActiveRule(metrics, ctx);
        else if (TryGetActiveException(metrics, ctx, out var exception)) active = exception;
        else
        {
            if (Condition != null) degree = Condition.Degree(metrics, ctx);
            active = degree > 0f && IsContextSatisfied(ctx) ? this : null;
        }

        if (active == null) degree = 0f;
        return active;
    }

    /// <summary> True when this value of the rule passes the score filter (or the rule has none). </summary>
    internal bool Applies(RuleValue value, in DifficultyContext ctx) =>
        value != null && (!FilterValuesByScore || IgnoreScoreFilter || value.MatchesScore(ctx));

    protected internal IEnumerable<RuleValue> GetOwnValues(DifficultyContext ctx)
    {
        if (Values == null) yield break;

        foreach (var v in Values)
            if (Applies(v, ctx)) yield return v;
    }

    /// <summary>
    /// Determines whether there is an active exception that satisfies the specified conditions based on the provided metrics.
    /// </summary>
    /// <param name="metrics">A dictionary containing key-value pairs representing metrics used to evaluate exception conditions, cannot be null.</param>
    /// <param name="ctx">Score, thresholds and profile the exceptions are checked against.</param>
    /// <param name="activeException">When the method returns true, the first exception whose condition and context are met.</param>
    protected bool TryGetActiveException(Dictionary<string, object> metrics, in DifficultyContext ctx, out RuleException activeException)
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
