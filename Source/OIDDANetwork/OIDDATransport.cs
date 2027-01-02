using FlaxEngine;
using FlaxEngine.Networking;
using System;

namespace OIDDA.Network;

/// <summary>
/// What the game says about the connection the messages travel on, when it has a protected driver or tunnel of its own. With <see cref="OIDDATlsDriver"/> it is not needed: that one is asked directly.
/// The default driver of the engine (ENet) sends everything in clear, and OIDDA cannot check what this interface answers.
/// </summary>
public interface IOIDDATransportSecurity
{
    /// <summary>
    /// True only if what travels on this connection is encrypted and cannot be changed on the way, and the client has made sure that the server is the real one (a certificate, for example).
    /// Called on the game thread: it must answer at once.
    /// </summary>
    /// <param name="clientId">On the server: the client. On a client: <see cref="OIDDANetworkIds.Server"/>.</param>
    bool IsProtected(uint clientId);
}

/// <summary> Whether a player key or a credential may travel on the connection. </summary>
public static class OIDDATransport
{
    static IOIDDATransportSecurity _security;
    static bool _requireProtected;
    static OIDDAProviderGuard _guard = NewGuard();
    static double _nextLog = double.NegativeInfinity;

    /// <summary>
    /// Who knows whether a connection is protected. Without one set by the game: <see cref="OIDDATlsDriver"/> if the engine is using it, otherwise null, and then no connection counts as protected.
    /// </summary>
    public static IOIDDATransportSecurity Security
    {
        get => _security ?? BuiltIn;
        set
        {
            _security = value;
            _guard = NewGuard();
        }
    }

    /// <summary>
    /// On: a client does not send its key or credential, and the server does not accept one, on a connection that <see cref="Security"/> does not say is protected. Set it on both sides.
    /// The server also refuses the connection itself. Off by default, because with the default driver nobody could play. Always on, whatever it is set to, with <see cref="OIDDASettings.Competitive"/>.
    /// </summary>
    public static bool RequireProtected
    {
        get => _requireProtected || OIDDACompetitive.IsOn;
        set => _requireProtected = value;
    }

    /// <summary> The game itself says which connections are protected. </summary>
    internal static bool HasOwnSecurity => _security != null;

    static OIDDAProviderGuard NewGuard() => new("OIDDATransport.Security", "the connection counts as not protected");

    internal static bool IsProtected(uint clientId)
    {
        try
        {
            return Security?.IsProtected(clientId) == true;
        }
        catch (Exception e)
        {
            _guard.Report(e);
            return false;
        }
    }

    /// <summary> True if a secret may be sent to, or taken from, this connection. </summary>
    internal static bool Allows(uint clientId) => !RequireProtected || IsProtected(clientId);

    /// <summary>
    /// Server side, for <see cref="NetworkManager.ClientConnecting"/>: with <see cref="RequireProtected"/> a connection that is not protected does not become a client at all. It never lets in one that
    /// somebody else refused.
    /// </summary>
    internal static void OnClientConnecting(ref NetworkClientConnectionData data)
    {
        if (!RequireProtected || data.Result != 0 || NetworkManager.Mode is not (NetworkManagerMode.Server or NetworkManagerMode.Host)) return;
        if (data.Client != null && (_security != null ? IsProtected(data.Client.ClientId) : OIDDATlsDriver.InUse?.IsProtected(data.Client.Connection) == true)) return;

        data.Result = 1;
        var now = OIDDAProviderGuard.Clock();
        if (now < _nextLog) return;
        _nextLog = now + 60.0;
        Debug.LogWarning("[OIDDA Network] A client was refused: OIDDATransport.RequireProtected is on, and its connection is not protected.");
    }

    /// <summary> Where a client connects from, when the driver knows it. Null: nobody can tell, and there is no limit for each address. </summary>
    internal static Func<uint, string> AddressOf => OIDDATlsDriver.InUse is { } driver ? id => Find(id) is { } client ? driver.AddressOf(client.Connection) : null : null;

    static IOIDDATransportSecurity BuiltIn => OIDDATlsDriver.InUse is { } driver ? new DriverSecurity(driver) : null;

    static NetworkClient Find(uint clientId) => clientId == OIDDANetworkIds.Server ? null : NetworkManager.GetClient(clientId);

    // The client id leads to the connection of the engine, and that to the stream: nothing here is a setting, or something a client said.
    sealed class DriverSecurity : IOIDDATransportSecurity
    {
        readonly OIDDATlsDriver _driver;

        public DriverSecurity(OIDDATlsDriver driver) => _driver = driver;

        public bool IsProtected(uint clientId)
        {
            if (NetworkManager.Mode == NetworkManagerMode.Client) return clientId == OIDDANetworkIds.Server && _driver.IsProtected(default);
            return Find(clientId) is { } client && _driver.IsProtected(client.Connection);
        }
    }

    internal static void ResetForTests()
    {
        Security = null;
        RequireProtected = false;
        _nextLog = double.NegativeInfinity;
    }
}
