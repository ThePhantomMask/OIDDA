namespace OIDDA.Network;

#region Connection and state

/// <summary>
/// Mirror of the engine's network manager modes, so the logic can be tested without the engine.
/// </summary>
public enum OIDDANetworkMode
{
    Offline,
    Server,
    Client,
    Host
}

/// <summary>
/// Channel the periodic state messages travel on.
/// </summary>
public enum OIDDAStateChannel
{
    /// <summary> Every message arrives, in order. </summary>
    Reliable,

    /// <summary>
    /// Messages may be lost. Each one is a complete picture, so a lost one is replaced by the next. The first message to a client
    /// and any message too big for one packet still go on the reliable channel.
    /// </summary>
    Unreliable
}

/// <summary> Which groups a client may know about. The server applies it: what a client may not see is never written in a message for it. </summary>
public enum OIDDAGroupVisibility
{
    /// <summary> The state of every group. </summary>
    AllGroups,

    /// <summary> Only the group the client's player is in. </summary>
    OwnGroup,

    /// <summary> Only the groups that <see cref="OIDDAGroupAccess.Authorizer"/> allows, its own included. Without an authorizer: none. </summary>
    AuthorizedGroups
}

#endregion

#region Player identity

/// <summary> What happened to a player key a client sent. </summary>
public enum IdentifyResult
{
    /// <summary>
    /// Ignored: invalid, duplicate, unknown sender, or reconnection is off. With an <see cref="IOIDDAPlayerAuthenticator"/>, also refused by it or sent too often.
    /// </summary>
    Rejected,

    /// <summary> The key now belongs to this player; nothing was waiting for it. </summary>
    Identified,

    /// <summary> A returning player: their previous state was restored. </summary>
    Resumed,

    /// <summary> A player seen in an earlier session: their saved profile was loaded. </summary>
    Restored,

    /// <summary>
    /// The key arrived before the sender got a player (the server registers new clients on its next state update): it is kept and
    /// applied as soon as the player exists, as long as the client stays connected.
    /// With an <see cref="IOIDDAPlayerAuthenticator"/> also: there is no answer yet, or the player is still connected (see <see cref="OIDDAServerSession.GetAuthStatus"/>).
    /// </summary>
    Pending
}

/// <summary> What is known about the identity of a client. </summary>
public enum OIDDAAuthStatus
{
    /// <summary> The client has not sent a credential. As the answer of an authenticator it counts as <see cref="Rejected"/>. </summary>
    None,

    /// <summary> The answer is not there yet: the authenticator is asked again at the next state update. </summary>
    Pending,

    /// <summary> The credential is good: the client is the player it says. </summary>
    Accepted,

    /// <summary> The credential is not valid. </summary>
    Rejected,

    /// <summary> The credential was valid once. </summary>
    Expired,

    /// <summary> The credential was withdrawn. </summary>
    Revoked,

    /// <summary> The authenticator could not answer (its service is down). It is asked again later. </summary>
    Unavailable,

    /// <summary> The credential is good, but the player is already connected. Never the answer of an authenticator. </summary>
    InUse,

    /// <summary>
    /// The credential was good once and is not any more: it was for one use, a newer one took its place, or it was withdrawn. It is refused without asking. Never the answer of an authenticator.
    /// </summary>
    Replayed,

    /// <summary> Too many credentials were refused for this address, this account or the whole server: this one waits its turn (see <see cref="OIDDALoginLimits"/>). Never the answer of an authenticator. </summary>
    Throttled,

    /// <summary> The credential came on a connection that is not protected, with <see cref="OIDDATransport.RequireProtected"/> on: it was not even looked at. Never the answer of an authenticator. </summary>
    NotProtected
}

/// <summary> What came of looking for a saved profile. </summary>
internal enum ProfileLoad
{
    Found,

    /// <summary> There is none: the player starts from scratch. </summary>
    NotFound,

    /// <summary> It could not be known. There may be one, so nothing must be saved in its place. </summary>
    Failed
}

#endregion

#region Client metrics

/// <summary> With <see cref="OIDDANetworkSync.OnlyVerifiedMetrics"/>, what to do with a saved profile that has, or may have, values that a client said and nobody verified. </summary>
public enum OIDDAUnverifiedProfiles
{
    /// <summary>
    /// The player keeps the values that only the server writes. Those that a client said, those that the rules and the forecasts of OIDDA compute, and the Director start over. In a profile that does not say where its
    /// values come from, all those of <see cref="OIDDANetworkSync.AllowedClientMetrics"/> count as said by the client.
    /// </summary>
    Clean,

    /// <summary> The profile is not used: the player starts from scratch, and <b>the next save replaces the profile</b>. </summary>
    StartOver,

    /// <summary> The profile is used as it is. Not with <see cref="OIDDASettings.Competitive"/>, where it counts as <see cref="Clean"/>. </summary>
    Keep
}

/// <summary>
/// The outcome of checking a metric report.
/// </summary>
public enum OIDDAMetricVerdict
{
    /// <summary> The report is taken (with its value clamped to the metric's range). </summary>
    Accepted,

    /// <summary> The client sent more reports than it may per second: this one is dropped. Nothing is wrong with the report itself. </summary>
    RateLimited,

    /// <summary> The name is empty, too long, not on the allow-list or reserved to the server, or the value is not a finite number. </summary>
    Invalid
}

/// <summary> What the server makes of a report. </summary>
public enum OIDDAMetricCheck
{
    /// <summary> Nothing proves it or rules it out: it is used as <see cref="OIDDAMetricOrigin.ClientReported"/>, unless the metric has <see cref="AllowedClientMetric.RequireVerification"/>. </summary>
    Unverified,

    /// <summary> It agrees with what the server knows: it is used as <see cref="OIDDAMetricOrigin.Verified"/>. </summary>
    Verified,

    /// <summary> It cannot be true. It is dropped, and counts as an invalid report. </summary>
    Refused
}

/// <summary> Where the value of a metric comes from, and so how much it can be trusted. </summary>
public enum OIDDAMetricOrigin
{
    /// <summary> Only the server writes it: clients may not report it, or the rules of OIDDA change it. </summary>
    ServerAuthoritative,

    /// <summary> Reported by the client, and the <see cref="IOIDDAMetricValidator"/> of the server found that it agrees with what the server knows. </summary>
    Verified,

    /// <summary> A metric the client may report, and nothing proves its value. A client that was modified can make it up, within its range: it is no proof of how good a player is. </summary>
    ClientReported,

    /// <summary> A report that did not pass the checks, which is never used. Also the answer when there is no such player, or no server. </summary>
    Untrusted
}

#endregion

#region Threads

/// <summary> What may be lost when too much is waiting for the game thread. </summary>
internal enum OIDDAQueueLane
{
    /// <summary> States and metrics: another one comes soon. </summary>
    Droppable,

    /// <summary> Keys and credentials: a client sends them once. </summary>
    Important,

    /// <summary> Changes of the network itself: they have room of their own. </summary>
    Control
}

#endregion
