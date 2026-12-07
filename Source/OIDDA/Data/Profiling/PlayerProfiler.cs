using FlaxEngine;
using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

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
/// Rule-based player profiling. Each style gets a score (0-1) from its <see cref="ProfileRule"/>s and a confidence (0-1).
/// Styles are independent: a player can be Aggressive and Strategic at once.
/// </summary>
/// <remarks>
/// Score: weighted mean of the normalised rule readings (rules without data are left out), smoothed with an exponential
/// moving average. Confidence: coverage x warm-up x stability. Adaptive has no rules: it grows with how often the leading
/// style changes. The class has no engine dependency beyond the vector types, so it can be tested on its own.
/// </remarks>
public class PlayerProfiler
{
    private const int StyleCount = 7;
    private const int RuledStyleCount = 6;           // every style but Adaptive
    private const PlayerStyle Adaptive = PlayerStyle.Adaptive;

    // Weights of the implicit Struggling evidence (UseDirectorSignalsForStruggling).
    internal const float SignalScoreWeight = 0.4f, SignalStressWeight = 0.4f, SignalFatigueWeight = 0.2f;

    // A new leader must beat the old one by this much, so a near tie does not count as a change of style.
    internal const float LeaderMargin = 0.05f;

    private sealed class RuleState
    {
        public bool HasBaseline, HasRate;
        public float Baseline, BaselineTime, Rate;
    }

    private sealed class StyleState
    {
        public bool Seeded;
        public float Score, Confidence, Deviation, Observed;
    }

    private List<ProfileRule> _rules;
    private PlayerProfilerSettings _settings = new();
    private RuleState[] _ruleStates = Array.Empty<RuleState>();

    private readonly StyleState[] _styles = new StyleState[StyleCount];
    private readonly bool[] _active = new bool[StyleCount];
    private readonly List<PlayerStyle> _dominant = new(StyleCount);
    private readonly List<float> _switchTimes = new();

    private float _time, _accumulated;
    private int _leader = -1;
    private float _firstLeaderTime;

    /// <summary>
    /// Raised when a style starts or stops counting as the player's style (score and confidence over their thresholds).
    /// The bool is true when the style became active.
    /// </summary>
    public event Action<PlayerStyle, bool> StyleChanged;

    public PlayerProfiler()
    {
        for (int i = 0; i < StyleCount; i++) _styles[i] = new StyleState();
    }

    public PlayerProfilerSettings Settings => _settings;

    /// <summary> Styles that count as the player's, best score first. The list is reused: copy it to keep it. </summary>
    public IReadOnlyList<PlayerStyle> DominantStyles => _dominant;

    public float GetScore(PlayerStyle style) => InRange(style) ? _styles[(int)style].Score : 0f;

    public float GetConfidence(PlayerStyle style) => InRange(style) ? _styles[(int)style].Confidence : 0f;

    public bool IsStyle(PlayerStyle style)
    {
        if (!InRange(style)) return false;
        var state = _styles[(int)style];
        return state.Score >= _settings.StyleThreshold && state.Confidence >= _settings.ConfidenceThreshold;
    }

    /// <summary>
    /// Sets the rules and settings. Nothing is lost when they are the same objects as before; new ones start from scratch.
    /// </summary>
    public void Configure(List<ProfileRule> rules, PlayerProfilerSettings settings)
    {
        settings ??= new PlayerProfilerSettings();
        if (ReferenceEquals(rules, _rules) && ReferenceEquals(settings, _settings)) return;

        _rules = rules;
        _settings = settings;
        Reset();
    }

    /// <summary>
    /// Forgets everything that was learned. The subscribers of <see cref="StyleChanged"/> are kept, and no event is raised.
    /// </summary>
    public void Reset()
    {
        _time = _accumulated = 0f;
        _leader = -1;
        _firstLeaderTime = 0f;
        _switchTimes.Clear();
        _dominant.Clear();

        for (int i = 0; i < StyleCount; i++)
        {
            _styles[i] = new StyleState();
            _active[i] = false;
        }

        int count = _rules?.Count ?? 0;
        _ruleStates = new RuleState[count];
        for (int i = 0; i < count; i++) _ruleStates[i] = new RuleState();
    }

    /// <summary>
    /// Adds the frame time and tells whether an update is due. Cheap, so it can run every frame: the caller reads the
    /// game variables (which may be a copy) only when it returns true.
    /// </summary>
    public bool ShouldUpdate(float deltaTime)
    {
        if (deltaTime > 0f) _accumulated += deltaTime;
        return _accumulated >= Math.Max(0f, _settings.UpdateInterval);
    }

    /// <summary>
    /// Evaluates every style with the current values. Call it when <see cref="ShouldUpdate"/> returned true.
    /// </summary>
    public void Update(Dictionary<string, object> values, ProfileSignals signals)
    {
        float elapsed = _accumulated;
        _accumulated = 0f;
        _time += elapsed;

        EnsureRuleStates();

        float alpha = Alpha(elapsed);

        for (int s = 0; s < RuledStyleCount; s++)
            UpdateRuledStyle((PlayerStyle)s, values, signals, elapsed, alpha);

        UpdateLeader();
        UpdateAdaptive(elapsed, alpha);
        RefreshDominantAndEvents();
    }

    private void UpdateRuledStyle(PlayerStyle style, Dictionary<string, object> values, ProfileSignals signals, float elapsed, float alpha)
    {
        float totalWeight = 0f, usedWeight = 0f, weightedSum = 0f;

        if (_rules != null)
        {
            for (int i = 0; i < _rules.Count; i++)
            {
                var rule = _rules[i];
                if (rule == null || rule.Style != style || string.IsNullOrEmpty(rule.VariableName)) continue;

                float weight = rule.Weight > 0f ? rule.Weight : 0f;
                if (weight <= 0f) continue;

                totalWeight += weight;
                if (!TryReadRule(i, rule, values, out float reading)) continue;

                usedWeight += weight;
                weightedSum += weight * reading;
            }
        }

        if (style == PlayerStyle.Struggling && _settings.UseDirectorSignalsForStruggling)
        {
            totalWeight += SignalScoreWeight + SignalStressWeight + SignalFatigueWeight;

            if (signals.HasOverallScore)
            {
                usedWeight += SignalScoreWeight;
                weightedSum += SignalScoreWeight * Saturate(signals.OverallScore);
            }
            if (signals.HasDirector)
            {
                usedWeight += SignalStressWeight + SignalFatigueWeight;
                weightedSum += SignalStressWeight * Saturate(signals.Stress / 100f)
                             + SignalFatigueWeight * Saturate(signals.Fatigue / 100f);
            }
        }

        var state = _styles[(int)style];

        if (usedWeight <= 0f)
        {
            // No evidence this time: keep the last score, but nothing supports it.
            state.Confidence = 0f;
            return;
        }

        float raw = weightedSum / usedWeight;
        Feed(state, raw, elapsed, alpha);

        float coverage = usedWeight / totalWeight;
        state.Confidence = coverage * WarmUp(state, _settings.MinObservationSeconds) * Stability(state);
    }

    // The first reading seeds the score (the confidence carries the doubt); later ones move it by the moving average.
    private static void Feed(StyleState state, float raw, float elapsed, float alpha)
    {
        state.Observed += elapsed;

        if (!state.Seeded)
        {
            state.Seeded = true;
            state.Score = raw;
            state.Deviation = 0f;
            return;
        }

        float distance = raw - state.Score;
        state.Deviation += alpha * (Math.Abs(distance) - state.Deviation);
        state.Score += alpha * distance;
    }

    private static float WarmUp(StyleState state, float minObservation) =>
        minObservation <= 0f ? 1f : Saturate(state.Observed / minObservation);

    // A reading that keeps jumping between 0 and 1 stays about 0.5 away from the score: stability 0.
    private static float Stability(StyleState state) => Saturate(1f - 2f * state.Deviation);

    private void UpdateLeader()
    {
        int best = -1;
        float bestScore = -1f;

        for (int s = 0; s < RuledStyleCount; s++)
        {
            var state = _styles[s];
            if (state.Confidence < _settings.ConfidenceThreshold || state.Score <= bestScore) continue;
            best = s;
            bestScore = state.Score;
        }

        if (best < 0) return;

        if (_leader < 0)
        {
            _leader = best;
            _firstLeaderTime = _time;
            return;
        }

        if (best == _leader) return;

        var current = _styles[_leader];
        bool currentQualifies = current.Confidence >= _settings.ConfidenceThreshold;
        if (currentQualifies && bestScore <= current.Score + LeaderMargin) return;

        _leader = best;
        _switchTimes.Add(_time);
    }

    private void UpdateAdaptive(float elapsed, float alpha)
    {
        var state = _styles[(int)Adaptive];
        if (_leader < 0) { state.Confidence = 0f; return; }

        float window = Math.Max(1f, _settings.AdaptiveWindowSeconds);
        while (_switchTimes.Count > 0 && _time - _switchTimes[0] > window) _switchTimes.RemoveAt(0);

        float full = Math.Max(1, _settings.AdaptiveFullSwitches);
        float raw = Saturate(_switchTimes.Count / full);

        Feed(state, raw, elapsed, alpha);
        state.Confidence = Saturate((_time - _firstLeaderTime) / window);
    }

    private void RefreshDominantAndEvents()
    {
        _dominant.Clear();

        for (int s = 0; s < StyleCount; s++)
        {
            var style = (PlayerStyle)s;
            bool now = IsStyle(style);

            if (now)
            {
                // Insertion by score keeps the list sorted without allocating.
                int at = _dominant.Count;
                while (at > 0 && _styles[(int)_dominant[at - 1]].Score < _styles[s].Score) at--;
                _dominant.Insert(at, style);
            }

            if (now != _active[s])
            {
                _active[s] = now;
                StyleChanged?.Invoke(style, now);
            }
        }
    }

    // Rules added or removed while playing: keep the per-rule state the same size as the list.
    private void EnsureRuleStates()
    {
        int count = _rules?.Count ?? 0;
        if (_ruleStates.Length == count) return;

        var states = new RuleState[count];
        for (int i = 0; i < count; i++) states[i] = i < _ruleStates.Length ? _ruleStates[i] : new RuleState();
        _ruleStates = states;
    }

    private bool TryReadRule(int index, ProfileRule rule, Dictionary<string, object> values, out float normalized)
    {
        normalized = 0f;
        if (values == null) return false;

        switch (rule.Mode)
        {
            case ProfileReadMode.Ratio:
            {
                if (string.IsNullOrEmpty(rule.DenominatorName)) return false;
                if (!TryGetNumber(values, rule.VariableName, out float numerator)) return false;
                if (!TryGetNumber(values, rule.DenominatorName, out float denominator) || denominator <= 0f) return false;

                normalized = rule.Normalize(numerator / denominator);
                return true;
            }

            case ProfileReadMode.RatePerMinute:
            {
                if (!TryGetNumber(values, rule.VariableName, out float current)) return false;

                var state = _ruleStates[index];
                if (!state.HasBaseline)
                {
                    state.HasBaseline = true;
                    state.Baseline = current;
                    state.BaselineTime = _time;
                }
                else
                {
                    float span = _time - state.BaselineTime;
                    if (current < state.Baseline)
                    {
                        // The counter went back (new level, new run): measure again from here.
                        state.Baseline = current;
                        state.BaselineTime = _time;
                    }
                    else if (span >= Math.Max(0.01f, _settings.RateWindowSeconds))
                    {
                        state.Rate = (current - state.Baseline) / span * 60f;
                        state.HasRate = true;
                        state.Baseline = current;
                        state.BaselineTime = _time;
                    }
                }

                if (!state.HasRate) return false;
                normalized = rule.Normalize(state.Rate);
                return true;
            }

            default:
            {
                if (!TryGetNumber(values, rule.VariableName, out float reading)) return false;
                normalized = rule.Normalize(reading);
                return true;
            }
        }
    }

    private static bool TryGetNumber(Dictionary<string, object> values, string name, out float number)
    {
        number = 0f;
        return !string.IsNullOrEmpty(name) && values.TryGetValue(name, out var raw) && TryToFloat(raw, out number);
    }

    // Same numbers as MetricBase.ConvertToFloat for the types a statistic can sensibly be. Profiling reads counters and
    // measures, so the exotic types (Color, Transform...) are not read: such a rule simply has no data.
    private static bool TryToFloat(object value, out float number)
    {
        switch (value)
        {
            case float f: number = f; break;
            case int i: number = i; break;
            case bool b: number = b ? 1f : 0f; break;
            case Vector2 v2: number = (float)v2.Length; break;
            case Vector3 v3: number = (float)v3.Length; break;
            case Vector4 v4: number = (float)v4.Length; break;
            default: number = 0f; return false;
        }

        return !float.IsNaN(number) && !float.IsInfinity(number);
    }

    // Weight of a new reading after "elapsed" seconds, for a half-life: after one half-life the score covers half the distance.
    private float Alpha(float elapsed)
    {
        float halfLife = _settings.HalfLifeSeconds;
        if (halfLife <= 0f) return 1f;
        if (elapsed <= 0f) return 0f;
        return 1f - (float)Math.Pow(0.5, elapsed / halfLife);
    }

    private static bool InRange(PlayerStyle style) => (int)style >= 0 && (int)style < StyleCount;

    private static float Saturate(float value) => value < 0f ? 0f : value > 1f ? 1f : value;
}
