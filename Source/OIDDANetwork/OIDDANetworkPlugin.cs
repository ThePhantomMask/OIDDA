using FlaxEngine;
using FlaxEngine.Networking;
using System;

namespace OIDDA.Network;

/// <summary>
/// Installs the network state provider into the ORS. Without a running network (offline) it reports authority, so the ORS
/// behaves exactly as in single player. It does nothing unless <see cref="OIDDASettings.EnableNetwork"/> is on.
/// </summary>
// It reads the OIDDA settings, which OIDDAPlugin loads in its own Initialize.
[PluginLoadOrder(InitializeAfter = typeof(OIDDAPlugin))]
public class OIDDANetworkPlugin : GamePlugin
{
    /// <summary>
    /// Whether the OIDDA settings turn the network support on (OIDDA settings, "Network Config"). Off by default, and off
    /// when the settings are missing.
    /// </summary>
    public static bool IsEnabled => OIDDAPlugin.Instance?.Settings?.EnableNetwork == true;

    /// <summary> The state received from the server, for the network script to feed. Null before initialization. </summary>
    public static OIDDAStateCache Cache { get; private set; }

    private NetworkManagerMode _lastMode;

    public OIDDANetworkPlugin()
    {
        _description = new PluginDescription
        {
            Name = "OIDDA Network",
            Category = "Networking",
            Author = "Phantom Raptor Studio",
            RepositoryUrl = "https://github.com/ThePhantomMask/OIDDA",
            Description = "Replicates the OIDDA pacing state to clients and accepts their metrics.",
            Version = new Version(0, 1, 500),
            IsAlpha = true,
            IsBeta = false
        };
    }

    /// <inheritdoc />
    public override void Initialize()
    {
        base.Initialize();

        OIDDACompetitive.Start();
        // Also without the rest of OIDDA's network: whoever is not protected does not get in.
        if (IsEnabled || OIDDACompetitive.IsOn) NetworkManager.ClientConnecting += OIDDATransport.OnClientConnecting;

        // Off: no provider, no events. The ORS keeps behaving as in single player.
        if (!IsEnabled) return;

        Cache = new OIDDAStateCache(new FlaxNetworkEnvironment());
        ORS.StateProvider = Cache;
        _lastMode = NetworkManager.Mode;
        NetworkManager.StateChanged += OnNetworkStateChanged;
    }

    /// <inheritdoc />
    public override void Deinitialize()
    {
        NetworkManager.StateChanged -= OnNetworkStateChanged;
        NetworkManager.ClientConnecting -= OIDDATransport.OnClientConnecting;
        OIDDACompetitive.Stop();

        if (ORS.StateProvider == Cache) ORS.StateProvider = null;
        Cache = null;

        base.Deinitialize();
    }

    // What was received belongs to one connection: drop it when the connection ends or the mode changes.
    private void OnNetworkStateChanged()
    {
        // As they are now: the next change may come before the update.
        var mode = NetworkManager.Mode;
        bool connected = NetworkManager.State == NetworkConnectionState.Connected;

        // The cache and the keys belong to the game thread.
        if (Platform.IsInMainThread) OnNetworkStateChanged(mode, connected);
        else Scripting.InvokeOnUpdate(() => OnNetworkStateChanged(mode, connected));
    }

    private void OnNetworkStateChanged(NetworkManagerMode mode, bool connected)
    {
        if (Cache == null) return; // it was waiting for the game thread, and the plugin is gone

        if (mode != _lastMode || !connected) Cache.Clear();

        // Also when no OIDDANetworkSync is there to see it, between two levels.
        if (!connected) OIDDANetworkSync.ForgetKeys();
        _lastMode = mode;
    }
}
