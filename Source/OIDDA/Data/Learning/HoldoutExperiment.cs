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
/// A holdout can be interrupted (<see cref="Interrupt"/>): the rule is free again, but the case stays held out and is measured to the end, as every other one. Taking it out would
/// leave only the holdouts that went well, and moving it to the applied ones would mix up the draw. So the effect is that of the draw: the interruptions usually make it smaller, but do not bias the draw.
/// The effect is the difference of the two means. In one session its standard error (Welch) takes the cases as independent, which cases close in time are not quite;
/// with more sessions see <see cref="SessionPool"/>.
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
        public bool HasDirector, Applied, CanInterrupt, Interrupted, Postponed;
        public DirectorState State;
        public int[] Others = Array.Empty<int>();
        public HoldoutCaseStatus Status = HoldoutCaseStatus.Watching;
        public float Improvement = float.NaN;
        public double Sum;
        public int Samples;
    }

    sealed class Group
    {
        public string RuleName;
        public SampleStats Applied, HeldOut, HeldOutChange;
        public double StrengthSum, Probability;
        public int Interrupted;
        public int Cases => Applied.Count + HeldOut.Count;
    }

    readonly record struct Key(int Rule, DecisionDirection Direction, int StateCode, int StrengthClass);

    // The cases of this session measured by this manager.
    readonly Dictionary<Key, Group> _groups = new();

    // Saved sessions, oldest first. The one with the id of this session holds the cases of its earlier levels.
    readonly List<SavedSession> _saved = new();
    string _sessionId = "";
    Func<long> _clock = () => 0;
    double _halfLifeDays = 30.0;
    int _maxSessions = 20;

    // For each rule, what it is called and what it is in a save. Null: it cannot be saved.
    (string Key, string Fingerprint)?[] _rules = Array.Empty<(string, string)?>();
    readonly Dictionary<string, int> _ruleByKey = new();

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

    /// <summary> Forgets every case, also those being watched (they are not counted) and those of the saved sessions. The draws go on from where they were. </summary>
    public void Clear()
    {
        _saved.Clear();
        _groups.Clear();
        _watching.Clear();
        _log.Clear();
        _cycle.Clear();
        MissingCount = ExemptCount = 0;
    }

    /// <summary>
    /// Ends the block of every rule held out now that may be interrupted, because going on would not be safe. The cases stay in the comparison as held out.
    /// </summary>
    /// <param name="interrupted">When not null, receives the rules that are free again.</param>
    public void Interrupt(float now, List<int> interrupted = null)
    {
        foreach (var c in _watching)
        {
            if (c.Applied || c.Interrupted || !c.CanInterrupt || now - c.Time >= _window) continue;
            c.Interrupted = c.Postponed = true;
            interrupted?.Add(c.Rule);
        }
    }

    /// <summary> True when a rule set free by <see cref="Interrupt"/> has not acted yet in its window: it is owed the firing the holdout took from it. </summary>
    public bool IsPostponed(int rule, float now) => CaseOf(rule, now) is { Postponed: true };

    /// <summary> True when <see cref="IsPostponed"/> is, for any rule. </summary>
    public bool HasPostponed(float now)
    {
        foreach (var c in _watching)
            if (c.Postponed && now - c.Time < _window) return true;
        return false;
    }

    /// <summary> The rule has fired: nothing is owed to it any more. </summary>
    public void NoteFired(int rule, float now)
    {
        if (CaseOf(rule, now) is { } c) c.Postponed = false;
    }

    /// <summary> True while the rule is held out: it must not act, whatever its conditions say. </summary>
    public bool IsBlocked(int rule, float now)
    {
        var c = CaseOf(rule, now);
        return c != null && !c.Applied && !c.Interrupted;
    }

    /// <summary>
    /// Decides if a rule that is about to fire may do it. Call it only when its conditions and its cooldown are satisfied.
    /// </summary>
    /// <param name="canHoldOut">False when skipping the rule would not be safe: it then fires, and is left out of the comparison.</param>
    /// <param name="before">Score at the decision.</param>
    /// <param name="level">Score just before the decision as the verdicts measure it (the line through the moment before), for <see cref="TryGetBaseline"/>.</param>
    /// <param name="canInterrupt">False when skipping the rule is safe whatever happens: <see cref="Interrupt"/> then leaves it alone.</param>
    /// <returns><see langword="true"/> to apply the rule, <see langword="false"/> when it is held out (now, or since earlier in this window).</returns>
    public bool Allow(int rule, string ruleName, DecisionDirection direction, bool hasDirector, DirectorState state, float strength, float now,
        float before, float level, float easyThreshold, float difficultThreshold, bool canHoldOut, bool canInterrupt = true)
    {
        if (!_enabled) return true;

        var current = CaseOf(rule, now);
        if (current != null) return current.Applied || current.Interrupted; // decided at the start of the window

        if (!canHoldOut)
        {
            ExemptCount++;
            return true;
        }

        var c = new Case
        {
            Time = now, Rule = rule, RuleName = ruleName, Direction = direction, HasDirector = hasDirector, State = state, Strength = strength,
            Probability = _probability, Applied = NextDouble() >= _probability, Before = before, Level = level, Easy = easyThreshold, Difficult = difficultThreshold,
            CanInterrupt = canInterrupt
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
        if (!_groups.TryGetValue(key, out var g)) _groups.Add(key, g = new Group { RuleName = c.RuleName, Probability = c.Probability });
        if (c.Applied) g.Applied.Add(c.Improvement);
        else
        {
            g.HeldOut.Add(c.Improvement);
            g.HeldOutChange.Add(after - c.Level);
            if (c.Interrupted) g.Interrupted++;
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
        var changes = new List<SessionPool.Entry>();
        foreach (var (weight, groups) in Sessions())
            foreach (var (key, g) in groups)
                if (key.Rule == rule && key.Direction == direction && key.StateCode == code)
                    changes.Add(new SessionPool.Entry { Weight = weight, Probability = g.Probability, HeldOut = g.HeldOutChange });

        var all = SessionPool.HeldOut(changes);
        if (!Enough(all)) return false;

        baseline = new ControlBaseline(true, (float)all.Mean, (float)Math.Sqrt(all.Variance), (float)all.EffectiveCount, all.Count, BaselineSource.Holdout);
        return true;
    }

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the effect of each rule in each situation, by rule, direction, Director state and strength.
    /// </summary>
    public void GetEffects(List<HoldoutEffect> result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        result.Clear();

        var all = new Dictionary<Key, (string Name, double StrengthSum, int Interrupted, List<SessionPool.Entry> Entries)>();
        foreach (var (weight, groups) in Sessions())
        {
            foreach (var (key, g) in groups)
            {
                if (!all.TryGetValue(key, out var group)) group = (g.RuleName, 0.0, 0, new List<SessionPool.Entry>());
                group.Entries.Add(new SessionPool.Entry { Weight = weight, Probability = g.Probability, Applied = g.Applied, HeldOut = g.HeldOut });
                all[key] = (group.Name, group.StrengthSum + g.StrengthSum, group.Interrupted + g.Interrupted, group.Entries);
            }
        }

        foreach (var (key, group) in all)
        {
            var applied = SessionPool.Applied(group.Entries);
            var heldOut = SessionPool.HeldOut(group.Entries);
            var enough = Enough(applied) && Enough(heldOut);
            result.Add(new HoldoutEffect(key.Rule, group.Name, key.Direction, key.StateCode > 0, key.StateCode > 0 ? (DirectorState)(key.StateCode - 1) : default,
                (float)(group.StrengthSum / (applied.Count + heldOut.Count)), applied.Count, heldOut.Count,
                applied.Count > 0 ? (float)applied.Mean : float.NaN, heldOut.Count > 0 ? (float)heldOut.Mean : float.NaN,
                enough ? (float)(applied.Mean - heldOut.Mean) : float.NaN,
                enough ? (float)SessionPool.StandardError(group.Entries, applied, heldOut) : float.NaN, enough, group.Entries.Count, group.Interrupted));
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
                c.Others, c.Status, c.Improvement, c.Interrupted));
    }

    // Old sessions count less: enough cases means enough after that.
    bool Enough(in SessionPool.Arm arm) => arm.Remaining >= _minCases - 1e-6;

    #region Saved sessions

    /// <summary> Sets how the saved sessions are used. </summary>
    /// <param name="rules">For each rule of the config, its name and its fingerprint; null for a rule that cannot be saved.</param>
    /// <param name="sessionId">The session being played.</param>
    /// <param name="clock">Real time in seconds: the game time starts again at every session.</param>
    internal void ConfigureSessions((string, string)?[] rules, string sessionId, Func<long> clock, float halfLifeDays, int maxSessions)
    {
        _rules = rules;
        _ruleByKey.Clear();
        for (int i = 0; i < rules.Length; i++)
            if (rules[i] is { } r) _ruleByKey[r.Item1] = i;
        _sessionId = sessionId;
        _clock = clock;
        _halfLifeDays = halfLifeDays;
        _maxSessions = Math.Max(1, maxSessions);
    }

    /// <summary>
    /// Replaces everything with these sessions. The cases of a rule that has changed since are dropped; those of a rule that is not in this config are kept aside
    /// (another level may have it).
    /// </summary>
    /// <param name="dropped">Receives the names of the rules whose cases were dropped.</param>
    internal void Import(List<SavedSession> sessions, ICollection<string> dropped)
    {
        Clear();
        foreach (var s in sessions)
        {
            var kept = new List<SavedGroup>();
            foreach (var g in s.Groups)
            {
                if (_ruleByKey.TryGetValue(g.Rule, out int i) && _rules[i].Value.Fingerprint != g.Fingerprint) dropped.Add(g.Rule);
                else kept.Add(g);
            }
            if (kept.Count > 0) _saved.Add(new SavedSession { Id = s.Id, EndedAt = s.EndedAt, Groups = kept });
        }
        _saved.Sort((a, b) => a.EndedAt.CompareTo(b.EndedAt));
        Trim(_saved);
    }

    /// <summary> The saved sessions and this one, oldest first. Cases still being watched are not in it. </summary>
    internal List<SavedSession> Export()
    {
        var result = new List<SavedSession>();
        SavedSession current = null;
        foreach (var s in _saved)
        {
            if (s.Id == _sessionId) current = s;
            else result.Add(s);
        }

        var groups = new List<SavedGroup>();
        foreach (var (key, g) in CurrentGroups(current))
        {
            if (key.Rule >= _rules.Length || _rules[key.Rule] is not { } rule) continue;
            var saved = new SavedGroup
            {
                Rule = rule.Key, Fingerprint = rule.Fingerprint, Direction = (int)key.Direction, State = key.StateCode, StrengthClass = key.StrengthClass,
                Strength = g.StrengthSum / g.Cases, Probability = g.Probability,
                Applied = SavedStats.From(g.Applied), HeldOut = SavedStats.From(g.HeldOut), HeldOutChange = SavedStats.From(g.HeldOutChange), Interrupted = g.Interrupted
            };
            if (saved.IsValid) groups.Add(saved); // one bad group would make the whole save unreadable
        }
        if (current != null)
            foreach (var g in current.Groups)
                if (!_ruleByKey.ContainsKey(g.Rule)) groups.Add(g);

        if (groups.Count > 0)
            result.Add(new SavedSession { Id = _sessionId, EndedAt = _groups.Count > 0 || current == null ? Math.Max(0, _clock()) : current.EndedAt, Groups = groups });
        Trim(result);
        return result;
    }

    void Trim(List<SavedSession> sessions)
    {
        if (sessions.Count > _maxSessions) sessions.RemoveRange(0, sessions.Count - _maxSessions);
    }

    // Every session with its weight. The levels of this session are put together first: they are one session.
    IEnumerable<(double Weight, Dictionary<Key, Group> Groups)> Sessions()
    {
        SavedSession current = null;
        var now = _clock();
        foreach (var s in _saved)
        {
            if (s.Id == _sessionId) { current = s; continue; }

            var groups = new Dictionary<Key, Group>();
            AddSaved(groups, s);
            if (groups.Count == 0) continue;
            var days = Math.Max(0.0, (now - s.EndedAt) / 86400.0);
            yield return (_halfLifeDays > 0.0 ? Math.Max(1e-9, Math.Pow(0.5, days / _halfLifeDays)) : 1.0, groups);
        }
        yield return (1.0, CurrentGroups(current));
    }

    Dictionary<Key, Group> CurrentGroups(SavedSession earlierLevels)
    {
        if (earlierLevels == null) return _groups;

        var groups = new Dictionary<Key, Group>();
        AddSaved(groups, earlierLevels);
        foreach (var (key, g) in _groups) Merge(groups, key, g);
        return groups;
    }

    void AddSaved(Dictionary<Key, Group> groups, SavedSession session)
    {
        foreach (var g in session.Groups)
        {
            if (!_ruleByKey.TryGetValue(g.Rule, out int rule)) continue;
            Merge(groups, new Key(rule, (DecisionDirection)g.Direction, g.State, g.StrengthClass), new Group
            {
                RuleName = g.Rule, Probability = g.Probability, StrengthSum = g.Strength * ((double)g.Applied.Count + g.HeldOut.Count),
                Applied = g.Applied.ToStats(), HeldOut = g.HeldOut.ToStats(), HeldOutChange = g.HeldOutChange.ToStats(), Interrupted = g.Interrupted
            });
        }
    }

    // Always into a new group: the ones put in are left as they are.
    static void Merge(Dictionary<Key, Group> groups, Key key, Group g)
    {
        var sum = new Group { RuleName = g.RuleName, Probability = g.Probability };
        if (groups.TryGetValue(key, out var old))
        {
            if (old.Cases + g.Cases > 0) sum.Probability = (old.Probability * old.Cases + g.Probability * g.Cases) / (old.Cases + g.Cases);
            sum.Applied = old.Applied;
            sum.HeldOut = old.HeldOut;
            sum.HeldOutChange = old.HeldOutChange;
            sum.StrengthSum = old.StrengthSum;
            sum.Interrupted = old.Interrupted;
        }
        sum.Applied.Add(g.Applied);
        sum.HeldOut.Add(g.HeldOut);
        sum.HeldOutChange.Add(g.HeldOutChange);
        sum.StrengthSum += g.StrengthSum;
        sum.Interrupted += g.Interrupted;
        groups[key] = sum;
    }

    #endregion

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
