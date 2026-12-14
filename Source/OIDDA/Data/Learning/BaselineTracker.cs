using OIDDA.Data;
using System;

namespace OIDDA;

/// <summary>
/// The situation of the base score just before a decision: what it was doing in the last few seconds. Measured, not guessed.
/// </summary>
public readonly struct PreWindow
{
    /// <summary> Samples in the window. </summary>
    public readonly int Count;
    /// <summary> Mean score in the window, and the time (mean of the sample times) it is centred on. </summary>
    public readonly float Mean, MeanTime;
    /// <summary> Slope of the score in score units per second (0 under 3 samples). </summary>
    public readonly float Slope;
    /// <summary> Noise of the score: standard deviation around the line. </summary>
    public readonly float Sigma;
    /// <summary> Sum of the squared distances of the sample times from <see cref="MeanTime"/>: how spread out in time the samples are. </summary>
    public readonly float TimeSpread;
    /// <summary> True when the Director state of the decision has a typical level, which is <see cref="Level"/>. </summary>
    public readonly bool HasLevel;
    public readonly float Level;

    /// <summary> At least two samples: enough for a baseline. </summary>
    public bool HasBaseline => Count >= 2;

    /// <summary> How uncertain the slope is (one standard deviation). </summary>
    public float SlopeSigma => TimeSpread > 0f ? Sigma / (float)Math.Sqrt(TimeSpread) : 0f;

    /// <summary> The score at time <paramref name="time"/> by the line through the window: where the score was at the decision, not its average. </summary>
    public float ValueAt(float time) => Mean + Slope * (time - MeanTime);

    /// <summary> How uncertain <see cref="ValueAt"/> is (one standard deviation): more the farther the time is from the samples. </summary>
    public float ValueSigmaAt(float time)
    {
        if (Count < 1) return 0f;
        if (TimeSpread <= 0f) return Sigma / (float)Math.Sqrt(Count);
        var d = time - MeanTime;
        return Sigma * (float)Math.Sqrt(1f / Count + d * d / TimeSpread);
    }

    public PreWindow(int count, float mean, float meanTime, float slope, float sigma, float timeSpread, bool hasLevel, float level)
    {
        Count = count;
        Mean = mean;
        MeanTime = meanTime;
        Slope = slope;
        Sigma = sigma;
        TimeSpread = timeSpread;
        HasLevel = hasLevel;
        Level = level;
    }
}

/// <summary>
/// Keeps the history of the base score that the attribution needs: a short rolling window to describe the moment before a decision,
/// and the typical level of the score in each Director state. It does not know the manager, so it can be reused for another player.
/// </summary>
public sealed class BaselineTracker
{
    const int StateCodes = 5; // no Director + the four Director states
    const int MinLevelSamples = 10;
    const int ExtraSamples = 8;

    float _preWindow = 5f, _halfLife = 600f;
    float[] _times = new float[1], _scores = new float[1];
    int _start, _count;

    readonly float[] _level = new float[StateCodes];
    readonly int[] _levelCount = new int[StateCodes];
    readonly float[] _levelTime = new float[StateCodes];

    /// <summary>
    /// Sets the size of the window before a decision and the half-life of the typical level of a state. Forgets everything.
    /// </summary>
    /// <param name="historySeconds">How far back the window before a moment can be asked for (at least the window itself): controls ask for a moment one observation window ago.</param>
    public void Configure(float preWindowSeconds, float levelHalfLifeSeconds, float historySeconds = 0f)
    {
        _preWindow = Math.Max(2f, preWindowSeconds);
        _halfLife = levelHalfLifeSeconds;

        var capacity = (int)Math.Ceiling((Math.Max(_preWindow, historySeconds)) / OutcomeEvaluator.SampleIntervalSeconds) + ExtraSamples;
        _times = new float[capacity];
        _scores = new float[capacity];
        Clear();
    }

    public void Clear()
    {
        _start = _count = 0;
        Array.Clear(_level, 0, StateCodes);
        Array.Clear(_levelCount, 0, StateCodes);
        Array.Clear(_levelTime, 0, StateCodes);
    }

    /// <summary>
    /// Stores one reading of the base score, and updates the typical level of the Director state it was read in.
    /// </summary>
    public void Record(float time, float score, bool hasDirector, DirectorState state)
    {
        int slot;
        if (_count < _times.Length)
        {
            slot = (_start + _count) % _times.Length;
            _count++;
        }
        else
        {
            slot = _start;
            _start = (_start + 1) % _times.Length;
        }

        _times[slot] = time;
        _scores[slot] = score;

        // A running mean while the state is new, then a moving average that fades with the half-life.
        var code = Code(hasDirector, state);
        if (_levelCount[code] == 0)
        {
            _level[code] = score;
        }
        else
        {
            var dt = Math.Max(0f, time - _levelTime[code]);
            var byTime = _halfLife > 0f ? 1f - (float)Math.Pow(0.5, dt / _halfLife) : 0f;
            var alpha = Math.Max(byTime, 1f / (_levelCount[code] + 1));
            _level[code] += alpha * (score - _level[code]);
        }
        _levelCount[code]++;
        _levelTime[code] = time;
    }

    /// <summary>
    /// Describes the last <c>preWindowSeconds</c> before <paramref name="now"/>: mean, slope, noise, and the typical level of the state.
    /// </summary>
    public PreWindow GetPreWindow(float now, bool hasDirector, DirectorState state)
    {
        var code = Code(hasDirector, state);
        var hasLevel = _levelCount[code] >= MinLevelSamples;
        var level = _level[code];

        double sumT = 0, sumS = 0;
        int n = 0;
        var from = now - _preWindow;

        for (int i = 0; i < _count; i++)
        {
            var slot = (_start + i) % _times.Length;
            var t = _times[slot];
            if (t < from || t > now) continue;
            sumT += t;
            sumS += _scores[slot];
            n++;
        }

        if (n == 0) return new PreWindow(0, 0f, now, 0f, 0f, 0f, hasLevel, level);

        var meanT = sumT / n;
        var meanS = sumS / n;
        if (n < 2) return new PreWindow(n, (float)meanS, (float)meanT, 0f, 0f, 0f, hasLevel, level);

        double sxx = 0, sxy = 0;
        for (int i = 0; i < _count; i++)
        {
            var slot = (_start + i) % _times.Length;
            var t = _times[slot];
            if (t < from || t > now) continue;
            sxx += (t - meanT) * (t - meanT);
            sxy += (t - meanT) * (_scores[slot] - meanS);
        }

        // Two samples: no line to fit, only the gap between them says something about the noise.
        if (n < 3 || sxx <= 1e-9)
        {
            double a = 0, b = 0;
            int k = 0;
            for (int i = 0; i < _count && k < 2; i++)
            {
                var slot = (_start + i) % _times.Length;
                var t = _times[slot];
                if (t < from || t > now) continue;
                if (k == 0) a = _scores[slot]; else b = _scores[slot];
                k++;
            }
            return new PreWindow(n, (float)meanS, (float)meanT, 0f, (float)(Math.Abs(a - b) / Math.Sqrt(2)), 0f, hasLevel, level);
        }

        var slope = sxy / sxx;
        double rss = 0;
        for (int i = 0; i < _count; i++)
        {
            var slot = (_start + i) % _times.Length;
            var t = _times[slot];
            if (t < from || t > now) continue;
            var r = _scores[slot] - (meanS + slope * (t - meanT));
            rss += r * r;
        }

        var sigma = Math.Sqrt(rss / (n - 2));
        return new PreWindow(n, (float)meanS, (float)meanT, (float)slope, (float)sigma, (float)sxx, hasLevel, level);
    }

    static int Code(bool hasDirector, DirectorState state) => hasDirector ? (int)state + 1 : 0;
}
