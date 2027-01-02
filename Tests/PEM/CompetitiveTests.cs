#if PEM
using System;
using System.Linq;
using FlaxEditor.Content.Settings;
using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA;
using OIDDA.Network;

// A competitive game does not start, and does not play, over a connection in clear. The refusal to build it is in the editor: see Tests/Flax.
static partial class PemTests
{
    sealed class OtherDriver : FlaxEngine.Object { }

    static void CompetitiveTests()
    {
        const string ENet = "FlaxEngine.Networking.ENetDriver", Tls = "OIDDA.Network.OIDDATlsDriver";
        var on = new OIDDASettings { Competitive = true };
        Check("COMPETITIVE A1 off by default, and then every driver may be used", !new OIDDASettings().Competitive && new OIDDASettings().ProblemWithDriver(ENet) == null && new OIDDASettings().ProblemWithDriver(null) == null);
        Check("COMPETITIVE A2 on: not the default driver, whether it is named or left out", new[] { ENet, $" {ENet} ", null, "", " " }.All(d => on.ProblemWithDriver(d) != null) && on.ProblemWithDriver(Tls) == null && on.ProblemWithDriver("My.Driver") == null);

        // ---- The start of the game, with this driver in the settings of the engine.
        (int? Exit, int Errors, bool Required) Begin(string driver, bool competitive, bool editor = false, bool network = true)
        {
            var w = new World(3, 0f, 0f).Start(); OIDDAPlugin.Instance.Settings.EnableNetwork = network; OIDDAPlugin.Instance.Settings.Competitive = competitive; NetworkSettings.Current = new NetworkSettings { NetworkDriver = driver }; Engine.Exit = null; Engine.IsEditor = editor; Debug.Lines.Clear();
            var plugin = new OIDDANetworkPlugin(); try { plugin.Initialize(); return (Engine.Exit, Debug.Lines.Count(l => l.StartsWith("E ") && l.Contains("Competitive")), OIDDATransport.RequireProtected); } finally { plugin.Deinitialize(); Engine.IsEditor = false; OIDDAPlugin.Instance.Settings.Competitive = false; NetworkSettings.Current = null; }
        }
        Check("COMPETITIVE B1 a built game with the default driver ends, with an exit code and an error", Begin(ENet, true) == (1, 1, true) && Begin("", true) == (1, 1, true));
        Check("COMPETITIVE B2 ... also when the network of OIDDA is off: the game may have one of its own", Begin(ENet, true, network: false) == (1, 1, true));
        Check("COMPETITIVE B3 in the editor it does not close the editor", Begin(ENet, true, editor: true) == (null, 1, true));
        Check("COMPETITIVE B4 with the protected driver it starts, and the protection is required", Begin(Tls, true) == (null, 0, true)); Check("COMPETITIVE B5 a game that is not competitive starts as before", Begin(ENet, false) == (null, 0, false));
        NetworkSettings.Current = null; { var w = new World(3, 0f, 0f).Start(); OIDDAPlugin.Instance.Settings.Competitive = true; Engine.Exit = null; var p = new OIDDANetworkPlugin(); p.Initialize(); p.Deinitialize(); OIDDAPlugin.Instance.Settings.Competitive = false; Check("COMPETITIVE B6 no network settings at all: the engine would take the default driver, so it does not start", Engine.Exit == 1); } Engine.Exit = null;

        // ---- The network starts with another driver than the settings say.
        {
            var w = new World(3, 0f, 0f).Start(); var settings = OIDDAPlugin.Instance.Settings; settings.Competitive = true; NetworkSettings.Current = new NetworkSettings { NetworkDriver = Tls }; var plugin = new OIDDANetworkPlugin(); plugin.Initialize();
            try
            {
                bool Runs(FlaxEngine.Object driver, IOIDDATransportSecurity security, NetworkManagerMode mode = NetworkManagerMode.Server)
                {
                    OIDDATransport.Security = security; NetworkManager.Peer = driver == null ? null : new NetworkPeer { NetworkDriver = (INetworkDriver)driver }; NetworkManager.Set(mode, NetworkConnectionState.Connecting); Scripting.Update(); if (!NetworkManager.IsOffline) NetworkManager.Set(mode, NetworkConnectionState.Connected); Scripting.Update(); bool runs = !NetworkManager.IsOffline; NetworkManager.Set(NetworkManagerMode.Offline, NetworkConnectionState.Offline); Scripting.Update(); return runs;
                }
                var yes = new FakeTransport { Says = _ => true }; Debug.Lines.Clear();
                Check("COMPETITIVE C1 the protected driver runs", Runs(new OIDDATlsDriver(), null)); Check("COMPETITIVE C2 the default driver is stopped: server, host and client, also when the game says that it is protected", !Runs(new ENetDriver(), null) && !Runs(new ENetDriver(), yes) && !Runs(new ENetDriver(), yes, NetworkManagerMode.Client) && !Runs(new ENetDriver(), null, NetworkManagerMode.Host) && Debug.Lines.Count(l => l.StartsWith("E ") && l.Contains("The network was stopped")) == 4);
                Check("COMPETITIVE C3 a driver of the game runs only if the game answers for it", OIDDACompetitive.ProblemWith(new OtherDriver()) != null); OIDDATransport.Security = yes; Check("COMPETITIVE C4 ... and then every connection is asked about", OIDDACompetitive.ProblemWith(new OtherDriver()) == null);
                OIDDATransport.Security = new FakeTransport { Says = id => id == 1 }; NetworkManager.Mode = NetworkManagerMode.Server; Check("COMPETITIVE C5 ... a client that is not protected does not get in, without OIDDA's network too", NetworkManager.Connecting(new NetworkClient { ClientId = 1 }) == 0 && NetworkManager.Connecting(new NetworkClient { ClientId = 2 }) != 0);
                OIDDATransport.RequireProtected = false; Check("COMPETITIVE C6 the protection cannot be turned off", OIDDATransport.RequireProtected && !OIDDATransport.Allows(2)); settings.Competitive = false; Check("COMPETITIVE C7 ... but by the setting", !OIDDATransport.RequireProtected);
            }
            finally { settings.Competitive = false; plugin.Deinitialize(); NetworkSettings.Current = null; OIDDATransport.ResetForTests(); NetworkManager.Peer = null; NetworkManager.Set(NetworkManagerMode.Offline, NetworkConnectionState.Offline); Scripting.Update(); Engine.Exit = null; }
        }

        // ---- The metrics.
        {
            bool Taken(bool competitive) { using var s = new Server(false, 1); OIDDAPlugin.Instance.Settings.Competitive = competitive; try { s.Sync.OnDisable(); s.Metrics = new() { new AllowedClientMetric { Name = "v0", Min = 0f, Max = 10f } }; s.LoadSync(); s.Run(0.2f); return s.Sync.HandleReport(1, "v0", 5f); } finally { OIDDAPlugin.Instance.Settings.Competitive = false; } }
            Check("COMPETITIVE D1 what a client only says is not used, whatever Only Verified Metrics says", Taken(false) && !Taken(true));
        }
    }
}
#endif
