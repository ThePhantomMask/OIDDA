using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Keeps what the score did, by itself, in situations that look like the ones where a decision is made but where no decision was made.
/// A decision is then compared with them: the same change without the decision is what it did not cause.
/// </summary>
/// <remarks>
/// A control is one stretch of time, as long as the observation window of a decision, that started with the score outside the balanced band, with no decision
/// working in it or just before it, and with the Director state and the style unchanged. It stores how the score changed from where it started to the second half of the stretch.
/// Controls are grouped by the situation they started in: Director state, which side of the band, and whether the score was rising, flat or falling.
/// </remarks>
public sealed class ControlStore
{
    const int PerGroup = 60;

    /// <summary> Score units per second above which the score counts as rising (or falling, below the opposite). </summary>
    public const float SlopeThreshold = 0.005f;

    /// <summary> Width of a band of distances from the balanced band: controls from the same band are preferred. </summary>
    public const float BucketWidth = 0.1f;

    const int MaxBucket = 5;

    struct Control
    {
        public float Time, Delta;
        public int Bucket;
    }

    readonly Dictionary<int, List<Control>> _groups = new();
    int _minControls = 5;
    float _halfLife = 600f;

    /// <summary> Controls kept, in all situations. </summary>
    public int Count
    {
        get
        {
            int n = 0;
            foreach (var g in _groups.Values) n += g.Count;
            return n;
        }
    }

    /// <summary>
    /// Sets how many controls a situation needs before they are used and how fast they fade. Forgets everything.
    /// </summary>
    public void Configure(int minControls, float halfLifeSeconds)
    {
        _minControls = Math.Max(1, minControls);
        _halfLife = halfLifeSeconds;
        Clear();
    }

    public void Clear() => _groups.Clear();

    /// <summary> The situation a control or a decision started in. </summary>
    /// <param name="stateCode">0 without Director, else Director state + 1.</param>
    /// <param name="side">0: the score was over the difficult threshold, 1: under the easy one.</param>
    public static int GroupKey(int stateCode, int side, float slope) => (stateCode * 2 + side) * 3 + SlopeClass(slope);

    public static int SlopeClass(float slope) => slope > SlopeThreshold ? 2 : slope < -SlopeThreshold ? 0 : 1;

    public static int BucketOf(float distanceFromBand) => Math.Min(MaxBucket, Math.Max(0, (int)(distanceFromBand / BucketWidth)));

    /// <summary> Stores one control: how the score changed over a stretch of time that started in this situation. </summary>
    public void Add(int groupKey, int bucket, float delta, float time)
    {
        if (!_groups.TryGetValue(groupKey, out var list))
        {
            list = new List<Control>();
            _groups.Add(groupKey, list);
        }

        list.Add(new Control { Time = time, Delta = delta, Bucket = bucket });
        if (list.Count > PerGroup) list.RemoveAt(0);
    }

    /// <summary>
    /// What the score did by itself in this situation: the controls from the same distance band if there are enough, else those of the whole situation.
    /// Older controls count less.
    /// </summary>
    /// <returns><see langword="false"/> when there are fewer controls than the minimum.</returns>
    public bool TryGet(int groupKey, int bucket, float now, out ControlBaseline baseline)
    {
        baseline = default;
        if (!_groups.TryGetValue(groupKey, out var list)) return false;

        int same = 0;
        foreach (var c in list)
            if (c.Bucket == bucket) same++;

        var useBucket = same >= _minControls;
        if (!useBucket && list.Count < _minControls) return false;

        double sw = 0, sw2 = 0, sd = 0;
        int n = 0;
        foreach (var c in list)
        {
            if (useBucket && c.Bucket != bucket) continue;
            var age = Math.Max(0f, now - c.Time);
            var w = _halfLife > 0f ? Math.Pow(0.5, age / _halfLife) : 1.0;
            sw += w;
            sw2 += w * w;
            sd += w * c.Delta;
            n++;
        }

        if (sw <= 0) return false;

        var mean = sd / sw;
        double variance = 0;
        foreach (var c in list)
        {
            if (useBucket && c.Bucket != bucket) continue;
            var age = Math.Max(0f, now - c.Time);
            var w = _halfLife > 0f ? Math.Pow(0.5, age / _halfLife) : 1.0;
            var d = c.Delta - mean;
            variance += w * d * d;
        }

        var effective = sw * sw / sw2; // how many controls the weights are worth
        var spread = Math.Sqrt(variance / sw * (effective > 1 ? effective / (effective - 1) : 1));
        baseline = new ControlBaseline(true, (float)mean, (float)spread, (float)effective, n);
        return true;
    }
}
