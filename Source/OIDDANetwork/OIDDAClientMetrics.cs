namespace OIDDA.Network;

/// <summary> A metric a client reported, for an <see cref="IOIDDAMetricValidator"/>. It has passed the allow-list, the limits of frequency and the check for a finite number. </summary>
public readonly struct OIDDAMetricReport
{
    /// <summary> Who sent it, from the network layer: a client cannot choose it. </summary>
    public readonly uint ClientId;

    public readonly string Name;

    /// <summary> The value that would be used: inside the range of the metric. </summary>
    public readonly float Value;

    /// <summary> The value as it was sent. </summary>
    public readonly float SentValue;

    /// <summary> The last value accepted from this client for this metric, with <see cref="HasPrevious"/>. </summary>
    public readonly float PreviousValue;

    /// <summary> Seconds since <see cref="PreviousValue"/>. </summary>
    public readonly float SecondsSincePrevious;

    public readonly bool HasPrevious;

    public OIDDAMetricReport(uint clientId, string name, float value, float sentValue, bool hasPrevious, float previousValue, float secondsSincePrevious)
    {
        ClientId = clientId;
        Name = name;
        Value = value;
        SentValue = sentValue;
        HasPrevious = hasPrevious;
        PreviousValue = previousValue;
        SecondsSincePrevious = secondsSincePrevious;
    }
}

/// <summary>
/// Server side: compares what a client reports with what the server knows of the game. Called on the game thread at every report, so it must answer at once.
/// An exception drops the report and is not held against the client.
/// </summary>
public interface IOIDDAMetricValidator
{
    OIDDAMetricCheck Validate(in OIDDAMetricReport report);
}

/// <summary> How the server checks the metrics of the clients. </summary>
public static class OIDDAClientMetrics
{
    /// <summary> Null (the default): a report is never <see cref="OIDDAMetricCheck.Verified"/>. Read when a level starts. </summary>
    public static IOIDDAMetricValidator Validator { get; set; }
}
