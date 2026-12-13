using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Learns from the verdicts on the DDA decisions and changes the strategy of the rules: how strongly a rule acts, and how often.
/// It keeps one record for each situation of a rule (rule + direction + Director state), so a rule can work in one situation and not in another.
/// It does not know the manager, so it can be reused for another player.
/// </summary>
/// <remarks>
/// Policy, for the verdicts of one situation:
/// <list type="bullet">
/// <item>Effective: keep the strength that worked.</item>
/// <item>Neutral: nothing was needed, nothing is learned.</item>
/// <item>Ineffective: once there is enough evidence, act stronger; if it already acts at the maximum, trust in the rule goes low.</item>
/// <item>Counterproductive: act weaker at once (no evidence needed); if it already acts at the minimum, trust in the rule goes low.</item>
/// <item>Low trust: the rule fires less often (longer cooldown) and so is only tried now and then; one effective verdict brings it back.</item>
/// </list>
/// A verdict whose window was cut short never makes a rule act stronger or lose trust: it can only keep or lower the strength.
/// Step S3: only actionable verdicts count; a verdict made with a strength no longer in force (more than 10% from the current one) is ignored;
/// a change of strength, of cooldown or of trust needs two verdicts of the same kind from independent observations (a strong Counterproductive verdict is enough alone)
/// and 60 seconds since the last change in that situation; low trust ends when what was learned has faded below 5%.
/// What was learned fades with time (half-life), so the strategy follows a player that changes.
/// </remarks>
public sealed class AdaptiveLearner
{
    sealed class Bucket
    {
        public int Rule;
        public DecisionDirection Direction;
        public bool HasDirector;
        public DirectorState State;

        public float Strength = 1f, CooldownFactor = 1f;
        public float ValueSum, WeightSum;
        public float Seen; // weight of verdicts, not faded while the situation is in use: the gate of the first change of strategy
        public bool LowTrust;
        public float LastUpdate;
        public float LastFired = float.NegativeInfinity;
        public int Effective, Neutral, Ineffective, Counterproductive;

        // S3: a change of strategy waits for a second, independent verdict of the same kind (see Confirmed).
        public DecisionOutcome PendingKind = DecisionOutcome.Inconclusive; // Inconclusive = nothing waits
        public float PendingDecisionTime, PendingEvaluatedAt;
        public float LastChange = float.NegativeInfinity;

        public float Trust => WeightSum > 0f ? 0.5f + 0.5f * Math.Clamp(ValueSum / WeightSum, -1f, 1f) : 0.5f;
    }

    const float Epsilon = 1e-4f;

    // Step S3: a strategy changes only with evidence that the change comes from the decision itself.
    /// <summary> A verdict judges the strength in force only if the strength it was made with is this close (as a fraction) to the one in force now. </summary>
    const float LateTolerance = 0.1f;
    /// <summary> Seconds between two changes of strategy in one situation. </summary>
    const float MinChangeInterval = 60f;
    /// <summary> Counterproductive verdicts that may change the strategy alone: confidence, cleanliness and share of the credit at least this high. </summary>
    const float StrongConfidence = 0.8f, StrongCleanliness = 1f, StrongShare = 0.5f;
    /// <summary> Low trust ends when what was learned has faded below this fraction. </summary>
    const float LowTrustExpiry = 0.05f;

    float _minEvidence = 3f, _minStrength = 0.25f, _maxStrength = 2f, _escalation = 1.5f, _retreat = 0.5f, _maxCooldownFactor = 4f, _halfLife = 600f;

    readonly Dictionary<long, Bucket> _buckets = new();

    /// <summary> Number of situations that have a record. </summary>
    public int BucketCount => _buckets.Count;

    /// <summary>
    /// Sets the rules of the learning and forgets everything that was learned.
    /// </summary>
    /// <param name="minSamples">Weight of verdicts a situation needs before a rule can act stronger (a verdict counts 1, a partial one 0.5).</param>
    /// <param name="minStrength">Weakest a rule can act, as a multiple of its normal strength (0 to 1).</param>
    /// <param name="maxStrength">Strongest a rule can act (1 or more).</param>
    /// <param name="escalationFactor">Multiplier of the strength after an ineffective verdict (over 1).</param>
    /// <param name="retreatFactor">Multiplier of the strength after a counterproductive verdict (under 1).</param>
    /// <param name="maxCooldownFactor">Longest cooldown of a rule that has low trust, as a multiple of the normal one (1 or more).</param>
    /// <param name="halfLifeSeconds">Seconds after which what was learned counts half. 0 or less: it never fades.</param>
    public void Configure(int minSamples = 3, float minStrength = 0.25f, float maxStrength = 2f, float escalationFactor = 1.5f,
        float retreatFactor = 0.5f, float maxCooldownFactor = 4f, float halfLifeSeconds = 600f)
    {
        _minEvidence = Math.Max(0, minSamples);
        _minStrength = Math.Clamp(minStrength, 0.01f, 1f);
        _maxStrength = Math.Max(1f, maxStrength);
        _escalation = Math.Max(1.01f, escalationFactor);
        _retreat = Math.Clamp(retreatFactor, 0.01f, 0.99f);
        _maxCooldownFactor = Math.Max(1f, maxCooldownFactor);
        _halfLife = halfLifeSeconds;
        Clear();
    }

    /// <summary> Forgets everything that was learned. </summary>
    public void Clear() => _buckets.Clear();

    /// <summary>
    /// How strongly the rule should act now, as a multiple of its normal strength: 1 when nothing was learned.
    /// </summary>
    public float GetStrength(int rule, DecisionDirection direction, bool hasDirector, DirectorState state, float now)
    {
        if (!_buckets.TryGetValue(Key(rule, direction, hasDirector, state), out var b)) return 1f;
        return 1f + (b.Strength - 1f) * Decay(b, now);
    }

    /// <summary>
    /// How much longer than normal the cooldown of the rule is now: 1 when nothing was learned.
    /// </summary>
    public float GetCooldownFactor(int rule, DecisionDirection direction, bool hasDirector, DirectorState state, float now)
    {
        if (!_buckets.TryGetValue(Key(rule, direction, hasDirector, state), out var b)) return 1f;
        return 1f + (b.CooldownFactor - 1f) * Decay(b, now);
    }

    /// <summary>
    /// Tells if the rule may fire now: false while it is still inside its own, longer cooldown (the normal cooldown is the owner's job).
    /// </summary>
    /// <param name="baseCooldown">The normal cooldown, in seconds.</param>
    public bool CanFire(int rule, DecisionDirection direction, bool hasDirector, DirectorState state, float now, float baseCooldown)
    {
        if (!_buckets.TryGetValue(Key(rule, direction, hasDirector, state), out var b)) return true;

        var factor = 1f + (b.CooldownFactor - 1f) * Decay(b, now);
        if (factor <= 1f + Epsilon) return true;

        return now - b.LastFired >= baseCooldown * factor;
    }

    /// <summary> Tells the learner that the rule fired now. </summary>
    public void NoteFired(int rule, DecisionDirection direction, bool hasDirector, DirectorState state, float now)
    {
        GetOrCreate(rule, direction, hasDirector, state).LastFired = now;
    }

    /// <summary>
    /// Learns from a verdict. The strength it judges is the one the decision was made with (<see cref="DecisionRecord.Strength"/>).
    /// </summary>
    /// <returns>The change of strategy it caused, if any.</returns>
    public StrategyChange Learn(in DecisionEvaluation evaluation)
    {
        // Too overlapped to tell what it caused: nothing to learn, and no record of it.
        if (evaluation.Outcome == DecisionOutcome.Inconclusive) return StrategyChange.None;

        if (evaluation.Confidence <= 0) return StrategyChange.None;

        // Not a measurement: whatever the outcome says, there is nothing it was made from. (Such a verdict is Inconclusive with confidence 0; this keeps it so for good.)
        if (!evaluation.IsMeasured) return StrategyChange.None;

        // Reported and logged, but not something a strategy may rest on (see NotActionableReason).
        if (!evaluation.IsActionable) return StrategyChange.None;

        var d = evaluation.Decision;
        var b = GetOrCreate(d.RuleIndex, d.Direction, d.HasDirector, d.DirectorState);

        if (evaluation.Outcome == DecisionOutcome.Neutral)
        {
            b.Neutral++;
            return StrategyChange.None;
        }

        // What was learned so far fades before the new verdict is added.
        var now = evaluation.EvaluatedAt;
        var f = Decay(b, now);
        var inForce = 1f + (b.Strength - 1f) * Decay(b, d.Time); // the strength the rule was acting with when the decision was made, unless it was changed since

        // Low trust is a way to check a rule now and then, not a verdict for ever: once what it rests on has faded, it ends.
        if (b.LowTrust && _halfLife > 0f && f < LowTrustExpiry)
        {
            b.LowTrust = false;
            b.PendingKind = DecisionOutcome.Inconclusive;
        }
        b.ValueSum *= f;
        b.WeightSum *= f;
        if (f < 0.5f) b.Seen *= f; // only a long silence makes the old verdicts count less for the gate
        b.Strength = 1f + (b.Strength - 1f) * f;
        b.CooldownFactor = 1f + (b.CooldownFactor - 1f) * f;
        b.LastUpdate = now;

        // A late verdict: the decision was made with a strength that is no longer the one in force, so what it shows is not about the strategy of now.
        if (!NearStrength(d.Strength > 0f ? Math.Clamp(d.Strength, _minStrength, _maxStrength) : 1f, inForce))
            return StrategyChange.None;

        // How much the verdict counts: a partial window counts less, a doubtful measurement counts less, and rules that fired together share it.
        var weight = Math.Max(0f, evaluation.Weight) * Math.Clamp(evaluation.Confidence, 0f, 1f) / Math.Max(1, evaluation.SimultaneousCount);
        b.WeightSum += weight;
        b.Seen += weight;
        var value = evaluation.Outcome switch
        {
            DecisionOutcome.Effective => 1f,
            DecisionOutcome.Ineffective => -0.5f,
            _ => -1f
        };
        b.ValueSum += weight * value;

        var applied = d.Strength > 0f ? Math.Clamp(d.Strength, _minStrength, _maxStrength) : 1f;

        switch (evaluation.Outcome)
        {
            case DecisionOutcome.Effective:
            {
                b.Effective++;
                b.PendingKind = DecisionOutcome.Inconclusive;
                var recovered = b.LowTrust;
                b.LowTrust = false;
                b.CooldownFactor = 1f;
                b.Strength = applied; // keep the strength that worked
                if (!recovered) return StrategyChange.None;
                b.LastChange = now;
                return StrategyChange.Recovered;
            }

            case DecisionOutcome.Ineffective:
            {
                b.Ineffective++;
                if (evaluation.IsPartial || b.Seen < _minEvidence) return StrategyChange.None;
                if (!Confirmed(b, evaluation)) return StrategyChange.None;

                if (b.LowTrust)
                {
                    b.CooldownFactor = Math.Min(_maxCooldownFactor, b.CooldownFactor * 2f);
                    b.LastChange = now;
                    return StrategyChange.None;
                }

                b.LastChange = now;
                if (applied < _maxStrength - Epsilon)
                {
                    b.Strength = Math.Min(_maxStrength, applied * _escalation);
                    return StrategyChange.Escalated;
                }

                // Still failing at the maximum strength: the rule does not move this score. Try it now and then, at its normal strength.
                EnterLowTrust(b, 1f);
                return StrategyChange.LowTrust;
            }

            default:
            {
                b.Counterproductive++;
                if (!Confirmed(b, evaluation)) return StrategyChange.None;

                b.LastChange = now;
                if (b.LowTrust)
                {
                    b.CooldownFactor = Math.Min(_maxCooldownFactor, b.CooldownFactor * 2f);
                    b.Strength = _minStrength;
                    return StrategyChange.None;
                }

                // Harm needs no minimum of evidence, and a partial window is enough: but it must be confirmed (see Confirmed).
                if (applied > _minStrength + Epsilon)
                {
                    b.Strength = Math.Max(_minStrength, applied * _retreat);
                    return StrategyChange.Retreated;
                }

                // Harmful even at the minimum strength: try it now and then, and cautiously.
                EnterLowTrust(b, _minStrength);
                return StrategyChange.LowTrust;
            }
        }
    }

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with what was learned for each situation that has verdicts, by rule, direction and state.
    /// </summary>
    public void CopyTo(List<RuleTrust> result, float now)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        result.Clear();

        foreach (var b in _buckets.Values)
        {
            if (b.Effective + b.Neutral + b.Ineffective + b.Counterproductive == 0) continue;

            var f = Decay(b, now);
            var low = b.LowTrust && !(_halfLife > 0f && f < LowTrustExpiry);
            result.Add(new RuleTrust(b.Rule, b.Direction, b.HasDirector, b.State,
                1f + (b.Strength - 1f) * f, 1f + (b.CooldownFactor - 1f) * f, b.Trust, b.WeightSum * f, low,
                b.Effective, b.Neutral, b.Ineffective, b.Counterproductive));
        }

        result.Sort((a, c) =>
        {
            var r = a.RuleIndex.CompareTo(c.RuleIndex);
            if (r != 0) return r;
            r = a.Direction.CompareTo(c.Direction);
            if (r != 0) return r;
            return Code(a.HasDirector, a.DirectorState).CompareTo(Code(c.HasDirector, c.DirectorState));
        });
    }

    static bool NearStrength(float applied, float current) => Math.Abs(applied - current) <= LateTolerance * Math.Max(current, Epsilon) + Epsilon;

    /// <summary>
    /// Tells if the change of strategy that this Ineffective or Counterproductive verdict asks for may happen now.
    /// It needs 60 seconds since the last change in the situation, and either a second verdict of the same kind from an independent observation
    /// (its decision came after the window of the first one was judged, and the first is not older than the half-life), or a strong Counterproductive verdict alone.
    /// The first verdict, when it does not suffice, waits as evidence.
    /// </summary>
    bool Confirmed(Bucket b, in DecisionEvaluation e)
    {
        var now = e.EvaluatedAt;
        if (now - b.LastChange < MinChangeInterval) return false;

        var strong = e.Outcome == DecisionOutcome.Counterproductive && e.Confidence >= StrongConfidence
            && e.Cleanliness >= StrongCleanliness - Epsilon && e.CreditShare >= StrongShare;
        if (strong)
        {
            b.PendingKind = DecisionOutcome.Inconclusive;
            return true;
        }

        var waiting = b.PendingKind == e.Outcome && (_halfLife <= 0f || now - b.PendingEvaluatedAt <= _halfLife);
        if (waiting && e.Decision.Time >= b.PendingEvaluatedAt)
        {
            b.PendingKind = DecisionOutcome.Inconclusive;
            return true;
        }

        // Not confirmed. A verdict that overlaps the one that waits adds nothing: the older one stays. Anything else takes its place.
        if (!waiting)
        {
            b.PendingKind = e.Outcome;
            b.PendingDecisionTime = e.Decision.Time;
            b.PendingEvaluatedAt = now;
        }
        return false;
    }

    void EnterLowTrust(Bucket b, float probeStrength)
    {
        b.LowTrust = true;
        b.Strength = probeStrength;
        b.CooldownFactor = Math.Min(_maxCooldownFactor, 2f);
    }

    float Decay(Bucket b, float now)
    {
        if (_halfLife <= 0f || now <= b.LastUpdate) return 1f;
        return (float)Math.Pow(0.5, (now - b.LastUpdate) / _halfLife);
    }

    Bucket GetOrCreate(int rule, DecisionDirection direction, bool hasDirector, DirectorState state)
    {
        var key = Key(rule, direction, hasDirector, state);
        if (!_buckets.TryGetValue(key, out var b))
        {
            b = new Bucket { Rule = rule, Direction = direction, HasDirector = hasDirector, State = state };
            _buckets.Add(key, b);
        }
        return b;
    }

    static int Code(bool hasDirector, DirectorState state) => hasDirector ? (int)state + 1 : 0;

    static long Key(int rule, DecisionDirection direction, bool hasDirector, DirectorState state) =>
        (((long)rule * 4) + (int)direction) * 16 + Code(hasDirector, state);
}
