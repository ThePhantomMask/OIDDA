using System;

namespace OIDDA.Network;

/// <summary> What an authenticator is asked. </summary>
public readonly struct OIDDAAuthRequest
{
    /// <summary> The client, as the network layer knows it. It is not proof of anything: it changes at every connection. </summary>
    public readonly uint ClientId;

    /// <summary> What the client sent. It is untrusted, and it is a secret: do not log it. </summary>
    public readonly string Credential;

    /// <summary> The profile the client already has, when a credential accepted before is checked again. Null the first time. </summary>
    public readonly string CurrentProfileId;

    public OIDDAAuthRequest(uint clientId, string credential, string currentProfileId = null)
    {
        ClientId = clientId;
        Credential = credential;
        CurrentProfileId = currentProfileId;
    }

    /// <summary> Without the credential, so that it does not end up in a log. </summary>
    public override string ToString() => $"client {ClientId}";
}

/// <summary> The answer of an authenticator. The default one is a refusal. </summary>
public readonly struct OIDDAAuthResult
{
    public readonly OIDDAAuthStatus Status;

    /// <summary> Who the player is: the key of its kept state and of its saved profile. It stays the same when the credential changes. </summary>
    public readonly string ProfileId;

    /// <summary> Seconds after which the credential must be checked again (or, with <see cref="SingleUse"/>, ends). Infinity: never. </summary>
    public readonly float ValidForSeconds;

    /// <summary> The credential is good for this connection only (see <see cref="AcceptOnce"/>). </summary>
    public readonly bool SingleUse;

    OIDDAAuthResult(OIDDAAuthStatus status, string profileId = null, float validForSeconds = float.PositiveInfinity, bool singleUse = false)
    {
        Status = status;
        ProfileId = profileId;
        ValidForSeconds = validForSeconds;
        SingleUse = singleUse;
    }

    /// <summary> The client is this player. </summary>
    /// <param name="profileId">8 to 64 letters, digits, '-' or '_' (see <see cref="OIDDAPlayerKey.IsValid"/>): an account id, never the credential.</param>
    /// <param name="validForSeconds">
    /// When to ask again: the time left to the credential, or less to notice sooner that it was revoked. With 0 or less the credential has expired.
    /// </param>
    public static OIDDAAuthResult Accept(string profileId, float validForSeconds = float.PositiveInfinity)
        => validForSeconds > 0f ? new(OIDDAAuthStatus.Accepted, profileId, validForSeconds) : Expired;

    /// <summary>
    /// The client is this player, with a ticket good for one use. The same ticket from another connection is refused without asking (<see cref="OIDDAAuthStatus.Replayed"/>), so a copy is worth nothing
    /// on this server. The service must still use it up by itself: OIDDA remembers it only until the program ends, and other servers do not know.
    /// </summary>
    /// <param name="profileId">See <see cref="Accept"/>.</param>
    /// <param name="validForSeconds">How long the player stays recognised. Then the identity ends, without asking about the ticket again, and the client must send a new one.</param>
    public static OIDDAAuthResult AcceptOnce(string profileId, float validForSeconds = float.PositiveInfinity)
        => validForSeconds > 0f ? new(OIDDAAuthStatus.Accepted, profileId, validForSeconds, true) : Expired;

    public static OIDDAAuthResult Pending => new(OIDDAAuthStatus.Pending);
    public static OIDDAAuthResult Rejected => new(OIDDAAuthStatus.Rejected);
    public static OIDDAAuthResult Expired => new(OIDDAAuthStatus.Expired);
    public static OIDDAAuthResult Revoked => new(OIDDAAuthStatus.Revoked);
    public static OIDDAAuthResult Unavailable => new(OIDDAAuthStatus.Unavailable);
}

/// <summary>
/// Server side: says which player a client is, from a credential the client sends (a session token of the account system, a matchmaking ticket...).
/// Install it with <see cref="OIDDAPlayerAuth.Authenticator"/>. OIDDA has no cryptography of its own for this: checking the credential is up to the game's service.
/// </summary>
/// <remarks>
/// It is called on the game thread, so it must not wait: start the request to the service, answer <see cref="OIDDAAuthResult.Pending"/>, and give the
/// result when it is asked again, at the next state updates. It can be asked about the same credential more than once. An answer that stays <see cref="OIDDAAuthResult.Pending"/> for
/// 30 seconds counts as <see cref="OIDDAAuthResult.Unavailable"/>, and after 5 minutes without a yes or a no the credential is given up: the client must send one again.
/// An exception counts as <see cref="OIDDAAuthResult.Unavailable"/>. In no case does a client get a player without an <see cref="OIDDAAuthStatus.Accepted"/>.
/// </remarks>
public interface IOIDDAPlayerAuthenticator
{
    OIDDAAuthResult Authenticate(in OIDDAAuthRequest request);
}

/// <summary> How the server recognises the players. </summary>
public static class OIDDAPlayerAuth
{
    /// <summary>
    /// Null (the default): a client is recognised by its player key alone (see <see cref="OIDDAPlayerKey"/>). Whoever knows the key is that player, so this is not
    /// authentication and is not enough for a competitive game.
    /// Set it on the server before the network starts. It is read when a level starts, so a change takes effect at the next one.
    /// </summary>
    public static IOIDDAPlayerAuthenticator Authenticator { get; set; }

    /// <summary> How many credentials may be tried. Read when a level starts. Null: the defaults. </summary>
    public static OIDDALoginLimits Limits { get; set; } = new();

    /// <summary>
    /// Server side: where a client connects from (its IP address, or the id of the relay or of the platform user), so that connecting again does not give new attempts. The engine does not say it.
    /// Null (the default): with <see cref="OIDDATlsDriver"/> the address the connection comes from; with another driver nobody knows it, and there is no limit for each address. The clients whose address
    /// cannot be told (null, or an exception) share one limit.
    /// </summary>
    public static Func<uint, string> AddressOf { get; set; }

    /// <summary>
    /// Server side: the account a credential says it is for, before anybody has checked it, so that guesses for one account add up wherever they come from. It proves nothing, and whoever knows the name
    /// of an account can use its attempts up and make its player wait. Null (the default): there is no limit for each account. When it is set, the credentials it cannot tell about share one limit.
    /// </summary>
    public static Func<string, string> AccountOf { get; set; }

    /// <summary> What outlives a level and a run of the server: a credential that was used up must not be good again because the map changed. </summary>
    internal static OIDDALoginGuard Shared { get; private set; } = new();

    internal static void ResetForTests()
    {
        Authenticator = null;
        Limits = new();
        AddressOf = null;
        AccountOf = null;
        Shared = new();
        OIDDATransport.ResetForTests();
    }
}

/// <summary>
/// Client side: what the client sends to the <see cref="IOIDDAPlayerAuthenticator"/> of the server.
/// </summary>
public static class OIDDAPlayerCredential
{
    /// <summary> Longest credential, in characters. It leaves room for a signed token such as a JWT. </summary>
    public const int MaxLength = 4096;

    static Func<string> _provider;
    static OIDDAProviderGuard _guard = NewGuard();

    /// <summary>
    /// Gives the credential to send in place of the player key. Null while the player has not logged in yet: it is asked again every second.
    /// After the credential has been renewed call <see cref="OIDDANetworkSync.ResendCredential"/>.
    /// </summary>
    public static Func<string> Provider
    {
        get => _provider;
        set
        {
            _provider = value;
            _guard = NewGuard();
        }
    }

    static OIDDAProviderGuard NewGuard() => new("The credential provider of this client", "the client is not identified for now");

    /// <summary> 1 to 4096 printable ASCII characters, without spaces. </summary>
    public static bool IsValid(string credential)
    {
        if (string.IsNullOrEmpty(credential) || credential.Length > MaxLength) return false;

        foreach (var c in credential)
            if (c <= ' ' || c > '~') return false;
        return true;
    }

    // False when there is none yet.
    internal static bool TryGet(out string credential)
    {
        credential = null;
        if (_provider == null || !_guard.CanCall) return false;

        try
        {
            credential = _provider();
        }
        catch (Exception e)
        {
            _guard.Failed(e);
            return false;
        }

        if (credential == null) return false;
        if (!IsValid(credential))
        {
            credential = null;
            _guard.Failed(new FormatException());
            return false;
        }

        _guard.Succeeded();
        return true;
    }
}
