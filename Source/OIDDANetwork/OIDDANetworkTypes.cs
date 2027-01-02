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
    public string Name = "";

    public float Min = 0f;

    public float Max = 1f;

    /// <summary> Most reports per second of this metric from each client, besides the limit on all of them. 0: no limit of its own. </summary>
    public float MaxPerSecond = 0f;

    /// <summary> Use a report only if the <see cref="IOIDDAMetricValidator"/> of the server verified it. Without a validator the metric is then never taken from a client. </summary>
    public bool RequireVerification = false;
}
