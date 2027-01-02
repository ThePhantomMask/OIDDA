using FlaxEditor.Content.Settings;
using FlaxEngine;
using FlaxEngine.Networking;

namespace OIDDA.Network;

/// <summary>
/// What <see cref="OIDDASettings.Competitive"/> does in a game that runs: no start, and no network, with a driver that does not protect what it sends. The editor also refuses to build such a game.
/// </summary>
internal static class OIDDACompetitive
{
    /// <summary> Whether the OIDDA settings say that this is a competitive game. It does not need <see cref="OIDDASettings.EnableNetwork"/>. </summary>
    public static bool IsOn => OIDDAPlugin.Instance?.Settings?.Competitive == true;

    /// <summary> When the game starts. A built game with the default driver ends here; in the editor only the network is refused. </summary>
    public static void Start()
    {
        if (!IsOn) return;

        NetworkManager.StateChanged += OnStateChanged;

        var problem = OIDDAPlugin.Instance.Settings.ProblemWithDriver(GameSettings.Load<NetworkSettings>()?.NetworkDriver);
        if (problem == null) return;

        Debug.LogError($"[OIDDA Network] {problem}. {(Engine.IsEditor ? "The network will not start" : "The game ends here")}.");
        // On Windows Flax 1.13 ends with the exit code 0 all the same: the reason is in the log.
        if (!Engine.IsEditor) Engine.RequestExit(1);
    }

    public static void Stop() => NetworkManager.StateChanged -= OnStateChanged;

    // The driver is looked at again when it is there: the settings are only a name, and the game may have changed them. At the next update, because the engine is still starting the network now.
    // Nobody gets in meanwhile: RequireProtected counts as on, so no client is accepted and no credential is sent.
    static void OnStateChanged()
    {
        if (NetworkManager.State is NetworkConnectionState.Connecting or NetworkConnectionState.Connected) Scripting.InvokeOnUpdate(CheckDriver);
    }

    static void CheckDriver()
    {
        if (!IsOn || NetworkManager.IsOffline || NetworkManager.Peer == null) return;

        var problem = ProblemWith(NetworkManager.Peer.NetworkDriver);
        if (problem == null) return;

        Debug.LogError($"[OIDDA Network] The network was stopped: Competitive is on in the OIDDA settings, and {problem}.");
        NetworkManager.Stop();
    }

    /// <summary> Null if the driver may be used. The default one never may, whatever <see cref="OIDDATransport.Security"/> says about it. </summary>
    internal static string ProblemWith(object driver) => driver switch
    {
        null => "there is no network driver",
        OIDDATlsDriver => null,
        ENetDriver => "the default driver of the engine (ENet) sends everything in clear",
        _ => OIDDATransport.HasOwnSecurity ? null : $"nothing says that the driver {driver.GetType().Name} protects what it sends (OIDDATransport.Security)"
    };
}
