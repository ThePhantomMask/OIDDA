using System;

namespace OIDDA;

/// <summary>
/// What a resource lost in the latest play segments (a fight, an attempt): the seconds watched, and the mean and the variance of the loss in each second.
/// Not to be confused with the episodes of <c>LearningSettings.UseEpisodes</c>, which group decisions. No engine calls; it allocates only when it is made.
/// </summary>
internal sealed class PlaySegmentHistory
{
    /// <summary> The most segments it can keep. </summary>
    public const int MaxCapacity = 100;

    const double TickSeconds = 1.0;
    // A segment counts half as much as the one this many segments later.
    const double HalfLifeSegments = 3.0;

    struct Segment
    {
        public int Seconds;
        public double Mean, Variance;
    }

    // A ring: _next is where the next segment goes, over the oldest one when it is full.
    readonly Segment[] _segments;
    readonly double _fullWeightSeconds;
    int _count, _next;

    // The segment that is open. Its seconds start with it, so they are not those of the estimator.
    bool _isOpen;
    int _seconds;
    double _mean, _squares, _tickTime, _tickLoss;

    /// <param name="capacity">How many segments to keep (1-100).</param>
    /// <param name="fullWeightSeconds">A shorter segment counts less, in proportion. It is not left out: a quick defeat is when the most is lost.</param>
    public PlaySegmentHistory(int capacity, float fullWeightSeconds)
    {
        _segments = new Segment[Math.Clamp(capacity, 1, MaxCapacity)];
        _fullWeightSeconds = fullWeightSeconds > 1f ? fullWeightSeconds : 1.0;
    }

    /// <summary> Segments kept. </summary>
    public int Count => _count;

    /// <summary> Opens a segment. One that was still open is dropped. </summary>
    public void Begin()
    {
        _isOpen = true;
        _seconds = 0;
        _mean = _squares = _tickTime = _tickLoss = 0.0;
    }

    /// <summary> What was lost in a frame. Call it only while the resource has a value: the time without it does not count. </summary>
    public void Observe(double loss, double deltaTime)
    {
        if (!_isOpen) return;

        _tickLoss += loss;
        _tickTime += deltaTime;
        if (_tickTime < TickSeconds) return;

        // A slow frame can hold more than one second: its loss is shared out.
        int ticks = (int)(_tickTime / TickSeconds);
        for (int i = 0; i < ticks; i++) Add(_tickLoss / ticks);
        _tickTime -= ticks * TickSeconds;
        _tickLoss = 0.0;
    }

    // Running mean and squares (Welford).
    void Add(double loss)
    {
        _seconds++;
        double delta = loss - _mean;
        _mean += delta / _seconds;
        _squares += delta * (loss - _mean);
    }

    /// <summary> Closes the segment and keeps it, in place of the oldest one when there is no more room. Nothing is kept when the resource was never watched in it. </summary>
    public void End()
    {
        if (!_isOpen) return;
        _isOpen = false;

        // The last second is cut short, and the blow that ends the fight is in it: it counts as a whole one when something was lost.
        if (_tickLoss > 0.0) Add(_tickLoss);
        if (_seconds == 0) return;

        _segments[_next] = new Segment { Seconds = _seconds, Mean = _mean, Variance = _squares / _seconds };
        _next = (_next + 1) % _segments.Length;
        if (_count < _segments.Length) _count++;
    }

    /// <summary> Drops the open segment. </summary>
    public void Discard() => _isOpen = false;

    /// <summary> Forgets everything, the open segment too. </summary>
    public void Clear()
    {
        _isOpen = false;
        _count = _next = 0;
    }

    /// <summary>
    /// One loss for all the segments kept, the recent ones with more weight. The variance has also how much the segments differ from each other.
    /// </summary>
    /// <param name="seconds">Seconds watched in all the segments. 0: there is no segment.</param>
    public void Summarize(out double mean, out double variance, out int seconds)
    {
        mean = variance = 0.0;
        seconds = 0;
        double total = 0.0;

        // From the oldest to the newest, adding one segment at a time to the mean and the variance (Chan, Golub and LeVeque, with weights).
        for (int age = _count - 1; age >= 0; age--)
        {
            ref readonly var s = ref _segments[(_next - 1 - age + _segments.Length) % _segments.Length];
            double weight = Math.Pow(0.5, age / HalfLifeSegments) * Math.Min(1.0, s.Seconds / _fullWeightSeconds);
            total += weight;
            double share = weight / total, delta = s.Mean - mean;
            mean += share * delta;
            variance = (1.0 - share) * (variance + share * delta * delta) + share * s.Variance;
            seconds += s.Seconds;
        }
    }
}
