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

    // Null: play segments are not used.
    readonly PlaySegmentHistory _segments;
    readonly int _priorTicks;
    bool _hasPrior;

    // ---- The adaptive history: it counts less while the losses of the fight are far from it.
    // How many standard errors of difference are still taken as chance. Set by hand: 1 is the formula as published.
    const double Tolerance = 1.5;
    // For the comparison only, the deviation of the history is at least this share of its mean: past losses all equal would make any difference look certain. Set by hand.
    const double MinSpread = 0.5;

    readonly bool _adaptive;
    // _isBlending: the mean and the variance are put together from the history and from the new seconds. _isComparing: a segment is open, so the two can be compared.
    bool _isBlending, _isComparing;
    double _pastMean, _pastVariance, _pastTicks, _pastShare, _discount;
    double _newMean, _newVariance;
    // The seconds of the open segment, all with the same weight.
    int _seconds;
    double _lost, _worstSecond;

    /// <param name="segments">What was lost in the latest play segments: each new one starts from it. Null: play segments are not used.</param>
    /// <param name="priorSeconds">How many seconds watched the history is worth at the start of a segment (at least 1).</param>
    /// <param name="adaptive">The history counts less while the losses of the segment are far from it.</param>
    public ShortfallEstimator(float emptyLevel, float horizonSeconds, float halfLifeSeconds, float minObservedSeconds,
        PlaySegmentHistory segments = null, float priorSeconds = 1f, bool adaptive = false)
    {
        _segments = segments;
        _adaptive = adaptive;
        _priorTicks = (int)Math.Min(AtLeastOne(priorSeconds) / TickSeconds, 1e6f);
        _emptyLevel = emptyLevel;
        _horizonTicks = AtLeastOne(horizonSeconds) / TickSeconds;
        _minTicks = AtLeastOne(minObservedSeconds) / TickSeconds;
        _alpha = 1.0 - Math.Pow(0.5, TickSeconds / AtLeastOne(halfLifeSeconds));
    }

    // NaN too.
    static float AtLeastOne(float seconds) => seconds > 1f ? seconds : 1f;

    /// <summary> False until the resource has been watched long enough, now or in the past play segments, and while it has no value. </summary>
    public bool IsKnown => (_hasPrior || _ticks >= _minTicks) && !float.IsNaN(_level);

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
        float loss = !float.IsNaN(_level) && level < _level ? _level - level : 0f;
        _tickLoss += loss;
        _level = level;
        _segments?.Observe(loss, deltaTime);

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
        double weight = Math.Max(_alpha, 1.0 / _ticks);
        if (_isBlending) Blend(loss, weight);
        else Learn(ref _mean, ref _variance, loss, weight);
    }

    static void Learn(ref double mean, ref double variance, double loss, double weight)
    {
        double delta = loss - mean;
        mean += weight * delta;
        variance = (1.0 - weight) * (variance + weight * delta * delta);
    }

    // The same weights as without the adaptive history, but the past and the new seconds are kept apart, so that the past can count less, and more again later.
    void Blend(double loss, double weight)
    {
        _pastShare *= 1.0 - weight;
        double newShare = 1.0 - _pastShare;
        Learn(ref _newMean, ref _newVariance, loss, weight / newShare);

        if (_isComparing)
        {
            _seconds++;
            _lost += loss;
            _worstSecond = Math.Max(_worstSecond, loss);
            _discount = Discount();
        }

        double past = _discount * _pastShare / (_discount * _pastShare + newShare), delta = _newMean - _pastMean;
        _mean = past * _pastMean + (1.0 - past) * _newMean;
        _variance = past * _pastVariance + (1.0 - past) * _newVariance + past * (1.0 - past) * delta * delta;
    }

    /// <summary>
    /// How much of its weight (0-1) the history keeps: the power prior of Ibrahim and Chen, with the empirical Bayes estimate of Gravestock and Held for normal data.
    /// The seconds without losses count like the others: many of them are how a player who got better is recognised.
    /// </summary>
    double Discount()
    {
        int seconds = _seconds;
        double mean = _lost / seconds;
        if (mean > _pastMean)
        {
            // More is lost than in the past: the worst second is left out, so a single blow, rare and heavy, never counts against the history. Ours.
            if (--seconds == 0) return 1.0;
            mean = (_lost - _worstSecond) / seconds;
            if (mean <= _pastMean) return 1.0;
        }

        double spread = MinSpread * _pastMean, variance = Math.Max(_pastVariance, spread * spread), ofNew = variance / seconds, ofPast = variance / _pastTicks;
        double distance = (mean - _pastMean) / Tolerance, squared = distance * distance;
        return squared <= ofNew + ofPast ? 1.0 : ofPast / (squared - ofNew);
    }

    /// <summary>
    /// A play segment starts. What was lost in the past ones takes the place of what was seen until now, which was another moment of the game; then the new seconds
    /// take its place as they come. With too little history (less than the minimum time to watch) the forecast just goes on.
    /// </summary>
    public void BeginSegment()
    {
        if (_segments == null) return;
        _isComparing = false;
        _segments.Begin();

        _segments.Summarize(out double mean, out double variance, out int seconds);
        if (seconds < _minTicks) return;

        _mean = mean;
        _variance = variance;
        // The credibility of Buhlmann, with K set by hand: Learn gives a new second the weight 1 / _ticks, so after n seconds the history still counts K / (K + n).
        // Later, when that weight is under the one of the half-life, it fades with the half-life.
        _ticks = Math.Min(_priorTicks, seconds);
        _tickTime = _tickLoss = 0f;
        _hasPrior = true;

        if (!_adaptive) return;
        _isBlending = _isComparing = true;
        _pastMean = mean;
        _pastVariance = variance;
        _pastTicks = _ticks;
        _pastShare = _discount = 1.0;
        _newMean = _newVariance = _lost = _worstSecond = 0.0;
        _seconds = 0;
    }

    /// <summary> The play segment ends, and is kept in the history. </summary>
    /// <param name="level">The resource now: the blow that ends a fight can come after the last <see cref="Update"/>.</param>
    public void EndSegment(float level)
    {
        if (_segments == null) return;
        Update(level, 0f);
        _segments.End();
        // The calm after a fight is not a player who got better: the history keeps the weight it has now.
        _isComparing = false;
    }

    /// <summary> The play segment does not count. The forecast goes on. </summary>
    public void DiscardSegment()
    {
        _segments?.Discard();
        _isComparing = false;
    }

    /// <summary> Forgets the play segments. The forecast goes on with what it has. </summary>
    public void ClearSegments()
    {
        _segments?.Clear();
        _isComparing = false;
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
