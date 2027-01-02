using FlaxEngine;
using OIDDA.Data;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OIDDA;

/// <summary>
/// OIDDA Manager
/// </summary>
[Category(name: "OIDDA")]
public class OIDDAManager : Script
{
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("OIDDA Manager"), Range(0, 1)]
    public float DifficultThreshold = OIDDADefaults.DifficultThreshold;

    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("OIDDA Manager"), Range(0, 1)]
    public float EasyThreshold = OIDDADefaults.EasyThreshold;

    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("OIDDA Manager"), Tooltip("Enable debug logging")]
    public bool DebugMode = false;

    [EditorDisplay("Smoothing"), Tooltip("Cooldown between adjustments (seconds)")]
    public float AdjustmentCooldown = 10f;

    [Range(0, 1), EditorDisplay("Director"), Tooltip("Influence of pacing on difficulty adjustments (0-1)")]
    public float DirectorInfluence = 0.7f;

    [Range(0, 1), EditorDisplay("Director"), Tooltip("Blend between legacy and inverted pacing (0-1)")]
    public float InvertPacingBlend = 0.5f;

    /// <summary>
    /// The Director in use: the standard <see cref="DirectorManager"/>, or any class derived from <see cref="DDEE"/>. In the game it is never null:
    /// null puts the standard one back. In the editor, outside play mode, it can be left empty (Flax lists the types to choose from only then).
    /// It can be replaced while playing: the new one starts from its own state (Build, no emotions).
    /// </summary>
    [Tooltip("The Director in use. To choose another one, clear it and press +: Flax lists the standard one and every class of the game derived from DDEE. Empty = the standard one.")]
    public DDEE Director
    {
        get => _director;
        set
        {
            if (value == null && Engine.IsPlayMode) value = new DirectorManager();
            if (ReferenceEquals(value, _director)) return;

            // Before the start there is nothing to hand over: Initialize gives the Director all it needs.
            if (value != null && _director?.currentConfig != null) value.TakeOver(_director, _smoothingManager);
            _director = value;
        }
    }
    private DDEE _director = new DirectorManager();

    private OIDDAPlugin _pluginInstance;

    private bool _isUseSmoothing, _isUseFuzzyLogic, _isUseDirector, _isUseProfiling, _isUseLearning, _isUseExperience;
    private readonly PlayerProfiler _profiler = new();
    private readonly PlayerExperienceModel _experience = new();
    private readonly DecisionLog _decisionLog = new();
    private readonly OutcomeEvaluator _outcomes = new();
    private readonly AdaptiveLearner _learner = new();
    private readonly HoldoutExperiment _holdouts = new();
    private readonly List<int> _firedRules = new();
    private bool _useHoldouts, _warnedHoldouts;
    private bool _applyLearning;
    private readonly List<DecisionEvaluation> _evaluations = new(), _evaluationQueue = new();
    private string[] _outcomeVariableNames = System.Array.Empty<string>();
    private float[] _outcomeVariables = System.Array.Empty<float>();
    private float _outcomeTimer;
    private readonly List<RuleValue> _appliedValues = new();
    private Dictionary<string, IORSAgentD> _orsAgentDB = new();
    private Dictionary<string, IORSAgentS> _staticORSDB = new();
    private float _updateInterval, _delay, _timeSinceLastUpdate = 0f, _timeSinceLastAdjustment = 0f;

    // Delay (per variable): last send/receive time, the newest value waiting to be sent, and the last value read.
    private readonly Dictionary<string, float> _lastSendTime = new(), _lastReceiveTime = new();
    private readonly Dictionary<string, object> _pendingSends = new(), _receiveCache = new();
    private readonly List<string> _flushKeys = new();

    private GameplayGlobals _currentGlobal;
    private SmoothingManager _smoothingManager = new();

    public override void OnStart()
    {
        LoadSettings();
    }

    void LoadSettings()
    {
        // OnEnable runs before OnStart: never rely on OnStart having cached the plugin.
        if (!_pluginInstance) _pluginInstance = OIDDAPlugin.Instance;
        if (!_pluginInstance) return;

        var OIDDASettings = _pluginInstance.Settings;
        if (OIDDASettings == null) return;

        _updateInterval = OIDDASettings.UpdateInterval;
        _delay = OIDDASettings.Delay;
    }

    private bool _isEnabled, _mustStart = true; // _mustStart: enabled, but the variables of its scene were not there yet

    // The plugin uses one manager at a time. OnEnable runs before the plugin knows the new scene: until then it holds what the previous one used.
    private bool IsInUse => _pluginInstance && ReferenceEquals(_pluginInstance.Manager, this);

    // False when the level has no variables: then there is nothing to send, read or change.
    internal bool HasGlobals => _currentGlobal;

    /// <summary> Called by the plugin when the variables and the config of this scene are known, and when the scene is in use again. </summary>
    internal void OnSceneReady()
    {
        if (_isEnabled && _mustStart) Initialize();
    }

    public override void OnEnable()
    {
        _isEnabled = _mustStart = true;
        _director ??= new DirectorManager(); // left empty in the editor
        RuleValue.ForgetWarnings();
        Initialize();
    }

    public override void OnDisable()
    {
        _isEnabled = false;
        OIDDAReset();
    }

    private void Initialize()
    {
        LoadSettings();

        if (IsInUse)
        {
            if (_pluginInstance.CurrentStaticORSAgents != null && _pluginInstance.CurrentStaticORSAgents.Count > 0)
                _pluginInstance.CurrentStaticORSAgents.ForEach(kv => _staticORSDB[kv.Key] = kv.Value);
            _currentGlobal = _pluginInstance.CurrentGlobals;
            _mustStart = !_currentGlobal;
            if (_pluginInstance.CurrentOIDDAConfig)
            {
                Director.currentConfig = _pluginInstance.CurrentOIDDAConfig.Instance;
                _isUseSmoothing = Director.currentConfig.UseDDASmoothing;
                _isUseFuzzyLogic = Director.currentConfig.UseFuzzyLogic;
                Director.ShareSmoothing(_smoothingManager);
                _isUseDirector = Director.currentConfig.UseDirector;
                _isUseProfiling = Director.currentConfig.UseProfiling;
                _profiler.Configure(Director.currentConfig.ProfileRules, Director.currentConfig.ProfileSettings);
                Director.Profile = _isUseProfiling ? _profiler : null;
                _isUseExperience = Director.currentConfig.UseExperienceModel;
                _experience.Configure(_isUseExperience, Director.currentConfig.Metrics, Director.currentConfig.ExperienceSettings);
                Director.Experience = _isUseExperience ? _experience : null;
                _isUseLearning = Director.currentConfig.UseAdaptiveLearning;
                _decisionLog.Resize(Director.currentConfig.LearningSettings?.DecisionLogSize ?? DecisionLog.DefaultCapacity);
                ConfigureOutcomes(Director.currentConfig.LearningSettings);
                ConfigureHoldouts(Director.currentConfig.LearningSettings);
                WarnIfStyleClausesWithoutProfiling(Director.currentConfig);
                WarnIfExperienceClausesWithoutModel(Director.currentConfig);
                WarnIfSkillWithoutModel(Director.currentConfig);
                WarnIfFlowLevelWithoutSkill(Director.currentConfig);
                WarnIfNamesAreMissing(Director.currentConfig);
                WarnIfOperatorsNeverAct(Director.currentConfig);
                if (_currentGlobal) ConfigureForecasts(Director.currentConfig);
                if (_currentGlobal) StartLearningState();
            }
        }
        _timeSinceLastUpdate = _timeSinceLastAdjustment = 0;
    }

    void OIDDAReset()
    {
        _learningReady = false;
        _savedSkill = null;
        if (_currentGlobal) _currentGlobal.ResetValues();  
        if (_orsAgentDB.Count != 0) _orsAgentDB.Clear(); 
        if (_staticORSDB.Count != 0) _staticORSDB.Clear();
        _smoothingManager.Clear();
        Director.ResetSmoothing();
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

    bool _isAnalyzing;

    void AnalyzeAndApply()
    {
        // Safety net against re-entrancy (e.g. user code calling QuickSender from a rule callback).
        if (_isAnalyzing) return;

        _isAnalyzing = true;
        try { AnalyzeAndApplyInternal(); }
        finally { _isAnalyzing = false; }
    }

    void AnalyzeAndApplyInternal()
    {
        var config = Director.currentConfig;
        if (config == null || config.Metrics == null || config.Metrics.Count == 0 ||
            !config.HasRulesFor(RuleType.DDA)) return;

        // A rule set free by the interruption of its holdout does not wait for the cooldown that the holdout itself started.
        bool postponed = _useHoldouts && _holdouts.HasPostponed(Time.GameTime);

        // Cheap early exit: nothing below can use a cooldown shorter than the smallest multiplier.
        if (!postponed && _timeSinceLastAdjustment < AdjustmentCooldown * MinCooldownFactor) return;

        // GameplayGlobals.Values can be a marshalled copy: read it once per cycle.
        var values = _currentGlobal.Values;
        float score, baseScore;

        if (DebugMode)
        {
            var analysis = MetricsAggregator.Analyze(config.Metrics, values, EasyThreshold, DifficultThreshold);
            LogAnalysis(analysis);
            score = analysis.OverallScore;
        }
        else
        {
            score = MetricsAggregator.CalculateOverallScore(config.Metrics, values);
        }

        baseScore = score;

        // Player Experience Model: the rules read the adjustment need N instead of the overall score (same convention: 1 = make it easier).
        bool usesModelScore = UsesModelScore;
        if (usesModelScore)
        {
            score = _experience.AdjustmentNeed(MetricsAggregator.OverallCoverage(config.Metrics, values), baseScore, out float confidence);
            if (DebugMode) Debug.Log($"[OIDDA] Experience: overall score {baseScore:F2} -> adjustment need {score:F2} (confidence {confidence:F2})");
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

            if (DebugMode && _isUseSmoothing && _smoothingManager.HasActiveSmoothings)
                Debug.Log($"[OIDDA] Smoothing {_smoothingManager.ActiveSmoothingCount} value(s)");
        }
    }

    /// <summary>
    /// Calculates an adjusted score by applying the current pacing influence and difficulty multiplier to the specified base score.
    /// </summary>
    /// <remarks>The adjustment uses a linear interpolation between the base score and the base score
    /// multiplied by the current difficulty multiplier, weighted by the pacing influence. The returned value reflects
    /// dynamic game pacing and may change as pacing parameters are updated.</remarks>
    /// <param name="baseScore">The original score to be modified based on pacing and difficulty. Must be a finite, non-negative value.</param>
    /// <returns>A floating-point value representing the base score adjusted for pacing and difficulty. The result may be higher or lower than the input depending on the current pacing state.</returns>
    float ApplyDirectorInfluence(float baseScore)
    {
        var pacingMultiplier = Director.DifficultyMultiplier;

        // Calculate both the legacy and inverted scores based on the pacing multiplier.
        var legacyScore = baseScore * pacingMultiplier;
        var invertedScore = Mathf.Saturate(baseScore / Mathf.Max(pacingMultiplier, 0.01f));

        // Blended score between the legacy and inverted scores based on the InvertPacingBlend parameter.
        float deviation = Mathf.Abs(pacingMultiplier - 1f);
        float blendValue = Mathf.SmoothStep(0f,1f, deviation) * InvertPacingBlend;
        var blendedScore = Mathf.Lerp(legacyScore, invertedScore, blendValue);

        var adjustedScore = Mathf.Lerp(baseScore, blendedScore, DirectorInfluence);

        if (DebugMode)
        {
            Debug.Log($"[Director] Base Score: {baseScore:F2} -> Adjusted: {adjustedScore:F2} " +
                     $"(Multiplier: {pacingMultiplier:F2}, State: {Director.CurrentState})");
        }

        return adjustedScore;
    }

    // Without emotions the levels of the Director are 0 because nobody measures them, not because the player is calm.
    bool HasEmotions => _isUseDirector && Director.UseEmotions;

    const float EasyCooldownFactor = 0.5f, PeakCooldownFactor = 0.7f, RelaxCooldownFactor = 2.0f;

    // Smallest multiplier dynamicCooldown can return (easy score, and Peak when the Director is on).
    float MinCooldownFactor => _isUseDirector ? EasyCooldownFactor * PeakCooldownFactor : EasyCooldownFactor;

    float dynamicCooldown(float score)
    {
        var baseCooldown = score < EasyThreshold ? AdjustmentCooldown * EasyCooldownFactor : AdjustmentCooldown;

        // Change cooldown based on director status
        if (_isUseDirector)
        {
            baseCooldown *= Director.CurrentState switch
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
        var config = Director.currentConfig;
        var ctx = new DifficultyContext(overallScore, EasyThreshold, DifficultThreshold, _isUseProfiling ? _profiler : null, _experience.Current);
        int rulesApplied = 0;
        var now = Time.GameTime;
        if (_useHoldouts) _firedRules.Clear();
        _smoothingManager.BeginCycle();

        for (int i = 0; i < config.Rules.Count; i++)
        {
            var rule = config.Rules[i];
            if (rule == null || !rule.RunsIn(RuleType.DDA)) continue;

            if (_isUseLearning) _appliedValues.Clear();
            if (_useHoldouts && _holdouts.IsBlocked(i, now)) continue;

            // What was learned about this rule in this situation: it can fire less often, and act weaker or stronger.
            float strength = 1f;
            var direction = DirectionOf(overallScore);
            var state = Director.CurrentState;
            // What is owed is relief: a rule that would now make the game harder waits for its cooldown as usual.
            bool owed = _useHoldouts && direction == DecisionDirection.Easier && _holdouts.IsPostponed(i, now);
            if (onlyPostponed && !owed) continue;
            if (_applyLearning)
            {
                if (!owed && !_learner.CanFire(i, direction, _isUseDirector, state, now, cooldown)) continue;
                strength = _learner.GetStrength(i, direction, _isUseDirector, state, now);
            }

            if (_useHoldouts && RuleApplier.WouldFire(rule, currentValues, ctx, _isUseSmoothing, _smoothingManager, strength, _isUseFuzzyLogic) && !PassesHoldout(i, rule, direction, state, strength, baseScore, now))
            {
                // For every cooldown a holdout is a firing: otherwise the other rules would act sooner after a skipped rule than after an applied one.
                rulesApplied++;
                if (_applyLearning) _learner.NoteFired(i, direction, _isUseDirector, state, now);
                continue;
            }

            // For the log alone, and before the rule changes what it was asked about. The holdouts and the learning know only the learned strength.
            float degree = 1f;
            if (_isUseFuzzyLogic && DebugMode) rule.GetActiveRule(currentValues, ctx, true, out degree);

            if (RuleApplier.ApplyRule(rule, currentValues, ctx, _isUseSmoothing, _smoothingManager, config.SmoothingSpeed, DebugMode,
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

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the effect of each rule measured with the holdouts, in each situation. Empty with holdouts off.
    /// </summary>
    public void GetHoldoutEffects(List<HoldoutEffect> result) => _holdouts.GetEffects(result);

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the latest cases of the holdouts (as many as <c>DecisionLogSize</c>), oldest first. Empty with holdouts off.
    /// </summary>
    public void GetHoldoutCases(List<HoldoutCase> result) => _holdouts.GetCases(result);

    void ConfigureHoldouts(LearningSettings settings)
    {
        _holdouts.Configure(_isUseLearning && settings != null && settings.UseHoldouts, settings?.HoldoutProbability ?? 0f, settings?.HoldoutSeed ?? 0,
            _outcomes.WindowSeconds, settings?.MinHoldoutCases ?? 8, _decisionLog.Capacity);
        _useHoldouts = _holdouts.Enabled;
        _outcomes.Holdouts = _useHoldouts ? _holdouts : null;
        Director.IsHeldOut = _useHoldouts ? rule => _holdouts.IsBlocked(rule, Time.GameTime) : null;

        if (_warnedHoldouts || settings == null || !settings.UseHoldouts) return;
        if (!_isUseLearning)
        {
            _warnedHoldouts = true;
            Debug.LogWarning("[OIDDA] UseHoldouts is on, but UseAdaptiveLearning is off: no rule is held out. Turn UseAdaptiveLearning on in the OIDDA config.");
        }
        else if (_useHoldouts && !_isUseExperience)
        {
            _warnedHoldouts = true;
            Debug.LogWarning("[OIDDA] UseHoldouts is on, but UseExperienceModel is off: the frustration is not known, so rules that make the game easier, and those the Director runs too, are never held out " +
                             "and their effect is not measured. Turn UseExperienceModel on in the OIDDA config.");
        }
    }

    // Known, and within the limit of the holdouts.
    bool IsFrustrationLow
    {
        get
        {
            var experience = _experience.Current;
            return _isUseExperience && experience.IsActive && experience.FrustrationConfidence > 0f &&
                   experience.Frustration <= Director.currentConfig.LearningSettings.HoldoutMaxFrustration;
        }
    }

    private readonly List<int> _interrupted = new();

    // What made a holdout safe at the draw must stay true until its end.
    void InterruptUnsafeHoldouts()
    {
        if (!_holdouts.NeedsSamples || IsFrustrationLow) return;

        _interrupted.Clear();
        _holdouts.Interrupt(Time.GameTime, _interrupted);
        if (!DebugMode) return;
        foreach (var rule in _interrupted)
            Debug.Log($"[OIDDA] Holdout: rule {rule} '{Director.currentConfig.Rules[rule]?.RuleName}' is free again, the frustration is over the limit or not known. The case still counts as held out");
    }

    // False when chance holds the rule out: now, or since earlier in this window.
    bool PassesHoldout(int index, Rule rule, DecisionDirection direction, DirectorState state, float strength, float baseScore, float now)
    {
        // Only a rule that makes the game harder is always safe to skip, and only if the DDA alone runs it: the Director has its own thresholds, and may be
        // making the game easier with the same rule. Any other (also in the band, where the direction is not known) needs a frustration
        // that is known and low.
        bool alwaysSafe = direction == DecisionDirection.Harder && !(_isUseDirector && rule.RunsIn(RuleType.Director));

        bool allowed = _holdouts.Allow(index, rule.RuleName, direction, _isUseDirector, state, strength, now,
            baseScore, _outcomes.LevelBefore(now, _isUseDirector, state, baseScore), EasyThreshold, DifficultThreshold,
            alwaysSafe || IsFrustrationLow, !alwaysSafe);

        if (DebugMode && !allowed)
            Debug.Log($"[OIDDA] Holdout: rule {index} '{rule.RuleName}' ({direction}) skipped at random, blocked for {_outcomes.WindowSeconds:F0} s");
        return allowed;
    }

    #endregion

    #region Saved learning

    private bool _learningReady, _warnedUnsavedRules;
    private SavedSkill _savedSkill; // the skill of the imported state, kept while the estimate is off so that the next save still has it

    // The config is known: a state imported before there was a manager can be read.
    void StartLearningState()
    {
        var config = Director.currentConfig;
        _holdouts.ConfigureSessions(IdentifyRules(config), LearningSession.Id, LearningSession.Now,
            config.LearningSettings?.SessionHalfLifeDays ?? 30f, config.LearningSettings?.MaxSavedSessions ?? 20);
        _learningReady = true;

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
            else result[i] = (rule.RuleName, ConfigFingerprint.OfRule(rule, config, EasyThreshold, DifficultThreshold, _outcomes.WindowSeconds, AdjustmentCooldown, Director));
        }

        if (unsaved && _useHoldouts && !_warnedUnsavedRules)
        {
            _warnedUnsavedRules = true;
            Debug.LogWarning("[OIDDA] Some DDA rules have no name, or the same name as another: their holdouts are measured, but ExportLearningState leaves them out. Give each rule its own name.");
        }
        return result;
    }

    /// <summary>
    /// What OIDDA has learned about this player, to be saved by the game: the skill and the holdouts of each session. Null when there is nothing to export from
    /// (the manager is off, or not started yet): then do not overwrite the save.
    /// </summary>
    public string ExportLearningState()
    {
        if (!_learningReady) return LearningSession.Pending;

        var skill = _savedSkill;
        if (_experience.UsesSkill)
        {
            var s = _experience.Skill;
            skill = s.AttemptCount == 0 ? null : new SavedSkill
            {
                Skill = s.Skill, Uncertainty = s.Uncertainty, Attempts = s.AttemptCount, EndedAt = System.Math.Max(0, LearningSession.Now()),
                Fingerprint = ConfigFingerprint.OfDifficulty(Director.currentConfig)
            };
        }
        return new LearningState { Version = LearningState.CurrentVersion, Skill = skill, Sessions = _holdouts.Export() }.ToJson();
    }

    /// <summary>
    /// Goes on from a state made by <see cref="ExportLearningState"/>. It replaces the skill and the holdouts, also those of the level being played: call it at the start of a level.
    /// Data that cannot be read never throw: OIDDA starts from zero, with a warning.
    /// </summary>
    /// <returns><see langword="true"/> when the state was read.</returns>
    public bool ImportLearningState(string state)
    {
        var read = ReadLearningState(state);
        if (!_learningReady)
        {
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
        if (read.Skill.Fingerprint != ConfigFingerprint.OfDifficulty(Director.currentConfig))
        {
            extra = settings.SkillInitialUncertainty;
            Debug.LogWarning("[OIDDA] Saved learning: the Difficulty metrics or SkillScale have changed since, so the saved skill is only a starting point (confidence 0).");
        }
        _experience.Skill.Restore((float)read.Skill.Skill, (float)read.Skill.Uncertainty, read.Skill.Attempts, (float)extra);
        return true;
    }

    /// <summary> Reads a state, with a warning when something is wrong. No state at all is a player who starts now. </summary>
    internal static LearningState ReadLearningState(string state)
    {
        if (string.IsNullOrEmpty(state)) return null;
        var read = LearningState.FromJson(state, out var error);
        if (LearningCipher.IsEncrypted(state)) error = "it is encrypted: pass the secret to ImportLearningState";
        if (read == null) Debug.LogWarning($"[OIDDA] Saved learning: the state was not used, because {error}. OIDDA starts from zero.");
        return read;
    }

    /// <summary>
    /// Forgets everything learned about the player: the skill, the holdouts and the saved sessions, the adaptive learning, the play style, the experience model and the play segments of the forecasts.
    /// For a new game or another player. The save itself belongs to the game: overwrite it or delete it.
    /// </summary>
    public void ClearLearningState()
    {
        LearningSession.Renew();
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

    /// <summary> Number of decisions in the log (0 with adaptive learning off). </summary>
    public int DecisionCount => _decisionLog.Count;

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the logged DDA decisions, oldest first. Empty with adaptive learning off.
    /// </summary>
    public void GetDecisionHistory(List<DecisionRecord> result) => _decisionLog.CopyTo(result);

    /// <summary> Number of verdicts in the log (0 with adaptive learning off). </summary>
    public int EvaluationCount => _evaluations.Count;

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the verdicts on the DDA decisions, oldest first. Empty with adaptive learning off.
    /// </summary>
    public void GetEvaluationHistory(List<DecisionEvaluation> result)
    {
        if (result == null) throw new System.ArgumentNullException(nameof(result));
        result.Clear();
        result.AddRange(_evaluations);
    }

    /// <summary>
    /// Raised when a decision has been judged: after its observation window, or sooner when a newer decision cuts it short.
    /// </summary>
    public event System.Action<DecisionEvaluation> OnDecisionEvaluated;

    void ConfigureOutcomes(LearningSettings settings)
    {
        var names = new List<string>();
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

        _outcomeVariableNames = names.ToArray();
        _outcomeVariables = new float[names.Count];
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

    // Missing variables are NaN: they are left out of the judgement.
    void ReadOutcomeVariables(Dictionary<string, object> values)
    {
        for (int i = 0; i < _outcomeVariableNames.Length; i++)
            _outcomeVariables[i] = values != null && values.TryGetValue(_outcomeVariableNames[i], out var value) && value != null
                ? MetricBase.ToFloat(value)
                : float.NaN;
    }

    // Samples the base score and the outcome variables while a decision is being watched, and judges the ones whose window is over.
    void UpdateOutcomes(float deltaTime)
    {
        // The attribution needs the score all the time (the moment before a decision, the typical level of a Director state).
        if (_outcomes.PendingCount == 0 && !_outcomes.ContinuousSampling && !_holdouts.NeedsSamples) return;

        _outcomeTimer += deltaTime;
        if (_outcomeTimer < OutcomeEvaluator.SampleIntervalSeconds) return;
        _outcomeTimer = 0f;

        var metrics = Director.currentConfig?.Metrics;
        if (metrics == null || metrics.Count == 0) return;

        // GameplayGlobals.Values can be a marshalled copy: read it once per sample.
        var values = _currentGlobal.Values;

        // No metric of the score has a value yet: the score would be a neutral 0.5 that means nothing.
        if (!MetricsAggregator.HasOverallKey(metrics, values))
        {
            // Also without a score: a case whose samples are missing must end, and give its rule back.
            if (_useHoldouts) _holdouts.Update(Time.GameTime);
            return;
        }

        ReadOutcomeVariables(values);
        var hasStyle = _isUseProfiling && _profiler.DominantStyles.Count > 0;
        float score = MetricsAggregator.CalculateOverallScore(metrics, values);
        if (_useHoldouts) _holdouts.Sample(Time.GameTime, score);
        _outcomes.Sample(Time.GameTime, score, _outcomeVariables, _isUseDirector, Director.CurrentState,
            hasStyle, hasStyle ? _profiler.DominantStyles[0] : default);
        _outcomes.Update(Time.GameTime, EasyThreshold, DifficultThreshold);
        if (_useHoldouts) _holdouts.Update(Time.GameTime);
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

            if (DebugMode)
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
                if (DebugMode && change != StrategyChange.None)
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

    // The rules fire on the adjusted score, so the direction is judged on it too.
    DecisionDirection DirectionOf(float adjustedScore) =>
        adjustedScore > DifficultThreshold ? DecisionDirection.Easier
        : adjustedScore < EasyThreshold ? DecisionDirection.Harder
        : DecisionDirection.Neutral;

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with what the learning knows about each situation of each rule that has verdicts:
    /// how strongly the rule acts now, how long its cooldown is and how much it is trusted. Empty unless <c>ApplyLearning</c> is on.
    /// </summary>
    public void GetRuleTrust(List<RuleTrust> result) => _learner.CopyTo(result, Time.GameTime);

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
            Time.GameTime, ruleIndex, rule.RuleName, direction, baseScore, adjustedScore,
            _isUseDirector, Director.CurrentState, Director.StressLevel, Director.FatigueLevel, Director.EngagementLevel, Director.IsInFlowState,
            hasStyle, hasStyle ? _profiler.DominantStyles[0] : default, changes, strength, hasModelScore, modelScore, _experience.Current);

        _decisionLog.Add(record);

        // Watch what the decision causes. This also judges, as partial, the decisions of earlier cycles.
        ReadOutcomeVariables(currentValues);
        _outcomes.Begin(record, _outcomeVariables, EasyThreshold, DifficultThreshold);
        CollectEvaluations();

        if (DebugMode)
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

        var problematic = analysis.MetricInfos.Where(info => info.NormalizedScore > DifficultThreshold)
                                              .OrderByDescending(info => info.NormalizedScore)
                                              .ToList();
        if (problematic.Count > 0)
        {
            analysisLog.AppendLine($"Problematic Metrics ({problematic.Count}):");
            problematic.ForEach(metric => analysisLog.AppendLine($"{metric.MetricName}: {metric.NormalizedScore:F3}"));
        }

        if (_isUseDirector) analysisLog.AppendLine($"[Director] {Director.DebugInfo}");

        Debug.Log(analysisLog.ToString());
    }

    void OIDDAUpdate()
    {
        // Another scene with its own manager is on top of this one: wait until it is unloaded.
        if (_pluginInstance && !IsInUse) return;

        // The plugin fills CurrentGlobals on scene load, possibly after this script's OnEnable: retry until available.
        if (_mustStart)
        {
            Initialize();
            if (_mustStart) return;
        }

        Director.DebugMode = DebugMode;

        if (_delay != 0f) FlushPendingSends();
        if (_isUseSmoothing) _smoothingManager.SmoothUpdate(Time.DeltaTime);
        if (_forecasts.Count > 0) UpdateForecasts(Time.DeltaTime);
        if (_isUseDirector) Director.OnDirectorUpdate(Time.DeltaTime, _currentGlobal);
        if (_isUseExperience && _experience.ShouldUpdate(Time.DeltaTime)) UpdateExperience();
        if (_useHoldouts) InterruptUnsafeHoldouts();
        if (_isUseExperience) WarnIfNoAttempts(Time.DeltaTime);
        if (_isUseProfiling && _profiler.ShouldUpdate(Time.DeltaTime)) UpdateProfiler();
        if (_isUseLearning) UpdateOutcomes(Time.DeltaTime);
        _timeSinceLastUpdate += Time.DeltaTime;
        _timeSinceLastAdjustment += Time.DeltaTime;

        if (_timeSinceLastUpdate >= _updateInterval)
        {
            AnalyzeAndApply();
            _timeSinceLastUpdate -= _updateInterval;
        }
    }

    #region Player Profiling

    /// <summary> Score (0-1) of a play style. Styles are independent: several can be high at once. </summary>
    public float GetStyleScore(PlayerStyle style) => _profiler.GetScore(style);

    /// <summary> How much the score of a play style can be trusted (0-1): data available, time observed, stability. </summary>
    public float GetStyleConfidence(PlayerStyle style) => _profiler.GetConfidence(style);

    /// <summary> True when both the score and the confidence of the style are over their thresholds. </summary>
    public bool IsStyle(PlayerStyle style) => _profiler.IsStyle(style);

    /// <summary> The styles that count as the player's, best score first. </summary>
    public IReadOnlyList<PlayerStyle> DominantStyles => _profiler.DominantStyles;

    /// <summary> Raised when a style starts (true) or stops (false) counting as the player's style. </summary>
    public event System.Action<PlayerStyle, bool> OnStyleChanged
    {
        add => _profiler.StyleChanged += value;
        remove => _profiler.StyleChanged -= value;
    }

    private bool _warnedStyleClauses;

    // Style clauses are false while profiling is off, so rules that depend on them silently never fire: say it once.
    void WarnIfStyleClausesWithoutProfiling(OIDDAConfig config)
    {
        if (_isUseProfiling || _warnedStyleClauses || !ConfigUsesStyleClauses(config)) return;

        _warnedStyleClauses = true;
        Debug.LogWarning("[OIDDA] The config has rules with style conditions, but UseProfiling is off: those conditions are never met. Turn UseProfiling on in the OIDDA config.");
    }

    private bool _warnedNames, _warnedOperators;

    // A new metric, condition or value that is not filled in yet: it is left out, the rest works.
    void WarnIfNamesAreMissing(OIDDAConfig config)
    {
        if (_warnedNames) return;
        if (!(config.Metrics?.Any(m => m != null && string.IsNullOrEmpty(m.MetricName)) ?? false) &&
            !ConfigUses(config, c => c?.Clauses?.Any(x => x != null && string.IsNullOrEmpty(x.MetricName)) ?? false) &&
            !(config.Rules?.Any(r => r != null && r.Type != RuleType.None && (HasNoTarget(r) || (r.RuleExceptions?.Any(HasNoTarget) ?? false))) ?? false)) return;

        _warnedNames = true;
        Debug.LogWarning("[OIDDA] The config has metrics, conditions or rule values with no name of a variable: they are left out (a condition with no name is never met).");
    }

    static bool HasNoTarget(Rule rule) => rule?.Values?.Any(v => v != null && string.IsNullOrEmpty(v.TargetGlobal)) ?? false;

    // The score filter lets only Add, Multiply, Subtract and Set through. The values of an exception are not filtered.
    void WarnIfOperatorsNeverAct(OIDDAConfig config)
    {
        if (_warnedOperators || config.Rules == null) return;

        var names = config.Rules.Where(r => r != null && r.Type != RuleType.None && !r.IgnoreScoreFilter && (r.Values?.Any(v => v != null &&
            v.Operator is AdjustmentOperator.Divide or AdjustmentOperator.Toggle or AdjustmentOperator.Append) ?? false)).Select(r => $"'{r.RuleName}'").ToList();
        if (names.Count == 0) return;

        _warnedOperators = true;
        Debug.LogWarning($"[OIDDA] Divide, Toggle and Append never act in these rules: {string.Join(", ", names)}. Turn IgnoreScoreFilter on in the rule, and choose with Context when it acts.");
    }

    static bool HasStyleClauses(ConditionBase condition) => condition?.StyleClauses != null && condition.StyleClauses.Count > 0;

    static bool ConfigUsesStyleClauses(OIDDAConfig config) => ConfigUses(config, HasStyleClauses);

    private bool _warnedExperienceClauses;

    // Experience clauses are false while the Player Experience Model is off, as style clauses without profiling: say it once.
    void WarnIfExperienceClausesWithoutModel(OIDDAConfig config)
    {
        if (_isUseExperience || _warnedExperienceClauses || !ConfigUses(config, HasExperienceClauses)) return;

        _warnedExperienceClauses = true;
        Debug.LogWarning("[OIDDA] The config has rules with experience conditions, but UseExperienceModel is off: those conditions are never met. Turn UseExperienceModel on in the OIDDA config.");
    }

    static bool HasExperienceClauses(ConditionBase condition) => condition?.ExperienceClauses != null && condition.ExperienceClauses.Count > 0;

    static bool ConfigUses(OIDDAConfig config, System.Func<ConditionBase, bool> has)
    {
        if (config.Rules == null) return false;

        foreach (var rule in config.Rules)
        {
            if (rule == null || rule.Type == RuleType.None) continue;
            if (has(rule.Condition)) return true;
            if (rule.RuleExceptions == null) continue;

            foreach (var exception in rule.RuleExceptions)
                if (exception != null && has(exception.Condition)) return true;
        }

        return false;
    }

    void UpdateProfiler()
    {
        // GameplayGlobals.Values can be a marshalled copy: read it once per update.
        var values = _currentGlobal.Values;
        _profiler.Update(values, BuildProfileSignals(values));
    }

    ProfileSignals BuildProfileSignals(Dictionary<string, object> values)
    {
        if (!_profiler.Settings.UseDirectorSignalsForStruggling) return ProfileSignals.None;

        // The score is only evidence when at least one metric of it has a value; with none it would be a made-up 0.5.
        var metrics = Director.currentConfig?.Metrics;
        bool hasScore = MetricsAggregator.HasOverallKey(metrics, values);

        float score = hasScore ? MetricsAggregator.CalculateOverallScore(metrics, values) : 0f;
        if (!_isUseExperience || !_experience.IsReady)
            return new ProfileSignals(hasScore, score, HasEmotions, Director.StressLevel, Director.FatigueLevel);

        // Player Experience Model: Performance and Frustration replace the overall score as Struggling evidence.
        var experience = _experience.Current;
        return new ProfileSignals(hasScore, score, HasEmotions, Director.StressLevel, Director.FatigueLevel,
            true, experience.PerformanceConfidence > 0f, experience.Performance, experience.FrustrationConfidence > 0f, experience.Frustration);
    }

    #endregion

    #region Player Experience Model

    /// <summary>
    /// The latest snapshot of the Player Experience Model: six dimensions (0-100) with their confidence (0-1).
    /// Default (every field 0, IsActive false) while UseExperienceModel is off.
    /// </summary>
    public PlayerExperience Experience => _experience.Current;

    /// <summary> Value (0-100) of a dimension of the Player Experience Model. 0 with the model off and for Overall. </summary>
    public float GetExperience(ExperienceDimension dimension) => _experience.Current.Get(dimension);

    /// <summary> Confidence (0-1) of a dimension of the Player Experience Model. 0 with the model off and for Overall. </summary>
    public float GetExperienceConfidence(ExperienceDimension dimension) => _experience.Current.GetConfidence(dimension);

    /// <summary>
    /// Tells the Player Experience Model that the player failed (died, lost a fight, retried). Raises the frustration at the next update;
    /// every call counts, also several in one frame. Does nothing with the model off.
    /// </summary>
    public void ReportFailure(string reason = "")
    {
        if (!_isUseExperience) return;
        _experience.ReportFailure();

        if (DebugMode) Debug.Log($"[OIDDA] Experience: failure reported ({reason})");
    }

    /// <summary>
    /// Tells the Player Experience Model that the player succeeded (checkpoint, fight won). Lowers the frustration at the next update;
    /// every call counts, also several in one frame. Does nothing with the model off.
    /// </summary>
    public void ReportSuccess(string reason = "")
    {
        if (!_isUseExperience) return;
        _experience.ReportSuccess();

        if (DebugMode) Debug.Log($"[OIDDA] Experience: success reported ({reason})");
    }

    #region Skill estimate

    /// <summary>
    /// Tells the skill estimate that the player has just won or lost a challenge. Without a difficulty (0-100) the measured Difficulty is used;
    /// when there is none either, nothing is learned. Does nothing unless UseExperienceModel and UseSkillEstimate are on.
    /// </summary>
    public void ReportAttempt(bool success, float? difficulty = null) =>
        LogAttempt(_experience.ReportAttempt(success, difficulty), success ? "won" : "lost", "");

    /// <summary>
    /// Starts a challenge and remembers how hard the game is now. Starting again a challenge that is still open abandons the first one.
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

    private bool _warnedNoAttempts, _warnedNoDifficulty, _warnedSkillWithoutModel;
    private float _timeWithoutAttempts;

    /// <summary> Seconds of game without a single attempt after which the skill estimate says it has nothing to learn from. </summary>
    const float NoAttemptsWarningSeconds = 120f;

    void LogAttempt(PlayerExperienceModel.AttemptResult result, string what, string challengeId)
    {
        if (result == PlayerExperienceModel.AttemptResult.Off) return;
        string name = string.IsNullOrEmpty(challengeId) ? "" : $" '{challengeId}'";

        if (result == PlayerExperienceModel.AttemptResult.NoDifficulty && !_warnedNoDifficulty)
        {
            _warnedNoDifficulty = true;
            Debug.LogWarning($"[OIDDA] Skill: attempt{name} {what}, but there is no measured Difficulty and none was given, so nothing is learned from it. " +
                             "Add a metric with Dimension = Difficulty, or pass the difficulty to ReportAttempt. (Said once.)");
        }

        if (!DebugMode) return;
        if (result == PlayerExperienceModel.AttemptResult.NotOpen)
            Debug.LogWarning($"[OIDDA] Skill: attempt{name} {what}, but no such attempt is open (never started, already ended or cancelled): ignored");
        else if (result == PlayerExperienceModel.AttemptResult.Counted)
            Debug.Log($"[OIDDA] Skill: attempt{name} {what}, skill {_experience.Skill.Skill:F1} +/- {_experience.Skill.Uncertainty:F1} (confidence {_experience.Skill.Confidence:F2})");
    }

    // The estimate is on but the game never reports an attempt: say it once.
    void WarnIfNoAttempts(float deltaTime)
    {
        if (_warnedNoAttempts || !_experience.UsesSkill || _experience.AttemptsReceived > 0) return;

        _timeWithoutAttempts += deltaTime;
        if (_timeWithoutAttempts < NoAttemptsWarningSeconds) return;

        _warnedNoAttempts = true;
        Debug.LogWarning("[OIDDA] UseSkillEstimate is on, but the game has not reported any attempt: the challenge gap is still Difficulty - Performance. " +
                         "Call ORS.Instance.BeginAttempt and EndAttempt (or ReportAttempt): see Docs/SkillEstimate.md.");
    }

    void WarnIfSkillWithoutModel(OIDDAConfig config)
    {
        if (_isUseExperience || _warnedSkillWithoutModel || config.ExperienceSettings == null || !config.ExperienceSettings.UseSkillEstimate) return;

        _warnedSkillWithoutModel = true;
        Debug.LogWarning("[OIDDA] UseSkillEstimate is on, but UseExperienceModel is off: the skill is not estimated. Turn UseExperienceModel on in the OIDDA config.");
    }

    bool _warnedFlowLevel;

    void WarnIfFlowLevelWithoutSkill(OIDDAConfig config)
    {
        var settings = config.ExperienceSettings;
        if (_warnedFlowLevel || settings == null || !(settings.FlowLevelWeight > 0f) || _isUseExperience && settings.UseSkillEstimate) return;

        _warnedFlowLevel = true;
        Debug.LogWarning("[OIDDA] FlowLevelWeight is over 0, but the skill is not estimated: the flow keeps reading only the gap. Turn UseExperienceModel and UseSkillEstimate on in the OIDDA config.");
    }

    #endregion

    void UpdateExperience()
    {
        // GameplayGlobals.Values can be a marshalled copy: read it once per update.
        var values = _currentGlobal.Values;
        var metrics = Director.currentConfig?.Metrics;
        float coverage = MetricsAggregator.OverallCoverage(metrics, values);
        float score = coverage > 0f ? MetricsAggregator.CalculateOverallScore(metrics, values) : 0f;

        _experience.Update(values, new ExperienceSignals(coverage, score, HasEmotions,
            Director.StressLevel, Director.FatigueLevel, Director.EngagementLevel));
    }

    #endregion

    #region Forecasts

    private sealed class Forecast
    {
        public string Variable, Output;
        public ShortfallEstimator Estimator;
        public float Written = float.NaN;
    }

    private readonly List<Forecast> _forecasts = new();

    // The play segment goes from the first attempt opened to the last one closed, so a loss is counted once also when several are open.
    // Kept here: the skill estimate knows its attempts only while it is on.
    private readonly HashSet<string> _openAttempts = new();
    private bool _isUseSegments;
    private float _segmentTime, _segmentMaxSeconds;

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
        var values = _currentGlobal.Values;
        foreach (var f in config.Forecasts)
        {
            if (f == null) continue;
            if (string.IsNullOrEmpty(f.VariableName) || !values.ContainsKey(f.VariableName))
            {
                Debug.LogWarning($"[OIDDA] Forecast: the variable '{f.VariableName}' does not exist, so this forecast is left out.");
                continue;
            }

            var output = string.IsNullOrEmpty(f.OutputVariable) ? null : f.OutputVariable;
            if (output != null && (output == f.VariableName || !values.TryGetValue(output, out var current) || current is not float))
            {
                Debug.LogWarning($"[OIDDA] Forecast of '{f.VariableName}': the risk cannot be written in '{output}'. It must be another variable, of type Float, in the GameplayGlobals.");
                output = null;
            }

            _forecasts.Add(new Forecast
            {
                Variable = f.VariableName, Output = output,
                Estimator = new ShortfallEstimator(f.EmptyLevel, f.HorizonSeconds, f.HalfLifeSeconds, f.MinObservedSeconds,
                    _isUseSegments ? new PlaySegmentHistory(config.SegmentHistorySize, f.MinObservedSeconds) : null, config.SegmentPriorSeconds, config.UseAdaptiveSegmentHistory)
            });
        }
    }

    // NaN while the variable has no value.
    float LevelOf(Forecast f) => OIDDAValue.TryToFloat(_currentGlobal.GetValue(f.Variable), out var level) ? level : float.NaN;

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

        if (DebugMode)
            Debug.LogWarning($"[OIDDA] Forecast: a play segment was still open after {_segmentMaxSeconds:F0} seconds (SegmentMaxSeconds), so it was closed and is not kept. " +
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

    /// <summary>
    /// How likely (0-1) a resource of <c>OIDDAConfig.Forecasts</c> is to run out within its horizon. False, with a risk of 0, while it is not known:
    /// forecasts off, no forecast of that variable, or not watched long enough.
    /// </summary>
    public bool TryGetShortfallRisk(string variableName, out float risk)
    {
        foreach (var f in _forecasts)
        {
            if (f.Variable != variableName) continue;
            risk = f.Estimator.Risk;
            return f.Estimator.IsKnown;
        }

        risk = 0f;
        return false;
    }

    #endregion

    #region Director Agent Management

    public void AddDirectorIntensity(float amount, string reason = "")
    {
        if (!_isUseDirector) return;
        Director.AddIntensity(amount, reason);

        if (DebugMode) Debug.Log($"[Director] Intensity added: + {amount} ({reason})");
    }

    /// <summary> The player is in a fight now: see <see cref="DDEE.ReportCombat"/>. </summary>
    public void ReportCombat()
    {
        if (_isUseDirector) Director.ReportCombat();
    }

    public bool IsShouldSpawnEncounter => _isUseDirector ? Director.ShouldSpawnEncounter() : true;
    public bool IsInFlowState => _isUseDirector ? Director.IsInFlowState : false;
    public DirectorState DirectorState => Director.CurrentState;
    public float Intensity => Director.CurrentIntensity;
    public float PlayerStress => Director.StressLevel;
    public float PlayerFatigue => Director.FatigueLevel;

    #endregion

    #region ORS Agent Management

    public bool Connect(string AgentName)
    {
        if (!string.IsNullOrEmpty(AgentName) && _staticORSDB.TryGetValue(AgentName, out var agent))
        {
            agent.TotalORSAgentsConnected++;
            _staticORSDB[AgentName] = agent;
            return true; 
        }
        return false;
    }

    public bool Connect(string ID, IORSAgentD agentD) => _orsAgentDB.TryAdd(ID, agentD);

    public bool Disconnect(string AgentName)
    {
        // Never under zero: a disconnection too many would make the next connection count for nothing.
        if (!string.IsNullOrEmpty(AgentName) && _staticORSDB.TryGetValue(AgentName, out var agent) && agent.TotalORSAgentsConnected > 0)
        {
            agent.TotalORSAgentsConnected--;
            _staticORSDB[AgentName] = agent;
            return true;
        }
        return false;
    }

    public bool Disconnect(string ID, ORSType type) => !string.IsNullOrEmpty(ID) && _orsAgentDB.Remove(ID);

    public bool ORSIsConnected(string ID) => _orsAgentDB.ContainsKey(ID);

    public bool StaticORSIsConnected(string name) => _staticORSDB.TryGetValue(name, out var agent) && agent.ORSStatus is ORSStatus.Connected;

    // Each variable has its own clock (game time, so it does not depend on how many calls are made per frame).
    // The first value goes out immediately; later ones are limited to one write per delay, keeping the newest
    // value instead of dropping it.
    private void DelaySender(string name, object value)
    {
        var now = Time.GameTime;

        if (!_lastSendTime.TryGetValue(name, out var last) || now - last >= _delay)
        {
            _pendingSends.Remove(name);
            SendNow(name, value, now);
            return;
        }

        _pendingSends[name] = value;
    }

    // The engine keeps a vector as a Float or Double one: it is read as the type the game asks for, and written as the type the variable has.
    private T Read<T>(string name)
    {
        var value = _currentGlobal.GetValue(name);
        return value is T typed ? typed : OIDDAValue.VectorAs(value, typeof(T)) is T vector ? vector : default;
    }

    private void Write(string name, object value)
    {
        if (OIDDAValue.IsVector(value))
            value = OIDDAValue.VectorAs(value, _currentGlobal.GetValue(name)?.GetType()) ?? value;
        _currentGlobal.SetValue(name, value);
    }

    private void SendNow(string name, object value, float now)
    {
        _lastSendTime[name] = now;
        AnalyzeAndApply();
        Write(name, value);
    }

    private void FlushPendingSends()
    {
        if (_pendingSends.Count == 0) return;

        var now = Time.GameTime;
        _flushKeys.Clear();
        foreach (var pending in _pendingSends)
            if (now - _lastSendTime[pending.Key] >= _delay) _flushKeys.Add(pending.Key);

        foreach (var key in _flushKeys)
        {
            var value = _pendingSends[key];
            _pendingSends.Remove(key);
            SendNow(key, value, now);
        }
    }

    // Reads the real value at most once per delay; in between, the last valid value is returned (never default).
    private T DelayReceiver<T>(string name)
    {
        var now = Time.GameTime;

        if (_lastReceiveTime.TryGetValue(name, out var last) && now - last < _delay &&
            _receiveCache.TryGetValue(name, out var cached) && cached is T cachedValue)
            return cachedValue;

        var value = Read<T>(name);
        _receiveCache[name] = value;
        _lastReceiveTime[name] = now;
        return value;
    }

    public bool VerifyIsReceiver(string ID) => _orsAgentDB[ID].ORSType.CanReceive();

    public bool VerifyIsStaticReceiver(string Name) => _staticORSDB[Name].ORSType.CanReceive();

    public bool VerifyIsSender(string ID) => _orsAgentDB[ID].ORSType.CanSend();

    public bool VerifyIsStaticSender(string Name) => _staticORSDB[Name].ORSType.CanSend();

    public void SetGlobal(string name, object value)
    {
        if (!_currentGlobal) return;
        if (_delay != 0f) DelaySender(name, value);
        else Write(name, value);
    }

    public void SetStaticGlobal(string NameAgent, object value)
    {
        if (!_currentGlobal) return;
        var variable = _staticORSDB[NameAgent].GlobalVariable;

        if (_delay != 0f)
        {
            DelaySender(variable, value);
            return;
        }

        AnalyzeAndApply();
        Write(variable, value);
    }

    public void QuickSender(string name, object value)
    {
        if (!_currentGlobal) return;
        Write(name, value);
        AnalyzeAndApply();
    }

    /// <summary>
    /// Writes a value without triggering an analysis (internal use by rules and smoothing).
    /// </summary>
    internal void WriteGlobal(string name, object value)
    {
        if (_currentGlobal) Write(name, value);
    }

    public T GetGlobal<T>(string name) => !_currentGlobal ? default : (_delay != 0f) ? DelayReceiver<T>(name) : Read<T>(name);

    public T GetStaticGlobal<T>(string NameAgent) => GetGlobal<T>(_staticORSDB[NameAgent].GlobalVariable);

    public T QuickReceiver<T>(string name) => !_currentGlobal ? default : Read<T>(name);
    #endregion

    public override void OnUpdate()
    {
        OIDDAUpdate();
    }
}