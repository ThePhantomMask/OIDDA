namespace OIDDA.Network;

/// <summary>
/// Ids the engine reserves.
/// </summary>
public static class OIDDANetworkIds
{
    /// <summary> Same value as NetworkManager.ServerClientId. The host's own client has this id too. </summary>
    public const uint Server = 0;
}

/// <summary>
/// What the network logic needs to know about the network manager.
/// </summary>
public interface INetworkEnvironment
{
    OIDDANetworkMode Mode { get; }

    /// <summary> True once the connection to the server is established (clients only). </summary>
    bool IsConnected { get; }

    /// <summary> The client id of this process. On a client it is only valid once connected. </summary>
    uint LocalClientId { get; }
}

/// <summary>
/// A metric a client is allowed to report, with the range its values are clamped to.
/// </summary>
public class AllowedClientMetric
{
    /// <summary> The <see cref="MaxPerSecond"/> of a metric that does not set it: the most that <see cref="OIDDANetworkSync.MaxReportsPerSecond"/> can be in the editor, so it holds nobody back. </summary>
    public const float DefaultMaxPerSecond = 100f;

    public string Name = "";

    /// <summary> Finite, and not above <see cref="Max"/>: otherwise nobody can report the metric. </summary>
    public float Min = 0f;

    /// <summary> Finite, and not below <see cref="Min"/>: otherwise nobody can report the metric. </summary>
    public float Max = 1f;

    /// <summary>
    /// Most reports per second of this metric from each client, besides the limit on all of them. It can be less than 1 (0.1: one every 10 seconds).
    /// Finite and above 0: otherwise nobody can report the metric.
    /// </summary>
    public float MaxPerSecond = DefaultMaxPerSecond;

    /// <summary> Use a report only if the <see cref="IOIDDAMetricValidator"/> of the server verified it. Without a validator the metric is then never taken from a client. </summary>
    public bool RequireVerification = false;
}
