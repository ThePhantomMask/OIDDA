using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Estimates the skill of the player from won and lost challenges, apart from how hard they were.
/// It does not know the manager or the clock (the owner tells it how much time passed), so it can be reused for another player.
/// </summary>
/// <remarks>
/// Elo / Rasch model: P(success) = 1 / (1 + exp(-(skill - difficulty) / scale)), then skill += K x (outcome - P), with outcome 1 or 0.
/// Skill and difficulty are both 0-100 points and <c>scale</c> is how many points make one logit, so the skill is the difficulty at which
/// the player wins half of the times.
/// The skill has an uncertainty (a standard deviation, in points). An attempt lowers it by what the attempt can teach, P x (1 - P): the most
/// when the outcome was open, almost nothing when it was certain. Time raises it again (the player may have changed), up to the initial one.
/// K comes from it, as in Glicko: large while little is known, small later.
/// </remarks>
public sealed class SkillEstimator
{
    /// <summary> Skill before any attempt: the middle of the scale. </summary>
    public const float InitialSkill = 50f;

    float _scale = 15f, _initialUncertainty = 25f, _growth = 3f;
    double _skill = InitialSkill, _variance = 625.0;

    // Difficulty at the start of each open challenge. NaN: it was not known.
    readonly Dictionary<string, float> _open = new();

    /// <summary> Estimated skill, 0-100: the difficulty at which the player wins half of the times. 50 before any attempt. </summary>
    public float Skill => (float)_skill;

    /// <summary> Uncertainty of the skill, in points (one standard deviation). </summary>
    public float Uncertainty => (float)Math.Sqrt(_variance);

    /// <summary> How much the skill can be trusted, 0-1: 1 - uncertainty / initial uncertainty. 0 before any attempt. </summary>
    public float Confidence => AttemptCount == 0 ? 0f : Math.Clamp(1f - Uncertainty / _initialUncertainty, 0f, 1f);

    /// <summary> Attempts the estimate has learned from. </summary>
    public int AttemptCount { get; private set; }

    /// <summary> Challenges started and not yet ended or cancelled. </summary>
    public int OpenCount => _open.Count;

    /// <summary>
    /// Sets the scale of the model and forgets everything.
    /// </summary>
    /// <param name="scale">Points of difficulty that make one logit (at least 1). With 15, a challenge 15 points under the skill is won 73% of the times.</param>
    /// <param name="initialUncertainty">Uncertainty before any attempt, in points (at least 1). It never grows over this.</param>
    /// <param name="growthPerMinute">Uncertainty gained in one minute without attempts, in points. Variances add up: n minutes give sqrt(n) times this. 0: it never grows.</param>
    public void Configure(float scale = 15f, float initialUncertainty = 25f, float growthPerMinute = 3f)
    {
        _scale = Positive(scale, 1f, 15f);
        _initialUncertainty = Positive(initialUncertainty, 1f, 25f);
        _growth = Positive(growthPerMinute, 0f, 0f);
        Reset();
    }

    /// <summary> Forgets the estimate and the open challenges (which do not count as failures). </summary>
    public void Reset()
    {
        _skill = InitialSkill;
        _variance = (double)_initialUncertainty * _initialUncertainty;
        AttemptCount = 0;
        _open.Clear();
    }

    /// <summary>
    /// Goes on from an estimate made earlier. Open challenges are dropped.
    /// </summary>
    /// <param name="uncertainty">Uncertainty it had, in points.</param>
    /// <param name="attempts">Attempts it had learned from.</param>
    /// <param name="extraUncertainty">Uncertainty to add for the time in between, in points (variances add up; never over the initial one).</param>
    public void Restore(float skill, float uncertainty, int attempts, float extraUncertainty)
    {
        Reset();
        if (attempts <= 0 || !float.IsFinite(skill) || !float.IsFinite(uncertainty) || uncertainty <= 0f || float.IsNaN(extraUncertainty)) return;

        _skill = Math.Clamp(skill, 0f, 100f);
        _variance = Math.Min(_variance, (double)uncertainty * uncertainty + (double)extraUncertainty * extraUncertainty);
        AttemptCount = attempts;
    }

    /// <summary> Raises the uncertainty for the time passed: the skill of the player may have changed meanwhile. </summary>
    public void Advance(double seconds)
    {
        if (!(seconds > 0.0)) return;
        _variance = Math.Min((double)_initialUncertainty * _initialUncertainty, _variance + (double)_growth * _growth * seconds / 60.0);
    }

    /// <summary> How likely the player is to win a challenge of this difficulty (0-100), with the skill estimated now. </summary>
    public float SuccessProbability(float difficulty) => (float)Probability(difficulty);

    /// <summary>
    /// Learns from one attempt.
    /// </summary>
    /// <param name="difficulty">Difficulty of the challenge, 0-100.</param>
    /// <returns><see langword="false"/> when the difficulty is not a number: nothing is learned.</returns>
    public bool AddAttempt(bool success, float difficulty)
    {
        if (float.IsNaN(difficulty)) return false;

        double p = Probability(Math.Clamp(difficulty, 0f, 100f));
        double s2 = (double)_scale * _scale;
        _variance = 1.0 / (1.0 / _variance + p * (1.0 - p) / s2);
        double k = _variance / s2; // in logits; times the scale it is in points
        _skill = Math.Clamp(_skill + k * _scale * ((success ? 1.0 : 0.0) - p), 0.0, 100.0);
        if (AttemptCount < int.MaxValue) AttemptCount++;
        return true;
    }

    /// <summary>
    /// Remembers the difficulty at the start of a challenge. A challenge with the same id that was still open is abandoned: it does not count.
    /// </summary>
    /// <param name="difficulty">Difficulty now, 0-100. NaN when it is not known: the end of the challenge then teaches nothing.</param>
    public void BeginAttempt(string challengeId, float difficulty) => _open[challengeId ?? ""] = difficulty;

    /// <summary>
    /// Ends a challenge and learns from it, with the difficulty it started with. Only once: the challenge is then closed.
    /// </summary>
    /// <param name="wasOpen"><see langword="false"/> when no challenge with this id was open (never started, already ended or cancelled): nothing is learned.</param>
    /// <returns><see langword="true"/> when the estimate learned from it.</returns>
    public bool EndAttempt(string challengeId, bool success, out bool wasOpen)
    {
        wasOpen = _open.Remove(challengeId ?? "", out float difficulty);
        return wasOpen && AddAttempt(success, difficulty);
    }

    /// <summary> Abandons a challenge: it counts neither as a success nor as a failure. </summary>
    /// <returns><see langword="false"/> when no challenge with this id was open.</returns>
    public bool CancelAttempt(string challengeId) => _open.Remove(challengeId ?? "");

    double Probability(double difficulty) => 1.0 / (1.0 + Math.Exp(-(_skill - difficulty) / _scale));

    static float Positive(float value, float min, float fallback) => float.IsNaN(value) ? fallback : Math.Max(min, value);
}
