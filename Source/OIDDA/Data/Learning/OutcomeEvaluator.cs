using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Judges what each DDA decision caused. After a decision it watches the base score (and the outcome variables) for a
/// window of time, then compares the second half of the window with the situation at the decision.
/// It only judges: nothing here changes the game. It does not know the manager, so it can be reused for another player.
/// </summary>
public class OutcomeEvaluator
{
    /// <summary> Seconds between two samples. The owner calls <see cref="Sample"/> at this rate while <see cref="PendingCount"/> is above 0. </summary>
    public const float SampleIntervalSeconds = 1f;

    /// <summary> Weight of a verdict whose window was cut short by a newer decision. </summary>
    public const float PartialWeight = 0.5f;

    const int MaxPending = 32;
    const int ExtraSamples = 8;

    sealed class Pending
    {
        public DecisionRecord Record;
        public float Start;
        public float[] VarsBefore;
        public PreWindow Pre;
    }

    float _window = 30f, _minChange = 0.05f, _fullChange = 0.25f;
    AttributionOptions _attribution;
    readonly BaselineTracker _baseline = new();
    OutcomeDirection[] _directions = Array.Empty<OutcomeDirection>();
    float[] _weights = Array.Empty<float>();
    int _varCount;

    // Samples: a ring of (time, base score, outcome variables). A missing variable is NaN.
    float[] _times = new float[1], _scores = new float[1], _vars = Array.Empty<float>();
    int _sampleStart, _sampleCount;

    readonly List<Pending> _pending = new();
    readonly List<DecisionEvaluation> _results = new();
    float[] _sumVars = Array.Empty<float>();
    int[] _countVars = Array.Empty<int>();

    /// <summary> Decisions that could not be judged (no sample in their window, or too many waiting). </summary>
    public int Discarded { get; private set; }

    /// <summary> Decisions still being watched. </summary>
    public int PendingCount => _pending.Count;

    /// <summary> Seconds a decision is watched. </summary>
    public float WindowSeconds => _window;

    /// <summary>
    /// True when the attribution needs the score all the time, not only while a decision is being watched: the owner then calls
    /// <see cref="Sample"/> every <see cref="SampleIntervalSeconds"/> whatever <see cref="PendingCount"/> is.
    /// </summary>
    public bool ContinuousSampling => _attribution.Enabled;

    /// <summary>
    /// Sets the rules of the judgement and forgets everything that was waiting.
    /// </summary>
    /// <param name="windowSeconds">Seconds a decision is watched (at least 5).</param>
    /// <param name="minChange">Change of the base score, in score units, under which the situation counts as unchanged.</param>
    /// <param name="fullChange">Change of the base score that counts as a complete success (never under <paramref name="minChange"/>).</param>
    /// <param name="directions">For each outcome variable, which way is better (null for none).</param>
    /// <param name="weights">For each outcome variable, its weight against the score, which weighs 1 (same length as <paramref name="directions"/>).</param>
    /// <param name="attribution">How to judge against what the score would have done anyway (default: off).</param>
    public void Configure(float windowSeconds, float minChange, float fullChange, OutcomeDirection[] directions = null, float[] weights = null,
        AttributionOptions attribution = default)
    {
        _attribution = attribution;
        if (attribution.Enabled) _baseline.Configure(attribution.PreWindowSeconds, attribution.LevelHalfLifeSeconds);

        _window = Math.Max(5f, windowSeconds);
        _minChange = Math.Max(0.001f, minChange);
        _fullChange = Math.Max(_minChange, fullChange);

        _varCount = directions?.Length ?? 0;
        _directions = new OutcomeDirection[_varCount];
        _weights = new float[_varCount];
        for (int i = 0; i < _varCount; i++)
        {
            _directions[i] = directions[i];
            _weights[i] = weights != null && i < weights.Length ? Math.Max(0f, weights[i]) : 0.5f;
        }

        var capacity = (int)Math.Ceiling(_window / SampleIntervalSeconds) + ExtraSamples;
        _times = new float[capacity];
        _scores = new float[capacity];
        _vars = new float[capacity * _varCount];
        _sumVars = new float[_varCount];
        _countVars = new int[_varCount];

        Clear();
    }

    /// <summary>
    /// Forgets the samples and the decisions that were waiting.
    /// </summary>
    public void Clear()
    {
        _sampleStart = _sampleCount = 0;
        _baseline.Clear();
        _pending.Clear();
        _results.Clear();
        Discarded = 0;
    }

    /// <summary>
    /// Stores one reading of the base score and of the outcome variables (NaN for one that is missing; null if there are none).
    /// </summary>
    /// <param name="hasDirector">True when the Director is on: <paramref name="state"/> is then valid (used for the typical level of a state).</param>
    public void Sample(float time, float baseScore, float[] variables, bool hasDirector = false, DirectorState state = default)
    {
        if (_attribution.Enabled) _baseline.Record(time, baseScore, hasDirector, state);

        int slot;
        if (_sampleCount < _times.Length)
        {
            slot = (_sampleStart + _sampleCount) % _times.Length;
            _sampleCount++;
        }
        else
        {
            slot = _sampleStart;
            _sampleStart = (_sampleStart + 1) % _times.Length;
        }

        _times[slot] = time;
        _scores[slot] = baseScore;
        for (int i = 0; i < _varCount; i++)
            _vars[slot * _varCount + i] = variables != null && i < variables.Length ? variables[i] : float.NaN;
    }

    /// <summary>
    /// Starts watching a decision. Decisions started earlier are judged now, as partial: a newer decision cuts their window short
    /// (decisions of the same moment do not cut each other).
    /// </summary>
    /// <param name="variablesBefore">The outcome variables at the decision (NaN for a missing one; null if there are none).</param>
    public void Begin(in DecisionRecord record, float[] variablesBefore, float easyThreshold, float difficultThreshold)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].Start >= record.Time) continue;

            Evaluate(_pending[i], record.Time, true, easyThreshold, difficultThreshold);
            _pending.RemoveAt(i);
        }

        if (_pending.Count >= MaxPending)
        {
            _pending.RemoveAt(0);
            Discarded++;
        }

        var before = new float[_varCount];
        for (int i = 0; i < _varCount; i++)
            before[i] = variablesBefore != null && i < variablesBefore.Length ? variablesBefore[i] : float.NaN;

        // The moment before the decision is measured now, while it is still there to measure.
        var pre = _attribution.Enabled ? _baseline.GetPreWindow(record.Time, record.HasDirector, record.DirectorState) : default;

        _pending.Add(new Pending { Record = record, Start = record.Time, VarsBefore = before, Pre = pre });
    }

    /// <summary>
    /// Judges the decisions whose window is over.
    /// </summary>
    public void Update(float now, float easyThreshold, float difficultThreshold)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (now - _pending[i].Start < _window) continue;

            Evaluate(_pending[i], now, false, easyThreshold, difficultThreshold);
            _pending.RemoveAt(i);
        }
    }

    /// <summary>
    /// Adds the verdicts made since the last call to <paramref name="destination"/>, oldest decision first, and forgets them.
    /// </summary>
    public void TakeResults(List<DecisionEvaluation> destination)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));

        destination.AddRange(_results);
        _results.Clear();
    }

    /// <summary> Distance of a score from the balanced band: 0 inside it. </summary>
    public static float DistanceFromBand(float score, float easyThreshold, float difficultThreshold)
    {
        if (score < easyThreshold) return easyThreshold - score;
        if (score > difficultThreshold) return score - difficultThreshold;
        return 0f;
    }

    void Evaluate(Pending p, float end, bool partial, float easy, float difficult)
    {
        var elapsed = end - p.Start;
        if (elapsed <= 0f)
        {
            Discarded++;
            return;
        }

        // Only the second half of the time watched counts: the first half is the effect still building up (smoothing).
        var from = p.Start + elapsed * 0.5f;
        float scoreSum = 0f;
        int scoreCount = 0;
        Array.Clear(_sumVars, 0, _varCount);
        Array.Clear(_countVars, 0, _varCount);

        for (int s = 0; s < _sampleCount; s++)
        {
            var slot = (_sampleStart + s) % _times.Length;
            var t = _times[slot];
            if (t < from || t > end) continue;

            scoreSum += _scores[slot];
            scoreCount++;

            for (int v = 0; v < _varCount; v++)
            {
                var value = _vars[slot * _varCount + v];
                if (float.IsNaN(value)) continue;
                _sumVars[v] += value;
                _countVars[v]++;
            }
        }

        if (scoreCount == 0)
        {
            Discarded++;
            return;
        }

        var scoreAfter = scoreSum / scoreCount;

        // With a baseline the decision is credited only with what the score did beyond what it was expected to do anyway.
        var attributed = _attribution.Enabled && p.Pre.HasBaseline;
        AttributionResult attribution = default;
        float distanceBefore, effectScore, thresholdScore;

        if (attributed)
        {
            attribution = AttributionModel.Estimate(p.Pre, p.Start, scoreAfter, scoreCount, p.Start + elapsed * 0.75f, _attribution, easy, difficult, _fullChange);
            distanceBefore = DistanceFromBand(attribution.BeforeLevel, easy, difficult);
            effectScore = attribution.EffectScore;
            thresholdScore = Math.Max(_minChange, _attribution.NoiseSigma * attribution.Noise);
        }
        else
        {
            distanceBefore = DistanceFromBand(p.Record.BaseScore, easy, difficult);
            effectScore = distanceBefore - DistanceFromBand(scoreAfter, easy, difficult);
            thresholdScore = _minChange;
        }

        var distanceAfter = DistanceFromBand(scoreAfter, easy, difficult);

        // The score weighs 1; each outcome variable weighs its own weight.
        var total = Clamp(effectScore / _fullChange);
        var variablesTotal = 0f;
        var weightSum = 1f;
        int used = 0;

        for (int v = 0; v < _varCount; v++)
        {
            var before = p.VarsBefore[v];
            if (float.IsNaN(before) || _countVars[v] == 0 || _weights[v] <= 0f) continue;

            var after = _sumVars[v] / _countVars[v];
            var scale = Math.Max(Math.Abs(before), Math.Abs(after));
            var change = scale > 0f ? (after - before) / scale : 0f; // -1..1, whatever the unit of the variable
            if (_directions[v] == OutcomeDirection.LowerIsBetter) change = -change;

            total += change * _weights[v];
            variablesTotal += change * _weights[v];
            weightSum += _weights[v];
            used++;
        }

        var effect = Clamp(total / weightSum);
        var threshold = thresholdScore / _fullChange;

        // Crossing over to the opposite side of the band is an overshoot, unless it is within the noise.
        var crossed = distanceAfter > _minChange &&
                      (p.Record.Direction == DecisionDirection.Easier && scoreAfter < easy ||
                       p.Record.Direction == DecisionDirection.Harder && scoreAfter > difficult);

        // Worse than expected is not harm by itself: the score must really have got worse, or an outcome variable.
        var harm = !attributed || distanceAfter > distanceBefore + _minChange || variablesTotal < 0f;

        DecisionOutcome outcome;
        if (crossed || effect <= -threshold && harm) outcome = DecisionOutcome.Counterproductive;
        else if (effect >= threshold) outcome = DecisionOutcome.Effective;
        else if (distanceAfter > _minChange) outcome = DecisionOutcome.Ineffective;
        else outcome = DecisionOutcome.Neutral;

        _results.Add(new DecisionEvaluation(p.Record, outcome, effect, distanceBefore, distanceAfter, scoreAfter, used,
            partial, partial ? PartialWeight : 1f, end,
            attributed ? attribution.ObservedChange : scoreAfter - p.Record.BaseScore,
            attributed ? attribution.ExpectedChange : 0f,
            effectScore,
            _attribution.Enabled ? (attributed ? attribution.Confidence : 0.3f) : 1f,
            attributed ? attribution.Source : BaselineSource.None));
    }

    static float Clamp(float value) => value < -1f ? -1f : value > 1f ? 1f : value;
}
