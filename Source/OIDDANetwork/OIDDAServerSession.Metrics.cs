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

    /// <summary> Compares the reports with what the server knows. Null: no report is ever verified (see <see cref="OIDDAClientMetrics.Validator"/>). </summary>
    public IOIDDAMetricValidator MetricValidator { get; init; }

    /// <summary>
    /// Handles a metric a client reported. The sender id comes from the network layer, never from the message, so a client
    /// can only report for itself. Invalid reports (not a metric the client may report, not a finite number, or refused by the <see cref="MetricValidator"/>) are
    /// counted and past the limit the client is removed (see <see cref="Kicked"/>); reports over the rate limit are only dropped.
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
        if (!verified && _gate.RequiresVerification(name)) return false;
        if (!_host.WriteMetric(senderId, name, clamped)) return false;

        origin = verified ? OIDDAMetricOrigin.ServerVerified : OIDDAMetricOrigin.ClientReported;
        if (!_reports.TryGetValue(senderId, out known)) _reports[senderId] = known = new Dictionary<string, AcceptedReport>();
        known[name] = new AcceptedReport { Value = clamped, At = now, Origin = origin, Written = _host.TryReadMetric(senderId, name, out var written) ? written : clamped };
        return true;
    }

    /// <summary>
    /// How far the value a variable of a client has now can be trusted. A metric that clients may report is never <see cref="OIDDAMetricOrigin.ServerComputed"/>, whoever wrote it last:
    /// it is <see cref="OIDDAMetricOrigin.ServerVerified"/> while it still holds a verified report, and <see cref="OIDDAMetricOrigin.ClientReported"/> otherwise (also when it came
    /// back with a saved profile).
    /// </summary>
    public OIDDAMetricOrigin GetMetricOrigin(uint clientId, string name)
    {
        if (_gate == null || name == null || !_gate.IsAllowed(name)) return OIDDAMetricOrigin.ServerComputed;
        if (!_reports.TryGetValue(clientId, out var known) || !known.TryGetValue(name, out var report) || report.Origin != OIDDAMetricOrigin.ServerVerified) return OIDDAMetricOrigin.ClientReported;

        bool changed = _host.TryReadMetric(clientId, name, out var current) && current != report.Written;
        return changed ? OIDDAMetricOrigin.ClientReported : OIDDAMetricOrigin.ServerVerified;
    }
}
