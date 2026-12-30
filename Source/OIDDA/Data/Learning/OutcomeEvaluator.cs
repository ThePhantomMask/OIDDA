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

        // Episodes only: how many decisions it has and, for each rule, how many times it fired (not the decisions themselves: an episode of thousands of
        // decisions holds one small entry for each rule), when the last decision was made, how it ended and what it goes on from.
        public bool IsEpisode;
        public int DecisionCount;
        public List<RuleAgg> Rules;
        public float LastTime;
        public int EpisodeId = -1;
        public int RootId = -1;
        public int Segment;
        public int ContinuationOf = -1;
        public bool Capped;
    }

    // What an episode needs to know about one rule: how many times it fired, the sum of its strengths, and its first decision (the values it changed).
    sealed class RuleAgg
    {
        public int RuleIndex;
        public int Count;
        public float StrengthSum;
        public DecisionRecord First;
        // How many times it fired in each Director state, and the state of the first activation (the one the verdict is about).
        public int[] States = new int[StateCodes];
        public int ReferenceCode;
    }

    // Everything a verdict says, to build it in one place whether it is a decision on its own, a rule of an episode or an interruption.
    struct Verdict
    {
        public DecisionOutcome Outcome;
        public float Effect, DistanceBefore, DistanceAfter, ScoreAfter, End, Observed, Expected, EffectScore, Confidence, Cleanliness;
        public int Used, Simultaneous, ControlCount, BaselineSamples, JudgedSamples;
        public float ExpectedSamples, DiagScoreAfter, DiagObserved, DiagEffect, DiagAttributed; // only read when Measurement is Insufficient
        public MeasurementStatus Measurement;
        public bool Partial;
        public BaselineSource Source;
        public AttributionConfounds Confounds;
        public DecisionOutcome RawOutcome;
        public NotActionableReason Blocks;
        public float ConfBeforeCap;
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
    int _capRoot = -1, _capSegment;
    float _lastSampleTime;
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

    /// <summary> Decisions that could not be judged (no time to watch, or too many waiting). </summary>
    public int Discarded { get; private set; }

    /// <summary> Verdicts that concluded nothing for lack of data (see <see cref="AttributionConfounds.InsufficientData"/>), over the life of the evaluator. </summary>
    public int InsufficientCount { get; private set; }

    /// <summary> Episodes or decisions that were being watched when the configuration was applied again or the learning was reset, over the life of the evaluator. </summary>
    public int InterruptedCount { get; private set; }

    /// <summary> Fewest samples of the score a verdict can rest on, in the time judged. </summary>
    public const int MinJudgedSamples = 3;

    /// <summary> Share of the samples expected in the time judged (one every <see cref="SampleIntervalSeconds"/>) that a verdict needs. </summary>
    public const float MinCoverage = 0.5f;

    /// <summary> Seconds a verdict cut short by a newer decision must have watched after the last decision. </summary>
    public const float MinPartialObservationSeconds = 10f;

    /// <summary> Samples before the decision under which the baseline is flagged as thin. </summary>
    public const int MinBaselineSamples = 3;

    /// <summary> Confidence under which a verdict is not actionable. </summary>
    public const float MinActionableConfidence = 0.5f;

    /// <summary> Share of an episode's credit under which a rule's verdict is not actionable. </summary>
    public const float MinActionableShare = 0.25f;

    /// <summary> The most confidence an Effective verdict can have when the expectation did not come from controls (it is not actionable either). </summary>
    public const float EffectiveWithoutControlsMaxConfidence = 0.6f;

    // Director states plus one: the index of a state in the distribution of activations is (int)state + 1, 0 is no Director.
    static readonly int StateCodes = Enum.GetValues(typeof(DirectorState)).Length + 1;

    /// <summary> The holdouts of the same player: once a rule has enough of them, they are its baseline. Null or off: not used. </summary>
    internal HoldoutExperiment Holdouts { get; set; }

    /// <summary> The score just before a moment, as the attribution sees it (the line through the moment before), or <paramref name="fallback"/> without a baseline. </summary>
    internal float LevelBefore(float time, bool hasDirector, DirectorState state, float fallback)
    {
        if (!_attribution.Enabled) return fallback;
        var pre = _baseline.GetPreWindow(time, hasDirector, state);
        return pre.HasBaseline ? Math.Clamp(pre.ValueAt(time), 0f, 1f) : fallback;
    }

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
        // What was being watched is not dropped in silence: it comes out as a verdict that says it was interrupted (take it with TakeResults).
        InterruptOpen();

        _sampleStart = _sampleCount = 0;
        _baseline.Clear();
        _controls.Clear();
        _lastControlStart = float.NegativeInfinity;
        _capId = -1;
        _capRoot = -1;
        _capSegment = 0;
        _capLastTime = float.NegativeInfinity;
        _decisionTimes.Clear();
        Discarded = 0;
        // The episode ids are not reset: two different episodes never share an id over the life of the evaluator.
    }

    /// <summary>
    /// Stores one reading of the base score and of the outcome variables (NaN for one that is missing; null if there are none).
    /// </summary>
    /// <param name="hasDirector">True when the Director is on: <paramref name="state"/> is then valid (used for the typical level of a state).</param>
    /// <param name="hasStyle">True when profiling is on and a style counts as the player's: <paramref name="style"/> is then valid.</param>
    public void Sample(float time, float baseScore, IReadOnlyList<float> variables, bool hasDirector = false, DirectorState state = default,
        bool hasStyle = false, PlayerStyle style = default)
    {
        _lastSampleTime = time;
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
            _vars[slot * _varCount + i] = variables != null && i < variables.Count ? variables[i] : float.NaN;
    }

    /// <summary>
    /// Starts watching a decision. Decisions started earlier are judged now, as partial: a newer decision cuts their window short
    /// (decisions of the same moment do not cut each other).
    /// </summary>
    /// <param name="variablesBefore">The outcome variables at the decision (NaN for a missing one; null if there are none).</param>
    public void Begin(in DecisionRecord record, IReadOnlyList<float> variablesBefore, float easyThreshold, float difficultThreshold)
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
            before[i] = variablesBefore != null && i < variablesBefore.Count ? variablesBefore[i] : float.NaN;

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

        _pending.Add(new Pending { Record = record, Start = record.Time, LastTime = record.Time, VarsBefore = before, Pre = pre, DecisionCount = 1 });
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
                AddActivation(o, record);
                o.LastTime = record.Time;
                return;
            }

            // It would have joined, but the episode is at its maximum length: it is judged as it is and this decision goes on from it.
            if (sameWay) MarkCapped(o);

            Evaluate(o, record.Time, !sameWay && record.Time < o.LastTime + _window, easy, difficult);
            _open = null;
        }

        // A decision that goes on from an episode that reached its maximum length starts a continuation: the same chain, the next position in it.
        var continues = _capId >= 0 && record.Direction == _capDirection && record.Time - _capLastTime <= _gap;
        var id = _nextEpisodeId++;

        _open = new Pending
        {
            Record = record, Start = record.Time, LastTime = record.Time, VarsBefore = before, Pre = pre, IsEpisode = true, Rules = new List<RuleAgg>(),
            EpisodeId = id, RootId = continues ? _capRoot : id, Segment = continues ? _capSegment + 1 : 0, ContinuationOf = continues ? _capId : -1
        };
        _capId = -1;
        AddActivation(_open, record);
    }

    void MarkCapped(Pending o)
    {
        o.Capped = true;
        _capId = o.EpisodeId;
        _capRoot = o.RootId;
        _capSegment = o.Segment;
        _capDirection = o.Record.Direction;
        _capLastTime = o.LastTime;
    }

    static int StateCode(in DecisionRecord record) => record.HasDirector ? Math.Min((int)record.DirectorState + 1, StateCodes - 1) : 0;

    // One more activation: counted for its rule, with its strength and the Director state it was in. The decision itself is not kept.
    static void AddActivation(Pending p, in DecisionRecord record)
    {
        p.DecisionCount++;

        foreach (var a in p.Rules)
        {
            if (a.RuleIndex != record.RuleIndex) continue;
            a.Count++;
            a.StrengthSum += record.Strength;
            a.States[StateCode(record)]++;
            return;
        }

        var agg = new RuleAgg { RuleIndex = record.RuleIndex, Count = 1, StrengthSum = record.Strength, First = record, ReferenceCode = StateCode(record) };
        agg.States[agg.ReferenceCode]++;
        p.Rules.Add(agg);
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
            MarkCapped(_open);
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

    // An episode longer than a control (one window) was not compared with what the score does by itself over that long: no controls for it.
    bool IsMismatch(Pending p) => p.IsEpisode && (p.Capped || p.LastTime - p.Start > _window * 0.5f);

    bool TryGetHoldouts(in DecisionRecord d, out ControlBaseline baseline)
    {
        baseline = default;
        return Holdouts != null && Holdouts.TryGetBaseline(d.RuleIndex, d.Direction, d.HasDirector, d.DirectorState, out baseline);
    }

    void Evaluate(Pending p, float end, bool partial, float easy, float difficult)
    {
        // Rules of one episode share its judgement, unless holdouts say what the score does without one of them: each is then judged against its own.
        if (p.IsEpisode && p.Rules.Count > 1 && !IsMismatch(p))
        {
            var own = false;
            foreach (var a in p.Rules) own |= TryGetHoldouts(a.First, out _);
            if (own)
            {
                for (int i = 0; i < p.Rules.Count; i++) Judge(p, end, partial, easy, difficult, p.Rules[i], i == 0);
                return;
            }
        }

        Judge(p, end, partial, easy, difficult, null, true);
    }

    // only: the rule of an episode the verdict is about, null for all of them. count: this is the one judgement of the observation that the counters see.
    void Judge(Pending p, float end, bool partial, float easy, float difficult, RuleAgg only, bool count)
    {
        var episode = p.IsEpisode;

        // The time watched runs from the last decision (the only one, for a decision judged on its own) to the end.
        var elapsed = end - p.LastTime;
        if (elapsed <= 0f)
        {
            if (count) Discarded++;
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

        // Without attribution a window with no sample is dropped, as it always was. With it, the verdict is made and says it concluded nothing.
        if (scoreCount == 0 && !_attribution.Enabled)
        {
            Discarded++;
            return;
        }

        var scoreAfter = scoreCount > 0 ? scoreSum / scoreCount : p.Record.BaseScore;

        // Enough of the time judged was actually seen: at least three samples and half of those expected there (one every SampleIntervalSeconds). Three samples taken
        // over an abnormally long time do not count: the time judged is the interval, however long it is. A verdict cut short must have watched a minimum of time.
        var expectedSamples = Math.Max(1f, (end - from) / SampleIntervalSeconds);
        var insufficient = _attribution.Enabled &&
                           (scoreCount < MinJudgedSamples || scoreCount < expectedSamples * MinCoverage || partial && elapsed < MinPartialObservationSeconds);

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

        var mismatch = IsMismatch(p);

        // With a baseline the decision is credited only with what the score did beyond what it was expected to do anyway.
        var attributed = _attribution.Enabled && p.Pre.HasBaseline;
        AttributionResult attribution = default;
        float distanceBefore, effectScore, thresholdScore;

        var controls = default(ControlBaseline);
        var about = only != null ? only.First : p.Record;
        var oneRule = !episode || only != null || p.Rules.Count == 1;
        // The rule's own holdouts come first: chance chose them, so they differ from this decision only in the rule not acting.
        if (attributed && !mismatch && oneRule && TryGetHoldouts(about, out var holdouts))
            controls = holdouts;
        else if (attributed && _attribution.MinControls > 0 && !mismatch)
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

        // What the score did, as a measurement. An insufficient verdict replaces these with NaN (see below).
        var measurement = MeasurementStatus.Valid;
        float diagScoreAfter = float.NaN, diagObserved = float.NaN, diagEffect = float.NaN, diagAttributed = float.NaN;
        var rawObserved = scoreCount == 0 ? 0f : attributed ? attribution.ObservedChange : scoreAfter - p.Record.BaseScore;
        var rawExpected = scoreCount == 0 || !attributed ? 0f : attribution.ExpectedChange;

        // What the judgement concluded, before a verdict is made inconclusive for any reason: kept for diagnosis. Why it cannot act is in <blocks>.
        var rawOutcome = outcome;
        var blocks = NotActionableReason.None;
        var confidenceBeforeCap = float.NaN; // set where it is limited; the confidence itself when nothing limits it

        // What else could have moved the score. Only with attribution: without it a decision is judged as it always was.
        float cleanliness = 1f, confidence = 1f;
        int simultaneous = 1;
        var confounds = AttributionConfounds.None;

        if (_attribution.Enabled)
        {
            confidence = attributed ? attribution.Confidence : 0.3f;

            if (p.Pre.Count < MinBaselineSamples) confounds |= AttributionConfounds.ThinBaseline;

            // Rules that fired in the same cycle cannot be told apart: they share the credit. (An episode shares it by activations, below.)
            if (episode)
            {
                // Several rules share one observation: how many rules is not how many observations there are.
                if (p.Rules.Count > 1) confounds |= AttributionConfounds.SimultaneousRules;
            }
            else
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

            // Effective without controls: what the score does by itself was guessed, not observed. It is reported with limited confidence and cannot act.
            confidenceBeforeCap = confidence;
            var observedBaseline = attributed && attribution.Source is BaselineSource.Controls or BaselineSource.Holdout;
            if (outcome == DecisionOutcome.Effective && !observedBaseline)
                confidence = Math.Min(confidence, EffectiveWithoutControlsMaxConfidence);

            if (insufficient)
            {
                rawOutcome = DecisionOutcome.Inconclusive;
                confidenceBeforeCap = 0f;
                confounds |= AttributionConfounds.InsufficientData;
                if (count) InsufficientCount++;
                confidence = 0f;
                outcome = DecisionOutcome.Inconclusive;

                // Not a measurement: what the samples said stays only in the diagnostic fields, and the fields a consumer reads are NaN.
                measurement = scoreCount > 0 ? MeasurementStatus.Insufficient : MeasurementStatus.None;
                if (scoreCount > 0)
                {
                    diagScoreAfter = scoreAfter;
                    diagObserved = rawObserved;
                    diagEffect = effect;
                    diagAttributed = effectScore;
                }

                effect = float.NaN;
                effectScore = float.NaN;
                distanceAfter = float.NaN;
                scoreAfter = float.NaN;
                rawObserved = float.NaN;
                rawExpected = float.NaN;
                used = 0;
            }

            // Why this verdict could not change a strategy, whatever it says. (The share of an episode and the Director states of a rule are added for each rule.)
            if (insufficient) blocks |= NotActionableReason.NotMeasured;
            if (outcome == DecisionOutcome.Inconclusive) blocks |= NotActionableReason.Inconclusive;
            if (mismatch) blocks |= NotActionableReason.HorizonMismatch;
            if (p.ContinuationOf >= 0) blocks |= NotActionableReason.Continuation;
            if (before > 0f) blocks |= NotActionableReason.ContaminatedBaseline;
            if (cleanliness < _attribution.MinCleanliness) blocks |= NotActionableReason.LowCleanliness;
            if (p.Pre.Count < MinBaselineSamples) blocks |= NotActionableReason.ThinBaseline;
            if (!insufficient && confidence < MinActionableConfidence) blocks |= NotActionableReason.LowConfidence;
            if (rawOutcome == DecisionOutcome.Effective && !observedBaseline) blocks |= NotActionableReason.NoControls;
        }

        Emit(p, only, new Verdict
        {
            Outcome = outcome, Effect = effect, DistanceBefore = distanceBefore, DistanceAfter = distanceAfter, ScoreAfter = scoreAfter, Used = used,
            Partial = partial, End = end, Observed = rawObserved, Expected = rawExpected,
            EffectScore = effectScore, Confidence = confidence, Source = attributed ? attribution.Source : BaselineSource.None,
            Cleanliness = cleanliness, Simultaneous = simultaneous, Confounds = confounds, ControlCount = controls.Has ? controls.Count : 0,
            BaselineSamples = p.Pre.Count, JudgedSamples = scoreCount, ExpectedSamples = expectedSamples, Measurement = measurement,
            DiagScoreAfter = diagScoreAfter, DiagObserved = diagObserved, DiagEffect = diagEffect, DiagAttributed = diagAttributed,
            RawOutcome = rawOutcome, Blocks = blocks, ConfBeforeCap = float.IsNaN(confidenceBeforeCap) ? confidence : confidenceBeforeCap
        });
    }

    // The raw numbers of an insufficient verdict are kept for diagnosis; any other verdict has none.
    static float Diag(in Verdict v, float value) => v.Measurement == MeasurementStatus.Insufficient ? value : float.NaN;

    // Builds the verdicts of a decision on its own (one) or of an episode (one for each rule).
    void Emit(Pending p, RuleAgg only, in Verdict v)
    {
        if (!p.IsEpisode)
        {
            _results.Add(new DecisionEvaluation(p.Record, v.Outcome, v.Effect, v.DistanceBefore, v.DistanceAfter, v.ScoreAfter, v.Used,
                v.Partial, v.Partial ? PartialWeight : 1f, v.End, v.Observed, v.Expected, v.EffectScore, v.Confidence, v.Source,
                v.Cleanliness, v.Simultaneous, v.Confounds, v.ControlCount, baselineSamples: v.BaselineSamples,
                measurement: v.Measurement, judgedSamples: v.JudgedSamples, expectedSamples: v.ExpectedSamples,
                diagnosticScoreAfter: Diag(v, v.DiagScoreAfter), diagnosticObservedChange: Diag(v, v.DiagObserved), diagnosticEffect: Diag(v, v.DiagEffect),
                diagnosticAttributedEffect: Diag(v, v.DiagAttributed),
                diagnosticOutcome: v.RawOutcome, isActionable: v.Blocks == NotActionableReason.None, notActionable: v.Blocks, confidenceBeforeCap: v.ConfBeforeCap));
            return;
        }

        // One verdict for each rule of the episode. The episode counts as one observation however many rules fired: each rule gets its share of it,
        // in proportion to how many times it fired, and the shares add up to 1. The rule is described by all its activations: the strength is their mean.
        var first = p.Record;
        foreach (var a in p.Rules)
        {
            if (only != null && a != only) continue;
            var share = (float)a.Count / p.DecisionCount;

            // What keeps this rule's verdict from acting: the verdict's own reasons, a small share of the episode, activations in other Director states than the first.
            var reasons = v.Blocks;
            if (share < MinActionableShare) reasons |= NotActionableReason.LowShare;
            var inReference = a.States[a.ReferenceCode];
            if (inReference < a.Count) reasons |= NotActionableReason.MixedState;

            // The situation is the one the episode started in (Director state, style): what changed later is in the confounds.
            var record = new DecisionRecord(p.Start, a.RuleIndex, a.First.RuleName, first.Direction, first.BaseScore, first.AdjustedScore,
                a.First.HasDirector, a.First.DirectorState, first.Stress, first.Fatigue, first.Engagement, first.IsInFlowState,
                first.HasStyle, first.LeadingStyle, a.First.Changes, a.StrengthSum / a.Count,
                a.First.HasModelScore, a.First.ModelScore, a.First.Experience);

            _results.Add(new DecisionEvaluation(record, v.Outcome, v.Effect, v.DistanceBefore, v.DistanceAfter, v.ScoreAfter, v.Used,
                v.Partial, (v.Partial ? PartialWeight : 1f) * share, v.End, v.Observed, v.Expected, v.EffectScore, v.Confidence, v.Source,
                v.Cleanliness, 1, v.Confounds, v.ControlCount, p.EpisodeId, p.DecisionCount, p.LastTime - p.Start, p.ContinuationOf, a.Count, share,
                p.RootId, p.Segment, p.Rules.Count, v.BaselineSamples,
                v.Measurement, v.JudgedSamples, v.ExpectedSamples, Diag(v, v.DiagScoreAfter), Diag(v, v.DiagObserved), Diag(v, v.DiagEffect), Diag(v, v.DiagAttributed),
                v.RawOutcome, reasons == NotActionableReason.None, reasons, inReference, a.States, v.ConfBeforeCap));
        }
    }

    // What was being watched when the configuration was applied again or the learning was reset: not judged, and not dropped in silence.
    void InterruptOpen()
    {
        if (_open != null)
        {
            EmitInterrupted(_open);
            _open = null;
        }

        foreach (var p in _pending) EmitInterrupted(p);
        _pending.Clear();
    }

    void EmitInterrupted(Pending p)
    {
        InterruptedCount++;
        Emit(p, null, new Verdict
        {
            Outcome = DecisionOutcome.Inconclusive, End = Math.Max(p.LastTime, _lastSampleTime), Confidence = 0f, Cleanliness = 1f, Simultaneous = 1,
            Confounds = AttributionConfounds.Interrupted, Source = BaselineSource.None, BaselineSamples = p.Pre.Count, Measurement = MeasurementStatus.None,
            RawOutcome = DecisionOutcome.Inconclusive, Blocks = NotActionableReason.NotMeasured | NotActionableReason.Inconclusive,
            // Nothing was judged: no number about what the score did.
            Effect = float.NaN, DistanceAfter = float.NaN, ScoreAfter = float.NaN, Observed = float.NaN, Expected = float.NaN, EffectScore = float.NaN
        });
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
