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
    readonly HoldoutExperiment _holdouts = new();
    readonly List<int> _firedRules = new(), _interrupted = new();
    readonly List<DecisionEvaluation> _evaluations = new(), _evaluationQueue = new();
    readonly List<RuleValue> _appliedValues = new();
    DDEE _director;

    bool _isUseSmoothing, _isUseFuzzyLogic, _isUseDirector, _isUseProfiling, _isUseExperience, _isUseLearning, _applyLearning, _useHoldouts, _isAnalyzing;

    // Saved learning: ready once the config is known. The skill of an imported state is kept while the estimate is off, so the next save still has it.
    bool _learningReady;
    SavedSkill _savedSkill;
    float _timeWithoutAttempts;
    float _timeSinceLastUpdate, _timeSinceLastAdjustment, _outcomeTimer;
    readonly List<string> _outcomeVariableNames = new();
    readonly List<float> _outcomeVariables = new();

    // Delay (per variable): last send/receive time, the newest value waiting to be sent, and the last value read.
    readonly Dictionary<string, float> _lastSendTime = new(), _lastReceiveTime = new();
    readonly Dictionary<string, object> _pendingSends = new(), _receiveCache = new();
    readonly List<string> _flushKeys = new();

    internal OIDDAContext(OIDDAManager owner, DDEE director)
    {
        _owner = owner;
        _director = director;
    }

    GroupOverlayStore _overlay;

    /// <summary> Seconds since this context started updating. </summary>
    public float Age { get; private set; }

    internal void RestoreAge(float age) => Age = age;

    /// <summary> Which values of this player a client only said. Kept when the player is parked and resumed, and saved with its profile. </summary>
    public OIDDAStateOrigin Origin { get; } = new();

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

    public DDEE Director => _director;

    internal PlayerProfiler Profiler => _profiler;

    public bool IsUseSmoothing => _isUseSmoothing;

    public bool IsUseDirector => _isUseDirector;

    // Without emotions the levels of the Director are 0 because nobody measures them, not because the player is calm.
    bool HasEmotions => _isUseDirector && _director.HasEmotions;

    #region Lifecycle

    // The Director of the manager was replaced: by the game, or when the scene was deserialized.
    internal void ReplaceDirector(DDEE director)
    {
        // Before the start there is nothing to hand over: ApplyConfig gives the Director all it needs.
        if (_director?.currentConfig != null) director.TakeOver(_director, _smoothing);
        _director = director;
    }

    internal void SetStore(IValueStore store)
    {
        Store = store;
        _smoothing.Store = store;
    }

    internal void ApplyConfig(OIDDAConfig config)
    {
        _director.currentConfig = config;
        _isUseSmoothing = config.UseDDASmoothing;
        _isUseFuzzyLogic = config.UseFuzzyLogic;
        _director.ShareSmoothing(_smoothing);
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
        ConfigureHoldouts(config.LearningSettings);
        _owner.WarnIfStyleClausesWithoutProfiling(config);
        _owner.WarnIfExperienceClausesWithoutModel(config);
        _owner.WarnIfSkillWithoutModel(config);
        _owner.WarnIfFlowLevelWithoutSkill(config);
        _owner.WarnIfNamesAreMissing(config);
        _owner.WarnIfOperatorsNeverAct(config);
        if (HasStore) ConfigureForecasts(config);
        if (HasStore) StartLearningState();
    }

    internal void ResetTimers() => _timeSinceLastUpdate = _timeSinceLastAdjustment = 0f;

    /// <summary>
    /// Shifts when this context runs its periodic analysis (fraction of the update interval, 0..1), so that several
    /// players do not all analyse in the same frame.
    /// </summary>
    internal void StaggerTimers(float fraction) => _timeSinceLastUpdate = Mathf.Clamp(fraction, 0f, 0.99f) * _owner.UpdateInterval;

    internal void Reset()
    {
        _learningReady = false;
        _savedSkill = null;
        if (HasStore) Store.ResetValues();
        _smoothing.Clear();
        _director.ResetSmoothing();
        _profiler.Reset();
        _experience.Reset();
        ClearForecasts();
        _decisionLog.Clear();
        // What was being watched is not dropped in silence: it comes out as an interrupted verdict (event and log), then the learning starts over.
        _evaluations.Clear();
        _outcomes.Clear();
        CollectEvaluations();
        _learner.Clear();
        _holdouts.Clear();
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
        if (_forecasts.Count > 0) UpdateForecasts(deltaTime);
        if (_isUseDirector) _director.OnDirectorUpdate(deltaTime, Effective);
        if (_isUseExperience && _experience.ShouldUpdate(deltaTime)) UpdateExperience();
        if (_useHoldouts) InterruptUnsafeHoldouts();
        if (_isUseExperience) WarnIfNoAttempts(deltaTime);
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
            return new ProfileSignals(hasScore, score, HasEmotions, _director.StressLevel, _director.FatigueLevel);

        // Player Experience Model: Performance and Frustration replace the overall score as Struggling evidence.
        var experience = _experience.Current;
        return new ProfileSignals(hasScore, score, HasEmotions, _director.StressLevel, _director.FatigueLevel,
            true, experience.PerformanceConfidence > 0f, experience.Performance, experience.FrustrationConfidence > 0f, experience.Frustration);
    }

    void UpdateExperience()
    {
        var values = Effective.Values;
        var metrics = _director.currentConfig?.Metrics;
        float coverage = MetricsAggregator.OverallCoverage(metrics, values);
        float score = coverage > 0f ? MetricsAggregator.CalculateOverallScore(metrics, values) : 0f;

        _experience.Update(values, new ExperienceSignals(coverage, score, HasEmotions,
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

        // A rule set free by the interruption of its holdout does not wait for the cooldown that the holdout itself started.
        bool postponed = _useHoldouts && _holdouts.HasPostponed(Age);

        // Cheap early exit: nothing below can use a cooldown shorter than the smallest multiplier.
        if (!postponed && _timeSinceLastAdjustment < _owner.AdjustmentCooldown * MinCooldownFactor) return;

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
        if (_timeSinceLastAdjustment < cooldown)
        {
            // Only those rules, and no cooldown starts over: the holdout has already counted as this firing, for every other rule.
            if (postponed) ApplyRules(values, score, baseScore, cooldown, usesModelScore, modelScore, onlyPostponed: true);
            return;
        }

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
        bool hasModelScore = false, float modelScore = 0f, bool onlyPostponed = false)
    {
        var config = _director.currentConfig;
        var ctx = new DifficultyContext(overallScore, _owner.EasyThreshold, _owner.DifficultThreshold, _isUseProfiling ? _profiler : null, _experience.Current);
        int rulesApplied = 0;
        var now = Age;
        if (_useHoldouts) _firedRules.Clear();
        _smoothing.BeginCycle();

        for (int i = 0; i < config.Rules.Count; i++)
        {
            var rule = config.Rules[i];
            if (rule == null || !rule.RunsIn(RuleType.DDA)) continue;

            if (_isUseLearning) _appliedValues.Clear();
            if (_useHoldouts && _holdouts.IsBlocked(i, now)) continue;

            // What was learned about this rule in this situation: it can fire less often, and act weaker or stronger.
            float strength = 1f;
            var direction = DirectionOf(overallScore);
            var state = _director.CurrentState;
            // What is owed is relief: a rule that would now make the game harder waits for its cooldown as usual.
            bool owed = _useHoldouts && direction == DecisionDirection.Easier && _holdouts.IsPostponed(i, now);
            if (onlyPostponed && !owed) continue;
            if (_applyLearning)
            {
                if (!owed && !_learner.CanFire(i, direction, _isUseDirector, state, now, cooldown)) continue;
                strength = _learner.GetStrength(i, direction, _isUseDirector, state, now);
            }

            if (_useHoldouts && RuleApplier.WouldFire(rule, currentValues, ctx, _isUseSmoothing, Store, _smoothing, strength, _isUseFuzzyLogic) && !PassesHoldout(i, rule, direction, state, strength, baseScore, now))
            {
                // For every cooldown a holdout is a firing: otherwise the other rules would act sooner after a skipped rule than after an applied one.
                rulesApplied++;
                if (_applyLearning) _learner.NoteFired(i, direction, _isUseDirector, state, now);
                continue;
            }

            // For the log alone, and before the rule changes what it was asked about. The holdouts and the learning know only the learned strength.
            float degree = 1f;
            if (_isUseFuzzyLogic && _owner.DebugMode) rule.GetActiveRule(currentValues, ctx, true, out degree);

            if (RuleApplier.ApplyRule(rule, currentValues, ctx, _isUseSmoothing, Store, _smoothing, config.SmoothingSpeed, _owner.DebugMode,
                    _isUseLearning ? _appliedValues : null, strength, useFuzzyLogic: _isUseFuzzyLogic))
            {
                rulesApplied++;
                if (_useHoldouts)
                {
                    _firedRules.Add(i);
                    _holdouts.NoteFired(i, now);
                }
                if (_applyLearning && !onlyPostponed) _learner.NoteFired(i, direction, _isUseDirector, state, now);
                if (_isUseLearning) RecordDecision(i, rule, baseScore, overallScore, currentValues, direction, strength, degree, hasModelScore, modelScore);
            }
        }
        if (_useHoldouts) _holdouts.EndCycle(_firedRules);
        return rulesApplied;
    }

    #region Holdouts

    // The clock of the holdouts is Age too, like the rest of the learning: a player kept aside after leaving does not age.

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the effect of each rule measured with the holdouts of this player, in each situation. Empty with holdouts off.
    /// </summary>
    public void GetHoldoutEffects(List<HoldoutEffect> result) => _holdouts.GetEffects(result);

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the latest cases of the holdouts of this player (as many as <c>DecisionLogSize</c>), oldest first. Empty with holdouts off.
    /// </summary>
    public void GetHoldoutCases(List<HoldoutCase> result) => _holdouts.GetCases(result);

    void ConfigureHoldouts(LearningSettings settings)
    {
        _holdouts.Configure(_isUseLearning && settings != null && settings.UseHoldouts, settings?.HoldoutProbability ?? 0f, settings?.HoldoutSeed ?? 0,
            _outcomes.WindowSeconds, settings?.MinHoldoutCases ?? 8, _decisionLog.Capacity);
        _useHoldouts = _holdouts.Enabled;
        _outcomes.Holdouts = _useHoldouts ? _holdouts : null;
        _director.IsHeldOut = _useHoldouts ? rule => _holdouts.IsBlocked(rule, Age) : null;
        _owner.WarnIfHoldoutsCannotRun(settings, _isUseLearning, _useHoldouts, _isUseExperience);
    }

    // Known, and within the limit of the holdouts.
    bool IsFrustrationLow
    {
        get
        {
            var experience = _experience.Current;
            return _isUseExperience && experience.IsActive && experience.FrustrationConfidence > 0f &&
                   experience.Frustration <= _director.currentConfig.LearningSettings.HoldoutMaxFrustration;
        }
    }

    // What made a holdout safe at the draw must stay true until its end.
    void InterruptUnsafeHoldouts()
    {
        if (!_holdouts.NeedsSamples || IsFrustrationLow) return;

        _interrupted.Clear();
        _holdouts.Interrupt(Age, _interrupted);
        if (!_owner.DebugMode) return;
        foreach (var rule in _interrupted)
            Debug.Log($"[OIDDA] Holdout: rule {rule} '{_director.currentConfig.Rules[rule]?.RuleName}' of player {PlayerId} is free again, the frustration is over the limit or not known. The case still counts as held out");
    }

    // False when chance holds the rule out: now, or since earlier in this window.
    bool PassesHoldout(int index, Rule rule, DecisionDirection direction, DirectorState state, float strength, float baseScore, float now)
    {
        // Only a rule that makes the game harder is always safe to skip, and only if the DDA alone runs it: the Director has its own thresholds, and may be
        // making the game easier with the same rule. Any other (also in the band, where the direction is not known) needs a frustration
        // that is known and low.
        bool alwaysSafe = direction == DecisionDirection.Harder && !(_isUseDirector && rule.RunsIn(RuleType.Director));

        bool allowed = _holdouts.Allow(index, rule.RuleName, direction, _isUseDirector, state, strength, now,
            baseScore, _outcomes.LevelBefore(now, _isUseDirector, state, baseScore), _owner.EasyThreshold, _owner.DifficultThreshold,
            alwaysSafe || IsFrustrationLow, !alwaysSafe);

        if (_owner.DebugMode && !allowed)
            Debug.Log($"[OIDDA] Holdout: rule {index} '{rule.RuleName}' ({direction}) of player {PlayerId} skipped at random, blocked for {_outcomes.WindowSeconds:F0} s");
        return allowed;
    }

    #endregion

    #region Saved learning

    // The config is known: a state imported before there was a manager can be read (only by the default player, who plays the level).
    void StartLearningState()
    {
        var config = _director.currentConfig;
        _holdouts.ConfigureSessions(IdentifyRules(config), LearningSession.Id, LearningSession.Now,
            config.LearningSettings?.SessionHalfLifeDays ?? 30f, config.LearningSettings?.MaxSavedSessions ?? 20);
        _learningReady = true;

        if (PlayerId != OIDDAManager.DefaultPlayerId) return;

        var pending = LearningSession.Pending;
        LearningSession.Pending = null;
        if (pending != null) ImportLearningState(pending);
    }

    // A rule is known by its name, never by its position. Without a name of its own it cannot be found again.
    (string, string)?[] IdentifyRules(OIDDAConfig config)
    {
        var count = new Dictionary<string, int>();
        var rules = config.Rules ?? new List<Rule>();
        foreach (var rule in rules)
            if (rule != null && !string.IsNullOrEmpty(rule.RuleName)) count[rule.RuleName] = count.GetValueOrDefault(rule.RuleName) + 1;

        var result = new (string, string)?[rules.Count];
        var unsaved = false;
        for (int i = 0; i < result.Length; i++)
        {
            var rule = rules[i];
            if (rule == null || !rule.RunsIn(RuleType.DDA)) continue;
            if (string.IsNullOrEmpty(rule.RuleName) || count[rule.RuleName] > 1) unsaved = true;
            else result[i] = (rule.RuleName, ConfigFingerprint.OfRule(rule, config, _owner.EasyThreshold, _owner.DifficultThreshold, _outcomes.WindowSeconds, _owner.AdjustmentCooldown, _director));
        }

        if (unsaved && _useHoldouts) _owner.WarnUnsavedRules();
        return result;
    }

    /// <summary>
    /// What OIDDA has learned about this player, to be saved by the game: the skill and the holdouts of each session. Null when there is nothing to export from
    /// (the manager is off, or not started yet): then do not overwrite the save.
    /// </summary>
    public string ExportLearningState()
    {
        if (!_learningReady) return PlayerId == OIDDAManager.DefaultPlayerId ? LearningSession.Pending : null;

        var skill = _savedSkill;
        if (_experience.UsesSkill)
        {
            var s = _experience.Skill;
            skill = s.AttemptCount == 0 ? null : new SavedSkill
            {
                Skill = s.Skill, Uncertainty = s.Uncertainty, Attempts = s.AttemptCount, EndedAt = System.Math.Max(0, LearningSession.Now()),
                Fingerprint = ConfigFingerprint.OfDifficulty(_director.currentConfig)
            };
        }
        return new LearningState { Version = LearningState.CurrentVersion, Skill = skill, Sessions = _holdouts.Export() }.ToJson();
    }

    /// <summary>
    /// Goes on from a state made by <see cref="ExportLearningState"/>. It replaces the skill and the holdouts of this player, also those of the level being played:
    /// call it when the player starts. Data that cannot be read never throw: OIDDA starts from zero, with a warning.
    /// Before the manager has started, only the default player keeps the state, to read it then.
    /// </summary>
    /// <returns><see langword="true"/> when the state was read.</returns>
    public bool ImportLearningState(string state)
    {
        var read = OIDDAManager.ReadLearningState(state);
        if (!_learningReady)
        {
            if (PlayerId != OIDDAManager.DefaultPlayerId) return false;
            LearningSession.Pending = read != null ? state : null;
            return read != null;
        }

        _savedSkill = null;
        if (_experience.UsesSkill) _experience.Skill.Reset();
        if (read == null)
        {
            _holdouts.Clear();
            return false;
        }

        var dropped = new SortedSet<string>(System.StringComparer.Ordinal);
        _holdouts.Import(read.Sessions, dropped);
        if (dropped.Count > 0)
            Debug.LogWarning($"[OIDDA] Saved learning: the holdouts of {string.Join(", ", dropped)} were discarded: the rule, the metrics, the thresholds, the cooldown, the smoothing, the fuzzy logic, the observation window, the score of the model or (Type All) the Director " +
                             "have changed since, so the old cases cannot be compared with the new ones.");

        if (read.Skill == null) return true;
        if (!_experience.UsesSkill)
        {
            _savedSkill = read.Skill;
            return true;
        }

        var settings = _experience.Settings;
        var extra = settings.SkillUncertaintyGrowthPerDay * System.Math.Sqrt(System.Math.Max(0L, LearningSession.Now() - read.Skill.EndedAt) / 86400.0);
        if (read.Skill.Fingerprint != ConfigFingerprint.OfDifficulty(_director.currentConfig))
        {
            extra = settings.SkillInitialUncertainty;
            Debug.LogWarning("[OIDDA] Saved learning: the Difficulty metrics or SkillScale have changed since, so the saved skill is only a starting point (confidence 0).");
        }
        _experience.Skill.Restore((float)read.Skill.Skill, (float)read.Skill.Uncertainty, read.Skill.Attempts, (float)extra);
        return true;
    }

    /// <summary>
    /// Forgets everything learned about this player: the skill, the holdouts and the saved sessions, the adaptive learning, the play style, the experience model and the play segments of the forecasts.
    /// For a new game or another player. The save itself belongs to the game: overwrite it or delete it.
    /// </summary>
    public void ClearLearningState()
    {
        // The session id belongs to the run: only the default player, who stands for a new game, starts a new one.
        if (PlayerId == OIDDAManager.DefaultPlayerId) LearningSession.Renew();
        _savedSkill = null;
        _experience.Reset();
        _profiler.Reset();
        _decisionLog.Clear();
        _outcomes.Clear();
        CollectEvaluations();
        _evaluations.Clear();
        _learner.Clear();
        _holdouts.Clear();
        _openAttempts.Clear();
        foreach (var f in _forecasts) f.Estimator.ClearSegments();
        if (_learningReady) StartLearningState();
    }

    #endregion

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
        if (_outcomes.PendingCount == 0 && !_outcomes.ContinuousSampling && !_holdouts.NeedsSamples) return;

        _outcomeTimer += deltaTime;
        if (_outcomeTimer < OutcomeEvaluator.SampleIntervalSeconds) return;
        _outcomeTimer = 0f;

        var metrics = _director.currentConfig?.Metrics;
        if (metrics == null || metrics.Count == 0) return;

        var values = Effective.Values;
        bool hasScore = MetricsAggregator.HasOverallKey(metrics, values);

        // Also without a score: a case whose samples are missing must end, and give its rule back.
        if (_useHoldouts && !hasScore) _holdouts.Update(Age);

        // No metric of the score has a value yet: the score would be a neutral 0.5 that means nothing.
        if (!hasScore) return;

        ReadOutcomeVariables(values);
        var hasStyle = _isUseProfiling && _profiler.DominantStyles.Count > 0;
        float score = MetricsAggregator.CalculateOverallScore(metrics, values);
        if (_useHoldouts) _holdouts.Sample(Age, score);
        _outcomes.Sample(Age, score, _outcomeVariables, _isUseDirector, _director.CurrentState,
            hasStyle, hasStyle ? _profiler.DominantStyles[0] : default);
        _outcomes.Update(Age, _owner.EasyThreshold, _owner.DifficultThreshold);
        if (_useHoldouts) _holdouts.Update(Age);
        CollectEvaluations();
    }

    void CollectEvaluations()
    {
        // The game can act while it is told of a verdict (send a value, clear the learning, turn the manager off), and that brings us here again:
        // each verdict leaves the queue before it is told, so the inner call goes on with the next ones and none is lost or told twice.
        _outcomes.TakeResults(_evaluationQueue);

        while (_evaluationQueue.Count > 0)
        {
            var evaluation = _evaluationQueue[0];
            _evaluationQueue.RemoveAt(0);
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

            // Learn first, so the subscribers see the strategy that follows from this verdict.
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
        DecisionDirection direction, float strength, float degree, bool hasModelScore, float modelScore)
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
                      (_isUseFuzzyLogic ? $", degree {degree:F2}" : "") +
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

    /// <summary> This player is in a fight now: see <see cref="DDEE.ReportCombat"/>. </summary>
    public void ReportCombat()
    {
        if (_isUseDirector) _director.ReportCombat();
    }

    public bool IsShouldSpawnEncounter => _isUseDirector ? _director.ShouldSpawnEncounter() : true;
    public bool IsInFlowState => _isUseDirector ? _director.IsInFlowState : false;
    public DirectorState DirectorState => _director.CurrentState;
    public float Intensity => _director.CurrentIntensity;
    public float PlayerStress => _director.StressLevel;
    public float PlayerFatigue => _director.FatigueLevel;

    #endregion

    #region Forecasts

    // Every player has its own, with its own clock: while a player is parked nothing is learned and nothing fades.

    sealed class Forecast
    {
        public ResourceForecast Settings;
        public string Output;
        public ShortfallEstimator Estimator;
        public float Written;

        public void Restart(OIDDAConfig config)
        {
            Estimator = new ShortfallEstimator(Settings.EmptyLevel, Settings.HorizonSeconds, Settings.HalfLifeSeconds, Settings.MinObservedSeconds,
                config.UseSegmentHistory ? new PlaySegmentHistory(config.SegmentHistorySize, Settings.MinObservedSeconds) : null, config.SegmentPriorSeconds, config.UseAdaptiveSegmentHistory);
            Written = float.NaN;
        }
    }

    readonly List<Forecast> _forecasts = new();

    // The play segment goes from the first attempt opened to the last one closed, so a loss is counted once also when several are open.
    // Kept here: the skill estimate knows its attempts only while it is on.
    readonly HashSet<string> _openAttempts = new();
    bool _isUseSegments;
    float _segmentTime, _segmentMaxSeconds;

    void ClearForecasts()
    {
        _forecasts.Clear();
        _openAttempts.Clear();
        _isUseSegments = false;
    }

    void ConfigureForecasts(OIDDAConfig config)
    {
        ClearForecasts();
        if (!config.UseForecast || config.Forecasts == null) return;
        _isUseSegments = config.UseSegmentHistory;
        _segmentMaxSeconds = config.SegmentMaxSeconds;

        // GameplayGlobals.Values can be a marshalled copy: read it once.
        var values = Store.Values;
        foreach (var f in config.Forecasts)
        {
            if (f == null) continue;
            if (string.IsNullOrEmpty(f.VariableName) || !values.ContainsKey(f.VariableName))
            {
                _owner.WarnForecast($"[OIDDA] Forecast: the variable '{f.VariableName}' does not exist, so this forecast is left out.");
                continue;
            }

            var output = string.IsNullOrEmpty(f.OutputVariable) ? null : f.OutputVariable;
            if (output != null && (output == f.VariableName || !values.TryGetValue(output, out var current) || current is not float))
            {
                _owner.WarnForecast($"[OIDDA] Forecast of '{f.VariableName}': the risk cannot be written in '{output}'. It must be another variable, of type Float, in the GameplayGlobals.");
                output = null;
            }

            var forecast = new Forecast { Settings = f, Output = output };
            forecast.Restart(config);
            _forecasts.Add(forecast);
        }
    }

    // The values of a saved profile have replaced those of this player: that is not something the player lost. The play segments start over too.
    internal void RestartForecasts()
    {
        _openAttempts.Clear();
        foreach (var f in _forecasts) f.Restart(_director.currentConfig);
    }

    // NaN while the variable has no value.
    float LevelOf(Forecast f) => OIDDAValue.TryToFloat(Store.GetValue<object>(f.Settings.VariableName), out var level) ? level : float.NaN;

    void BeginSegment(string challengeId)
    {
        if (!_isUseSegments) return;
        _openAttempts.Add(challengeId ?? "");
        // Another attempt is open: the segment goes on. The same one, started again: a new segment, and the first is dropped.
        if (_openAttempts.Count > 1) return;
        _segmentTime = 0f;
        foreach (var f in _forecasts) f.Estimator.BeginSegment();
    }

    void EndSegment(string challengeId, bool counts)
    {
        if (!_isUseSegments || !_openAttempts.Remove(challengeId ?? "") || _openAttempts.Count > 0) return;
        foreach (var f in _forecasts)
        {
            if (counts) f.Estimator.EndSegment(LevelOf(f));
            else f.Estimator.DiscardSegment();
        }
    }

    // An attempt the game forgot to close would leave every other fight without the history. The skill estimate keeps it open: nobody knows how it ended.
    void CloseLongSegment(float deltaTime)
    {
        if (_openAttempts.Count == 0 || !(_segmentMaxSeconds > 0f)) return;

        _segmentTime += deltaTime;
        if (_segmentTime < _segmentMaxSeconds) return;

        if (_owner.DebugMode)
            Debug.LogWarning($"[OIDDA] Forecast: a play segment of player {PlayerId} was still open after {_segmentMaxSeconds:F0} seconds (SegmentMaxSeconds), so it was closed and is not kept. " +
                             $"Attempts that were open: '{string.Join("', '", _openAttempts)}'. Call EndAttempt or CancelAttempt for each one.");
        _openAttempts.Clear();
        foreach (var f in _forecasts) f.Estimator.DiscardSegment();
    }

    // Every frame: a loss and a gain between two samples would hide each other.
    void UpdateForecasts(float deltaTime)
    {
        if (_isUseSegments) CloseLongSegment(deltaTime);
        foreach (var f in _forecasts)
        {
            f.Estimator.Update(LevelOf(f), deltaTime);
            if (f.Output == null) continue;

            var risk = f.Estimator.Risk;
            if (risk == f.Written) continue;
            f.Written = risk;
            WriteGlobal(f.Output, risk);
        }
    }

    // For the snapshot. Null when none is known, so nothing is allocated with the forecasts off.
    internal ResourceRisk[] KnownShortfallRisks()
    {
        int count = 0;
        foreach (var f in _forecasts) if (f.Estimator.IsKnown) count++;
        if (count == 0) return null;

        var risks = new ResourceRisk[count];
        count = 0;
        foreach (var f in _forecasts) if (f.Estimator.IsKnown) risks[count++] = new ResourceRisk(f.Settings.VariableName, f.Estimator.Risk);
        return risks;
    }

    /// <summary>
    /// How likely (0-1) a resource of <c>OIDDAConfig.Forecasts</c> is to run out for this player within its horizon. False, with a risk of 0, while it is
    /// not known: forecasts off, no forecast of that variable, or not watched long enough.
    /// </summary>
    public bool TryGetShortfallRisk(string variableName, out float risk)
    {
        foreach (var f in _forecasts)
        {
            if (f.Settings.VariableName != variableName) continue;
            risk = f.Estimator.Risk;
            return f.Estimator.IsKnown;
        }

        risk = 0f;
        return false;
    }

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

    #region Skill estimate

    // Every player has an estimate of their own, and their own open challenges: the same challenge id can be open for two players at once.

    /// <summary>
    /// Tells this player's skill estimate that the player has just won or lost a challenge. Without a difficulty (0-100) the measured Difficulty is used;
    /// when there is none either, nothing is learned. Does nothing unless UseExperienceModel and UseSkillEstimate are on.
    /// </summary>
    public void ReportAttempt(bool success, float? difficulty = null) =>
        LogAttempt(_experience.ReportAttempt(success, difficulty), success ? "won" : "lost", "");

    /// <summary>
    /// Starts a challenge and remembers how hard the game is now for this player. Starting again a challenge that is still open abandons the first one.
    /// </summary>
    public void BeginAttempt(string challengeId)
    {
        BeginSegment(challengeId);
        LogAttempt(_experience.BeginAttempt(challengeId), "started", challengeId);
    }

    /// <summary>
    /// Ends a challenge: the skill estimate learns from it, with the difficulty it started with. Ignored when it was not started, or already ended or cancelled.
    /// </summary>
    public void EndAttempt(string challengeId, bool success)
    {
        EndSegment(challengeId, true);
        LogAttempt(_experience.EndAttempt(challengeId, success), success ? "won" : "lost", challengeId);
    }

    /// <summary> Abandons a challenge: it counts neither as a success nor as a failure. </summary>
    public void CancelAttempt(string challengeId)
    {
        EndSegment(challengeId, false);
        LogAttempt(_experience.CancelAttempt(challengeId), "cancelled", challengeId);
    }

    /// <summary> This player's skill estimate. Its confidence is 0 while the estimate is off or has not learned anything yet. </summary>
    public float Skill => _experience.Current.Skill;

    void LogAttempt(PlayerExperienceModel.AttemptResult result, string what, string challengeId)
    {
        if (result == PlayerExperienceModel.AttemptResult.Off) return;
        string name = string.IsNullOrEmpty(challengeId) ? "" : $" '{challengeId}'";

        if (result == PlayerExperienceModel.AttemptResult.NoDifficulty) _owner.WarnNoDifficulty(name, what);

        if (!_owner.DebugMode) return;
        if (result == PlayerExperienceModel.AttemptResult.NotOpen)
            Debug.LogWarning($"[OIDDA] Skill: attempt{name} of player {PlayerId} {what}, but no such attempt is open (never started, already ended or cancelled): ignored");
        else if (result == PlayerExperienceModel.AttemptResult.Counted)
            Debug.Log($"[OIDDA] Skill: attempt{name} of player {PlayerId} {what}, skill {_experience.Skill.Skill:F1} +/- {_experience.Skill.Uncertainty:F1} (confidence {_experience.Skill.Confidence:F2})");
    }

    /// <summary> Seconds of game without a single attempt after which the skill estimate says it has nothing to learn from. </summary>
    const float NoAttemptsWarningSeconds = 120f;

    // The estimate is on but the game never reports an attempt for this player: the manager says it once for all of them.
    void WarnIfNoAttempts(float deltaTime)
    {
        if (!_experience.UsesSkill || _experience.AttemptsReceived > 0 || _timeWithoutAttempts >= NoAttemptsWarningSeconds) return;

        _timeWithoutAttempts += deltaTime;
        if (_timeWithoutAttempts >= NoAttemptsWarningSeconds) _owner.WarnNoAttempts();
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
        if (!HasStore) return;
        if (_owner.Delay != 0f) DelaySender(name, value);
        else Store.SetValue(name, value);
    }

    /// <summary>
    /// Static ORS variant of <see cref="SetGlobal"/>: without a delay it runs an analysis before writing the value.
    /// </summary>
    public void SetStaticGlobal(string variable, object value)
    {
        if (!HasStore) return;
        if (_owner.Delay != 0f)
        {
            DelaySender(variable, value);
            return;
        }

        AnalyzeAndApply();
        Store.SetValue(variable, value);
    }

    public void QuickSender(string name, object value)
    {
        if (!HasStore) return;
        Store.SetValue(name, value);
        AnalyzeAndApply();
    }

    /// <summary>
    /// Writes a value without triggering an analysis (internal use by rules and smoothing).
    /// </summary>
    internal void WriteGlobal(string name, object value)
    {
        if (HasStore) Store.SetValue(name, value);
    }

    // Without the variables of the level there is nothing to read: default, as for a name that does not exist.
    public T GetGlobal<T>(string name) => !HasStore ? default : (_owner.Delay != 0f) ? DelayReceiver<T>(name) : Store.GetValue<T>(name);

    public T QuickReceiver<T>(string name) => !HasStore ? default : Store.GetValue<T>(name);

    #endregion

    public static implicit operator bool(OIDDAContext context)
    {
        return context is not null;
    }
}
