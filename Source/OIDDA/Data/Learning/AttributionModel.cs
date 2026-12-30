using OIDDA.Data;
using System;

namespace OIDDA;

/// <summary>
/// Estimates how much of the change of the base score after a decision is the decision's, and how much would have happened anyway.
/// </summary>
/// <remarks>
/// What is expected without the decision starts from the score at the decision, measured on the window before it. Two optional bets can move
/// it: the trend the score already had (damped, so it does not run on forever) and the score going back to the typical level of the Director
/// state. Both are off by default: with one window of data a natural recovery and an effect of the rule look the same, so the size of the
/// recovery is a guess (see Docs/AdaptiveLearning.md). With enough controls (stretches of time without a decision that started in the same
/// situation) what the score did by itself is measured instead, and replaces the bets. The effect is how far the observed score ended from the
/// expected one, in the direction the decision pushed it. It is an estimate, not a causal proof: the <c>Confidence</c> tells how well it could be measured.
/// </remarks>
public static class AttributionModel
{
    /// <summary>
    /// Compares the second half of the observation window with what was expected from the moment before the decision.
    /// </summary>
    /// <param name="pre">The moment before the decision (needs a baseline).</param>
    /// <param name="decisionTime">Time of the decision: the score before it is the line of the window taken there, not the window's mean.</param>
    /// <param name="afterMean">Mean base score over the second half of the window.</param>
    /// <param name="afterCount">Samples in that half.</param>
    /// <param name="afterCenterTime">Time the second half is centred on.</param>
    /// <param name="fullChange">Change of the score that counts as a complete success.</param>
    /// <param name="controls">What the score did by itself in situations like this one: when it has enough, it replaces the trend and the level.</param>
    /// <param name="direction">Which way the decision was meant to push the score.</param>
    public static AttributionResult Estimate(in PreWindow pre, float decisionTime, float afterMean, int afterCount, float afterCenterTime,
        in AttributionOptions options, float easyThreshold, float difficultThreshold, float fullChange, ControlBaseline controls = default,
        DecisionDirection direction = DecisionDirection.Neutral)
    {
        var before = Math.Clamp(pre.ValueAt(decisionTime), 0f, 1f);
        var dt = Math.Max(0f, afterCenterTime - decisionTime);

        // The trend continues for a while (up to about TrendHorizonSeconds of it), not for ever.
        var horizon = options.TrendHorizonSeconds;
        var reach = horizon > 0f ? horizon * (1f - (float)Math.Exp(-dt / horizon)) : 0f;
        var expected = before + pre.Slope * reach;
        if (controls.Has) reach = 0f; // the controls already hold whatever the score does by itself: no trend on top

        // The score goes back towards the typical level of the state, with a time constant of ReversionSeconds.
        var source = horizon > 0f ? BaselineSource.TrendOnly : BaselineSource.PreWindowOnly;
        if (controls.Has)
        {
            // What the score did over stretches of time that started like this one and had no decision: that is what is expected.
            expected = before + controls.MeanChange;
            source = controls.Source == BaselineSource.Holdout ? BaselineSource.Holdout : BaselineSource.Controls;
        }
        else if (pre.HasLevel && options.ReversionSeconds > 0f)
        {
            var keep = (float)Math.Exp(-dt / options.ReversionSeconds);
            expected = pre.Level + (expected - pre.Level) * keep;
            source = BaselineSource.TrendAndLevel;
        }

        expected = Math.Clamp(expected, 0f, 1f);

        // How far the score ended from where it was expected, in the direction the decision was meant to push it. Not the distance from the band: that stops
        // at zero as soon as the score is back in it, which hides how much a rule moved it. Without a direction (a decision made inside the band) it is the distance.
        var effect = direction == DecisionDirection.Easier ? expected - afterMean
                   : direction == DecisionDirection.Harder ? afterMean - expected
                   : DistanceFromBand(expected, easyThreshold, difficultThreshold) - DistanceFromBand(afterMean, easyThreshold, difficultThreshold);

        // How uncertain is "observed minus expected": the noise of the score before (at the decision, at the edge of the window), the noise
        // of the mean after, and the uncertainty of the trend that was extrapolated.
        var n = Math.Max(1, afterCount);
        var beforeNoise = pre.ValueSigmaAt(decisionTime);
        var afterNoise = pre.Sigma / (float)Math.Sqrt(n);
        var trendNoise = pre.SlopeSigma * reach;
        var noise = (float)Math.Sqrt(beforeNoise * beforeNoise + afterNoise * afterNoise + trendNoise * trendNoise);

        // Controls vary from one to the next: that spread is the natural variability of the change, and the mean of the controls is itself uncertain.
        if (controls.Has)
            noise = Math.Max(noise, controls.Spread * (float)Math.Sqrt(1f + 1f / Math.Max(1f, controls.EffectiveCount)));

        // Confidence: enough samples before the decision, and a noise that is small against the change that matters.
        var wanted = Math.Max(2f, options.PreWindowSeconds / OutcomeEvaluator.SampleIntervalSeconds);
        var coverage = Math.Clamp(pre.Count / wanted, 0f, 1f);
        var reliability = fullChange / (fullChange + options.NoiseSigma * noise);

        return new AttributionResult(before, expected, afterMean, afterMean - before, expected - before, effect, noise, coverage * reliability, source);
    }

    static float DistanceFromBand(float score, float easy, float difficult) => OutcomeEvaluator.DistanceFromBand(score, easy, difficult);
}
