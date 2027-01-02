using FlaxEngine;
using System;
using System.Collections.Generic;

namespace OIDDA.Network;

/// <summary>
/// Decides which metric reports from clients the server accepts. A client is not trusted: only metrics on the allow-list are
/// taken, values are clamped to their range, and each client has a limited number of reports per second.
/// </summary>
/// <remarks>
/// A metric that is not set up well is closed, never opened: nobody can report it, the log says why, and it is in <see cref="Misconfigured"/>. Its <c>Min</c> and <c>Max</c> must be finite and
/// in order, and its <c>MaxPerSecond</c> finite and above 0.
/// </remarks>
public sealed class OIDDAMetricGate
{
    public const int MaxNameLength = 64;

    /// <summary> The highest limit of reports per second. A higher one counts as this. </summary>
    public const int HighestRate = (int)OIDDATokenBuckets<uint>.Highest;

    sealed class Allowed
    {
        public float Min, Max, PerSecond;
        public bool RequireVerification;
    }

    readonly Dictionary<string, Allowed> _allowed = new();
    readonly HashSet<string> _misconfigured = new();
    readonly OIDDATokenBuckets<uint> _buckets = new();

    // Only for metrics that are on the list, so a client cannot fill it with names it makes up.
    readonly OIDDATokenBuckets<(uint, string)> _metricBuckets = new();
    readonly int _perSecond;

    public int Accepted { get; private set; }
    public int Rejected { get; private set; }

    /// <summary> The metrics of the list that are closed because their settings are wrong. Look at it at start-up: it should be empty. </summary>
    public IReadOnlyCollection<string> Misconfigured => _misconfigured;

    /// <summary> On: every metric of the list must be verified, whatever its own <see cref="AllowedClientMetric.RequireVerification"/> says (see <see cref="OIDDANetworkSync.OnlyVerifiedMetrics"/>). </summary>
    public bool RequireVerification { get; init; }

    /// <summary> The metrics clients may report. </summary>
    internal IReadOnlyCollection<string> AllowedNames => _allowed.Keys;

    /// <param name="allowed">Metrics clients may report. Empty means none.</param>
    /// <param name="maxReportsPerSecond">Reports per second and per client, at most <see cref="HighestRate"/>. 0 or less rejects everything.</param>
    public OIDDAMetricGate(IEnumerable<AllowedClientMetric> allowed, int maxReportsPerSecond) : this(allowed, maxReportsPerSecond, null) { }

    /// <param name="allowed">Metrics clients may report. Empty means none.</param>
    /// <param name="maxReportsPerSecond">Reports per second and per client, at most <see cref="HighestRate"/>. 0 or less rejects everything.</param>
    /// <param name="serverOnly">Metrics no client may ever report, even if they are in <paramref name="allowed"/>.</param>
    public OIDDAMetricGate(IEnumerable<AllowedClientMetric> allowed, int maxReportsPerSecond, IEnumerable<string> serverOnly)
    {
        _perSecond = maxReportsPerSecond;

        if (allowed == null) return;

        foreach (var metric in allowed)
        {
            if (metric == null || string.IsNullOrEmpty(metric.Name)) continue;

            var problem = ProblemOf(metric);
            if (problem != null)
            {
                // Closed for good, also if the same name is on the list again with good settings: it is not known which of the two was meant.
                _misconfigured.Add(metric.Name);
                _allowed.Remove(metric.Name);
                Debug.LogError($"[OIDDA Network] The allowed client metric '{metric.Name}' {problem}: clients cannot report it.");
                continue;
            }

            if (_misconfigured.Contains(metric.Name)) continue;
            bool twice = _allowed.TryGetValue(metric.Name, out var first);
            if (twice) Debug.LogWarning($"[OIDDA Network] The allowed client metric '{metric.Name}' is on the list more than once: the last one counts, and it must be verified if any of them says so.");

            _allowed[metric.Name] = new Allowed
            {
                Min = metric.Min,
                Max = metric.Max,
                PerSecond = metric.MaxPerSecond,
                RequireVerification = metric.RequireVerification || (twice && first.RequireVerification)
            };
        }

        if (serverOnly == null) return;

        foreach (var name in serverOnly)
        {
            if (name == null || !_allowed.Remove(name)) continue;
            Debug.LogWarning($"[OIDDA Network] '{name}' is both an allowed client metric and a server-only one: clients cannot report it.");
        }
    }

    // What is wrong with the settings of a metric, or null. Nothing is put right: a guess could be more open than what was meant.
    static string ProblemOf(AllowedClientMetric metric)
    {
        if (metric.Name.Length > MaxNameLength) return $"has a name longer than {MaxNameLength} characters";
        if (!float.IsFinite(metric.Min) || !float.IsFinite(metric.Max)) return "has a Min or a Max that is not a finite number";
        if (metric.Min > metric.Max) return "has its Min above its Max";
        if (!float.IsFinite(metric.MaxPerSecond) || metric.MaxPerSecond <= 0f) return "has a Max Per Second that is not a finite number above 0";
        return null;
    }

    /// <summary> True if clients may report this metric. </summary>
    public bool IsAllowed(string name) => name != null && _allowed.ContainsKey(name);

    internal bool RequiresVerification(string name) => _allowed.TryGetValue(name, out var metric) && (RequireVerification || metric.RequireVerification);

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

        // Every report costs a token, valid or not, so a flood of garbage cannot get through either. As many at once as in one second.
        if (!_buckets.TryTake(senderId, _perSecond, _perSecond, now)) return Reject(OIDDAMetricVerdict.RateLimited);

        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength) return Reject(OIDDAMetricVerdict.Invalid);
        if (!_allowed.TryGetValue(name, out var range)) return Reject(OIDDAMetricVerdict.Invalid);
        if (!float.IsFinite(value)) return Reject(OIDDAMetricVerdict.Invalid);
        if (!_metricBuckets.TryTake((senderId, name), range.PerSecond, Math.Max(1.0, range.PerSecond), now)) return Reject(OIDDAMetricVerdict.RateLimited);

        clamped = Math.Clamp(value, range.Min, range.Max);
        Accepted++;
        return OIDDAMetricVerdict.Accepted;
    }

    /// <summary> 
    /// Forgets a client's rate-limit state (when they leave). 
    /// </summary>
    public void Forget(uint senderId)
    {
        _buckets.Forget(senderId);
        if (_metricBuckets.Count == 0) return;

        foreach (var name in _allowed.Keys) _metricBuckets.Forget((senderId, name));
    }

    OIDDAMetricVerdict Reject(OIDDAMetricVerdict verdict)
    {
        Rejected++;
        return verdict;
    }
}
