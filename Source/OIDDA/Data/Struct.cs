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
    /// <summary>
    /// True when the Player Experience Model is on and ready: Struggling then reads Performance and Frustration instead of the overall score
    /// (the estimated Performance already comes from that score).
    /// </summary>
    public readonly bool HasExperience;
    public readonly bool HasPerformance;
    /// <summary> Performance of the model, 0-100 (100 = very well). </summary>
    public readonly float Performance;
    public readonly bool HasFrustration;
    /// <summary> Frustration of the model, 0-100. </summary>
    public readonly float Frustration;

    public ProfileSignals(bool hasOverallScore, float overallScore, bool hasDirector, float stress, float fatigue)
        : this(hasOverallScore, overallScore, hasDirector, stress, fatigue, false, false, 0f, false, 0f)
    {
    }

    public ProfileSignals(bool hasOverallScore, float overallScore, bool hasDirector, float stress, float fatigue,
        bool hasExperience, bool hasPerformance, float performance, bool hasFrustration, float frustration)
    {
        HasOverallScore = hasOverallScore;
        OverallScore = overallScore;
        HasDirector = hasDirector;
        Stress = stress;
        Fatigue = fatigue;
        HasExperience = hasExperience;
        HasPerformance = hasExperience && hasPerformance;
        Performance = performance;
        HasFrustration = hasExperience && hasFrustration;
        Frustration = frustration;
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
    /// <summary> True when the DDA read the adjustment need N of the Player Experience Model instead of the overall score. </summary>
    public readonly bool HasModelScore;
    /// <summary> Adjustment need N before the Director influence (equal to <see cref="BaseScore"/> when <see cref="HasModelScore"/> is false). </summary>
    public readonly float ModelScore;
    /// <summary> Snapshot of the Player Experience Model at the decision (not active when the model was off). </summary>
    public readonly PlayerExperience Experience;

    public DecisionRecord(float time, int ruleIndex, string ruleName, DecisionDirection direction, float baseScore, float adjustedScore,
        bool hasDirector, DirectorState directorState, float stress, float fatigue, float engagement, bool isInFlowState,
        bool hasStyle, PlayerStyle leadingStyle, DecisionChange[] changes, float strength = 1f)
        : this(time, ruleIndex, ruleName, direction, baseScore, adjustedScore, hasDirector, directorState, stress, fatigue, engagement,
            isInFlowState, hasStyle, leadingStyle, changes, strength, false, baseScore, default)
    {
    }

    public DecisionRecord(float time, int ruleIndex, string ruleName, DecisionDirection direction, float baseScore, float adjustedScore,
        bool hasDirector, DirectorState directorState, float stress, float fatigue, float engagement, bool isInFlowState,
        bool hasStyle, PlayerStyle leadingStyle, DecisionChange[] changes, float strength,
        bool hasModelScore, float modelScore, in PlayerExperience experience)
    {
        HasModelScore = hasModelScore;
        ModelScore = hasModelScore ? modelScore : baseScore;
        Experience = experience;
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
    /// <summary> How the base score changed from before the decision to the second half of the window. </summary>
    public readonly float ObservedChange;
    /// <summary> How much it was expected to change without the decision (0 without a baseline). </summary>
    public readonly float ExpectedChange;
    /// <summary>
    /// What the decision is credited with, in score units: how far the score ended from where it was expected, in the direction the decision pushed it
    /// (for a decision made in the band: how much closer to the band than expected; without a baseline: than before). Negative when it went the other way.
    /// </summary>
    public readonly float AttributedEffect;
    /// <summary> 0 to 1: how well the attributed effect could be measured. 1 when attribution is off (not assessed). </summary>
    public readonly float Confidence;
    /// <summary> What the expected change was worked out from. </summary>
    public readonly BaselineSource BaselineSource;
    /// <summary>
    /// 0 to 1: how free of other decisions the moment before and the second half of the window were. 1 when attribution is off or nothing overlapped.
    /// Under <c>MinCleanliness</c> the verdict is <see cref="DecisionOutcome.Inconclusive"/>.
    /// </summary>
    public readonly float Cleanliness;
    /// <summary> How many rules fired in the same cycle as this one, itself included (1 when it was alone, and when attribution is off). </summary>
    public readonly int SimultaneousCount;
    /// <summary> What else may have moved the score. </summary>
    public readonly AttributionConfounds Confounds;
    /// <summary> How many controls (stretches of time without a decision, started in the same situation) the expectation comes from. 0 when it does not. </summary>
    public readonly int ControlCount;
    /// <summary> The episode this verdict is about (decisions of the same direction closer than the gap), or -1 when episodes are off. </summary>
    public readonly int EpisodeId;
    /// <summary> How many decisions the episode had, all rules together. 1 when episodes are off or the episode was a single decision. </summary>
    public readonly int EpisodeDecisionCount;
    /// <summary> Seconds from the first to the last decision of the episode. </summary>
    public readonly float EpisodeSeconds;
    /// <summary> The episode this one goes on from (it reached its maximum length), or -1. </summary>
    public readonly int ContinuationOf;
    /// <summary> How many times this rule fired in the episode. </summary>
    public readonly int ActivationCount;
    /// <summary> This rule's share of the episode's credit: its activations over all of them. The shares of an episode add up to 1. 1 when episodes are off. </summary>
    public readonly float CreditShare;
    /// <summary> The first episode of the chain this one belongs to (its own id when it is not a continuation), or -1 when episodes are off. </summary>
    public readonly int EpisodeRootId;
    /// <summary> Position in the chain: 0 for the original episode, 1 for the first continuation, and so on. </summary>
    public readonly int SegmentIndex;
    /// <summary> How many different rules fired in the episode. It tells how many rules share the observation, not how many observations there are (always one). </summary>
    public readonly int DistinctRuleCount;
    /// <summary> Samples of the score in the moment before the decision. </summary>
    public readonly int BaselineSamples;
    /// <summary>
    /// Whether <see cref="Effect"/>, <see cref="DistanceAfter"/>, <see cref="BaseScoreAfter"/>, <see cref="ObservedChange"/> and <see cref="AttributedEffect"/> are
    /// measurements. When it is not <see cref="MeasurementStatus.Valid"/> they are NaN, never a number that looks like one.
    /// </summary>
    public readonly MeasurementStatus Measurement;
    /// <summary> Samples of the score in the judged part of the window. </summary>
    public readonly int JudgedSamples;
    /// <summary> How many samples that part should have had (one every sample interval). </summary>
    public readonly float ExpectedSamples;
    /// <summary> What <see cref="BaseScoreAfter"/> would have been. NaN unless <see cref="Measurement"/> is <see cref="MeasurementStatus.Insufficient"/>. For diagnosis only. </summary>
    public readonly float DiagnosticScoreAfter;
    /// <summary> What <see cref="ObservedChange"/> would have been. NaN unless <see cref="Measurement"/> is <see cref="MeasurementStatus.Insufficient"/>. For diagnosis only. </summary>
    public readonly float DiagnosticObservedChange;
    /// <summary> What <see cref="Effect"/> would have been. NaN unless <see cref="Measurement"/> is <see cref="MeasurementStatus.Insufficient"/>. For diagnosis only. </summary>
    public readonly float DiagnosticEffect;
    /// <summary> What <see cref="AttributedEffect"/> would have been. NaN unless <see cref="Measurement"/> is <see cref="MeasurementStatus.Insufficient"/>. For diagnosis only. </summary>
    public readonly float DiagnosticAttributedEffect;

    /// <summary> The numbers describing what the score did are measurements (not NaN, not for diagnosis only). </summary>
    public bool IsMeasured => Measurement == MeasurementStatus.Valid;

    /// <summary>
    /// What the judgement concluded before a verdict was made inconclusive for a reason other than missing data (a long episode that looked Effective, a
    /// continuation, a decision with too little cleanliness). The same as <see cref="Outcome"/> otherwise. For diagnosis: nothing acts on it.
    /// </summary>
    public readonly DecisionOutcome DiagnosticOutcome;
    /// <summary>
    /// The verdict may change a strategy. A verdict that is not actionable is still reported and logged, with its outcome and confounds, but the learner ignores it:
    /// <see cref="NotActionable"/> says why. True when attribution is off (judged as it always was).
    /// </summary>
    public readonly bool IsActionable;
    /// <summary> Why the verdict is not actionable (<see cref="NotActionableReason.None"/> when it is). </summary>
    public readonly NotActionableReason NotActionable;
    /// <summary>
    /// <see cref="Confidence"/> before the limit on an Effective verdict without controls. The same as <see cref="Confidence"/> otherwise (0 when nothing was measured).
    /// It keeps what the confounds took off (Director state, style, cleanliness) visible where the limit would flatten it.
    /// </summary>
    public readonly float ConfidenceBeforeCap;
    /// <summary> How many of this rule's activations in the episode were in the Director state of its first one (the one the verdict is about). 1 for a decision on its own. </summary>
    public readonly int ActivationsInReferenceState;
    /// <summary>
    /// For an episode: how many times this rule fired in each Director state, indexed by <c>(int)state + 1</c> (index 0: Director off). Null when episodes are off.
    /// </summary>
    public readonly int[] ActivationsByDirectorState;

    /// <summary> See <see cref="AttributionConfounds.HorizonMismatch"/>. </summary>
    public bool HorizonMismatch => (Confounds & AttributionConfounds.HorizonMismatch) != 0;

    /// <summary> This verdict is about a continuation: it describes what happened and teaches nothing. </summary>
    public bool IsContinuation => ContinuationOf >= 0;

    public DecisionEvaluation(DecisionRecord decision, DecisionOutcome outcome, float effect, float distanceBefore, float distanceAfter,
        float baseScoreAfter, int variablesUsed, bool isPartial, float weight, float evaluatedAt, float observedChange = 0f,
        float expectedChange = 0f, float attributedEffect = 0f, float confidence = 1f, BaselineSource baselineSource = BaselineSource.None,
        float cleanliness = 1f, int simultaneousCount = 1, AttributionConfounds confounds = AttributionConfounds.None, int controlCount = 0,
        int episodeId = -1, int episodeDecisionCount = 1, float episodeSeconds = 0f, int continuationOf = -1, int activationCount = 1, float creditShare = 1f,
        int episodeRootId = -1, int segmentIndex = 0, int distinctRuleCount = 1, int baselineSamples = 0,
        MeasurementStatus measurement = MeasurementStatus.Valid, int judgedSamples = 0, float expectedSamples = 0f,
        float diagnosticScoreAfter = float.NaN, float diagnosticObservedChange = float.NaN, float diagnosticEffect = float.NaN, float diagnosticAttributedEffect = float.NaN,
        DecisionOutcome? diagnosticOutcome = null, bool isActionable = true, NotActionableReason notActionable = NotActionableReason.None,
        int activationsInReferenceState = -1, int[] activationsByDirectorState = null, float? confidenceBeforeCap = null)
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
        ObservedChange = observedChange;
        ExpectedChange = expectedChange;
        AttributedEffect = attributedEffect;
        Confidence = confidence;
        BaselineSource = baselineSource;
        Cleanliness = cleanliness;
        SimultaneousCount = simultaneousCount;
        Confounds = confounds;
        ControlCount = controlCount;
        EpisodeId = episodeId;
        EpisodeDecisionCount = episodeDecisionCount;
        EpisodeSeconds = episodeSeconds;
        ContinuationOf = continuationOf;
        ActivationCount = activationCount;
        CreditShare = creditShare;
        EpisodeRootId = episodeRootId;
        SegmentIndex = segmentIndex;
        DistinctRuleCount = distinctRuleCount;
        BaselineSamples = baselineSamples;
        Measurement = measurement;
        JudgedSamples = judgedSamples;
        ExpectedSamples = expectedSamples;
        DiagnosticScoreAfter = diagnosticScoreAfter;
        DiagnosticObservedChange = diagnosticObservedChange;
        DiagnosticEffect = diagnosticEffect;
        DiagnosticAttributedEffect = diagnosticAttributedEffect;
        DiagnosticOutcome = diagnosticOutcome ?? outcome;
        IsActionable = isActionable;
        NotActionable = notActionable;
        ActivationsInReferenceState = activationsInReferenceState < 0 ? activationCount : activationsInReferenceState;
        ActivationsByDirectorState = activationsByDirectorState;
        ConfidenceBeforeCap = confidenceBeforeCap ?? confidence;
    }
}

/// <summary>
/// Tuning of the attribution (see <see cref="AttributionModel"/>).
/// </summary>
public readonly struct AttributionOptions
{
    /// <summary> Off: decisions are judged by the score before and after, as they were before the attribution existed. </summary>
    public readonly bool Enabled;
    /// <summary> Seconds before a decision that describe the moment before it. </summary>
    public readonly float PreWindowSeconds;
    /// <summary> An effect counts only beyond this many standard deviations of its uncertainty. </summary>
    public readonly float NoiseSigma;
    /// <summary> About how many seconds the trend the score already had are allowed to continue. 0: the trend is ignored. </summary>
    public readonly float TrendHorizonSeconds;
    /// <summary> Time constant, in seconds, of the score going back to the typical level of the Director state. 0: it is ignored. </summary>
    public readonly float ReversionSeconds;
    /// <summary> Half-life, in seconds, of the typical level of a Director state. </summary>
    public readonly float LevelHalfLifeSeconds;
    /// <summary> Under this cleanliness (0 to 1) a decision is <see cref="DecisionOutcome.Inconclusive"/>. 0: never. </summary>
    public readonly float MinCleanliness;
    /// <summary> Controls a situation needs before they replace the other baselines. 0: controls are not collected. </summary>
    public readonly int MinControls;

    public AttributionOptions(bool enabled, float preWindowSeconds, float noiseSigma, float trendHorizonSeconds, float reversionSeconds,
        float levelHalfLifeSeconds, float minCleanliness = 0.5f, int minControls = 0)
    {
        MinCleanliness = minCleanliness;
        MinControls = minControls;
        Enabled = enabled;
        PreWindowSeconds = preWindowSeconds;
        NoiseSigma = noiseSigma;
        TrendHorizonSeconds = trendHorizonSeconds;
        ReversionSeconds = reversionSeconds;
        LevelHalfLifeSeconds = levelHalfLifeSeconds;
    }
}

/// <summary>
/// Tuning of the episodes: decisions of the same direction that come closer than a gap are judged together, as one intervention.
/// </summary>
public readonly struct EpisodeOptions
{
    /// <summary> Off: every decision is judged on its own. Needs attribution. </summary>
    public readonly bool Enabled;
    /// <summary> Seconds between two decisions of the same episode at most. 0: one observation window. </summary>
    public readonly float GapSeconds;
    /// <summary> Seconds an episode can last before it is judged and a continuation starts. 0: three observation windows. </summary>
    public readonly float MaxSeconds;

    public EpisodeOptions(bool enabled, float gapSeconds = 0f, float maxSeconds = 0f)
    {
        Enabled = enabled;
        GapSeconds = gapSeconds;
        MaxSeconds = maxSeconds;
    }
}

/// <summary>
/// What the score did by itself in situations like the one of a decision, from the controls (see <see cref="ControlStore"/>).
/// </summary>
public readonly struct ControlBaseline
{
    public readonly bool Has;
    /// <summary> Mean change of the score over a stretch of time (second half against the start), in score units. </summary>
    public readonly float MeanChange;
    /// <summary> How much that change varies from one control to the next. </summary>
    public readonly float Spread;
    /// <summary> How many controls the (aged) weights are worth. </summary>
    public readonly float EffectiveCount;
    /// <summary> Controls used. </summary>
    public readonly int Count;
    /// <summary> <see cref="BaselineSource.Controls"/>, or <see cref="BaselineSource.Holdout"/> when they are holdouts of the rule itself. </summary>
    public readonly BaselineSource Source;

    public ControlBaseline(bool has, float meanChange, float spread, float effectiveCount, int count)
        : this(has, meanChange, spread, effectiveCount, count, BaselineSource.Controls)
    {
    }

    public ControlBaseline(bool has, float meanChange, float spread, float effectiveCount, int count, BaselineSource source)
    {
        Source = source;
        Has = has;
        MeanChange = meanChange;
        Spread = spread;
        EffectiveCount = effectiveCount;
        Count = count;
    }
}

/// <summary>
/// One case of the holdout experiment: a rule was about to fire, and chance decided if it did.
/// </summary>
public readonly struct HoldoutCase
{
    /// <summary> Game time (seconds) of the draw. </summary>
    public readonly float Time;
    public readonly int RuleIndex;
    public readonly string RuleName;
    public readonly DecisionDirection Direction;
    /// <summary> True when the Director was on: <see cref="DirectorState"/> is then valid. </summary>
    public readonly bool HasDirector;
    public readonly DirectorState DirectorState;
    /// <summary> How strongly the rule acted, or would have. </summary>
    public readonly float Strength;
    /// <summary> True when the rule was applied, false when it was held out. </summary>
    public readonly bool Applied;
    /// <summary> Probability of a holdout at the draw. </summary>
    public readonly float HoldoutProbability;
    /// <summary> Positions of the other rules that fired in the same cycle. </summary>
    public readonly int[] OtherRules;
    public readonly HoldoutCaseStatus Status;
    /// <summary> How far the score moved in the direction of the rule, in score units (positive is better). NaN unless <see cref="Status"/> is Measured. </summary>
    public readonly float Improvement;
    /// <summary> True when the rule was held out and then set free before the end of the window, because the frustration went over the limit. It still counts as held out. </summary>
    public readonly bool Interrupted;

    public HoldoutCase(float time, int ruleIndex, string ruleName, DecisionDirection direction, bool hasDirector, DirectorState directorState, float strength,
        bool applied, float holdoutProbability, int[] otherRules, HoldoutCaseStatus status, float improvement, bool interrupted = false)
    {
        Time = time;
        RuleIndex = ruleIndex;
        RuleName = ruleName;
        Direction = direction;
        HasDirector = hasDirector;
        DirectorState = directorState;
        Strength = strength;
        Applied = applied;
        HoldoutProbability = holdoutProbability;
        OtherRules = otherRules ?? System.Array.Empty<int>();
        Status = status;
        Improvement = improvement;
        Interrupted = interrupted;
    }
}

/// <summary>
/// What a rule really does in one situation, from the holdouts: how much better the score did when the rule was applied than when it was skipped at random.
/// </summary>
public readonly struct HoldoutEffect
{
    public readonly int RuleIndex;
    public readonly string RuleName;
    public readonly DecisionDirection Direction;
    /// <summary> True when the Director was on: <see cref="DirectorState"/> is then valid. </summary>
    public readonly bool HasDirector;
    public readonly DirectorState DirectorState;
    /// <summary> Mean strength of the cases. Cases of very different strengths are different interventions: they have an effect each. </summary>
    public readonly float Strength;
    public readonly int AppliedCount, HeldOutCount;
    /// <summary> Mean improvement with the rule applied and held out, in score units (NaN with no case). </summary>
    public readonly float AppliedMean, HeldOutMean;
    /// <summary> Applied minus held out, in score units: over 0 the rule helps, under 0 it harms. NaN while the data are not sufficient. </summary>
    public readonly float Effect;
    /// <summary> Standard error of <see cref="Effect"/>. An effect within about two of them cannot be told from none. NaN while the data are not sufficient. </summary>
    public readonly float StandardError;
    /// <summary> False while either kind of case has fewer than <c>MinHoldoutCases</c> (old sessions count less): nothing can be said yet. </summary>
    public readonly bool IsSufficient;
    /// <summary> Sessions the cases come from: 1 unless a saved state was imported. </summary>
    public readonly int SessionCount;
    /// <summary> How many of the <see cref="HeldOutCount"/> were interrupted for the frustration. The more they are, the smaller the effect looks than it is. </summary>
    public readonly int InterruptedCount;

    public HoldoutEffect(int ruleIndex, string ruleName, DecisionDirection direction, bool hasDirector, DirectorState directorState, float strength,
        int appliedCount, int heldOutCount, float appliedMean, float heldOutMean, float effect, float standardError, bool isSufficient, int sessionCount = 1, int interruptedCount = 0)
    {
        RuleIndex = ruleIndex;
        RuleName = ruleName;
        Direction = direction;
        HasDirector = hasDirector;
        DirectorState = directorState;
        Strength = strength;
        AppliedCount = appliedCount;
        HeldOutCount = heldOutCount;
        AppliedMean = appliedMean;
        HeldOutMean = heldOutMean;
        Effect = effect;
        StandardError = standardError;
        IsSufficient = isSufficient;
        SessionCount = sessionCount;
        InterruptedCount = interruptedCount;
    }
}

/// <summary>
/// The result of the attribution of one decision.
/// </summary>
public readonly struct AttributionResult
{
    /// <summary> The score before the decision: the line through the window before it, taken at the decision. </summary>
    public readonly float BeforeLevel;
    /// <summary> The score expected after the decision if there had been none. </summary>
    public readonly float ExpectedLevel;
    /// <summary> The score observed after the decision. </summary>
    public readonly float ObservedLevel;
    public readonly float ObservedChange, ExpectedChange;
    /// <summary> How far the observed score ended from the expected one, in the direction the decision pushed it: positive is better than expected. </summary>
    public readonly float EffectScore;
    /// <summary> Uncertainty of the effect, in score units (one standard deviation). </summary>
    public readonly float Noise;
    public readonly float Confidence;
    public readonly BaselineSource Source;

    public AttributionResult(float beforeLevel, float expectedLevel, float observedLevel, float observedChange, float expectedChange,
        float effectScore, float noise, float confidence, BaselineSource source)
    {
        BeforeLevel = beforeLevel;
        ExpectedLevel = expectedLevel;
        ObservedLevel = observedLevel;
        ObservedChange = observedChange;
        ExpectedChange = expectedChange;
        EffectScore = effectScore;
        Noise = noise;
        Confidence = confidence;
        Source = source;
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

/// <summary>
/// Snapshot of the Player Experience Model: six separate dimensions, each 0-100, with how much each can be trusted (0-1).
/// With the model off every field is 0 and <see cref="IsActive"/> is false.
/// </summary>
public readonly struct PlayerExperience
{
    /// <summary> True when the model is on (UseExperienceModel). </summary>
    public readonly bool IsActive;

    /// <summary> How hard the game pushes, whatever the player does. 50 with confidence 0 while it is not measured. </summary>
    public readonly float Difficulty;
    /// <summary> How well the player does: 100 = very well. </summary>
    public readonly float Performance;
    public readonly float Stress;
    public readonly float Engagement;
    public readonly float Fatigue;
    public readonly float Frustration;

    /// <summary>
    /// Difficulty minus Performance (-100..100): over 0 the game asks more than the player gives.
    /// With <c>UseSkillEstimate</c> on it moves toward Difficulty minus <see cref="Skill"/>, as much as <see cref="SkillConfidence"/> says.
    /// </summary>
    public readonly float ChallengeGap;

    /// <summary> Estimated skill (0-100): the difficulty at which the player wins half of the attempts. 0 with <c>UseSkillEstimate</c> off, 50 before any attempt. </summary>
    public readonly float Skill;
    /// <summary> How much <see cref="Skill"/> can be trusted (0-1). 0 with <c>UseSkillEstimate</c> off and before any attempt. </summary>
    public readonly float SkillConfidence;

    public readonly float DifficultyConfidence;
    public readonly float PerformanceConfidence;
    public readonly float StressConfidence;
    public readonly float EngagementConfidence;
    public readonly float FatigueConfidence;
    public readonly float FrustrationConfidence;

    internal PlayerExperience(float difficulty, float difficultyConfidence, float performance, float performanceConfidence,
        float stress, float stressConfidence, float engagement, float engagementConfidence,
        float fatigue, float fatigueConfidence, float frustration, float frustrationConfidence,
        float? challengeGap = null, float skill = 0f, float skillConfidence = 0f)
    {
        IsActive = true;
        Difficulty = difficulty;
        DifficultyConfidence = difficultyConfidence;
        Performance = performance;
        PerformanceConfidence = performanceConfidence;
        Stress = stress;
        StressConfidence = stressConfidence;
        Engagement = engagement;
        EngagementConfidence = engagementConfidence;
        Fatigue = fatigue;
        FatigueConfidence = fatigueConfidence;
        Frustration = frustration;
        FrustrationConfidence = frustrationConfidence;
        ChallengeGap = challengeGap ?? difficulty - performance;
        Skill = skill;
        SkillConfidence = skillConfidence;
    }

    /// <summary> Value (0-100) of a dimension. 0 for <see cref="ExperienceDimension.Overall"/>, which is not a dimension of the model. </summary>
    public float Get(ExperienceDimension dimension) => dimension switch
    {
        ExperienceDimension.Difficulty => Difficulty,
        ExperienceDimension.Performance => Performance,
        ExperienceDimension.Stress => Stress,
        ExperienceDimension.Engagement => Engagement,
        ExperienceDimension.Fatigue => Fatigue,
        ExperienceDimension.Frustration => Frustration,
        _ => 0f
    };

    /// <summary> Confidence (0-1) of a dimension. 0 for <see cref="ExperienceDimension.Overall"/>. </summary>
    public float GetConfidence(ExperienceDimension dimension) => dimension switch
    {
        ExperienceDimension.Difficulty => DifficultyConfidence,
        ExperienceDimension.Performance => PerformanceConfidence,
        ExperienceDimension.Stress => StressConfidence,
        ExperienceDimension.Engagement => EngagementConfidence,
        ExperienceDimension.Fatigue => FatigueConfidence,
        ExperienceDimension.Frustration => FrustrationConfidence,
        _ => 0f
    };
}
