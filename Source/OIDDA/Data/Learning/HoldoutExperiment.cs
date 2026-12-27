using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Measures what the rules really do by skipping them now and then, at random (holdouts), and comparing what the score did in the two cases.
/// It does not know the manager and changes nothing in the game: the owner asks it what to do and does it.
/// </summary>
/// <remarks>
/// The unit is one observation window of one rule, not one firing. When a rule is about to fire and no case of it is being watched, chance decides for the whole
/// window: applied (the rule then acts as usual, and may fire again) or held out (the rule is blocked until the window ends). A draw at every firing would put a
/// holdout in the middle of the window of an applied case.
/// Each rule has its own draw, so two rules that always fire together are told apart.
/// Both kinds of case are measured in the same way: how the score changed from the draw to the second half of the window, in the direction the rule pushes.
/// A rule fires when the score is at a peak, so part of that change is the score coming back by itself: chance makes that part the same in both, and the difference takes it out.
/// Nothing that happens after the draw takes a case out (a newer decision, a change of the Director state): that would bring back the bias the draw removes.
/// Only missing samples and a reset do, for both kinds alike.
/// The effect is the difference of the two means. Its standard error (Welch) takes the cases as independent, which cases close in time are not quite.
/// </remarks>
public sealed class HoldoutExperiment
{
    /// <summary> Highest probability of a holdout: over half, the rules would mostly be off. </summary>
    public const float MaxProbability = 0.5f;

    // A step of this factor in strength is another intervention: the default steps of the learning (x1.5, x0.5) never share a class.
    const double StrengthStep = 1.4;

    sealed class Case
    {
        public float Time, Strength, Probability, Before, Level, Easy, Difficult;
        public int Rule;
        public string RuleName;
        public DecisionDirection Direction;
        public bool HasDirector, Applied;
        public DirectorState State;
        public int[] Others = Array.Empty<int>();
        public HoldoutCaseStatus Status = HoldoutCaseStatus.Watching;
        public float Improvement = float.NaN;
        public double Sum;
        public int Samples;
    }

    /// <summary> Count, mean and sum of the squared deviations of a set of cases (Welford). </summary>
    struct Stats
    {
        public int Count;
        public double Mean, SquaredDeviations;

        public void Add(double value)
        {
            Count++;
            var delta = value - Mean;
            Mean += delta / Count;
            SquaredDeviations += delta * (value - Mean);
        }

        public void Add(in Stats other)
        {
            if (other.Count == 0) return;
            if (Count == 0) { this = other; return; }
            var total = Count + other.Count;
            var delta = other.Mean - Mean;
            SquaredDeviations += other.SquaredDeviations + delta * delta * Count * other.Count / total;
            Mean += delta * other.Count / total;
            Count = total;
        }

        public readonly double Variance => Count > 1 ? SquaredDeviations / (Count - 1) : double.NaN;
    }

    sealed class Group
    {
        public string RuleName;
        public Stats Applied, HeldOut, HeldOutChange;
        public double StrengthSum;
    }

    readonly record struct Key(int Rule, DecisionDirection Direction, int StateCode, int StrengthClass);

    readonly Dictionary<Key, Group> _groups = new();
    readonly List<Case> _watching = new();
    readonly List<Case> _log = new();
    readonly List<Case> _cycle = new();
    int _logCapacity = 100, _minCases = 8;
    float _probability, _window = 30f;
    bool _enabled;
    ulong _random;

    /// <summary> True when holdouts are on. </summary>
    public bool Enabled => _enabled;

    /// <summary> True while a case is being watched: the owner must then call <see cref="Sample"/> and <see cref="Update"/> once a second. </summary>
    public bool NeedsSamples => _watching.Count > 0;

    /// <summary> Cases that could not be measured, for lack of samples of the score. </summary>
    public int MissingCount { get; private set; }

    /// <summary> Times a rule fired without a draw because it could not be held out safely. Those are in neither group. </summary>
    public int ExemptCount { get; private set; }

    /// <summary>
    /// Sets the experiment and forgets every case.
    /// </summary>
    /// <param name="probability">Probability of a holdout, 0 to <see cref="MaxProbability"/>.</param>
    /// <param name="seed">Seed of the draws: the same seed and the same game give the same holdouts. 0: different every time.</param>
    /// <param name="windowSeconds">Seconds a case is watched, and a held-out rule is blocked.</param>
    /// <param name="minCases">Cases each kind needs before an effect is stated (at least 2).</param>
    /// <param name="logCapacity">Cases kept in the log. The effects do not depend on it.</param>
    public void Configure(bool enabled, float probability = 0.1f, int seed = 0, float windowSeconds = 30f, int minCases = 8, int logCapacity = 100)
    {
        _probability = float.IsNaN(probability) ? 0f : Math.Clamp(probability, 0f, MaxProbability);
        _enabled = enabled && _probability > 0f;
        _window = Math.Max(5f, windowSeconds);
        _minCases = Math.Max(2, minCases);
        _logCapacity = Math.Max(1, logCapacity);
        _random = seed != 0 ? (ulong)(uint)seed : (ulong)BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0);
        Clear();
    }

    /// <summary> Forgets every case, also those being watched: they are not counted. The draws go on from where they were. </summary>
    public void Clear()
    {
        _groups.Clear();
        _watching.Clear();
        _log.Clear();
        _cycle.Clear();
        MissingCount = ExemptCount = 0;
    }

    /// <summary> True while the rule is held out: it must not act, whatever its conditions say. </summary>
    public bool IsBlocked(int rule, float now)
    {
        var c = CaseOf(rule, now);
        return c != null && !c.Applied;
    }

    /// <summary>
    /// Decides if a rule that is about to fire may do it. Call it only when its conditions and its cooldown are satisfied.
    /// </summary>
    /// <param name="canHoldOut">False when skipping the rule would not be safe: it then fires, and is left out of the comparison.</param>
    /// <param name="before">Score at the decision.</param>
    /// <param name="level">Score just before the decision as the verdicts measure it (the line through the moment before), for <see cref="TryGetBaseline"/>.</param>
    /// <returns><see langword="true"/> to apply the rule, <see langword="false"/> when it is held out (now, or since earlier in this window).</returns>
    public bool Allow(int rule, string ruleName, DecisionDirection direction, bool hasDirector, DirectorState state, float strength, float now,
        float before, float level, float easyThreshold, float difficultThreshold, bool canHoldOut)
    {
        if (!_enabled) return true;

        var current = CaseOf(rule, now);
        if (current != null) return current.Applied; // decided at the start of the window

        if (!canHoldOut)
        {
            ExemptCount++;
            return true;
        }

        var c = new Case
        {
            Time = now, Rule = rule, RuleName = ruleName, Direction = direction, HasDirector = hasDirector, State = state, Strength = strength,
            Probability = _probability, Applied = NextDouble() >= _probability, Before = before, Level = level, Easy = easyThreshold, Difficult = difficultThreshold
        };
        _watching.Add(c);
        _cycle.Add(c);
        _log.Add(c);
        if (_log.Count > _logCapacity) _log.RemoveAt(0);
        return c.Applied;
    }

    /// <summary> Ends a cycle of the rules: the cases started in it remember which other rules fired. </summary>
    public void EndCycle(List<int> firedRules)
    {
        foreach (var c in _cycle)
        {
            var others = new List<int>();
            foreach (var rule in firedRules)
                if (rule != c.Rule) others.Add(rule);
            if (others.Count > 0) c.Others = others.ToArray();
        }
        _cycle.Clear();
    }

    /// <summary> Stores one reading of the score. </summary>
    public void Sample(float time, float score)
    {
        foreach (var c in _watching)
        {
            // Only the second half counts, as for a verdict: in the first the effect is still building up.
            if (time < c.Time + _window * 0.5f || time > c.Time + _window + OutcomeEvaluator.SampleIntervalSeconds * 0.5f) continue;
            c.Sum += score;
            c.Samples++;
        }
    }

    /// <summary> Measures the cases whose window is over. </summary>
    public void Update(float now)
    {
        for (int i = 0; i < _watching.Count; i++)
        {
            var c = _watching[i];
            if (now - c.Time < _window) continue;

            _watching.RemoveAt(i--);
            Measure(c);
        }
    }

    void Measure(Case c)
    {
        var expected = _window * 0.5f / OutcomeEvaluator.SampleIntervalSeconds;
        if (c.Samples < OutcomeEvaluator.MinJudgedSamples || c.Samples < expected * OutcomeEvaluator.MinCoverage)
        {
            c.Status = HoldoutCaseStatus.Missing;
            MissingCount++;
            return;
        }

        var after = (float)(c.Sum / c.Samples);
        c.Improvement = c.Direction switch
        {
            DecisionDirection.Easier => c.Before - after,
            DecisionDirection.Harder => after - c.Before,
            _ => OutcomeEvaluator.DistanceFromBand(c.Before, c.Easy, c.Difficult) - OutcomeEvaluator.DistanceFromBand(after, c.Easy, c.Difficult)
        };
        c.Status = HoldoutCaseStatus.Measured;

        var key = new Key(c.Rule, c.Direction, StateCode(c.HasDirector, c.State), StrengthClass(c.Strength));
        if (!_groups.TryGetValue(key, out var g)) _groups.Add(key, g = new Group { RuleName = c.RuleName });
        if (c.Applied) g.Applied.Add(c.Improvement);
        else
        {
            g.HeldOut.Add(c.Improvement);
            g.HeldOutChange.Add(after - c.Level);
        }
        g.StrengthSum += c.Strength;
    }

    /// <summary>
    /// What the score did when this rule was held out in this situation, if there are enough cases. A held-out rule did nothing whatever its strength would
    /// have been, so every strength counts. Never for a decision made in the band, which has no direction.
    /// </summary>
    public bool TryGetBaseline(int rule, DecisionDirection direction, bool hasDirector, DirectorState state, out ControlBaseline baseline)
    {
        baseline = default;
        if (!_enabled || direction == DecisionDirection.Neutral) return false;

        var code = StateCode(hasDirector, state);
        var all = new Stats();
        foreach (var pair in _groups)
            if (pair.Key.Rule == rule && pair.Key.Direction == direction && pair.Key.StateCode == code) all.Add(pair.Value.HeldOutChange);

        if (all.Count < _minCases) return false;

        baseline = new ControlBaseline(true, (float)all.Mean, (float)Math.Sqrt(all.Variance), all.Count, all.Count, BaselineSource.Holdout);
        return true;
    }

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the effect of each rule in each situation, by rule, direction, Director state and strength.
    /// </summary>
    public void GetEffects(List<HoldoutEffect> result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        result.Clear();

        foreach (var (key, g) in _groups)
        {
            var enough = g.Applied.Count >= _minCases && g.HeldOut.Count >= _minCases;
            var error = enough ? Math.Sqrt(g.Applied.Variance / g.Applied.Count + g.HeldOut.Variance / g.HeldOut.Count) : double.NaN;
            result.Add(new HoldoutEffect(key.Rule, g.RuleName, key.Direction, key.StateCode > 0, key.StateCode > 0 ? (DirectorState)(key.StateCode - 1) : default,
                (float)(g.StrengthSum / (g.Applied.Count + g.HeldOut.Count)), g.Applied.Count, g.HeldOut.Count,
                g.Applied.Count > 0 ? (float)g.Applied.Mean : float.NaN, g.HeldOut.Count > 0 ? (float)g.HeldOut.Mean : float.NaN,
                enough ? (float)(g.Applied.Mean - g.HeldOut.Mean) : float.NaN, (float)error, enough));
        }

        result.Sort((a, b) =>
        {
            var r = a.RuleIndex.CompareTo(b.RuleIndex);
            if (r != 0) return r;
            r = a.Direction.CompareTo(b.Direction);
            if (r != 0) return r;
            r = StateCode(a.HasDirector, a.DirectorState).CompareTo(StateCode(b.HasDirector, b.DirectorState));
            return r != 0 ? r : a.Strength.CompareTo(b.Strength);
        });
    }

    /// <summary> Replaces the content of <paramref name="result"/> with the latest cases, oldest first. </summary>
    public void GetCases(List<HoldoutCase> result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        result.Clear();
        foreach (var c in _log)
            result.Add(new HoldoutCase(c.Time, c.Rule, c.RuleName, c.Direction, c.HasDirector, c.State, c.Strength, c.Applied, c.Probability,
                c.Others, c.Status, c.Improvement));
    }

    Case CaseOf(int rule, float now)
    {
        for (int i = _watching.Count - 1; i >= 0; i--)
            if (_watching[i].Rule == rule && now - _watching[i].Time < _window) return _watching[i];
        return null;
    }

    static int StateCode(bool hasDirector, DirectorState state) => hasDirector ? (int)state + 1 : 0;

    static int StrengthClass(float strength) => (int)Math.Round(Math.Log(Math.Max(0.01f, strength)) / Math.Log(StrengthStep));

    // SplitMix64: its own generator, so the draws depend only on the seed and never touch the one of the game.
    double NextDouble()
    {
        var z = _random += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return ((z ^ (z >> 31)) >> 11) * (1.0 / (1UL << 53));
    }
}
