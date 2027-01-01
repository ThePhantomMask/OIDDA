using System;

namespace OIDDA;

/// <summary>
/// Probability that a resource runs out within a horizon, from the mean and the variance of what was lost in each second (Hunicke and Chapman, Hamlet).
/// Only the losses count: what the player finds raises the level, not the forecast of the demand. No engine calls, no allocations.
/// </summary>
internal sealed class ShortfallEstimator
{
    const float TickSeconds = 1f;
    // A longer frame is a loading or a pause, not game.
    const float MaxFrameSeconds = 5f;

    readonly float _emptyLevel, _horizonTicks, _minTicks;
    readonly double _alpha;

    double _mean, _variance;
    float _level = float.NaN, _tickTime, _tickLoss;
    int _ticks;

    public ShortfallEstimator(float emptyLevel, float horizonSeconds, float halfLifeSeconds, float minObservedSeconds)
    {
        _emptyLevel = emptyLevel;
        _horizonTicks = AtLeastOne(horizonSeconds) / TickSeconds;
        _minTicks = AtLeastOne(minObservedSeconds) / TickSeconds;
        _alpha = 1.0 - Math.Pow(0.5, TickSeconds / AtLeastOne(halfLifeSeconds));
    }

    // NaN too.
    static float AtLeastOne(float seconds) => seconds > 1f ? seconds : 1f;

    /// <summary> False until the resource has been watched long enough, and while it has no value. </summary>
    public bool IsKnown => _ticks >= _minTicks && !float.IsNaN(_level);

    /// <summary> Probability (0-1) that the resource runs out within the horizon. 0 while it is not known. </summary>
    public float Risk
    {
        get
        {
            // Nothing lost so far: an empty resource nobody uses is not a shortfall.
            if (!IsKnown || _mean <= 0.0) return 0f;

            double left = _level - _emptyLevel;
            if (left <= 0.0) return 1f;

            // The losses of each second are taken as independent: over the horizon both the mean and the variance add up.
            double mean = _mean * _horizonTicks, deviation = Math.Sqrt(_variance * _horizonTicks);
            if (deviation < 1e-6) return mean >= left ? 1f : 0f;
            return (float)(1.0 - NormalCdf((left - mean) / deviation));
        }
    }

    /// <param name="level">The resource now. NaN when it has no value: the time without it does not count.</param>
    public void Update(float level, float deltaTime)
    {
        if (float.IsNaN(level) || float.IsInfinity(level) || deltaTime > MaxFrameSeconds)
        {
            _level = float.NaN;
            return;
        }

        // The first value, also after a gap, is where the count starts.
        if (!float.IsNaN(_level) && level < _level) _tickLoss += _level - level;
        _level = level;

        _tickTime += deltaTime;
        if (_tickTime < TickSeconds) return;

        // A slow frame can hold more than one second: its loss is shared out.
        int ticks = (int)(_tickTime / TickSeconds);
        for (int i = 0; i < ticks; i++) Learn(_tickLoss / ticks);
        _tickTime -= ticks * TickSeconds;
        _tickLoss = 0f;
    }

    // Plain mean and variance at first, then weights that fade with the half-life.
    void Learn(double loss)
    {
        if (_ticks < int.MaxValue) _ticks++;
        double weight = Math.Max(_alpha, 1.0 / _ticks), delta = loss - _mean;
        _mean += weight * delta;
        _variance = (1.0 - weight) * (_variance + weight * delta * delta);
    }

    /// <summary> Standard normal distribution. Abramowitz and Stegun 26.2.17: the error is under 1e-7. </summary>
    internal static double NormalCdf(double x)
    {
        double t = 1.0 / (1.0 + 0.2316419 * Math.Abs(x));
        double tail = Math.Exp(-0.5 * x * x) * 0.3989422804014327 *
                      t * (0.319381530 + t * (-0.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
        return x >= 0.0 ? 1.0 - tail : tail;
    }
}
