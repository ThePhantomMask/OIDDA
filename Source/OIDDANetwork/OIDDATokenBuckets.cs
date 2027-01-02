using System;
using System.Collections.Generic;

namespace OIDDA.Network;

/// <summary>
/// Limits how often something may happen, for each key apart: so many at once (the burst), then so many per second. In doubt the answer is no: a limit that is not a
/// positive number, or a time that is not one, lets nothing through.
/// </summary>
internal sealed class OIDDATokenBuckets<TKey>
{
    /// <summary> The highest limit, at once and per second. Far above this a number has no room left to take 1 away from it, and the limit would limit nothing. </summary>
    public const double Highest = 10000.0;

    struct Bucket
    {
        public double Tokens, LastTime;
    }

    readonly Dictionary<TKey, Bucket> _buckets = new();
    readonly List<TKey> _scratch = new();

    public int Count => _buckets.Count;

    public bool Contains(TKey key) => _buckets.ContainsKey(key);

    /// <summary> True if there is one left. Nothing is taken. </summary>
    public bool CanTake(TKey key, double perSecond, double burst, double now) => TryFill(key, perSecond, burst, now, out var bucket) && bucket.Tokens >= 1.0;

    public bool TryTake(TKey key, double perSecond, double burst, double now)
    {
        if (!TryFill(key, perSecond, burst, now, out var bucket)) return false;

        bool taken = bucket.Tokens >= 1.0;
        if (taken) bucket.Tokens -= 1.0;
        _buckets[key] = bucket;
        return taken;
    }

    /// <summary> Puts back one that was taken for something that does not count. </summary>
    public void GiveBack(TKey key, double burst)
    {
        if (!_buckets.TryGetValue(key, out var bucket)) return;

        bucket.Tokens = Math.Min(Math.Min(burst, Highest), bucket.Tokens + 1.0);
        _buckets[key] = bucket;
    }

    public void Forget(TKey key) => _buckets.Remove(key);

    public void Clear() => _buckets.Clear();

    /// <summary> Forgets the keys that are full again: they are the same as new ones. </summary>
    public void Purge(double perSecond, double burst, double now)
    {
        _scratch.Clear();
        foreach (var key in _buckets.Keys)
            if (TryFill(key, perSecond, burst, now, out var bucket) && bucket.Tokens >= Math.Min(burst, Highest)) _scratch.Add(key);
        foreach (var key in _scratch) _buckets.Remove(key);
    }

    // What the bucket of a key holds now. Time that goes back fills nothing, and does not count twice when it goes on again.
    bool TryFill(TKey key, double perSecond, double burst, double now, out Bucket bucket)
    {
        bucket = default;
        if (!(perSecond > 0.0) || !(burst >= 1.0) || !double.IsFinite(now)) return false;

        perSecond = Math.Min(perSecond, Highest);
        burst = Math.Min(burst, Highest);
        if (!_buckets.TryGetValue(key, out bucket))
        {
            bucket = new Bucket { Tokens = burst, LastTime = now };
            return true;
        }

        double elapsed = now - bucket.LastTime;
        if (elapsed <= 0.0) return true;

        bucket.Tokens = Math.Min(burst, bucket.Tokens + elapsed * perSecond);
        bucket.LastTime = now;
        return true;
    }
}
