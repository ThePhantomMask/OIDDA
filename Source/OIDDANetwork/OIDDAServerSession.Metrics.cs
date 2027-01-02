using FlaxEngine;
using System;
using System.Collections.Generic;

namespace OIDDA.Network;

// The metrics the clients report.
public sealed partial class OIDDAServerSession
{
    struct AcceptedReport
    {
        public float Value, At;

        // What the variable holds after the write: an int or a bool is not the number that was reported.
        public float Written;
        public OIDDAMetricOrigin Origin;
    }

    readonly Dictionary<uint, Dictionary<string, AcceptedReport>> _reports = new();
    readonly OIDDAProviderGuard _validatorGuard = new("The metric validator", "the report is dropped");
    readonly HashSet<string> _warnedServerOwned = new();

    /// <summary> Compares the reports with what the server knows. Null: no report is ever verified (see <see cref="OIDDAClientMetrics.Validator"/>). </summary>
    public IOIDDAMetricValidator MetricValidator { get; init; }

    /// <summary>
    /// Handles a metric a client reported. The sender id comes from the network layer, never from the message, so a client
    /// can only report for itself. Invalid reports (not a metric the client may report, not a finite number, or refused by the <see cref="MetricValidator"/>) are
    /// counted and past the limit the client is removed (see <see cref="Kicked"/>); reports over the rate limit are only dropped.
    /// Nothing is written before every check has passed, and a variable that the rules of OIDDA change is never written.
    /// </summary>
    public bool HandleReport(uint senderId, string name, float value, float now) => HandleReport(senderId, name, value, now, out _);

    /// <summary> Same as the other overload, and tells how far the value can be trusted: <see cref="OIDDAMetricOrigin.Untrusted"/> when it was not used. </summary>
    public bool HandleReport(uint senderId, string name, float value, float now, out OIDDAMetricOrigin origin)
    {
        origin = OIDDAMetricOrigin.Untrusted;

        // A client that was removed is not in _players, so its reports end here.
        if (_gate == null || !_players.Contains(senderId)) return false;

        switch (_gate.Check(senderId, name, value, now, out var clamped))
        {
            case OIDDAMetricVerdict.Accepted:
                break;
            case OIDDAMetricVerdict.Invalid:
                NoteInvalidReport(senderId, name, now);
                return false;
            default:
                // Too many reports: the gate already dropped it, and a client that is merely too fast is not punished.
                _stats.ReportsLimited++;
                return false;
        }

        if (_host.IsServerOwned(senderId, name))
        {
            // The list of the allowed metrics is wrong, not the client.
            _stats.ReportsServerOwned++;
            if (_warnedServerOwned.Add(name))
                Debug.LogError($"[OIDDA Network] '{name}' is an allowed client metric, but the server decides its value (a rule changes it, or it is a variable of the group): clients cannot report it. Take it off the list.");
            return false;
        }

        AcceptedReport previous = default;
        bool hasPrevious = _reports.TryGetValue(senderId, out var known) && known.TryGetValue(name, out previous);

        var check = OIDDAMetricCheck.Unverified;
        if (MetricValidator != null)
        {
            try
            {
                check = MetricValidator.Validate(new OIDDAMetricReport(senderId, name, clamped, value, hasPrevious, previous.Value, hasPrevious ? now - previous.At : 0f));
            }
            catch (Exception e)
            {
                _validatorGuard.Report(e);
                _stats.ReportsUnverified++;
                return false;
            }

            if (!_players.Contains(senderId)) return false; // the game removed the client from the validator
        }

        if (check == OIDDAMetricCheck.Refused)
        {
            NoteInvalidReport(senderId, name, now);
            return false;
        }

        bool verified = check == OIDDAMetricCheck.Verified;
        if (!verified && _gate.RequiresVerification(name))
        {
            _stats.ReportsUnverified++;
            return false;
        }

        if (!_reports.TryGetValue(senderId, out known)) _reports[senderId] = known = new Dictionary<string, AcceptedReport>();
        if (!_host.WriteMetric(senderId, name, clamped, verified)) return false;

        origin = verified ? OIDDAMetricOrigin.Verified : OIDDAMetricOrigin.ClientReported;
        // The write runs the rules, and with them code of the game: if it took the client out, or its profile away, what the variable has now is not this report.
        if (!_reports.TryGetValue(senderId, out var still) || !ReferenceEquals(still, known)) return true;
        known[name] = new AcceptedReport { Value = clamped, At = now, Origin = origin, Written = _host.TryReadMetric(senderId, name, out var written) ? written : clamped };
        return true;
    }

    /// <summary>
    /// How far the value a variable of a client has now can be trusted. A metric that clients may report is never <see cref="OIDDAMetricOrigin.ServerAuthoritative"/>, whoever wrote it last:
    /// it is <see cref="OIDDAMetricOrigin.Verified"/> while it still holds a verified report, and <see cref="OIDDAMetricOrigin.ClientReported"/> otherwise (also when it came
    /// back with a saved profile). <see cref="OIDDAMetricOrigin.Untrusted"/> for a client that has no player.
    /// </summary>
    /// <remarks>
    /// It says who writes the variable, not what the value was computed from: a variable that a rule changes is <see cref="OIDDAMetricOrigin.ServerAuthoritative"/> also when the rule looked at a metric
    /// that a client reported (see <see cref="OIDDANetworkSync.OnlyVerifiedMetrics"/>, and <see cref="GetProfileOrigin"/> for the state as a whole). A value that a client reported when the metric was still allowed
    /// stays <see cref="OIDDAMetricOrigin.ClientReported"/> when the metric is taken off the list, also in a saved profile. Only in a profile written before OIDDA kept this (<see cref="OIDDAProfileOrigin.Unknown"/>) it cannot be told apart.
    /// </remarks>
    public OIDDAMetricOrigin GetMetricOrigin(uint clientId, string name)
    {
        if (string.IsNullOrEmpty(name) || (clientId != OIDDANetworkIds.Server && !_players.Contains(clientId))) return OIDDAMetricOrigin.Untrusted;

        // Nobody reports for the player of the server.
        if (clientId == OIDDANetworkIds.Server) return OIDDAMetricOrigin.ServerAuthoritative;
        if (_gate == null || !_gate.IsAllowed(name) || _host.IsServerOwned(clientId, name)) return _host.IsUnverified(clientId, name) ? OIDDAMetricOrigin.ClientReported : OIDDAMetricOrigin.ServerAuthoritative;
        if (!_reports.TryGetValue(clientId, out var known) || !known.TryGetValue(name, out var report) || report.Origin != OIDDAMetricOrigin.Verified) return OIDDAMetricOrigin.ClientReported;

        bool changed = _host.TryReadMetric(clientId, name, out var current) && current != report.Written;
        return changed ? OIDDAMetricOrigin.ClientReported : OIDDAMetricOrigin.Verified;
    }

    /// <summary>
    /// The number a variable of a client has, only if it can be used as a proof (a ranking, a reward, the skill of a player): the server computed it or verified it. False, and 0, for what
    /// a client only says, and for a variable that is not there or is not a number.
    /// </summary>
    public bool TryGetTrustedMetric(uint clientId, string name, out float value)
    {
        value = 0f;
        return GetMetricOrigin(clientId, name) is OIDDAMetricOrigin.ServerAuthoritative or OIDDAMetricOrigin.Verified && _host.TryReadMetric(clientId, name, out value);
    }
}
