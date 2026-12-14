using FlaxEngine;
using OIDDA.Data;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OIDDA;

/// <summary>
/// Everything OIDDA keeps for one player: the value store, smoothing, the personal Director, the adjustment timers
/// and the delay state. Single-player uses one default context, owned by <see cref="OIDDAManager"/>.
/// Thresholds, cooldowns and debug flags are manager-level settings, shared by every context.
/// </summary>
public sealed class OIDDAContext
{
    readonly OIDDAManager _owner;
    readonly SmoothingManager _smoothing = new();
    readonly PlayerProfiler _profiler = new();
    readonly PlayerExperienceModel _experience = new();
    readonly DecisionLog _decisionLog = new();
    readonly OutcomeEvaluator _outcomes = new();
    readonly AdaptiveLearner _learner = new();
    readonly List<DecisionEvaluation> _evaluations = new(), _evaluationScratch = new();
    readonly List<RuleValue> _appliedValues = new();
    DirectorManager _director;

    bool _isUseSmoothing, _isUseDirector, _isUseProfiling, _isUseExperience, _isUseLearning, _applyLearning, _isAnalyzing;
    float _timeSinceLastUpdate, _timeSinceLastAdjustment, _outcomeTimer;
    readonly List<string> _outcomeVariableNames = new();
    readonly List<float> _outcomeVariables = new();

    // Delay (per variable): last send/receive time, the newest value waiting to be sent, and the last value read.
    readonly Dictionary<string, float> _lastSendTime = new(), _lastReceiveTime = new();
    readonly Dictionary<string, object> _pendingSends = new(), _receiveCache = new();
    readonly List<string> _flushKeys = new();

    internal OIDDAContext(OIDDAManager owner, DirectorManager director)
    {
        _owner = owner;
        _director = director;
    }

    OIDDAGroup _group;
    GroupOverlayStore _overlay;

    /// <summary> Seconds since this context started updating. </summary>
    public float Age { get; private set; }

    internal void RestoreAge(float age) => Age = age;

    /// <summary> Weight of this player when the group uses <see cref="GroupAggregation.Weighted"/>. </summary>
    public float GroupWeight { get; set; } = 1f;

    /// <summary>
    /// True while this player is left out of the group: it does not count in any aggregation or in <see cref="OIDDAGroup.PlayerCount"/>.
    /// The player keeps its own difficulty and still reads the Group.* variables (it is like a spectator). Set it at will, for example
    /// when the player dies and when it comes back (see <c>ORS.SetGroupExcluded</c>). It is kept when a player is parked and resumed.
    /// </summary>
    public bool ExcludedFromGroup { get; set; }

    /// <summary>
    /// Id of the group this player belongs to. Everyone starts in group 0; change it with <c>ORS.SetPlayerGroup</c>.
    /// It is kept when a player is parked and resumed.
    /// </summary>
    public uint GroupId { get; internal set; }

    // What metrics and rules read: the player's values, plus the Group.* variables when a group is active.
    IValueStore Effective => _overlay ?? Store;

    internal void AttachGroup(OIDDAGroup group)
    {
        _group = group;
        _overlay = group != null ? new GroupOverlayStore(this, group) : null;
    }

    /// <summary>
    /// Overall difficulty score of this player right now (0 = very easy, 1 = very difficult), from their own values only.
    /// 0.5 when there is no configuration yet.
    /// </summary>
    public float EvaluateScore()
    {
        var config = _director.currentConfig;
        if (!HasStore || config == null || config.Metrics == null || config.Metrics.Count == 0) return 0.5f;
        return MetricsAggregator.CalculateOverallScore(config.Metrics, Store.Values);
    }

    /// <summary> The player this context belongs to. 0 is the default (local) player. </summary>
    public uint PlayerId { get; internal set; }

    /// <summary> Where this context reads and writes its gameplay values. </summary>
    public IValueStore Store { get; private set; }

    public bool HasStore => Store != null && Store.IsValid;

    public DirectorManager Director => _director;

    internal PlayerProfiler Profiler => _profiler;

    public bool IsUseSmoothing => _isUseSmoothing;

    public bool IsUseDirector => _isUseDirector;

    #region Lifecycle

    // The manager's Director field can be replaced when the scene is deserialized, so it is re-bound on every initialization.
    internal void BindDirector(DirectorManager director) => _director = director;

    internal void SetStore(IValueStore store)
    {
        Store = store;
        _smoothing.Store = store;
    }

    internal void ApplyConfig(OIDDAConfig config)
    {
        _director.currentConfig = config;
        _isUseSmoothing = config.UseDDASmoothing;
        _director.isDirectorSmoothing = config.OverrideDirectorSmoothing ? config.UseDirectorSmoothing : _isUseSmoothing;
        _isUseDirector = config.UseDirector;
        _isUseProfiling = config.UseProfiling;
        _profiler.Configure(config.ProfileRules, config.ProfileSettings);
        _director.Profile = _isUseProfiling ? _profiler : null;
        _isUseExperience = config.UseExperienceModel;
        _experience.Configure(_isUseExperience, config.Metrics, config.ExperienceSettings);
        _director.Experience = _isUseExperience ? _experience : null;
        _isUseLearning = config.UseAdaptiveLearning;
        _decisionLog.Resize(config.LearningSettings?.DecisionLogSize ?? DecisionLog.DefaultCapacity);
        ConfigureOutcomes(config.LearningSettings);
        _owner.WarnIfStyleClausesWithoutProfiling(config);
        _owner.WarnIfExperienceClausesWithoutModel(config);
    }

    internal void ResetTimers() => _timeSinceLastUpdate = _timeSinceLastAdjustment = 0f;

    /// <summary>
    /// Shifts when this context runs its periodic analysis (fraction of the update interval, 0..1), so that several
    /// players do not all analyse in the same frame.
    /// </summary>
    internal void StaggerTimers(float fraction) => _timeSinceLastUpdate = Mathf.Clamp(fraction, 0f, 0.99f) * _owner.UpdateInterval;

    internal void Reset()
    {
        if (HasStore) Store.ResetValues();
        _smoothing.Clear();
        _director.ResetSmoothing();
        _profiler.Reset();
        _experience.Reset();
        _decisionLog.Clear();
        // What was being watched is not dropped in silence: it comes out as an interrupted verdict (event and log), then the learning starts over.
        _evaluations.Clear();
        _outcomes.Clear();
        CollectEvaluations();
        _learner.Clear();
        _outcomeTimer = 0f;
        _lastSendTime.Clear();
        _lastReceiveTime.Clear();
        _pendingSends.Clear();
        _receiveCache.Clear();
    }

    internal void Update(float deltaTime)
    {
        Age += deltaTime;
        _director.DebugMode = _owner.DebugMode;

        if (_owner.Delay != 0f) FlushPendingSends();
        if (_isUseSmoothing) _smoothing.SmoothUpdate(deltaTime);
        if (_isUseDirector) _director.OnDirectorUpdate(deltaTime, Effective);
        if (_isUseExperience && _experience.ShouldUpdate(deltaTime)) UpdateExperience();
        if (_isUseProfiling && _profiler.ShouldUpdate(deltaTime)) UpdateProfiler();
        if (_isUseLearning) UpdateOutcomes(deltaTime);
        _timeSinceLastUpdate += deltaTime;
        _timeSinceLastAdjustment += deltaTime;

        if (_timeSinceLastUpdate >= _owner.UpdateInterval)
        {
            AnalyzeAndApply();
            _timeSinceLastUpdate -= _owner.UpdateInterval;
        }
    }

    void UpdateProfiler()
    {
        var values = Effective.Values;
        _profiler.Update(values, BuildProfileSignals(values));
    }

    ProfileSignals BuildProfileSignals(Dictionary<string, object> values)
    {
        if (!_profiler.Settings.UseDirectorSignalsForStruggling) return ProfileSignals.None;

        // The score is only evidence when at least one metric of it has a value; with none it would be a made-up 0.5.
        var metrics = _director.currentConfig?.Metrics;
        bool hasScore = MetricsAggregator.HasOverallKey(metrics, values);

        float score = hasScore ? MetricsAggregator.CalculateOverallScore(metrics, values) : 0f;
        if (!_isUseExperience || !_experience.IsReady)
            return new ProfileSignals(hasScore, score, _isUseDirector, _director.StressLevel, _director.FatigueLevel);

        // Player Experience Model: Performance and Frustration replace the overall score as Struggling evidence.
        var experience = _experience.Current;
        return new ProfileSignals(hasScore, score, _isUseDirector, _director.StressLevel, _director.FatigueLevel,
            true, experience.PerformanceConfidence > 0f, experience.Performance, experience.FrustrationConfidence > 0f, experience.Frustration);
    }

    void UpdateExperience()
    {
        var values = Effective.Values;
        var metrics = _director.currentConfig?.Metrics;
        float coverage = MetricsAggregator.OverallCoverage(metrics, values);
        float score = coverage > 0f ? MetricsAggregator.CalculateOverallScore(metrics, values) : 0f;

        _experience.Update(values, new ExperienceSignals(coverage, score, _isUseDirector,
            _director.StressLevel, _director.FatigueLevel, _director.EngagementLevel));
    }

    #endregion

    #region Analysis

    internal void AnalyzeAndApply()
    {
        // Safety net against re-entrancy (e.g. user code calling QuickSender from a rule callback).
        if (_isAnalyzing) return;

        _isAnalyzing = true;
        try { AnalyzeAndApplyInternal(); }
        finally { _isAnalyzing = false; }
    }

    void AnalyzeAndApplyInternal()
    {
        var config = _director.currentConfig;
        if (config == null || config.Metrics == null || config.Metrics.Count == 0 ||
            !config.HasRulesFor(RuleType.DDA)) return;

        // Cheap early exit: nothing below can use a cooldown shorter than the smallest multiplier.
        if (_timeSinceLastAdjustment < _owner.AdjustmentCooldown * MinCooldownFactor) return;

        // GameplayGlobals.Values can be a marshalled copy: read it once per cycle.
        var values = Effective.Values;
        float score;

        if (_owner.DebugMode)
        {
            var analysis = MetricsAggregator.Analyze(config.Metrics, values, _owner.EasyThreshold, _owner.DifficultThreshold);
            LogAnalysis(analysis);
            score = analysis.OverallScore;
        }
        else
        {
            score = MetricsAggregator.CalculateOverallScore(config.Metrics, values);
        }

        var baseScore = score;

        // Player Experience Model: the rules read the adjustment need N instead of the overall score (same convention: 1 = make it easier).
        bool usesModelScore = UsesModelScore;
        if (usesModelScore)
        {
            score = _experience.AdjustmentNeed(MetricsAggregator.OverallCoverage(config.Metrics, values), baseScore, out float confidence);
            if (_owner.DebugMode) Debug.Log($"[OIDDA] Experience: overall score {baseScore:F2} -> adjustment need {score:F2} (confidence {confidence:F2})");
        }
        float modelScore = score;

        if (_isUseDirector) score = ApplyDirectorInfluence(score);
        var cooldown = dynamicCooldown(score);
        if (_timeSinceLastAdjustment < cooldown) return;

        int rulesApplied = ApplyRules(values, score, baseScore, cooldown, usesModelScore, modelScore);

        if (rulesApplied > 0)
        {
            _timeSinceLastAdjustment = 0f;

            if (_owner.DebugMode && _isUseSmoothing && _smoothing.HasActiveSmoothings)
                Debug.Log($"[OIDDA] Smoothing {_smoothing.ActiveSmoothingCount} value(s)");
        }
    }

    /// <summary>
    /// Calculates an adjusted score by applying the current pacing influence and difficulty multiplier to the specified base score.
    /// </summary>
    /// <remarks>The adjustment uses a linear interpolation between the base score and the base score
    /// multiplied by the current difficulty multiplier, weighted by the pacing influence. The returned value reflects
    /// dynamic game pacing and may change as pacing parameters are updated.</remarks>
    float ApplyDirectorInfluence(float baseScore)
    {
        var pacingMultiplier = _director.DifficultyMultiplier;

        // Calculate both the legacy and inverted scores based on the pacing multiplier.
        var legacyScore = baseScore * pacingMultiplier;
        var invertedScore = Mathf.Saturate(baseScore / Mathf.Max(pacingMultiplier, 0.01f));

        // Blended score between the legacy and inverted scores based on the InvertPacingBlend parameter.
        float deviation = Mathf.Abs(pacingMultiplier - 1f);
        float blendValue = Mathf.SmoothStep(0f, 1f, deviation) * _owner.InvertPacingBlend;
        var blendedScore = Mathf.Lerp(legacyScore, invertedScore, blendValue);

        var adjustedScore = Mathf.Lerp(baseScore, blendedScore, _owner.DirectorInfluence);

        if (_owner.DebugMode)
        {
            Debug.Log($"[Director] Base Score: {baseScore:F2} -> Adjusted: {adjustedScore:F2} " +
                     $"(Multiplier: {pacingMultiplier:F2}, State: {_director.CurrentState})");
        }

        return adjustedScore;
    }

    const float EasyCooldownFactor = 0.5f, PeakCooldownFactor = 0.7f, RelaxCooldownFactor = 2.0f;

    // Smallest multiplier dynamicCooldown can return (easy score, and Peak when the Director is on).
    float MinCooldownFactor => _isUseDirector ? EasyCooldownFactor * PeakCooldownFactor : EasyCooldownFactor;

    float dynamicCooldown(float score)
    {
        var baseCooldown = score < _owner.EasyThreshold ? _owner.AdjustmentCooldown * EasyCooldownFactor : _owner.AdjustmentCooldown;

        // Change cooldown based on director status
        if (_isUseDirector)
        {
            baseCooldown *= _director.CurrentState switch
            {
                DirectorState.Peak => PeakCooldownFactor,    // Faster during peaks
                DirectorState.Relax => RelaxCooldownFactor,  // Slower during rest
                _ => 1.0f
            };
        }

        return baseCooldown;
    }

    // The DDA reads N only with the model on and ready, and DdaScoreSource = Model.
    bool UsesModelScore => _isUseExperience && _experience.IsReady && _experience.Settings.DdaScoreSource == DdaScoreSource.Model;

    int ApplyRules(Dictionary<string, object> currentValues, float overallScore, float baseScore, float cooldown,
        bool hasModelScore = false, float modelScore = 0f)
    {
        var config = _director.currentConfig;
        var ctx = new DifficultyContext(overallScore, _owner.EasyThreshold, _owner.DifficultThreshold, _isUseProfiling ? _profiler : null, _experience.Current);
        int rulesApplied = 0;

        for (int i = 0; i < config.Rules.Count; i++)
        {
            var rule = config.Rules[i];
            if (rule == null || !rule.RunsIn(RuleType.DDA)) continue;

            if (_isUseLearning) _appliedValues.Clear();

            float strength = 1f;
            var direction = DirectionOf(overallScore);
            var state = _director.CurrentState;
            if (_applyLearning)
            {
                if (!_learner.CanFire(i, direction, _isUseDirector, state, Age, cooldown)) continue;
                strength = _learner.GetStrength(i, direction, _isUseDirector, state, Age);
            }

            if (RuleApplier.ApplyRule(rule, currentValues, ctx, _isUseSmoothing, Store, _smoothing, config.SmoothingSpeed, _owner.DebugMode,
                    _isUseLearning ? _appliedValues : null, strength))
            {
                rulesApplied++;
                if (_applyLearning) _learner.NoteFired(i, direction, _isUseDirector, state, Age);
                if (_isUseLearning) RecordDecision(i, rule, baseScore, overallScore, currentValues, direction, strength, hasModelScore, modelScore);
            }
        }
        return rulesApplied;
    }

    #region Adaptive Learning

    // The clock of the learning is Age, which only runs while this player is in the game: a player kept aside after leaving does not age.

    public int DecisionCount => _decisionLog.Count;

    public void GetDecisionHistory(List<DecisionRecord> result) => _decisionLog.CopyTo(result);

    public int EvaluationCount => _evaluations.Count;

    public void GetEvaluationHistory(List<DecisionEvaluation> result)
    {
        if (result == null) throw new System.ArgumentNullException(nameof(result));
        result.Clear();
        result.AddRange(_evaluations);
    }

    public event System.Action<DecisionEvaluation> OnDecisionEvaluated;

    void ConfigureOutcomes(LearningSettings settings)
    {
        var names = _outcomeVariableNames;
        names.Clear();
        var directions = new List<OutcomeDirection>();
        var weights = new List<float>();

        if (settings?.OutcomeVariables != null)
        {
            foreach (var variable in settings.OutcomeVariables)
            {
                if (variable == null || string.IsNullOrEmpty(variable.VariableName)) continue;
                names.Add(variable.VariableName);
                directions.Add(variable.Direction);
                weights.Add(variable.Weight);
            }
        }

        _outcomeVariables.Clear();
        for (int i = 0; i < names.Count; i++) _outcomeVariables.Add(float.NaN);
        _evaluations.Clear();
        _outcomes.Configure(settings?.OutcomeWindowSeconds ?? 30f, settings?.OutcomeMinChange ?? 0.05f, settings?.OutcomeFullChange ?? 0.25f,
            directions.ToArray(), weights.ToArray(),
            new AttributionOptions(settings?.UseAttribution ?? true, settings?.PreWindowSeconds ?? 5f, settings?.NoiseSigma ?? 1.5f,
                settings?.TrendHorizonSeconds ?? 0f, settings?.ReversionSeconds ?? 0f, settings?.LevelHalfLifeSeconds ?? 600f,
                settings?.MinCleanliness ?? 0.5f, settings?.MinControls ?? 5),
            new EpisodeOptions(settings?.UseEpisodes ?? false, settings?.EpisodeGapSeconds ?? 0f, settings?.MaxEpisodeSeconds ?? 0f));

        // An episode that was open when the configuration was applied again comes out as an interrupted verdict.
        CollectEvaluations();
        _outcomeTimer = 0f;

        _applyLearning = _isUseLearning && settings != null && settings.ApplyLearning;
        _learner.Configure(settings?.MinSamples ?? 3, settings?.MinStrength ?? 0.25f, settings?.MaxStrength ?? 2f,
            settings?.EscalationFactor ?? 1.5f, settings?.RetreatFactor ?? 0.5f, settings?.MaxCooldownFactor ?? 4f, settings?.HalfLifeSeconds ?? 600f,
            settings?.CounterproductivePolicy ?? CounterproductivePolicy.Standard, settings?.ExceptionConfidence ?? AdaptiveLearner.DefaultExceptionConfidence);
    }

    void ReadOutcomeVariables(Dictionary<string, object> values)
    {
        for (int i = 0; i < _outcomeVariableNames.Count; i++)
            _outcomeVariables[i] = values != null && values.TryGetValue(_outcomeVariableNames[i], out var value) && value != null
                ? MetricBase.ToFloat(value)
                : float.NaN;
    }

    void UpdateOutcomes(float deltaTime)
    {
        // The attribution needs the score all the time (the moment before a decision, the typical level of a Director state).
        if (_outcomes.PendingCount == 0 && !_outcomes.ContinuousSampling) return;

        _outcomeTimer += deltaTime;
        if (_outcomeTimer < OutcomeEvaluator.SampleIntervalSeconds) return;
        _outcomeTimer = 0f;

        var metrics = _director.currentConfig?.Metrics;
        if (metrics == null || metrics.Count == 0) return;

        var values = Effective.Values;

        // No metric of the score has a value yet: the score would be a neutral 0.5 that means nothing.
        if (!MetricsAggregator.HasOverallKey(metrics, values)) return;

        ReadOutcomeVariables(values);
        var hasStyle = _isUseProfiling && _profiler.DominantStyles.Count > 0;
        _outcomes.Sample(Age, MetricsAggregator.CalculateOverallScore(metrics, values), _outcomeVariables, _isUseDirector, _director.CurrentState,
            hasStyle, hasStyle ? _profiler.DominantStyles[0] : default);
        _outcomes.Update(Age, _owner.EasyThreshold, _owner.DifficultThreshold);
        CollectEvaluations();
    }

    void CollectEvaluations()
    {
        _evaluationScratch.Clear();
        _outcomes.TakeResults(_evaluationScratch);

        foreach (var evaluation in _evaluationScratch)
        {
            _evaluations.Add(evaluation);
            while (_evaluations.Count > _decisionLog.Capacity) _evaluations.RemoveAt(0);

            if (_owner.DebugMode)
            {
                var d = evaluation.Decision;
                var diagnostic = evaluation.DiagnosticOutcome != evaluation.Outcome ? "; diagnostic outcome " + evaluation.DiagnosticOutcome : "";
                var actionability = evaluation.IsActionable ? ", actionable" : ", not actionable (" + evaluation.NotActionable + diagnostic + ")";
                Debug.Log($"[OIDDA] Verdict: rule {d.RuleIndex} '{d.RuleName}' ({d.Direction}) was {evaluation.Outcome}{(evaluation.IsPartial ? " (partial)" : "")}, " +
                          (evaluation.IsMeasured
                              ? $"effect {evaluation.Effect:F2}, distance from the band {evaluation.DistanceBefore:F2} -> {evaluation.DistanceAfter:F2}, "
                              : $"not measured ({evaluation.Measurement}: {evaluation.JudgedSamples} of {evaluation.ExpectedSamples:F0} samples), distance from the band {evaluation.DistanceBefore:F2} before, ") +
                          $"confidence {evaluation.Confidence:F2}, cleanliness {evaluation.Cleanliness:F2}, {evaluation.SimultaneousCount} at once, confounds {evaluation.Confounds}" +
                          actionability +
                          (evaluation.EpisodeId >= 0 ? $", episode {evaluation.EpisodeId} (chain {evaluation.EpisodeRootId}, segment {evaluation.SegmentIndex}; {evaluation.EpisodeDecisionCount} decisions, {evaluation.DistinctRuleCount} rule(s), in {evaluation.EpisodeSeconds:F0} s, share {evaluation.CreditShare:F2})" : ""));
            }

            if (_applyLearning)
            {
                var change = _learner.Learn(evaluation);
                if (_owner.DebugMode && change != StrategyChange.None)
                {
                    var d = evaluation.Decision;
                    var now = evaluation.EvaluatedAt;
                    var basis = _learner.LastChangeWasException ? "alone" : "confirmed";
                    Debug.Log($"[OIDDA] Learning: rule {d.RuleIndex} '{d.RuleName}' ({d.Direction}) {change} ({basis}): strength {_learner.GetStrength(d.RuleIndex, d.Direction, d.HasDirector, d.DirectorState, now):F2}, " +
                              $"cooldown x{_learner.GetCooldownFactor(d.RuleIndex, d.Direction, d.HasDirector, d.DirectorState, now):F2}");
                }
            }

            OnDecisionEvaluated?.Invoke(evaluation);
        }
    }

    DecisionDirection DirectionOf(float adjustedScore) =>
        adjustedScore > _owner.DifficultThreshold ? DecisionDirection.Easier
        : adjustedScore < _owner.EasyThreshold ? DecisionDirection.Harder
        : DecisionDirection.Neutral;

    public void GetRuleTrust(List<RuleTrust> result) => _learner.CopyTo(result, Age);

    void RecordDecision(int ruleIndex, Rule rule, float baseScore, float adjustedScore, Dictionary<string, object> currentValues,
        DecisionDirection direction, float strength, bool hasModelScore, float modelScore)
    {
        var changes = new DecisionChange[_appliedValues.Count];
        for (int i = 0; i < changes.Length; i++)
        {
            var rv = _appliedValues[i];
            changes[i] = new DecisionChange(rv.TargetGlobal, rv.Operator, rv.Value);
        }

        bool hasStyle = _isUseProfiling && _profiler.DominantStyles.Count > 0;
        var record = new DecisionRecord(
            Age, ruleIndex, rule.RuleName, direction, baseScore, adjustedScore,
            _isUseDirector, _director.CurrentState, _director.StressLevel, _director.FatigueLevel, _director.EngagementLevel, _director.IsInFlowState,
            hasStyle, hasStyle ? _profiler.DominantStyles[0] : default, changes, strength, hasModelScore, modelScore, _experience.Current);

        _decisionLog.Add(record);
        ReadOutcomeVariables(currentValues);
        _outcomes.Begin(record, _outcomeVariables, _owner.EasyThreshold, _owner.DifficultThreshold);
        CollectEvaluations();

        if (_owner.DebugMode)
            Debug.Log($"[OIDDA] Decision: rule {ruleIndex} '{rule.RuleName}' ({direction}), base score {baseScore:F2}, adjusted {adjustedScore:F2}, {changes.Length} value(s) changed, strength {strength:F2}" +
                      (hasModelScore ? $", adjustment need {modelScore:F2}" : ""));
    }

    #endregion

    void LogAnalysis(MetricsAnalysis analysis)
    {
        var analysisLog = new StringBuilder();
        analysisLog.AppendLine("OIDDA Analysis:");
        analysisLog.AppendLine($"Overall Score: {analysis.OverallScore:F3} ({analysis.OverallState})");
        analysisLog.AppendLine($"Individual Metrics: {string.Join("\n", analysis.MetricInfos.Select(info => $"[{info.State}] {info.MetricName}: {info.NormalizedScore:F3}"))}");

        var problematic = analysis.MetricInfos.Where(info => info.NormalizedScore > _owner.DifficultThreshold)
                                              .OrderByDescending(info => info.NormalizedScore)
                                              .ToList();
        if (problematic.Count > 0)
        {
            analysisLog.AppendLine($"Problematic Metrics ({problematic.Count}):");
            problematic.ForEach(metric => analysisLog.AppendLine($"{metric.MetricName}: {metric.NormalizedScore:F3}"));
        }

        if (_isUseDirector) analysisLog.AppendLine($"[Director] {_director.DebugInfo}");

        Debug.Log(analysisLog.ToString());
    }

    #endregion

    #region Director

    public void AddDirectorIntensity(float amount, string reason = "")
    {
        if (!_isUseDirector) return;
        _director.AddIntensity(amount, reason);

        if (_owner.DebugMode) Debug.Log($"[Director] Intensity added: + {amount} ({reason})");
    }

    public bool IsShouldSpawnEncounter => _isUseDirector ? _director.ShouldSpawnEncounter() : true;
    public bool IsInFlowState => _isUseDirector ? _director.IsInFlowState : false;
    public DirectorState DirectorState => _director.CurrentState;
    public float Intensity => _director.CurrentIntensity;
    public float PlayerStress => _director.StressLevel;
    public float PlayerFatigue => _director.FatigueLevel;

    #endregion

    #region Player Experience Model

    // Every player has its own model, with its own clock (the deltaTime of this context): a parked player keeps it as it was.

    /// <summary>
    /// The latest snapshot of this player's Player Experience Model: six dimensions (0-100) with their confidence (0-1).
    /// Default (every field 0, IsActive false) while UseExperienceModel is off.
    /// </summary>
    public PlayerExperience Experience => _experience.Current;

    /// <summary> Value (0-100) of a dimension of this player's model. 0 with the model off and for Overall. </summary>
    public float GetExperience(ExperienceDimension dimension) => _experience.Current.Get(dimension);

    /// <summary> Confidence (0-1) of a dimension of this player's model. 0 with the model off and for Overall. </summary>
    public float GetExperienceConfidence(ExperienceDimension dimension) => _experience.Current.GetConfidence(dimension);

    /// <summary>
    /// Tells this player's model that the player failed (died, lost a fight, retried). Raises the frustration at the next update;
    /// every call counts, also several in one frame. Does nothing with the model off.
    /// </summary>
    public void ReportFailure(string reason = "")
    {
        if (!_isUseExperience) return;
        _experience.ReportFailure();

        if (_owner.DebugMode) Debug.Log($"[OIDDA] Experience: failure reported for player {PlayerId} ({reason})");
    }

    /// <summary>
    /// Tells this player's model that the player succeeded (checkpoint, fight won). Lowers the frustration at the next update;
    /// every call counts, also several in one frame. Does nothing with the model off.
    /// </summary>
    public void ReportSuccess(string reason = "")
    {
        if (!_isUseExperience) return;
        _experience.ReportSuccess();

        if (_owner.DebugMode) Debug.Log($"[OIDDA] Experience: success reported for player {PlayerId} ({reason})");
    }

    #endregion

    #region Values

    // Each variable has its own clock (game time, so it does not depend on how many calls are made per frame).
    // The first value goes out immediately; later ones are limited to one write per delay, keeping the newest
    // value instead of dropping it.
    void DelaySender(string name, object value)
    {
        var now = Time.GameTime;

        if (!_lastSendTime.TryGetValue(name, out var last) || now - last >= _owner.Delay)
        {
            _pendingSends.Remove(name);
            SendNow(name, value, now);
            return;
        }

        _pendingSends[name] = value;
    }

    void SendNow(string name, object value, float now)
    {
        _lastSendTime[name] = now;
        AnalyzeAndApply();
        Store.SetValue(name, value);
    }

    void FlushPendingSends()
    {
        if (_pendingSends.Count == 0) return;

        var now = Time.GameTime;
        _flushKeys.Clear();
        foreach (var pending in _pendingSends)
            if (now - _lastSendTime[pending.Key] >= _owner.Delay) _flushKeys.Add(pending.Key);

        foreach (var key in _flushKeys)
        {
            var value = _pendingSends[key];
            _pendingSends.Remove(key);
            SendNow(key, value, now);
        }
    }

    // Reads the real value at most once per delay; in between, the last valid value is returned (never default).
    T DelayReceiver<T>(string name)
    {
        var now = Time.GameTime;

        if (_lastReceiveTime.TryGetValue(name, out var last) && now - last < _owner.Delay &&
            _receiveCache.TryGetValue(name, out var cached) && cached is T cachedValue)
            return cachedValue;

        var value = Store.GetValue<T>(name);
        _receiveCache[name] = value;
        _lastReceiveTime[name] = now;
        return value;
    }

    public void SetGlobal(string name, object value)
    {
        if (_owner.Delay != 0f) DelaySender(name, value);
        else Store.SetValue(name, value);
    }

    /// <summary>
    /// Static ORS variant of <see cref="SetGlobal"/>: without a delay it runs an analysis before writing the value.
    /// </summary>
    public void SetStaticGlobal(string variable, object value)
    {
        if (_owner.Delay != 0f)
        {
            DelaySender(variable, value);
            return;
        }

        AnalyzeAndApply();
        Store.SetValue(variable, value);
    }

    public void QuickSender(string name, object value) { Store.SetValue(name, value); AnalyzeAndApply(); }

    /// <summary>
    /// Writes a value without triggering an analysis (internal use by rules and smoothing).
    /// </summary>
    internal void WriteGlobal(string name, object value) => Store.SetValue(name, value);

    public T GetGlobal<T>(string name) => (_owner.Delay != 0f) ? DelayReceiver<T>(name) : Store.GetValue<T>(name);

    public T QuickReceiver<T>(string name) => Store.GetValue<T>(name);

    #endregion

    public static implicit operator bool(OIDDAContext context)
    {
        return context is not null;
    }
}
