using FlaxEngine;
using System;
using System.Collections.Generic;

namespace OIDDA.Network;

// Who the clients are, when the game has an IOIDDAPlayerAuthenticator. Without one the player key is used as it is (see HandleIdentify).
public sealed partial class OIDDAServerSession
{
    /// <summary> Seconds a client that was already recognised stays so while the authenticator cannot answer. </summary>
    public const float AuthOutageSeconds = 60f;

    /// <summary> Seconds of <see cref="OIDDAAuthStatus.Pending"/> after which the service counts as not answering. </summary>
    public const float AuthPendingSeconds = 30f;

    /// <summary> Seconds after which a credential nobody said yes or no about is given up. The client must send one again. </summary>
    public const float AuthGiveUpSeconds = 300f;

    const float FirstRetry = 5f, LongestRetry = 60f;
    const double SecondsBetweenReplayLogs = 60.0;

    /// <summary> What the server knows of the identity of a client. It has the credential in it: never log it. </summary>
    internal sealed class ClientIdentity
    {
        public OIDDAAuthStatus Status;

        // Recognised: the profile, the credential that proved it, whether it was good for one use, and when to check it again.
        public string ProfileId, Credential;
        public bool SingleUse;
        public float RecheckAt, UnavailableSince = -1f;

        // A credential being checked: the first one, or a new one in place of Credential.
        public string Candidate;
        public float CandidateAt, CandidateSince, RetryDelay, PendingSince = -1f;
        public bool CandidateSingleUse;

        // The limits beyond this connection: whether the candidate must still take an attempt from them, and from whose.
        public bool MustBegin, Begun;
        public string Address, Account;

        // The candidate is good, but its player is still connected: what to do when that one leaves, without asking again.
        public string Waiting;
        public float WaitingUntil;

        // The profile the player had until its credential expired. The player still has that state.
        public string Lapsed;

        public float Attempts, AttemptsAt;
    }

    readonly Dictionary<uint, ClientIdentity> _identities = new();
    readonly Dictionary<uint, ClientIdentity> _expectedIdentities = new();
    readonly List<uint> _identityScratch = new();
    readonly OIDDAProviderGuard _authGuard = new("The player authenticator", "nobody is recognised without its answer, and it is asked again later");
    readonly OIDDAProviderGuard _addressGuard = new("OIDDAPlayerAuth.AddressOf", "the client shares one limit with the others that have no address");
    readonly OIDDAProviderGuard _accountGuard = new("OIDDAPlayerAuth.AccountOf", "the credential shares one limit with the others that have no account");
    readonly OIDDALoginGuard _logins = new();
    double _nextReplayLog = double.NegativeInfinity;
    bool _warnedProfileId;

    /// <summary> What is remembered of the credentials beyond this session. </summary>
    internal OIDDALoginGuard Logins { get => _logins; init => _logins = value; }

    /// <summary> Who says which player a client is. Null: the player key alone decides (see <see cref="OIDDAPlayerAuth.Authenticator"/>). </summary>
    public IOIDDAPlayerAuthenticator Authenticator { get; init; }

    /// <summary> What is known about the identity of a client. Always <see cref="OIDDAAuthStatus.None"/> without an <see cref="Authenticator"/>. </summary>
    public OIDDAAuthStatus GetAuthStatus(uint clientId) => _identities.TryGetValue(clientId, out var c) ? c.Status : OIDDAAuthStatus.None;

    /// <summary>
    /// The profile of a client, as the <see cref="Authenticator"/> gave it. False if the client has not been recognised, and always without an authenticator:
    /// a player key is a secret, and proves nothing to the game.
    /// </summary>
    public bool TryGetProfileId(uint clientId, out string profileId)
    {
        profileId = _identities.TryGetValue(clientId, out var c) ? c.ProfileId : null;
        return profileId != null;
    }

    /// <summary>
    /// Takes a profile away from whoever is using it, at once: that client starts over without an identity, what it did since the last save is not saved, and the state kept for
    /// a return is dropped. The saved profile stays (see <see cref="OIDDAProfileStore.Delete"/>). The credentials this server has accepted for the profile are refused from now on, without asking; a new
    /// one is up to the authenticator, which must refuse it if the player is to stay out.
    /// </summary>
    /// <returns> False if nobody was using it. </returns>
    public bool RevokeProfile(string profileId)
    {
        if (profileId == null) return false;

        bool found = _parked.Remove(profileId);
        if (Authenticator != null) _logins.SpendAllOf(profileId);

        foreach (var c in _identities.Values)
        {
            if (c.Lapsed == profileId) c.Lapsed = null;
            if (c.Waiting != profileId) continue;
            c.Waiting = c.Candidate = null;
            c.Status = OIDDAAuthStatus.Revoked;
            found = true;
        }

        _identityScratch.Clear();
        foreach (var pair in _expectedIdentities)
            if (pair.Value.ProfileId == profileId) _identityScratch.Add(pair.Key);
        for (int i = 0; i < _identityScratch.Count; i++) found |= _expectedIdentities.Remove(_identityScratch[i]);

        if (!_playerByKey.TryGetValue(profileId, out var id)) return found;

        if (_identities.TryGetValue(id, out var holder)) Revoke(id, holder, OIDDAAuthStatus.Revoked);
        else
        {
            Unbind(id);
            StartOver(id);
        }
        return true;
    }

    /// <summary> The clients already recognised, for the session that takes the place of this one: a credential good for one use only is not asked again. </summary>
    internal void CopyIdentities(Dictionary<uint, ClientIdentity> into)
    {
        foreach (var pair in _expectedIdentities) into[pair.Key] = pair.Value;
        foreach (var pair in _identities) into[pair.Key] = pair.Value;
    }

    internal void ExpectIdentities(Dictionary<uint, ClientIdentity> identities)
    {
        if (Authenticator == null) return;
        foreach (var pair in identities) _expectedIdentities.TryAdd(pair.Key, pair.Value);
    }

    IdentifyResult HandleCredential(uint id, string credential, float now)
    {
        if (!_identities.TryGetValue(id, out var c)) _identities[id] = c = new ClientIdentity { Attempts = _logins.ConnectionBurst, AttemptsAt = now };

        // Sent again: nothing new to ask.
        if (c.ProfileId != null && credential == c.Credential) return IdentifyResult.Identified;
        if (credential == c.Candidate) return IdentifyResult.Pending;

        if (now > c.AttemptsAt)
        {
            c.Attempts = Math.Min(_logins.ConnectionBurst, c.Attempts + (now - c.AttemptsAt) * _logins.ConnectionPerSecond);
            c.AttemptsAt = now;
        }
        if (c.Attempts < 1f) return IdentifyResult.Rejected;
        c.Attempts -= 1f;

        if (!OIDDATransport.Allows(id))
        {
            _stats.Refused++;
            if (c.ProfileId == null) c.Status = OIDDAAuthStatus.NotProtected;
            return IdentifyResult.Rejected;
        }

        if (_logins.IsSpent(credential)) return RefuseReplay(id, c);

        c.Candidate = credential;
        c.Waiting = null;
        c.RetryDelay = 0f;
        c.CandidateSince = now;
        c.PendingSince = -1f;
        c.MustBegin = true;
        c.Begun = false;
        c.Address = KeyFor(OIDDAPlayerAuth.AddressOf ?? OIDDATransport.AddressOf, id, _addressGuard);
        c.Account = KeyFor(OIDDAPlayerAuth.AccountOf, credential, _accountGuard);
        return CheckCandidate(id, c, now);
    }

    // Null without a provider: then there is no such limit. What the provider cannot tell about has one limit for all of it, so that it is no way around.
    static string KeyFor<T>(Func<T, string> provider, T of, OIDDAProviderGuard guard)
    {
        if (provider == null) return null;

        try
        {
            return provider(of) ?? "";
        }
        catch (Exception e)
        {
            guard.Report(e);
            return "";
        }
    }

    // A credential that was good once. Somebody may have copied it, so it is said, but not at every try.
    IdentifyResult RefuseReplay(uint id, ClientIdentity c)
    {
        _stats.Refused++;
        _stats.Replayed++;
        if (c.ProfileId == null) c.Status = OIDDAAuthStatus.Replayed;

        double time = OIDDAProviderGuard.Clock();
        if (time >= _nextReplayLog)
        {
            _nextReplayLog = time + SecondsBetweenReplayLogs;
            Debug.LogWarning($"[OIDDA Network] Client {id} sent a credential that was used up, replaced or withdrawn: it is refused. If it goes on, somebody may have copied it.");
        }
        return IdentifyResult.Rejected;
    }

    IdentifyResult CheckCandidate(uint id, ClientIdentity c, float now)
    {
        if (c.Waiting != null)
        {
            if (now < c.WaitingUntil) return UseWaiting(id, c, now);

            c.Waiting = null;
            if (c.CandidateSingleUse)
            {
                // Its time ended while it waited, and it cannot be asked about twice.
                c.Candidate = null;
                if (c.ProfileId == null) c.Status = OIDDAAuthStatus.Expired;
                return IdentifyResult.Rejected;
            }
        }

        // It is a secret, and a request of the service: neither is kept for ever without an answer. The attempt stays spent.
        if (now - c.CandidateSince >= AuthGiveUpSeconds)
        {
            c.Candidate = null;
            _stats.Refused++;
            if (c.ProfileId == null) c.Status = OIDDAAuthStatus.Unavailable;
            return IdentifyResult.Rejected;
        }

        if (c.MustBegin)
        {
            if (!_logins.TryBegin(ref c.Address, ref c.Account))
            {
                c.CandidateAt = now; // at the next update
                if (c.ProfileId == null) c.Status = OIDDAAuthStatus.Throttled;
                return IdentifyResult.Pending;
            }
            c.MustBegin = false;
            c.Begun = true;
        }

        var candidate = c.Candidate;
        var answer = Ask(id, candidate, c.ProfileId);
        if (!IsCurrent(id, c) || c.Candidate == null) return IdentifyResult.Rejected; // the game removed the client, or its profile, from the authenticator

        if (answer.Status == OIDDAAuthStatus.Accepted)
        {
            if (c.Begun) _logins.WasGood(c.Address, c.Account);
            c.Begun = false;

            // While the answer was on its way the same ticket may have been used by another client, or withdrawn.
            if (_logins.IsSpent(candidate))
            {
                c.Candidate = null;
                return RefuseReplay(id, c);
            }

            _logins.Remember(candidate, answer.ProfileId);
            if (answer.SingleUse) _logins.Spend(candidate);
            c.CandidateSingleUse = answer.SingleUse;
        }

        switch (answer.Status)
        {
            case OIDDAAuthStatus.Accepted when c.ProfileId == null:
                c.Waiting = answer.ProfileId;
                c.WaitingUntil = now + answer.ValidForSeconds;
                return UseWaiting(id, c, now);

            case OIDDAAuthStatus.Accepted when c.ProfileId == answer.ProfileId:
                _logins.Spend(c.Credential); // the new one takes its place
                c.Credential = c.Candidate;
                c.SingleUse = c.CandidateSingleUse;
                c.Candidate = null;
                Renew(c, answer, now);
                return IdentifyResult.Identified;

            case OIDDAAuthStatus.Accepted:
                // One connection is one player: to change account the client connects again.
                c.Candidate = null;
                _stats.Refused++;
                Debug.LogWarning($"[OIDDA Network] Client {id} sent the credential of another player: it is refused, and the client stays who it was.");
                return IdentifyResult.Rejected;

            case OIDDAAuthStatus.Pending:
            case OIDDAAuthStatus.Unavailable:
                answer = StillPending(c, answer, now);
                c.CandidateAt = NextTry(c, answer.Status, now);
                if (c.ProfileId == null) c.Status = answer.Status;
                return IdentifyResult.Pending;

            default:
                c.Candidate = null;
                _stats.Refused++;
                if (c.ProfileId == null) c.Status = answer.Status;
                return IdentifyResult.Rejected;
        }
    }

    // The candidate is good: the client becomes that player, unless the player is connected already.
    IdentifyResult UseWaiting(uint id, ClientIdentity c, float now)
    {
        var profileId = c.Waiting;
        if (_playerByKey.ContainsKey(profileId))
        {
            c.Status = OIDDAAuthStatus.InUse;
            c.CandidateAt = now;
            return IdentifyResult.Pending;
        }

        // The state this client still has from before its credential expired: that of the same player goes on, that of another one must not.
        bool goesOn = c.Lapsed == profileId;
        if (c.Lapsed != null && !goesOn && !StartOver(id)) return IdentifyResult.Rejected;

        foreach (var other in _identities.Values)
            if (other.Lapsed == profileId) other.Lapsed = null;
        c.Lapsed = null;

        c.ProfileId = profileId;
        c.Credential = c.Candidate;
        c.SingleUse = c.CandidateSingleUse;
        c.RecheckAt = c.WaitingUntil;
        c.Candidate = c.Waiting = null;
        c.UnavailableSince = -1f;
        c.Status = OIDDAAuthStatus.Accepted;
        _stats.Authenticated++;

        return Bind(id, profileId, now, goesOn);
    }

    void Recheck(uint id, ClientIdentity c, float now)
    {
        if (c.SingleUse)
        {
            Lapse(id, c); // the ticket is used up: asking about it again would only tell that
            return;
        }

        var answer = Ask(id, c.Credential, c.ProfileId);
        if (!IsCurrent(id, c) || c.ProfileId == null) return;

        switch (answer.Status)
        {
            case OIDDAAuthStatus.Accepted when answer.ProfileId == c.ProfileId:
                Renew(c, answer, now);
                break;

            case OIDDAAuthStatus.Pending:
            case OIDDAAuthStatus.Unavailable:
                // A short fault of the service must not throw everybody out, a long one must not keep a revoked player in.
                if (c.UnavailableSince < 0f) c.UnavailableSince = now;
                if (now - c.UnavailableSince >= AuthOutageSeconds) Lapse(id, c);
                else c.RecheckAt = NextTry(c, answer.Status, now);
                break;

            case OIDDAAuthStatus.Expired:
                _logins.Spend(c.Credential);
                Lapse(id, c);
                break;

            default:
                Revoke(id, c, answer.Status == OIDDAAuthStatus.Revoked ? OIDDAAuthStatus.Revoked : OIDDAAuthStatus.Rejected);
                break;
        }
    }

    static void Renew(ClientIdentity c, in OIDDAAuthResult answer, float now)
    {
        c.RecheckAt = now + answer.ValidForSeconds;
        c.UnavailableSince = -1f;
        c.RetryDelay = 0f;
    }

    // A service that says "wait" for too long is not answering: it is asked less and less, like one that says so.
    OIDDAAuthResult StillPending(ClientIdentity c, OIDDAAuthResult answer, float now)
    {
        if (answer.Status != OIDDAAuthStatus.Pending)
        {
            c.PendingSince = -1f;
            return answer;
        }

        if (c.PendingSince < 0f) c.PendingSince = now;
        if (now - c.PendingSince < AuthPendingSeconds) return answer;

        _authGuard.Report(null);
        return OIDDAAuthResult.Unavailable;
    }

    static float NextTry(ClientIdentity c, OIDDAAuthStatus status, float now)
    {
        if (status == OIDDAAuthStatus.Pending) return now; // at the next update

        c.RetryDelay = c.RetryDelay <= 0f ? FirstRetry : Math.Min(c.RetryDelay * 2f, LongestRetry);
        return now + c.RetryDelay;
    }

    // The credential expired: the player is saved as it is now, and goes on playing without an identity until it sends a new one.
    void Lapse(uint id, ClientIdentity c)
    {
        c.Lapsed = _unloaded.Contains(id) ? null : c.ProfileId;
        if (_saveProfiles) SaveProfile(id, c.ProfileId);
        Unbind(id);
        c.ProfileId = c.Credential = null;
        c.Status = OIDDAAuthStatus.Expired;
        _stats.Lapsed++;
    }

    void Revoke(uint id, ClientIdentity c, OIDDAAuthStatus status)
    {
        Unbind(id);
        _logins.Spend(c.Credential);
        c.ProfileId = c.Credential = c.Candidate = c.Waiting = c.Lapsed = null;
        c.Status = status;
        _stats.Revoked++;
        Debug.LogWarning($"[OIDDA Network] The identity of client {id} was withdrawn: it starts over as an unknown player.");
        StartOver(id);
    }

    // The player is no longer who it was: nothing of that state may stay. False if it could not be registered again.
    bool StartOver(uint id)
    {
        _reports.Remove(id);
        _needReliable.Add(id);
        if (_host.ResetPlayer(id)) return true;

        RemovePlayer(id, 0f);
        _rejected.Add(id);
        return false;
    }

    OIDDAAuthResult Ask(uint id, string credential, string currentProfileId)
    {
        OIDDAAuthResult answer;
        try
        {
            answer = Authenticator.Authenticate(new OIDDAAuthRequest(id, credential, currentProfileId));
        }
        catch (Exception e)
        {
            // Not paused for everybody: what a client sends can be what makes it fail. Each client is tried again later and later.
            _authGuard.Report(e);
            return OIDDAAuthResult.Unavailable;
        }

        if (answer.Status == OIDDAAuthStatus.Unavailable) _authGuard.Report(null);
        if (answer.Status != OIDDAAuthStatus.Accepted || OIDDAPlayerKey.IsValid(answer.ProfileId)) return answer;

        if (!_warnedProfileId)
        {
            _warnedProfileId = true;
            Debug.LogError("[OIDDA Network] The player authenticator accepted a client with a profile id that is not valid (8 to 64 letters, digits, '-' or '_'): the client is not recognised.");
        }
        return OIDDAAuthResult.Unavailable;
    }

    bool IsCurrent(uint id, ClientIdentity c) => _identities.TryGetValue(id, out var now) && ReferenceEquals(now, c);

    // The clients recognised by the session before this one.
    void ApplyExpectedIdentities(float now)
    {
        if (_expectedIdentities.Count == 0) return;

        _identityScratch.Clear();
        foreach (var id in _expectedIdentities.Keys)
            if (_players.Contains(id) || !_connected.Contains(id)) _identityScratch.Add(id);

        foreach (var id in _identityScratch.ToArray())
        {
            if (!_expectedIdentities.Remove(id, out var c) || !_players.Contains(id) || !_identities.TryAdd(id, c)) continue;

            c.Lapsed = null; // a new level: a new state
            if (c.ProfileId == null) continue;

            var next = c.Candidate;
            c.Waiting = c.ProfileId;
            c.WaitingUntil = c.RecheckAt;
            c.Candidate = c.Credential;
            c.CandidateSingleUse = c.SingleUse;
            c.CandidateSince = now;
            c.MustBegin = c.Begun = false; // it was good already
            c.ProfileId = null;
            CheckCandidate(id, c, now);
            if (c.ProfileId != null && next != null)
            {
                c.Candidate = next;
                c.CandidateSince = now;
                c.PendingSince = -1f;
                c.MustBegin = true;
            }
        }
    }

    // Answers that were not there yet, players that have left, credentials to check again.
    void UpdateIdentities(float now)
    {
        if (_identities.Count == 0) return;

        _identityScratch.Clear();
        foreach (var pair in _identities)
            if ((pair.Value.Candidate != null && now > pair.Value.CandidateAt) || (pair.Value.ProfileId != null && now >= pair.Value.RecheckAt)) _identityScratch.Add(pair.Key);
        if (_identityScratch.Count == 0) return;

        foreach (var id in _identityScratch.ToArray()) // the authenticator is code of the game: it may call this session
        {
            if (!_identities.TryGetValue(id, out var c)) continue;
            if (c.Candidate != null && now > c.CandidateAt) CheckCandidate(id, c, now);
            if (IsCurrent(id, c) && c.ProfileId != null && now >= c.RecheckAt) Recheck(id, c, now);
        }
    }
}
