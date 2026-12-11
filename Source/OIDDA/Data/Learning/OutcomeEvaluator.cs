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

    /// <summary> How much the confidence loses if the Director changed state for the whole second half of the window (it loses less for part of it). </summary>
    public const float StatePenalty = 0.5f;

    /// <summary> Same, for a change of the style found by the profiling. </summary>
    public const float StylePenalty = 0.3f;

    sealed class Pending
    {
        public DecisionRecord Record;
        public float Start;
        public float[] VarsBefore;
        public PreWindow Pre;

        // Episodes only (Decisions is null for a decision judged on its own): all the decisions of the episode, when the last one was made,
        // how it ended and what it goes on from.
        public List<DecisionRecord> Decisions;
        public float LastTime;
        public int EpisodeId = -1;
        public int ContinuationOf = -1;
        public bool Capped;
    }

    float _window = 30f, _minChange = 0.05f, _fullChange = 0.25f;
    AttributionOptions _attribution;
    readonly BaselineTracker _baseline = new();
    readonly ControlStore _controls = new();
    float _lastControlStart = float.NegativeInfinity;

    // Episodes: at most one is open (a change of direction closes it).
    bool _useEpisodes;
    float _gap, _maxEpisode;
    Pending _open;
    int _nextEpisodeId;
    // The last episode that reached its maximum length: a decision that goes on from it starts a continuation.
    int _capId = -1;
    DecisionDirection _capDirection;
    float _capLastTime = float.NegativeInfinity;
    readonly List<int> _ruleIndexes = new();
    readonly List<int> _ruleCounts = new();
    readonly List<float> _ruleStrengths = new();
    readonly List<int> _ruleFirst = new();
    OutcomeDirection[] _directions = Array.Empty<OutcomeDirection>();
    float[] _weights = Array.Empty<float>();
    int _varCount;

    // Samples: a ring of (time, base score, outcome variables). A missing variable is NaN.
    float[] _times = new float[1], _scores = new float[1], _vars = Array.Empty<float>();
    // Director state and style at each sample (0 = none, else enum value + 1), to see what changed while a decision was watched.
    int[] _stateCodes = new int[1], _styleCodes = new int[1];
    int _sampleStart, _sampleCount;

    // When each recent decision was made, oldest first (one entry for each decision: rules of the same cycle repeat the time).
    readonly List<float> _decisionTimes = new();

    readonly List<Pending> _pending = new();
    readonly List<DecisionEvaluation> _results = new();
    float[] _sumVars = Array.Empty<float>();
    int[] _countVars = Array.Empty<int>();

    /// <summary> Decisions that could not be judged (no sample in their window, or too many waiting). </summary>
    public int Discarded { get; private set; }

    /// <summary> Decisions (or episodes) still being watched. </summary>
    public int PendingCount => _pending.Count + (_open != null ? 1 : 0);

    /// <summary> Seconds a decision is watched. </summary>
    public float WindowSeconds => _window;

    /// <summary> Controls collected so far, in all situations (0 unless attribution is on and <c>MinControls</c> is above 0). </summary>
    public int ControlCount => _controls.Count;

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
    /// <param name="episodes">Judge decisions that come close together as one episode (default: off; needs attribution).</param>
    public void Configure(float windowSeconds, float minChange, float fullChange, OutcomeDirection[] directions = null, float[] weights = null,
        AttributionOptions attribution = default, EpisodeOptions episodes = default)
    {
        _attribution = attribution;

        _window = Math.Max(5f, windowSeconds);
        _minChange = Math.Max(0.001f, minChange);
        _fullChange = Math.Max(_minChange, fullChange);

        _useEpisodes = episodes.Enabled && attribution.Enabled;
        _gap = episodes.GapSeconds > 0f ? episodes.GapSeconds : _window;
        _maxEpisode = Math.Max(_window, episodes.MaxSeconds > 0f ? episodes.MaxSeconds : 3f * _window);

        if (attribution.Enabled)
        {
            // Controls ask for the moment before a stretch of time that started one window ago: the history must reach that far back.
            _baseline.Configure(attribution.PreWindowSeconds, attribution.LevelHalfLifeSeconds, _window + attribution.PreWindowSeconds);
            _controls.Configure(attribution.MinControls, attribution.LevelHalfLifeSeconds);
        }

        _varCount = directions?.Length ?? 0;
        _directions = new OutcomeDirection[_varCount];
        _weights = new float[_varCount];
        for (int i = 0; i < _varCount; i++)
        {
            _directions[i] = directions[i];
            _weights[i] = weights != null && i < weights.Length ? Math.Max(0f, weights[i]) : 0.5f;
        }

        // An episode is judged from its first decision to the end of the window after its last: the samples must reach back that far.
        var capacity = (int)Math.Ceiling((_window + (_useEpisodes ? _maxEpisode : 0f)) / SampleIntervalSeconds) + ExtraSamples;
        _times = new float[capacity];
        _scores = new float[capacity];
        _stateCodes = new int[capacity];
        _styleCodes = new int[capacity];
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
        _controls.Clear();
        _lastControlStart = float.NegativeInfinity;
        _open = null;
        _nextEpisodeId = 0;
        _capId = -1;
        _capLastTime = float.NegativeInfinity;
        _decisionTimes.Clear();
        _pending.Clear();
        _results.Clear();
        Discarded = 0;
    }

    /// <summary>
    /// Stores one reading of the base score and of the outcome variables (NaN for one that is missing; null if there are none).
    /// </summary>
    /// <param name="hasDirector">True when the Director is on: <paramref name="state"/> is then valid (used for the typical level of a state).</param>
    /// <param name="hasStyle">True when profiling is on and a style counts as the player's: <paramref name="style"/> is then valid.</param>
    public void Sample(float time, float baseScore, float[] variables, bool hasDirector = false, DirectorState state = default,
        bool hasStyle = false, PlayerStyle style = default)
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
        _stateCodes[slot] = hasDirector ? (int)state + 1 : 0;
        _styleCodes[slot] = hasStyle ? (int)style + 1 : 0;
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

        if (_attribution.Enabled)
        {
            _decisionTimes.Add(record.Time);
            // Older than any window that can still be judged (the longest reach back is a window plus the moment before it).
            var oldest = record.Time - (2f * _window + _attribution.PreWindowSeconds + 5f + (_useEpisodes ? _maxEpisode : 0f));
            while (_decisionTimes.Count > 0 && _decisionTimes[0] < oldest) _decisionTimes.RemoveAt(0);
        }

        // The moment before the decision is measured now, while it is still there to measure.
        var pre = _attribution.Enabled ? _baseline.GetPreWindow(record.Time, record.HasDirector, record.DirectorState) : default;

        if (_useEpisodes)
        {
            BeginEpisodeDecision(record, before, pre, easyThreshold, difficultThreshold);
            return;
        }

        _pending.Add(new Pending { Record = record, Start = record.Time, LastTime = record.Time, VarsBefore = before, Pre = pre });
    }

    // A decision joins the open episode if it goes the same way, comes within the gap of the last one, and the episode has not reached its maximum length.
    // Otherwise the open episode is judged now, on the time it had, and this decision starts a new one.
    void BeginEpisodeDecision(in DecisionRecord record, float[] before, PreWindow pre, float easy, float difficult)
    {
        if (_open != null)
        {
            var o = _open;
            var sameWay = record.Direction == o.Record.Direction && record.Time - o.LastTime <= _gap;
            if (sameWay && record.Time - o.Start < _maxEpisode)
            {
                o.Decisions.Add(record);
                o.LastTime = record.Time;
                return;
            }

            // It would have joined, but the episode is at its maximum length: it is judged as it is and this decision goes on from it.
            if (sameWay)
            {
                o.Capped = true;
                _capId = o.EpisodeId;
                _capDirection = o.Record.Direction;
                _capLastTime = o.LastTime;
            }

            Evaluate(o, record.Time, !sameWay && record.Time < o.LastTime + _window, easy, difficult);
            _open = null;
        }

        var continuation = _capId >= 0 && record.Direction == _capDirection && record.Time - _capLastTime <= _gap ? _capId : -1;
        _capId = -1;

        _open = new Pending
        {
            Record = record, Start = record.Time, LastTime = record.Time, VarsBefore = before, Pre = pre,
            Decisions = new List<DecisionRecord> { record }, EpisodeId = _nextEpisodeId++, ContinuationOf = continuation
        };
    }

    /// <summary>
    /// Judges the decisions whose window is over.
    /// </summary>
    public void Update(float now, float easyThreshold, float difficultThreshold)
    {
        if (_attribution.Enabled && _attribution.MinControls > 0) TryAddControl(now, easyThreshold, difficultThreshold);

        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (now - _pending[i].Start < _window) continue;

            Evaluate(_pending[i], now, false, easyThreshold, difficultThreshold);
            _pending.RemoveAt(i);
        }

        if (_open == null) return;

        if (now - _open.LastTime >= _window)
        {
            // Nothing for a whole window after the last decision: the episode is over, and its effect has had time to build up.
            Evaluate(_open, now, false, easyThreshold, difficultThreshold);
            _open = null;
        }
        else if (now - _open.Start >= _maxEpisode)
        {
            // Still being acted on: judged on what happened until now. A decision that goes on from here starts a continuation.
            _open.Capped = true;
            _capId = _open.EpisodeId;
            _capDirection = _open.Record.Direction;
            _capLastTime = _open.LastTime;
            Evaluate(_open, now, false, easyThreshold, difficultThreshold);
            _open = null;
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
        var episode = p.Decisions != null;

        // The time watched runs from the last decision (the only one, for a decision judged on its own) to the end.
        var elapsed = end - p.LastTime;
        if (elapsed <= 0f)
        {
            Discarded++;
            return;
        }

        // Only the second half of the time watched counts: the first half is the effect still building up (smoothing).
        // An episode cut at its maximum length is still being acted on, so the last half window counts.
        var from = p.Capped ? Math.Max(p.Start, end - _window * 0.5f) : p.LastTime + elapsed * 0.5f;
        float scoreSum = 0f;
        int scoreCount = 0;
        int stateChanged = 0, styleChanged = 0, confCount = 0;
        var stateAtDecision = p.Record.HasDirector ? (int)p.Record.DirectorState + 1 : 0;
        var styleAtDecision = p.Record.HasStyle ? (int)p.Record.LeadingStyle + 1 : 0;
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

        // Changes of the Director state or of the style: during the judged half for a decision, during the whole episode for an episode.
        var confFrom = episode ? p.Start : from;
        for (int s = 0; s < _sampleCount; s++)
        {
            var slot = (_sampleStart + s) % _times.Length;
            var t = _times[slot];
            if (t < confFrom || t > end) continue;

            confCount++;
            if (_stateCodes[slot] != stateAtDecision) stateChanged++;
            if (_styleCodes[slot] != styleAtDecision) styleChanged++;
        }

        // An episode longer than a control (one window) was not compared with what the score does by itself over that long: no controls for it.
        var mismatch = episode && (p.Capped || p.LastTime - p.Start > _window * 0.5f);

        // With a baseline the decision is credited only with what the score did beyond what it was expected to do anyway.
        var attributed = _attribution.Enabled && p.Pre.HasBaseline;
        AttributionResult attribution = default;
        float distanceBefore, effectScore, thresholdScore;

        var controls = default(ControlBaseline);
        if (attributed && _attribution.MinControls > 0 && !mismatch)
        {
            // What the score did by itself in situations like the one this decision was made in, if there are enough of them.
            var level = Math.Clamp(p.Pre.ValueAt(p.Start), 0f, 1f);
            if (level > difficult || level < easy)
            {
                var key = ControlStore.GroupKey(p.Record.HasDirector ? (int)p.Record.DirectorState + 1 : 0, level > difficult ? 0 : 1, p.Pre.Slope);
                _controls.TryGet(key, ControlStore.BucketOf(DistanceFromBand(level, easy, difficult)), end, out controls);
            }
        }

        if (attributed)
        {
            var center = episode ? (from + end) * 0.5f : p.Start + (end - p.Start) * 0.75f;
            attribution = AttributionModel.Estimate(p.Pre, p.Start, scoreAfter, scoreCount, center, _attribution, easy, difficult, _fullChange, controls, p.Record.Direction);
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

        // What else could have moved the score. Only with attribution: without it a decision is judged as it always was.
        float cleanliness = 1f, confidence = 1f;
        int simultaneous = 1;
        var confounds = AttributionConfounds.None;

        if (_attribution.Enabled)
        {
            confidence = attributed ? attribution.Confidence : 0.3f;

            // Rules that fired in the same cycle cannot be told apart: they share the credit. (An episode shares it by activations, below.)
            if (!episode)
            {
                simultaneous = 0;
                foreach (var t in _decisionTimes)
                    if (t == p.Start) simultaneous++;
                simultaneous = Math.Max(1, simultaneous);
                if (simultaneous > 1) confounds |= AttributionConfounds.SimultaneousRules;
            }

            // Decisions of earlier cycles were still working in the moment before this one, and/or in the half of the window that is judged.
            var before = Overlap(p.Start - _attribution.PreWindowSeconds, p.Start, p.Start);
            var during = Overlap(from, end, p.Start);
            if (before > 0f) confounds |= AttributionConfounds.ContaminatedBaseline;
            if (during > 0f) confounds |= AttributionConfounds.OverlappingDecision;
            cleanliness = (1f - before) * (1f - during);

            var stateShare = confCount > 0 ? (float)stateChanged / confCount : 0f;
            var styleShare = confCount > 0 ? (float)styleChanged / confCount : 0f;
            if (stateChanged > 0) confounds |= AttributionConfounds.DirectorStateChanged;
            if (styleChanged > 0) confounds |= AttributionConfounds.StyleChanged;

            confidence *= cleanliness * (1f - StatePenalty * stateShare) * (1f - StylePenalty * styleShare);

            if (cleanliness < _attribution.MinCleanliness) outcome = DecisionOutcome.Inconclusive;

            if (mismatch)
            {
                // Over that long, a recovery cannot be told from an effect: it is not credited to the rules. That the rules did not help, or made things worse, still stands:
                // a recovery by itself could only have made them look better.
                confounds |= AttributionConfounds.HorizonMismatch;
                confidence *= 0.5f;
                if (outcome == DecisionOutcome.Effective) outcome = DecisionOutcome.Inconclusive;
            }

            if (p.ContinuationOf >= 0)
            {
                // The earlier part of this intervention already worked on the score and its effect may still be there: this part is described, not judged.
                confounds |= AttributionConfounds.ContinuedEpisode;
                confidence *= 0.5f;
                outcome = DecisionOutcome.Inconclusive;
            }
        }

        var observedChange = attributed ? attribution.ObservedChange : scoreAfter - p.Record.BaseScore;
        var expectedChange = attributed ? attribution.ExpectedChange : 0f;
        var source = attributed ? attribution.Source : BaselineSource.None;
        var controlCount = controls.Has ? controls.Count : 0;

        if (!episode)
        {
            _results.Add(new DecisionEvaluation(p.Record, outcome, effect, distanceBefore, distanceAfter, scoreAfter, used,
                partial, partial ? PartialWeight : 1f, end, observedChange, expectedChange, effectScore, confidence, source,
                cleanliness, simultaneous, confounds, controlCount));
            return;
        }

        // One verdict for each rule of the episode. The episode counts as one observation however many rules fired: each rule gets its share of it,
        // in proportion to how many times it fired, and the shares add up to 1. The rule is described by all its activations: the strength is their mean.
        _ruleIndexes.Clear();
        _ruleCounts.Clear();
        _ruleStrengths.Clear();
        _ruleFirst.Clear();
        for (int d = 0; d < p.Decisions.Count; d++)
        {
            var r = p.Decisions[d];
            var k = _ruleIndexes.IndexOf(r.RuleIndex);
            if (k < 0)
            {
                _ruleIndexes.Add(r.RuleIndex);
                _ruleCounts.Add(0);
                _ruleStrengths.Add(0f);
                _ruleFirst.Add(d);
                k = _ruleIndexes.Count - 1;
            }
            _ruleCounts[k]++;
            _ruleStrengths[k] += r.Strength;
        }

        var total2 = p.Decisions.Count;
        var first = p.Record;
        for (int k = 0; k < _ruleIndexes.Count; k++)
        {
            var own = p.Decisions[_ruleFirst[k]];
            var share = (float)_ruleCounts[k] / total2;

            // The situation is the one the episode started in (Director state, style): what changed later is in the confounds.
            var record = new DecisionRecord(p.Start, own.RuleIndex, own.RuleName, first.Direction, first.BaseScore, first.AdjustedScore,
                first.HasDirector, first.DirectorState, first.Stress, first.Fatigue, first.Engagement, first.IsInFlowState,
                first.HasStyle, first.LeadingStyle, own.Changes, _ruleStrengths[k] / _ruleCounts[k]);

            _results.Add(new DecisionEvaluation(record, outcome, effect, distanceBefore, distanceAfter, scoreAfter, used,
                partial, (partial ? PartialWeight : 1f) * share, end, observedChange, expectedChange, effectScore, confidence, source,
                cleanliness, 1, confounds, controlCount, p.EpisodeId, total2, p.LastTime - p.Start, p.ContinuationOf, _ruleCounts[k], share));
        }
    }

    // Collects a control: the stretch of time that started one window ago, if no decision was working in it or just before it, the score started outside the
    // balanced band, and the Director state and the style did not change. Like a decision's window, only its second half is compared with where it started.
    void TryAddControl(float now, float easy, float difficult)
    {
        var start = now - _window;

        // At most one control for each window, so that the ones kept do not overlap and count as separate observations.
        if (start < _lastControlStart + _window) return;

        // No decision since a window before the start: none working at the start, none during it.
        if (_decisionTimes.Count > 0 && _decisionTimes[_decisionTimes.Count - 1] > start - _window) return;

        // The state and style at the start, and the same all the way to now.
        int stateAtStart = -1, styleAtStart = -1;
        float latest = float.NegativeInfinity;
        for (int s = 0; s < _sampleCount; s++)
        {
            var slot = (_sampleStart + s) % _times.Length;
            var t = _times[slot];
            if (t <= start && t > latest) { latest = t; stateAtStart = _stateCodes[slot]; styleAtStart = _styleCodes[slot]; }
        }

        if (stateAtStart < 0 || start - latest > 2f * SampleIntervalSeconds) return;

        var from = start + _window * 0.5f;
        float sum = 0f;
        int count = 0;
        for (int s = 0; s < _sampleCount; s++)
        {
            var slot = (_sampleStart + s) % _times.Length;
            var t = _times[slot];
            if (t < start || t > now) continue;
            if (_stateCodes[slot] != stateAtStart || _styleCodes[slot] != styleAtStart) return;
            if (t >= from) { sum += _scores[slot]; count++; }
        }

        if (count < 3) return;

        var pre = _baseline.GetPreWindow(start, stateAtStart > 0, stateAtStart > 0 ? (DirectorState)(stateAtStart - 1) : default);
        if (!pre.HasBaseline) return;

        var before = Math.Clamp(pre.ValueAt(start), 0f, 1f);
        var distance = DistanceFromBand(before, easy, difficult);
        if (distance < _minChange) return; // in the band: nothing a decision would have been made for

        _controls.Add(ControlStore.GroupKey(stateAtStart, before > difficult ? 0 : 1, pre.Slope), ControlStore.BucketOf(distance), sum / count - before, start);
        _lastControlStart = start;
    }

    // Share (0 to 1) of [from, to] in which a decision made before <start> was still working: each lasts one window.
    float Overlap(float from, float to, float start)
    {
        var length = to - from;
        if (length <= 0f) return 0f;

        float covered = 0f, runStart = 0f, runEnd = 0f;
        bool open = false;

        foreach (var t in _decisionTimes) // oldest first
        {
            if (t >= start) break;

            var a = Math.Max(t, from);
            var b = Math.Min(t + _window, to);
            if (b <= a) continue;

            if (!open) { runStart = a; runEnd = b; open = true; }
            else if (a <= runEnd) runEnd = Math.Max(runEnd, b);
            else { covered += runEnd - runStart; runStart = a; runEnd = b; }
        }

        if (open) covered += runEnd - runStart;
        return Math.Clamp(covered / length, 0f, 1f);
    }

    static float Clamp(float value) => value < -1f ? -1f : value > 1f ? 1f : value;
}
