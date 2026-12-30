using FlaxEngine;
using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Evidence the manager hands to the experience model besides the game variables: the overall score and the Director's own estimates.
/// </summary>
internal readonly struct ExperienceSignals
{
    /// <summary> Share (0-1) of the weight of the overall-score metrics that has a value (not null). 0: the score is not evidence. </summary>
    public readonly float OverallCoverage;
    /// <summary> Overall score, 0-1 (1 = too difficult). Meaningful only with <see cref="OverallCoverage"/> over 0. </summary>
    public readonly float OverallScore;
    /// <summary> True when the Director is on: the three values below are then its estimates (0-100). </summary>
    public readonly bool HasDirector;
    public readonly float Stress, Fatigue, Engagement;

    public ExperienceSignals(float overallCoverage, float overallScore, bool hasDirector, float stress, float fatigue, float engagement)
    {
        OverallCoverage = Mathf.Saturate(overallCoverage);
        OverallScore = overallScore;
        HasDirector = hasDirector;
        Stress = stress;
        Fatigue = fatigue;
        Engagement = engagement;
    }
}

/// <summary>
/// Player Experience Model: keeps six separate dimensions (Difficulty, Performance, Stress, Engagement, Fatigue, Frustration),
/// each 0-100 with a confidence 0-1, so the systems that read it do not depend on one aggregate score.
/// </summary>
/// <remarks>
/// A dimension can be measured (metrics with that <see cref="Metrics.Dimension"/>), estimated, or both; with both, each side counts
/// <see cref="ExperienceSettings.MeasuredWeight"/> (or its complement) times its confidence, and the confidence of the result is the
/// average of the two confidences with the same weights (never above the better one).
/// Confidence criterion: a measurement is worth the share of its metric weight that has a value (not null), 0-1. An estimate is a model,
/// not a measurement: it is worth at most <see cref="EstimateConfidence"/>, times the confidence of the data it is computed from.
/// Estimates: Performance from the overall score (times the overall coverage); Stress, Fatigue and Engagement from the Director
/// (its own model of the player); Frustration from its integrator (times the Performance confidence, or 1 once the game reported
/// failures or successes, which are facts). Difficulty is never estimated. Nothing available: neutral value, confidence 0.
/// Every smoothing and rate uses the real elapsed time. With the model off nothing runs and <see cref="Current"/> is the default snapshot.
/// </remarks>
public class PlayerExperienceModel
{
    /// <summary> What became of an attempt the game reported. </summary>
    internal enum AttemptResult
    {
        /// <summary> Taken: learned from, started or cancelled. </summary>
        Counted,
        /// <summary> The model or the skill estimate is off. </summary>
        Off,
        /// <summary> No explicit difficulty and none measured: nothing can be learned. </summary>
        NoDifficulty,
        /// <summary> No challenge with this id is open. </summary>
        NotOpen
    }

    /// <summary> Most an estimate can be trusted, with inputs fully trusted: half of a complete measurement, so an estimate never counts as one. </summary>
    internal const float EstimateConfidence = 0.5f;

    /// <summary> Share of the frustration recovery rate that applies while the performance is not over the threshold (or unknown). </summary>
    internal const float SlowRecoveryFactor = 0.3f;

    /// <summary> Value of a dimension with nothing to read: Difficulty and Performance are neutral, the others start from nothing. </summary>
    internal const float NeutralLevel = 50f;

    private struct Reading
    {
        public bool Has;
        public float Value, Confidence;
    }

    private ExperienceSettings _settings = new();
    private List<Metrics> _metrics;
    private bool _active;

    private float _accumulated;
    private bool _difficultySeeded, _performanceSeeded, _eventsSeen;
    private float _difficultyAverage, _performanceAverage, _frustration;
    private int _pendingFailures, _pendingSuccesses;
    private Reading _performanceMeasured;
    private PlayerExperience _current;
    private readonly SkillEstimator _skill = new();
    private int _attemptsReceived;

    /// <summary> True when the model is on. </summary>
    public bool IsActive => _active;

    public ExperienceSettings Settings => _settings;

    /// <summary> The latest snapshot. Default (every field 0, <c>IsActive</c> false) while the model is off or before its first update. </summary>
    public PlayerExperience Current => _current;

    /// <summary> True when the model is on and has a snapshot: only then do the Director and the DDA read it. </summary>
    internal bool IsReady => _active && _current.IsActive;

    /// <summary>
    /// Turns the model on or off and sets its metrics and settings. Nothing is lost when they are the same as before; otherwise it starts from scratch.
    /// </summary>
    public void Configure(bool active, List<Metrics> metrics, ExperienceSettings settings)
    {
        settings ??= new ExperienceSettings();
        if (active == _active && ReferenceEquals(metrics, _metrics) && ReferenceEquals(settings, _settings)) return;

        _active = active;
        _metrics = metrics;
        _settings = settings;
        Reset();
    }

    /// <summary>
    /// Forgets everything: smoothing, frustration, pending reports and the snapshot.
    /// </summary>
    public void Reset()
    {
        _accumulated = 0f;
        _difficultySeeded = _performanceSeeded = _eventsSeen = false;
        _difficultyAverage = _performanceAverage = _frustration = 0f;
        _pendingFailures = _pendingSuccesses = 0;
        _performanceMeasured = default;
        _current = default;
        _attemptsReceived = 0;
        _skill.Configure(_settings.SkillScale, _settings.SkillInitialUncertainty, _settings.SkillUncertaintyGrowth);
    }

    /// <summary> True when the model is on and estimates the skill of the player. </summary>
    internal bool UsesSkill => _active && _settings.UseSkillEstimate;

    /// <summary> Skill of the player, learned from the attempts. It learns only while <see cref="ExperienceSettings.UseSkillEstimate"/> is on. </summary>
    internal SkillEstimator Skill => _skill;

    /// <summary> Attempts started or reported since the last reset, also those the estimate could not learn from. </summary>
    internal int AttemptsReceived => _attemptsReceived;

    // The Difficulty a challenge is played at: only a measured one counts. NaN when there is none.
    private float MeasuredDifficulty => _current.IsActive && _current.DifficultyConfidence > 0f ? _current.Difficulty : float.NaN;

    /// <summary>
    /// One attempt at a challenge that has just ended. Without an explicit difficulty the measured one is used.
    /// </summary>
    internal AttemptResult ReportAttempt(bool success, float? difficulty)
    {
        if (!UsesSkill) return AttemptResult.Off;
        _attemptsReceived++;
        return _skill.AddAttempt(success, difficulty ?? MeasuredDifficulty) ? AttemptResult.Counted : AttemptResult.NoDifficulty;
    }

    /// <summary> Starts a challenge: its difficulty is the one measured now. </summary>
    internal AttemptResult BeginAttempt(string challengeId)
    {
        if (!UsesSkill) return AttemptResult.Off;
        _attemptsReceived++;
        float difficulty = MeasuredDifficulty;
        _skill.BeginAttempt(challengeId, difficulty);
        return float.IsNaN(difficulty) ? AttemptResult.NoDifficulty : AttemptResult.Counted;
    }

    /// <summary> Ends a challenge: the skill learns from it, once, with the difficulty it started with. </summary>
    internal AttemptResult EndAttempt(string challengeId, bool success)
    {
        if (!UsesSkill) return AttemptResult.Off;
        if (_skill.EndAttempt(challengeId, success, out bool wasOpen)) return AttemptResult.Counted;
        return wasOpen ? AttemptResult.NoDifficulty : AttemptResult.NotOpen;
    }

    /// <summary> Abandons a challenge: it does not count. </summary>
    internal AttemptResult CancelAttempt(string challengeId)
    {
        if (!UsesSkill) return AttemptResult.Off;
        return _skill.CancelAttempt(challengeId) ? AttemptResult.Counted : AttemptResult.NotOpen;
    }

    // How much the challenge gap reads the skill instead of the Performance (0-1). A skill says nothing about the gap while the difficulty is not measured.
    private float SkillShare(bool difficultyMeasured) => UsesSkill && difficultyMeasured ? _skill.Confidence : 0f;

    // Difficulty - Performance, moved toward Difficulty - Skill as much as the skill can be trusted. The one place where the gap is made.
    private float Gap(float difficulty, bool difficultyMeasured, float performance)
    {
        float share = SkillShare(difficultyMeasured);
        return share > 0f ? difficulty - Mathf.Lerp(performance, _skill.Skill, share) : difficulty - performance;
    }

    /// <summary>
    /// What the flow is multiplied by for the level of the game (0-1): 1 - FlowLevelWeight x skill confidence x max(0, 1 - L / FlowLevelReference), with L the mean of
    /// Difficulty and of the skill the gap was made with. Exactly 1 with the option off, or while the skill or the difficulty is not known: a low Performance is not a low skill.
    /// </summary>
    internal float FlowLevelFactor
    {
        get
        {
            float weight = Mathf.Saturate(_settings.FlowLevelWeight);
            if (!(weight > 0f) || !UsesSkill || !_current.IsActive || _current.DifficultyConfidence <= 0f) return 1f;

            float level = _current.Difficulty - _current.ChallengeGap * 0.5f; // (D + skill) / 2, since the gap is D - skill
            float low = Mathf.Saturate(1f - level / Math.Max(1f, _settings.FlowLevelReference));
            return 1f - weight * _current.SkillConfidence * low;
        }
    }

    /// <summary>
    /// Counts a failure reported by the game. Every report counts, also several in the same frame: they are applied at the next update.
    /// Ignored while the model is off.
    /// </summary>
    public void ReportFailure()
    {
        if (_active && _pendingFailures < int.MaxValue) _pendingFailures++;
    }

    /// <summary>
    /// Counts a success reported by the game. Every report counts, also several in the same frame: they are applied at the next update.
    /// Ignored while the model is off.
    /// </summary>
    public void ReportSuccess()
    {
        if (_active && _pendingSuccesses < int.MaxValue) _pendingSuccesses++;
    }

    /// <summary>
    /// Adds the frame time and tells whether an update is due. Cheap, so it can run every frame: the caller reads the
    /// game variables (which may be a copy) only when it returns true. Always false while the model is off.
    /// </summary>
    public bool ShouldUpdate(float deltaTime)
    {
        if (!_active) return false;
        if (deltaTime > 0f) _accumulated += deltaTime;
        return _accumulated >= Math.Max(0f, _settings.UpdateInterval);
    }

    /// <summary>
    /// Updates every dimension with the time added by <see cref="ShouldUpdate"/>. Call it when that returned true.
    /// </summary>
    internal void Update(Dictionary<string, object> values, in ExperienceSignals signals)
    {
        if (!_active) return;

        float elapsed = _accumulated;
        _accumulated = 0f;

        float measuredWeight = Mathf.Saturate(_settings.MeasuredWeight);

        // Difficulty: measured only, smoothed. Neutral and untrusted while no metric has a value.
        var difficulty = Read(values, ExperienceDimension.Difficulty);
        difficulty = Smooth(difficulty, ref _difficultyAverage, ref _difficultySeeded, elapsed, _settings.DifficultySmoothingSeconds);

        // Performance: measured (smoothed) and estimated from the overall score (1 = too difficult, so 0 performance).
        var performance = Read(values, ExperienceDimension.Performance);
        performance = Smooth(performance, ref _performanceAverage, ref _performanceSeeded, elapsed, _settings.PerformanceSmoothingSeconds);
        _performanceMeasured = performance;
        performance = Blend(performance, ScoreEstimate(signals.OverallCoverage, signals.OverallScore), measuredWeight);

        var stress = Blend(Read(values, ExperienceDimension.Stress), Estimate(signals.HasDirector, signals.Stress), measuredWeight);
        var fatigue = Blend(Read(values, ExperienceDimension.Fatigue), Estimate(signals.HasDirector, signals.Fatigue), measuredWeight);
        var engagement = Blend(Read(values, ExperienceDimension.Engagement), Estimate(signals.HasDirector, signals.Engagement), measuredWeight);

        UpdateFrustration(performance, elapsed);
        // The integrator is an estimate: at most EstimateConfidence, times what it rests on (the performance, or reported events, which are facts).
        var frustrationEstimate = new Reading
        {
            Has = performance.Has || _eventsSeen,
            Value = _frustration,
            Confidence = EstimateConfidence * Math.Max(performance.Has ? performance.Confidence : 0f, _eventsSeen ? 1f : 0f)
        };
        var frustration = Blend(Read(values, ExperienceDimension.Frustration), frustrationEstimate, measuredWeight);

        bool usesSkill = UsesSkill;
        if (usesSkill) _skill.Advance(elapsed);

        _current = new PlayerExperience(
            Level(difficulty, NeutralLevel), Trust(difficulty),
            Level(performance, NeutralLevel), Trust(performance),
            Level(stress, 0f), Trust(stress),
            Level(engagement, 0f), Trust(engagement),
            Level(fatigue, 0f), Trust(fatigue),
            Level(frustration, 0f), Trust(frustration),
            Gap(Level(difficulty, NeutralLevel), Trust(difficulty) > 0f, Level(performance, NeutralLevel)),
            usesSkill ? _skill.Skill : 0f, usesSkill ? _skill.Confidence : 0f);
    }

    /// <summary>
    /// Stress load (-1..1) for the Director: clamp(G / 50, -1, 1), with G = Difficulty - Performance. Performance is rebuilt with the
    /// overall score of this frame (its measured part and Difficulty come from the last update), so with neither Difficulty nor
    /// Performance measured the load is exactly the legacy one, (score - 0.5) x 2. Nothing known: 0.
    /// With the skill estimate on, G moves toward Difficulty - Skill as much as the skill can be trusted (see <see cref="Gap"/>).
    /// </summary>
    internal float StressLoad(float overallCoverage, float overallScore)
    {
        bool difficultyMeasured = _current.IsActive && _current.DifficultyConfidence > 0f;

        if (!difficultyMeasured && !_performanceMeasured.Has)
            return overallCoverage > 0f ? (overallScore - 0.5f) * 2f : 0f;

        var performance = Blend(_performanceMeasured, ScoreEstimate(overallCoverage, overallScore), Mathf.Saturate(_settings.MeasuredWeight));
        float difficulty = difficultyMeasured ? _current.Difficulty : NeutralLevel;
        float gap = Gap(difficulty, difficultyMeasured, Level(performance, NeutralLevel));
        return Mathf.Clamp(gap / 50f, -1f, 1f);
    }

    /// <summary>
    /// Adjustment need N for the DDA, 0 (make it harder) .. 1 (make it easier), the same convention as the overall score.
    /// N of the model = 0.5 + 0.5 x clamp(GapWeight x clamp(G/50, -1, 1) + FrustrationWeight x Fr/100
    /// + StressWeight x max(0, S - 70)/30 - BoredomWeight x Boredom, -1, 1), Boredom = max(0, -G/100) x (1 - E/100).
    /// The gap term is <see cref="StressLoad"/>, so with neither Difficulty nor Performance measured it is exactly (score - 0.5) x 2.
    /// Then N = lerp(overall score, N of the model, C): C is the confidence of the terms, averaged with their weights
    /// (gap: the Performance confidence, and the lower of Difficulty and Performance once Difficulty is measured; boredom: the lower of
    /// the gap and the Engagement; the others their own dimension). Uncertain data pull N back toward the overall score.
    /// </summary>
    internal float AdjustmentNeed(float overallCoverage, float overallScore, out float confidence)
    {
        confidence = 0f;
        if (!IsReady) return overallScore;

        var e = _current;
        var performance = Blend(_performanceMeasured, ScoreEstimate(overallCoverage, overallScore), Mathf.Saturate(_settings.MeasuredWeight));
        bool difficultyMeasured = e.DifficultyConfidence > 0f;
        float performanceConfidence = performance.Has ? performance.Confidence : 0f;
        // The gap rests on the Performance and on the skill, each for its share.
        float skillShare = SkillShare(difficultyMeasured);
        if (skillShare > 0f) performanceConfidence = Mathf.Lerp(performanceConfidence, _skill.Confidence, skillShare);
        float gapConfidence = difficultyMeasured ? Math.Min(e.DifficultyConfidence, performanceConfidence) : performanceConfidence;
        float gap = Gap(difficultyMeasured ? e.Difficulty : NeutralLevel, difficultyMeasured, Level(performance, NeutralLevel));

        float gapWeight = Math.Max(0f, _settings.GapWeight), frustrationWeight = Math.Max(0f, _settings.FrustrationWeight);
        float stressWeight = Math.Max(0f, _settings.StressWeight), boredomWeight = Math.Max(0f, _settings.BoredomWeight);

        float boredom = Math.Max(0f, -gap / 100f) * (1f - Mathf.Saturate(e.Engagement / 100f));
        float sum = gapWeight * StressLoad(overallCoverage, overallScore)
                    + frustrationWeight * Mathf.Saturate(e.Frustration / 100f)
                    + stressWeight * Mathf.Saturate((e.Stress - 70f) / 30f)
                    - boredomWeight * boredom;
        float modelNeed = 0.5f + 0.5f * Mathf.Clamp(sum, -1f, 1f);

        float totalWeight = gapWeight + frustrationWeight + stressWeight + boredomWeight;
        if (totalWeight > 0f)
        {
            confidence = Mathf.Saturate((gapWeight * gapConfidence + frustrationWeight * e.FrustrationConfidence
                                         + stressWeight * e.StressConfidence + boredomWeight * Math.Min(gapConfidence, e.EngagementConfidence)) / totalWeight);
        }

        return Mathf.Lerp(overallScore, modelNeed, confidence);
    }

    // dFr/dt = rise x shortfall - recovery x success, then the reported events, once each.
    private void UpdateFrustration(in Reading performance, float elapsed)
    {
        float threshold = Math.Max(1f, _settings.FrustrationPerformanceThreshold);
        float rise = 0f, recovery = SlowRecoveryFactor;

        if (performance.Has)
        {
            rise = Math.Max(0f, (threshold - performance.Value) / threshold);
            if (performance.Value > threshold) recovery = 1f;
        }

        float change = (Math.Max(0f, _settings.FrustrationRiseRate) * rise - Math.Max(0f, _settings.FrustrationRecoveryRate) * recovery) * elapsed;

        if (_pendingFailures > 0 || _pendingSuccesses > 0)
        {
            change += _pendingFailures * Math.Max(0f, _settings.FrustrationPerFailure) - _pendingSuccesses * Math.Max(0f, _settings.FrustrationPerSuccess);
            _pendingFailures = _pendingSuccesses = 0;
            _eventsSeen = true;
        }

        _frustration = Clamp100(_frustration + change);
    }

    // Weighted mean (0-100) of the metrics of a dimension that have a value; confidence = share of their weight that has one.
    private Reading Read(Dictionary<string, object> values, ExperienceDimension dimension)
    {
        var reading = new Reading();
        if (_metrics == null || values == null) return reading;

        float totalWeight = 0f, usedWeight = 0f, sum = 0f;
        foreach (var metric in _metrics)
        {
            if (metric == null || metric.Dimension != dimension || string.IsNullOrEmpty(metric.MetricName)) continue;

            float weight = metric.Weight > 0f ? metric.Weight : 0f;
            if (weight <= 0f) continue;

            totalWeight += weight;

            // A missing or null value is no data (the overall score counts a null as "difficult": here it is not evidence).
            if (!values.TryGetValue(metric.MetricName, out var value) || value == null) continue;

            usedWeight += weight;
            sum += weight * metric.CalculateScore(value);
        }

        if (usedWeight <= 0f) return reading;

        reading.Has = true;
        reading.Value = Clamp100(sum / usedWeight * 100f);
        reading.Confidence = Mathf.Saturate(usedWeight / totalWeight);
        return reading;
    }

    private static Reading Estimate(bool has, float value) => has
        ? new Reading { Has = true, Value = Clamp100(value), Confidence = EstimateConfidence }
        : default;

    // Performance from the overall score (1 = too difficult, so 0 performance), trusted as much as the score has real data.
    private static Reading ScoreEstimate(float coverage, float overallScore) => coverage > 0f
        ? new Reading { Has = true, Value = Clamp100((1f - Mathf.Saturate(overallScore)) * 100f), Confidence = EstimateConfidence * Mathf.Saturate(coverage) }
        : default;

    // Exponential moving average with the real elapsed time. A reading after a gap without data starts the average again.
    private static Reading Smooth(Reading reading, ref float average, ref bool seeded, float elapsed, float seconds)
    {
        if (!reading.Has)
        {
            seeded = false;
            return reading;
        }

        if (!seeded || seconds <= 0f)
        {
            average = reading.Value;
            seeded = true;
        }
        else
        {
            float alpha = 1f - (float)Math.Exp(-Math.Max(0f, elapsed) / seconds);
            average += (reading.Value - average) * alpha;
        }

        reading.Value = Clamp100(average);
        return reading;
    }

    // Each side counts its share times its confidence, so a poorly covered measurement or a weak estimate pulls less.
    private static Reading Blend(in Reading measured, in Reading estimated, float measuredWeight)
    {
        if (!measured.Has) return estimated;
        if (!estimated.Has) return measured;

        float wm = measuredWeight * measured.Confidence;
        float we = (1f - measuredWeight) * estimated.Confidence;
        float total = wm + we;
        if (total <= 0f) return measuredWeight >= 0.5f ? measured : estimated;

        return new Reading
        {
            Has = true,
            Value = Clamp100((wm * measured.Value + we * estimated.Value) / total),
            Confidence = Mathf.Saturate((wm * measured.Confidence + we * estimated.Confidence) / total)
        };
    }

    private static float Level(in Reading reading, float neutral) => reading.Has ? reading.Value : neutral;

    private static float Trust(in Reading reading) => reading.Has ? reading.Confidence : 0f;

    private static float Clamp100(float value) => float.IsNaN(value) ? 0f : Mathf.Clamp(value, 0f, 100f);
}
