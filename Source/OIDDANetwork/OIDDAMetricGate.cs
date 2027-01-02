using FlaxEngine;
using System;
using System.Collections.Generic;

namespace OIDDA.Network;

/// <summary>
/// Decides which metric reports from clients the server accepts. A client is not trusted: only metrics on the allow-list are
/// taken, values are clamped to their range, and each client has a limited number of reports per second.
/// </summary>
public sealed class OIDDAMetricGate
{
    public const int MaxNameLength = 64;

    sealed class Bucket
    {
        public float Tokens;
        public float LastTime;
    }

    sealed class Allowed
    {
        public float Min, Max, PerSecond;
        public bool RequireVerification;
    }

    readonly Dictionary<string, Allowed> _allowed = new();
    readonly Dictionary<uint, Bucket> _buckets = new();

    // Only for the metrics that have their own limit, so a client cannot fill it with names it makes up.
    readonly Dictionary<(uint, string), Bucket> _metricBuckets = new();
    readonly float _perSecond;

    public int Accepted { get; private set; }
    public int Rejected { get; private set; }

    /// <param name="allowed">Metrics clients may report. Empty means none.</param>
    /// <param name="maxReportsPerSecond">Reports per second and per client. 0 or less rejects everything.</param>
    public OIDDAMetricGate(IEnumerable<AllowedClientMetric> allowed, int maxReportsPerSecond) : this(allowed, maxReportsPerSecond, null) { }

    /// <param name="allowed">Metrics clients may report. Empty means none.</param>
    /// <param name="maxReportsPerSecond">Reports per second and per client. 0 or less rejects everything.</param>
    /// <param name="serverOnly">Metrics no client may ever report, even if they are in <paramref name="allowed"/>.</param>
    public OIDDAMetricGate(IEnumerable<AllowedClientMetric> allowed, int maxReportsPerSecond, IEnumerable<string> serverOnly)
    {
        _perSecond = maxReportsPerSecond;

        if (allowed == null) return;

        foreach (var metric in allowed)
        {
            if (metric == null || string.IsNullOrEmpty(metric.Name) || metric.Name.Length > MaxNameLength) continue;

            // A range with a NaN in it limits nothing.
            if (float.IsNaN(metric.Min) || float.IsNaN(metric.Max) || float.IsNaN(metric.MaxPerSecond))
            {
                Debug.LogWarning($"[OIDDA Network] The allowed client metric '{metric.Name}' has a limit that is not a number: clients cannot report it.");
                _allowed.Remove(metric.Name);
                continue;
            }

            _allowed[metric.Name] = new Allowed
            {
                Min = Math.Min(metric.Min, metric.Max),
                Max = Math.Max(metric.Min, metric.Max),
                PerSecond = metric.MaxPerSecond,
                RequireVerification = metric.RequireVerification
            };
        }

        if (serverOnly == null) return;

        foreach (var name in serverOnly)
        {
            if (name == null || !_allowed.Remove(name)) continue;
            Debug.LogWarning($"[OIDDA Network] '{name}' is both an allowed client metric and a server-only one: clients cannot report it.");
        }
    }

    /// <summary> True if clients may report this metric. </summary>
    public bool IsAllowed(string name) => name != null && _allowed.ContainsKey(name);

    internal bool RequiresVerification(string name) => _allowed.TryGetValue(name, out var metric) && metric.RequireVerification;

    /// <summary>
    /// Decides whether to accept or reject a value received from a sender
    /// </summary>
    /// <param name="senderId">Sender ID</param>
    /// <param name="name">Data's name</param>
    /// <param name="value">Data's value</param>
    /// <param name="now">Current time in seconds, from a clock that always moves forward.</param>
    /// <param name="clamped">The value to use, inside the metric's range.</param>
    public bool TryAccept(uint senderId, string name, float value, float now, out float clamped)
        => Check(senderId, name, value, now, out clamped) == OIDDAMetricVerdict.Accepted;

    /// <summary>
    /// Same decision as <see cref="TryAccept"/>, but tells why a report was refused: because the client sent too many, or because the
    /// report itself is not valid.
    /// </summary>
    public OIDDAMetricVerdict Check(uint senderId, string name, float value, float now, out float clamped)
    {
        clamped = 0f;

        // Every report costs a token, valid or not, so a flood of garbage cannot get through either.
        if (!TakeToken(_buckets, senderId, _perSecond, now)) return Reject(OIDDAMetricVerdict.RateLimited);

        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength) return Reject(OIDDAMetricVerdict.Invalid);
        if (!_allowed.TryGetValue(name, out var range)) return Reject(OIDDAMetricVerdict.Invalid);
        if (!float.IsFinite(value)) return Reject(OIDDAMetricVerdict.Invalid);
        if (range.PerSecond > 0f && !TakeToken(_metricBuckets, (senderId, name), range.PerSecond, now)) return Reject(OIDDAMetricVerdict.RateLimited);

        clamped = Math.Clamp(value, range.Min, range.Max);
        Accepted++;
        return OIDDAMetricVerdict.Accepted;
    }

    /// <summary> 
    /// Forgets a client's rate-limit state (when they leave). 
    /// </summary>
    public void Forget(uint senderId)
    {
        _buckets.Remove(senderId);
        if (_metricBuckets.Count == 0) return;

        foreach (var name in _allowed.Keys) _metricBuckets.Remove((senderId, name));
    }

    OIDDAMetricVerdict Reject(OIDDAMetricVerdict verdict)
    {
        Rejected++;
        return verdict;
    }

    // As many reports as in one second at once (at least one), then the given number per second.
    static bool TakeToken<T>(Dictionary<T, Bucket> buckets, T key, float perSecond, float now)
    {
        if (perSecond <= 0f) return false;

        float most = Math.Max(1f, perSecond);
        if (!buckets.TryGetValue(key, out var bucket))
        {
            bucket = new Bucket { Tokens = most, LastTime = now };
            buckets[key] = bucket;
        }

        float elapsed = now - bucket.LastTime;
        if (elapsed > 0f) bucket.Tokens = Math.Min(most, bucket.Tokens + elapsed * perSecond);
        bucket.LastTime = now;

        if (bucket.Tokens < 1f) return false;

        bucket.Tokens -= 1f;
        return true;
    }
}
