using FlaxEngine;
using System;

namespace OIDDA.Network;

/// <summary>
/// What the game says about the connection the messages travel on. OIDDA neither encrypts nor can it check: the default driver of the engine (ENet) sends everything in clear, and a game that wants
/// protection sets a driver of its own (an <c>INetworkDriver</c>, in the Network Settings) or runs inside a protected tunnel.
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
    static OIDDAProviderGuard _guard = NewGuard();

    /// <summary> Null (the default): nothing is known, so no connection counts as protected. </summary>
    public static IOIDDATransportSecurity Security
    {
        get => _security;
        set
        {
            _security = value;
            _guard = NewGuard();
        }
    }

    /// <summary>
    /// On: a client does not send its key or credential, and the server does not accept one, on a connection that <see cref="Security"/> does not say is protected. Set it on both sides.
    /// Off by default, because with the default driver nobody would be recognised.
    /// </summary>
    public static bool RequireProtected { get; set; }

    static OIDDAProviderGuard NewGuard() => new("OIDDATransport.Security", "the connection counts as not protected");

    internal static bool IsProtected(uint clientId)
    {
        try
        {
            return _security != null && _security.IsProtected(clientId);
        }
        catch (Exception e)
        {
            _guard.Report(e);
            return false;
        }
    }

    /// <summary> True if a secret may be sent to, or taken from, this connection. </summary>
    internal static bool Allows(uint clientId) => !RequireProtected || IsProtected(clientId);
}
