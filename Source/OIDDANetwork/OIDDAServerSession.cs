using FlaxEngine;
using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA.Network;

/// <summary>
/// What the server-side logic needs from OIDDA. <see cref="ManagerPlayerHost"/> implements it over the real manager.
/// </summary>
public interface IOIDDAPlayerHost
{
    bool RegisterPlayer(uint playerId);
    bool UnregisterPlayer(uint playerId);

    /// <summary> Takes a player out of play keeping their state. Returns an opaque token, or null if that is not possible. </summary>
    object ParkPlayer(uint playerId);

    /// <summary> Puts a parked player back in play under a (new) id. </summary>
    bool ResumePlayer(uint playerId, object parked);

    bool TryGetPlayerState(uint playerId, out OIDDAStateSnapshot snapshot);
    bool TryGetGroupState(out OIDDAStateSnapshot snapshot);
    void SetDefaultPlayerIsReal(bool value);

    /// <summary> The group a player is in. By default 0: a host without groups puts everyone in group 0. </summary>
    uint GetPlayerGroup(uint playerId) => 0;

    /// <summary> Adds the state of every group, with its id, to the list. By default only group 0, if there is one. </summary>
    void GetGroupStates(List<KeyValuePair<uint, OIDDAStateSnapshot>> into)
    {
        if (TryGetGroupState(out var snapshot)) into.Add(new KeyValuePair<uint, OIDDAStateSnapshot>(0, snapshot));
    }

    bool WriteMetric(uint playerId, string name, float value);

    /// <summary> Same, and tells whether the value was verified, for a host that keeps where the values come from. </summary>
    bool WriteMetric(uint playerId, string name, float value, bool verified) => WriteMetric(playerId, name, value);

    /// <summary> True if the last report of this variable was not verified, also when it came back with a saved profile. </summary>
    bool IsUnverified(uint playerId, string name) => false;

    /// <summary> What is known about where the state of a player comes from. </summary>
    OIDDAProfileOrigin GetProfileOrigin(uint playerId) => OIDDAProfileOrigin.Unknown;

    /// <summary> The number a variable of a player has now. False if the host cannot tell. </summary>
    bool TryReadMetric(uint playerId, string name, out float value)
    {
        value = 0f;
        return false;
    }

    /// <summary> True for a variable that only the server may write, whatever the list of the allowed metrics says: one that the rules change, for example. </summary>
    bool IsServerOwned(uint playerId, string name) => false;

    /// <summary> Gives a player its starting state again, in the group it is in. False if it could not be put back in play. </summary>
    bool ResetPlayer(uint playerId)
    {
        UnregisterPlayer(playerId);
        return RegisterPlayer(playerId);
    }

    /// <summary> The profile of a player (see <c>OIDDAProfile</c>) to keep between sessions, or null if there is none. </summary>
    byte[] CaptureProfile(uint playerId) => null;

    /// <summary> Puts a saved profile into a player. False if the profile is not valid or the player is unknown. </summary>
    bool RestoreProfile(uint playerId, byte[] profile) => false;

    /// <summary>
    /// Puts into a player only what can be trusted of a saved profile that has, or may have, values nobody verified. <paramref name="reportable"/> tells which variables a client may have said: it is used for a
    /// profile that does not say it. By default false: a host that cannot do it does not use the profile.
    /// </summary>
    bool RestoreCleaned(uint playerId, byte[] profile, Func<string, bool> reportable) => false;
}

/// <summary>
/// One state message and the clients it is for.
/// </summary>
public readonly struct OutgoingState
{
    public readonly uint[] Targets;
    public readonly byte[] Payload;

    /// <summary> True if the message must go on the reliable channel. </summary>
    public readonly bool Reliable;

    public OutgoingState(uint[] targets, byte[] payload, bool reliable)
    {
        Targets = targets;
        Payload = payload;
        Reliable = reliable;
    }
}

/// <summary> Counters of the reconnection logic, for debugging and tests. </summary>
public struct OIDDASessionStats
{
    public int Parked;
    public int Resumed;
    public int Expired;
    public int Evicted;

    /// <summary> Profiles saved. </summary>
    public int Saved;

    /// <summary> Profiles loaded for returning players. </summary>
    public int Restored;

    /// <summary> Profiles that had, or may have had, values nobody verified: restored without them, or not used at all. </summary>
    public int Cleaned, StartedOver;

    /// <summary> Clients removed for repeated invalid metric reports. </summary>
    public int Kicked;

    /// <summary> Clients recognised by the authenticator. </summary>
    public int Authenticated;

    /// <summary> Credentials refused. </summary>
    public int Refused;

    /// <summary> Identities that ended because the credential expired. </summary>
    public int Lapsed;

    /// <summary> Identities that were withdrawn while in use. </summary>
    public int Revoked;

    /// <summary> Credentials refused because they had been used up, replaced or withdrawn. Also counted in <see cref="Refused"/>. </summary>
    public int Replayed;

    /// <summary> Metric reports that are not valid, or that the validator refused. They count against the client. </summary>
    public int ReportsInvalid;

    /// <summary> Metric reports beyond the limits of frequency. </summary>
    public int ReportsLimited;

    /// <summary> Metric reports dropped because nothing proved them: the metric must be verified, or the validator failed. </summary>
    public int ReportsUnverified;

    /// <summary> Metric reports dropped because the server decides that variable. </summary>
    public int ReportsServerOwned;
}

/// <summary>
/// Server-side logic: keeps OIDDA's players in step with the connected clients, builds what each client is sent,
/// handles metric reports and recognises returning players. The player id is the client id: the host's own player is 0
/// (the default player), remote clients start from 1, as the engine assigns them.
/// </summary>
public sealed partial class OIDDAServerSession
{
    /// <summary>
    /// Biggest message (in bytes) sent on an unreliable channel. A bigger one is split into parts by the engine and losing any part
    /// loses the whole message, so it goes on the reliable channel instead.
    /// </summary>
    public const int MaxUnreliableBytes = 1000;

    struct Parked
    {
        public object Token;
        public float ExpiresAt;
        public bool Unloaded;
    }

    readonly IOIDDAPlayerHost _host;
    readonly OIDDAMetricGate _gate;
    readonly float _graceSeconds;
    readonly int _maxParked;
    readonly bool _saveProfiles;
    readonly float _autosaveSeconds;
    readonly List<uint> _saveQueue = new();
    float _nextAutosave = -1f;
    int _saveCursor;
    readonly HashSet<uint> _players = new();
    readonly HashSet<uint> _needReliable = new();
    readonly HashSet<uint> _rejected = new();
    readonly HashSet<uint> _connected = new();
    readonly List<uint> _scratch = new();
    readonly List<uint> _idScratch = new();
    readonly List<string> _keyScratch = new();
    readonly List<OutgoingState> _messages = new();
    readonly List<(uint Id, uint GroupId, OIDDAStateSnapshot State)> _entries = new();
    readonly List<KeyValuePair<uint, OIDDAStateSnapshot>> _groupStates = new();

    // Replication to everyone, one message per group (OnlyOwnGroup).
    readonly List<(uint Id, uint GroupId)> _memberships = new();
    readonly List<uint> _distinctGroups = new();
    readonly List<uint> _members = new();
    readonly List<uint> _staleGroups = new();
    readonly List<(uint Id, uint GroupId, OIDDAStateSnapshot State)> _groupEntries = new();
    readonly Dictionary<uint, uint[]> _groupTargets = new();
    readonly Dictionary<uint, uint[]> _targetCache = new();
    readonly Dictionary<uint, string> _keyByPlayer = new();
    readonly Dictionary<string, uint> _playerByKey = new();
    readonly Dictionary<string, Parked> _parked = new();

    // Players whose saved profile could not be looked for. They play on, but are not saved: it would replace the profile that may be there.
    const float LoadRetrySeconds = 5f;
    readonly HashSet<uint> _unloaded = new();
    float _nextLoadRetry = -1f;

    readonly OIDDAProviderGuard _codecGuard = new("The network codec, writing a message,", "the message is not sent");
    bool _warnedTooMany;

    // Keys (or credentials) sent by clients that had no player yet, applied once they have one.
    readonly Dictionary<uint, string> _pendingKeys = new();
    readonly List<uint> _pendingScratch = new();

    // Invalid metric reports: how many a client sent in the current window, and when the window began.
    internal struct Violations
    {
        public int Count;
        public float WindowStart;
    }

    /// <summary> How the clients behaved. It lives as long as a run of the server: a new level, or a player that connects again, does not start clean. </summary>
    internal sealed class Conduct
    {
        /// <summary> Most players remembered after they left. Beyond it the oldest is forgotten: without an authenticator a client can make up as many keys as it likes. </summary>
        public const int MaxPlayers = 1024;

        public readonly HashSet<uint> Kicked = new();
        public readonly Dictionary<uint, Violations> ByClient = new();
        public readonly Dictionary<string, Violations> ByPlayer = new();

        public void Clear()
        {
            Kicked.Clear();
            ByClient.Clear();
            ByPlayer.Clear();
        }
    }

    readonly Conduct _conduct = new();

    /// <summary> What is remembered of the clients beyond this session. </summary>
    internal Conduct ClientConduct { get => _conduct; init => _conduct = value; }

    Dictionary<uint, Violations> _violations => _conduct.ByClient;
    HashSet<uint> _kicked => _conduct.Kicked;
    readonly HashSet<uint> _warnedInvalid = new();
    readonly int _maxViolations;
    readonly float _violationWindow;
    uint[] _allTargets = System.Array.Empty<uint>();
    bool _allTargetsDirty = true;
    OIDDASessionStats _stats;

    // Shared by every session: a new level makes a new session, but its clients stay connected and drop the messages that are not newer than the last one.
    static ushort _sequence;

    /// <summary>
    /// Initialize the OIDDA Server session.
    /// </summary>
    /// <param name="host">Server</param>
    /// <param name="gate">Decides which client metrics are accepted. Null refuses all of them.</param>
    /// <param name="reconnectGraceSeconds">How long a disconnected player's state is kept for them to come back. 0 turns reconnection off.</param>
    /// <param name="maxParked">Most disconnected players kept at once; beyond it the oldest is dropped.</param>
    /// <param name="saveProfiles">Keep the profile of each identified player between sessions (see <see cref="OIDDAProfileStore"/>).</param>
    /// <param name="profileAutosaveSeconds">With saveProfiles, how often the profiles of the connected players are saved. 0: only when they leave and when the server stops.</param>
    /// <param name="maxMetricViolations">A client that sends more than this many invalid metric reports within the window is removed (see <see cref="Kicked"/>). 0 never removes anyone.</param>
    /// <param name="metricViolationWindowSeconds">Seconds, from a client's first invalid report, in which its invalid reports add up.</param>
    public OIDDAServerSession(IOIDDAPlayerHost host, OIDDAMetricGate gate = null, float reconnectGraceSeconds = 0f, int maxParked = 64, bool saveProfiles = false, float profileAutosaveSeconds = 0f, int maxMetricViolations = 10, float metricViolationWindowSeconds = 60f)
    {
        _maxViolations = System.Math.Max(0, maxMetricViolations);
        _violationWindow = System.Math.Max(0f, metricViolationWindowSeconds);
        _host = host;
        _gate = gate;
        _graceSeconds = reconnectGraceSeconds;
        _maxParked = maxParked;
        _saveProfiles = saveProfiles;
        _autosaveSeconds = profileAutosaveSeconds;
    }

    /// <summary> Most profiles written in one call of <see cref="Reconcile(List{uint}, bool, float)"/>, so saving many players never stalls a frame. </summary>
    public const int MaxAutosavesPerTick = 4;

    /// <summary> 
    /// Remote clients that have a player. 
    /// </summary>
    public IReadOnlyCollection<uint> Players => _players;

    /// <summary> 
    /// Clients that were refused because the manager's MaxPlayers was reached. 
    /// </summary>
    public IReadOnlyCollection<uint> Rejected => _rejected;

    /// <summary>
    /// Clients that were removed from OIDDA for repeated invalid metric reports and are still connected to the network. They get
    /// no state, their reports are ignored and they are not registered again until they disconnect, not even in the next level.
    /// </summary>
    public IReadOnlyCollection<uint> Kicked => _kicked;

    /// <summary> 
    /// Disconnected players whose state is being kept. 
    /// </summary>
    public int ParkedCount => _parked.Count;

    public OIDDASessionStats Stats => _stats;

    /// <summary>
    /// Registers a player for each newly connected remote client and removes the ones that left. 
    /// A player who sent a key keeps their state for the grace period instead of losing it. 
    /// Safe to call every tick.
    /// </summary>
    /// <param name="connectedRemoteIds">Ids of the connected remote clients. The host's own client (id 0) is ignored.</param>
    /// <param name="defaultPlayerIsReal">False on a dedicated server.</param>
    /// <param name="now">Current time in seconds, from a clock that always moves forward.</param>
    public void Reconcile(IEnumerable<uint> connectedRemoteIds, bool defaultPlayerIsReal, float now = 0f)
    {
        _idScratch.Clear();
        _idScratch.AddRange(connectedRemoteIds);
        Reconcile(_idScratch, defaultPlayerIsReal, now);
    }

    /// <summary>
    /// Same as the other overload, for callers that already have a list (no allocation).
    /// </summary>
    public void Reconcile(List<uint> connectedRemoteIds, bool defaultPlayerIsReal, float now = 0f)
    {
        _now = now;
        _host.SetDefaultPlayerIsReal(defaultPlayerIsReal);
        PurgeExpired(now);
        PurgeConduct(now);
        RetryLoads(now);
        Autosave(now);

        _connected.Clear();
        for (int i = 0; i < connectedRemoteIds.Count; i++)
        {
            var id = connectedRemoteIds[i];
            if (id == OIDDANetworkIds.Server) continue;

            _connected.Add(id);
            if (_players.Contains(id) || _rejected.Contains(id) || _kicked.Contains(id)) continue;

            // A refused client is not retried every tick (the manager warns each time): only after someone leaves.
            if (!_host.RegisterPlayer(id))
            {
                _rejected.Add(id);
                continue;
            }

            _players.Add(id);
            _needReliable.Add(id);
            _allTargetsDirty = true;
        }

        _scratch.Clear();
        foreach (var id in _players)
            if (!_connected.Contains(id)) _scratch.Add(id);

        bool freedSlot = _scratch.Count > 0;
        for (int i = 0; i < _scratch.Count; i++) RemovePlayer(_scratch[i], now);

        if (_kicked.Count > 0)
        {
            _scratch.Clear();
            foreach (var id in _kicked)
                if (!_connected.Contains(id)) _scratch.Add(id);
            for (int i = 0; i < _scratch.Count; i++) _kicked.Remove(_scratch[i]);
        }

        if (_rejected.Count > 0)
        {
            _scratch.Clear();
            foreach (var id in _rejected)
                if (!_connected.Contains(id)) _scratch.Add(id);
            for (int i = 0; i < _scratch.Count; i++) _rejected.Remove(_scratch[i]);

            if (freedSlot) _rejected.Clear();
        }

        ApplyExpectedIdentities(now);
        ApplyPendingKeys(now);
        UpdateIdentities(now);
    }

    /// <summary>
    /// Removes every player, as if all clients had left: identified players are saved (with profiles on) and kept for the grace
    /// period. Call it when the server stops, so nothing of this run is mistaken for the clients of the next one (the engine gives
    /// out the same ids again from 1).
    /// </summary>
    public void LeaveAll(float now)
    {
        _scratch.Clear();
        _scratch.AddRange(_players);
        for (int i = 0; i < _scratch.Count; i++) RemovePlayer(_scratch[i], now);

        _rejected.Clear();
        _kicked.Clear();
        _pendingKeys.Clear();
        _expectedIdentities.Clear();
        _connected.Clear();
    }

    void RemovePlayer(uint id, float now)
    {
        Leave(id, now);
        Forget(id);
    }

    void Forget(uint id)
    {
        _players.Remove(id);
        _identities.Remove(id);
        _unloaded.Remove(id);
        _reports.Remove(id);
        _authorizerRetryAt.Remove(id);
        _needReliable.Remove(id);
        _targetCache.Remove(id);
        _gate?.Forget(id);
        _violations.Remove(id);
        _warnedInvalid.Remove(id);
        _allTargetsDirty = true;
    }

    // Keys that arrived before their sender had a player: applied once it has one, dropped once the sender is gone.
    void ApplyPendingKeys(float now)
    {
        if (_pendingKeys.Count == 0) return;

        _pendingScratch.Clear();
        foreach (var id in _pendingKeys.Keys)
            if (_players.Contains(id) || !_connected.Contains(id)) _pendingScratch.Add(id);

        for (int i = 0; i < _pendingScratch.Count; i++)
        {
            var id = _pendingScratch[i];
            if (_pendingKeys.Remove(id, out var key) && _players.Contains(id)) HandleIdentify(id, key, now);
        }
    }

    /// <summary> Keys waiting for their sender to get a player (for tests). </summary>
    internal int PendingKeyCount => _pendingKeys.Count;

    void SaveProfile(uint id, string key)
    {
        if (_unloaded.Contains(id)) return;

        var profile = _host.CaptureProfile(id);
        if (profile != null && OIDDAProfileStore.Save(key, profile)) _stats.Saved++;
    }

    // Saves the connected players one after another: a few per call, then the rest in the next calls.
    void Autosave(float now)
    {
        if (!_saveProfiles || _autosaveSeconds <= 0f) return;

        if (_saveCursor >= _saveQueue.Count)
        {
            if (_nextAutosave < 0f)
            {
                _nextAutosave = now + _autosaveSeconds;
                return;
            }

            if (now < _nextAutosave) return;

            _nextAutosave = now + _autosaveSeconds;
            _saveQueue.Clear();
            foreach (var id in _keyByPlayer.Keys) _saveQueue.Add(id);
            _saveCursor = 0;
        }

        for (int n = 0; n < MaxAutosavesPerTick && _saveCursor < _saveQueue.Count; n++, _saveCursor++)
        {
            var id = _saveQueue[_saveCursor];
            if (_keyByPlayer.TryGetValue(id, out var key)) SaveProfile(id, key);
        }
    }

    /// <summary> Saves the profile of every identified player now (when the server stops). Does nothing unless profiles are on. </summary>
    public void FlushProfiles()
    {
        if (!_saveProfiles) return;

        foreach (var pair in CopyOf(_keyByPlayer)) SaveProfile(pair.Key, pair.Value);
    }

    // For the calls to the code of the game (a provider), which may call this session.
    static KeyValuePair<uint, string>[] CopyOf(Dictionary<uint, string> keys)
    {
        var copy = new KeyValuePair<uint, string>[keys.Count];
        ((ICollection<KeyValuePair<uint, string>>)keys).CopyTo(copy, 0);
        return copy;
    }

    /// <summary>
    /// Adds the key of every client that sent one, by client id: for the session that takes the place of this one. With an <see cref="Authenticator"/> only the
    /// credentials that have not been looked at yet.
    /// </summary>
    public void CopyKeys(Dictionary<uint, string> into)
    {
        foreach (var pair in _pendingKeys) into[pair.Key] = pair.Value;
        if (Authenticator != null) return; // those are profile ids, not what the clients sent
        foreach (var pair in _keyByPlayer) into[pair.Key] = pair.Value;
    }

    /// <summary>
    /// The keys that clients still connected sent to an earlier session: a client sends its key only once per connection. They are applied by the
    /// next <see cref="Reconcile(List{uint}, bool, float)"/>, and dropped for the clients that are gone.
    /// </summary>
    public void ExpectKeys(Dictionary<uint, string> keys)
    {
        foreach (var pair in keys) _pendingKeys.TryAdd(pair.Key, pair.Value);
    }

    /// <summary>
    /// Loads again the profile of every identified player: their values were reset while they stayed connected (the manager was turned off and on).
    /// Does nothing unless profiles are on.
    /// </summary>
    public void RestoreProfiles()
    {
        if (!_saveProfiles) return;

        foreach (var pair in CopyOf(_keyByPlayer)) TryRestoreProfile(pair.Key, pair.Value);
    }

    /// <summary> What to do with a saved profile that has, or may have, values nobody verified. By default it is used as it is. </summary>
    public OIDDAUnverifiedProfiles UnverifiedProfiles { get; init; } = OIDDAUnverifiedProfiles.Keep;

    /// <summary> The variables that clients may report, or could: for the profiles that do not say what came from a client. Null: those that the gate allows. </summary>
    public IReadOnlyCollection<string> ReportableMetrics { get; init; }

    bool IsReportable(string name)
    {
        if (ReportableMetrics == null) return _gate?.IsAllowed(name) == true;

        foreach (var other in ReportableMetrics)
            if (other == name) return true;
        return false;
    }

    /// <summary>
    /// What is known about where the state of a client comes from: whether values that it said, and nobody verified, have been used, now or before its profile was saved.
    /// <see cref="OIDDAProfileOrigin.Unknown"/> also for a client that has no player.
    /// </summary>
    public OIDDAProfileOrigin GetProfileOrigin(uint clientId) =>
        clientId == OIDDANetworkIds.Server || _players.Contains(clientId) ? _host.GetProfileOrigin(clientId) : OIDDAProfileOrigin.Unknown;

    bool TryRestoreProfile(uint id, string key)
    {
        _unloaded.Remove(id);
        switch (OIDDAProfileStore.Load(key, out var profile))
        {
            case ProfileLoad.Failed:
                _unloaded.Add(id);
                return false;
            case ProfileLoad.NotFound:
                return false;
        }

        bool clean = UnverifiedProfiles != OIDDAUnverifiedProfiles.Keep && OIDDAProfile.TryReadOrigin(profile, out var origin) && origin is OIDDAProfileOrigin.Unverified or OIDDAProfileOrigin.Unknown;
        if (clean && UnverifiedProfiles == OIDDAUnverifiedProfiles.StartOver)
        {
            if (_stats.StartedOver++ == 0)
                Debug.LogWarning("[OIDDA Network] A saved profile has, or may have, values that a client said and nobody verified: it is not used, and its player starts over (Unverified Profiles). Said once.");
            return false;
        }

        _reports.Remove(id); // as above: nobody verified what is in a profile
        if (!(clean ? _host.RestoreCleaned(id, profile, IsReportable) : _host.RestoreProfile(id, profile)))
        {
            // The profile is good (the store has checked it), so what failed is putting it into the player: it must not be lost for that.
            Debug.LogWarning($"[OIDDA Network] The saved profile of client {id} could not be applied: it is tried again, and nothing is saved over it meanwhile.");
            _unloaded.Add(id);
            return false;
        }

        _stats.Restored++;
        if (clean && _stats.Cleaned++ == 0)
            Debug.LogWarning("[OIDDA Network] A saved profile has, or may have, values that a client said and nobody verified: its player gets it without them, and without what OIDDA computed from them (Unverified Profiles). Said once.");
        _needReliable.Add(id);
        return true;
    }

    // The profiles that could not be looked for when their players arrived.
    void RetryLoads(float now)
    {
        if (_unloaded.Count == 0)
        {
            _nextLoadRetry = -1f;
            return;
        }

        if (_nextLoadRetry >= 0f && now < _nextLoadRetry) return;

        bool first = _nextLoadRetry < 0f;
        _nextLoadRetry = now + LoadRetrySeconds;
        if (first) return;

        foreach (var pair in CopyOf(_keyByPlayer))
            if (_unloaded.Contains(pair.Key)) TryRestoreProfile(pair.Key, pair.Value);
    }

    void Unbind(uint id)
    {
        if (_keyByPlayer.Remove(id, out var key)) _playerByKey.Remove(key);
        _unloaded.Remove(id);
    }

    // A player who identified themselves can come back: keep their state aside. Anyone else is simply removed.
    void Leave(uint id, float now)
    {
        if (_keyByPlayer.TryGetValue(id, out var key))
        {
            if (_violations.TryGetValue(id, out var violations)) RememberConduct(key, violations);
            if (_saveProfiles) SaveProfile(id, key);

            bool unloaded = _unloaded.Contains(id);
            Unbind(id);

            if (_graceSeconds > 0f && _maxParked > 0)
            {
                var token = _host.ParkPlayer(id);
                if (token != null)
                {
                    EvictOldestIfFull();
                    _parked[key] = new Parked { Token = token, ExpiresAt = now + _graceSeconds, Unloaded = unloaded };
                    _stats.Parked++;
                    return;
                }
            }
        }

        _host.UnregisterPlayer(id);
    }

    void PurgeExpired(float now)
    {
        if (_parked.Count == 0) return;

        _keyScratch.Clear();
        foreach (var kv in _parked)
            if (now >= kv.Value.ExpiresAt) _keyScratch.Add(kv.Key);

        for (int i = 0; i < _keyScratch.Count; i++)
        {
            _parked.Remove(_keyScratch[i]);
            _stats.Expired++;
        }
    }

    void EvictOldestIfFull()
    {
        while (_parked.Count >= _maxParked && _parked.Count > 0)
        {
            string oldest = null;
            float earliest = float.MaxValue;
            foreach (var kv in _parked)
            {
                if (kv.Value.ExpiresAt >= earliest) continue;
                earliest = kv.Value.ExpiresAt;
                oldest = kv.Key;
            }

            _parked.Remove(oldest);
            _stats.Evicted++;
        }
    }

    /// <summary>
    /// A client tells the server its player key. If a disconnected player was waiting for that key, their state is restored.
    /// The sender id comes from the network layer. One key per connection, and a key already used by a connected player is refused.
    /// A key from a client that has no player yet is kept (<see cref="IdentifyResult.Pending"/>) and applied by the next
    /// <see cref="Reconcile(List{uint}, bool, float)"/> that registers it; it is dropped if the client leaves first.
    /// With an <see cref="Authenticator"/> the client sends a credential instead, and the authenticator says which player it is.
    /// </summary>
    public IdentifyResult HandleIdentify(uint senderId, string key, float now)
    {
        if (Authenticator != null)
        {
            if (!OIDDAPlayerCredential.IsValid(key)) return IdentifyResult.Rejected;
        }
        else if ((_graceSeconds <= 0f && !_saveProfiles) || !OIDDAPlayerKey.IsValid(key) || !OIDDATransport.Allows(senderId)) return IdentifyResult.Rejected;

        if (senderId == OIDDANetworkIds.Server || _kicked.Contains(senderId)) return IdentifyResult.Rejected;

        if (!_players.Contains(senderId))
        {
            // The client connected after the last update: only one key per client is kept, the latest.
            _pendingKeys[senderId] = key;
            return IdentifyResult.Pending;
        }

        if (Authenticator != null) return HandleCredential(senderId, key, now);
        if (_keyByPlayer.ContainsKey(senderId) || _playerByKey.ContainsKey(key)) return IdentifyResult.Rejected;

        return Bind(senderId, key, now, false);
    }

    // The client is the player of this key (or profile id), which nobody is using: it gets back its state. goesOn: it has it already.
    IdentifyResult Bind(uint senderId, string key, float now, bool goesOn)
    {
        _keyByPlayer[senderId] = key;
        _playerByKey[key] = senderId;
        RecallConduct(senderId, key);
        if (goesOn) return IdentifyResult.Identified;

        var result = IdentifyResult.Identified;

        if (_parked.TryGetValue(key, out var parked))
        {
            _parked.Remove(key);

            if (now < parked.ExpiresAt && _host.ResumePlayer(senderId, parked.Token))
            {
                _stats.Resumed++;
                result = IdentifyResult.Resumed;
                _needReliable.Add(senderId); // their state jumped back: make sure they get it
                _reports.Remove(senderId); // what was verified was in the state it had before
                if (parked.Unloaded) _unloaded.Add(senderId);
            }
        }

        // Nobody was waiting in memory: maybe the player was here in an earlier session.
        if (result == IdentifyResult.Identified && _saveProfiles && TryRestoreProfile(senderId, key)) result = IdentifyResult.Restored;
        return result;
    }

    /// <summary>
    /// Builds what to send. By default each client receives only its own player and every group; with
    /// <paramref name="replicateToAll"/> everyone receives every player (and the host's own player, when it is a real player).
    /// Every message tells the group of each player and carries the state of every group (none when there is no group).
    /// The returned list and its target arrays are reused by the next call: send them before building again.
    /// Every call numbers its messages with the next sequence number. With <paramref name="allowUnreliable"/> a message may go on
    /// an unreliable channel, except the first one to a client (new or resumed) and any bigger than <see cref="MaxUnreliableBytes"/>:
    /// those are marked reliable.
    /// With <paramref name="replicateToAll"/> and <paramref name="onlyOwnGroup"/> each client receives only the players of its own group:
    /// one message per group that has clients, instead of one for everybody.
    /// <see cref="GroupVisibility"/> comes before all of this: a client is never sent the state of a group it may not see, nor that of its players, only its own.
    /// </summary>
    public List<OutgoingState> BuildMessages(bool replicateToAll, bool includeHostPlayer, bool allowUnreliable = false, bool onlyOwnGroup = false)
    {
        _messages.Clear();
        if (_players.Count == 0) return _messages;

        unchecked { _sequence++; }

        if (GroupVisibility != OIDDAGroupVisibility.AllGroups) return BuildMessagesPerView(replicateToAll, includeHostPlayer, allowUnreliable, onlyOwnGroup);
        if (replicateToAll && onlyOwnGroup) return BuildMessagesPerGroup(includeHostPlayer, allowUnreliable);

        _groupStates.Clear();
        _host.GetGroupStates(_groupStates);

        if (replicateToAll)
        {
            _entries.Clear();
            foreach (var id in _players)
                if (_host.TryGetPlayerState(id, out var snapshot)) _entries.Add((id, _host.GetPlayerGroup(id), snapshot));

            if (includeHostPlayer && _host.TryGetPlayerState(OIDDANetworkIds.Server, out var hostState))
                _entries.Add((OIDDANetworkIds.Server, _host.GetPlayerGroup(OIDDANetworkIds.Server), hostState));

            AddMessage(AllTargets(), _entries, _groupStates, allowUnreliable);
            return _messages;
        }

        foreach (var id in _players)
        {
            _entries.Clear();
            if (_host.TryGetPlayerState(id, out var own)) _entries.Add((id, _host.GetPlayerGroup(id), own));
            else if (_groupStates.Count == 0) continue;

            AddMessage(TargetOf(id), _entries, _groupStates, allowUnreliable);
        }
        return _messages;
    }

    // The groups, the players and who is in which group.
    void CollectEntries(bool includeHostPlayer)
    {
        _groupStates.Clear();
        _host.GetGroupStates(_groupStates);

        _entries.Clear();
        _memberships.Clear();
        foreach (var id in _players)
        {
            uint groupId = _host.GetPlayerGroup(id);
            _memberships.Add((id, groupId));
            if (_host.TryGetPlayerState(id, out var snapshot)) _entries.Add((id, groupId, snapshot));
        }

        if (includeHostPlayer && _host.TryGetPlayerState(OIDDANetworkIds.Server, out var hostState))
            _entries.Add((OIDDANetworkIds.Server, _host.GetPlayerGroup(OIDDANetworkIds.Server), hostState));
    }

    // Everyone's state, but each client only gets the players of its own group (and every group's state).
    List<OutgoingState> BuildMessagesPerGroup(bool includeHostPlayer, bool allowUnreliable)
    {
        CollectEntries(includeHostPlayer);

        _distinctGroups.Clear();
        for (int i = 0; i < _memberships.Count; i++)
            if (!_distinctGroups.Contains(_memberships[i].GroupId)) _distinctGroups.Add(_memberships[i].GroupId);

        for (int g = 0; g < _distinctGroups.Count; g++)
        {
            uint groupId = _distinctGroups[g];

            _members.Clear();
            for (int i = 0; i < _memberships.Count; i++)
                if (_memberships[i].GroupId == groupId) _members.Add(_memberships[i].Id);

            _groupEntries.Clear();
            for (int i = 0; i < _entries.Count; i++)
                if (_entries[i].GroupId == groupId) _groupEntries.Add(_entries[i]);

            AddMessage(TargetsOfGroup(groupId), _groupEntries, _groupStates, allowUnreliable);
        }

        ForgetEmptyGroupTargets();
        return _messages;
    }

    // The clients of a group (in _members), as an array that is reused while the group's clients stay the same.
    uint[] TargetsOfGroup(uint groupId)
    {
        if (_groupTargets.TryGetValue(groupId, out var cached) && SameIds(cached, _members)) return cached;

        var targets = _members.ToArray();
        _groupTargets[groupId] = targets;
        return targets;
    }

    // Groups that no longer have clients leave the cache.
    void ForgetEmptyGroupTargets()
    {
        if (_groupTargets.Count <= _distinctGroups.Count) return;

        _staleGroups.Clear();
        foreach (var id in _groupTargets.Keys)
            if (!_distinctGroups.Contains(id)) _staleGroups.Add(id);
        for (int i = 0; i < _staleGroups.Count; i++) _groupTargets.Remove(_staleGroups[i]);
    }

    /// <summary> Groups whose client lists are kept for reuse (for tests). </summary>
    internal int CachedGroupTargets => _groupTargets.Count;

    uint[] AllTargets()
    {
        if (_allTargetsDirty)
        {
            _allTargets = new uint[_players.Count];
            _players.CopyTo(_allTargets);
            _allTargetsDirty = false;
        }
        return _allTargets;
    }

    uint[] TargetOf(uint id)
    {
        if (!_targetCache.TryGetValue(id, out var target))
        {
            target = new[] { id };
            _targetCache[id] = target;
        }
        return target;
    }

    void AddMessage(uint[] targets, List<(uint Id, uint GroupId, OIDDAStateSnapshot State)> players, List<KeyValuePair<uint, OIDDAStateSnapshot>> groups, bool allowUnreliable)
    {
        if (players.Count > OIDDAStandardCodec.MaxPlayersPerMessage && OIDDANetworkCodec.Current == OIDDAStandardCodec.Instance)
        {
            targets = SendLeftOut(targets, players, groups, allowUnreliable);
            if (targets.Length == 0) return;
        }
        Encode(targets, players, groups, allowUnreliable);
    }

    // More players than a message has room for: the clients whose own state would be among those left out get a message of their own, where it comes first.
    // Returns the other clients.
    uint[] SendLeftOut(uint[] targets, List<(uint Id, uint GroupId, OIDDAStateSnapshot State)> players, List<KeyValuePair<uint, OIDDAStateSnapshot>> groups, bool allowUnreliable)
    {
        if (!_warnedTooMany)
        {
            _warnedTooMany = true;
            Debug.LogWarning($"[OIDDA Network] {players.Count} players do not fit in one message ({OIDDAStandardCodec.MaxPlayersPerMessage} at most): each client gets its own state and only a part of the others. Use Only Own Group, or turn Replicate State To All off.");
        }

        List<uint> rest = null;
        for (int i = OIDDAStandardCodec.MaxPlayersPerMessage; i < players.Count; i++)
        {
            uint id = players[i].Id;
            if (System.Array.IndexOf(targets, id) < 0) continue;

            (players[0], players[i]) = (players[i], players[0]);
            Encode(TargetOf(id), players, groups, allowUnreliable);
            (players[0], players[i]) = (players[i], players[0]);
            (rest ??= new List<uint>(targets)).Remove(id);
        }
        return rest?.ToArray() ?? targets;
    }

    void Encode(uint[] targets, List<(uint Id, uint GroupId, OIDDAStateSnapshot State)> players, List<KeyValuePair<uint, OIDDAStateSnapshot>> groups, bool allowUnreliable)
    {
        if (!_codecGuard.CanCall) return;

        byte[] payload;
        try
        {
            payload = OIDDANetworkCodec.Encode(players, groups, _sequence);
            _codecGuard.Succeeded();
        }
        catch (System.Exception e)
        {
            _codecGuard.Failed(e);
            return;
        }

        bool reliable = !allowUnreliable || payload.Length > MaxUnreliableBytes || AnyNeedsReliable(targets);
        if (reliable && _needReliable.Count > 0)
            for (int i = 0; i < targets.Length; i++) _needReliable.Remove(targets[i]);

        _messages.Add(new OutgoingState(targets, payload, reliable));
    }

    bool AnyNeedsReliable(uint[] targets)
    {
        if (_needReliable.Count == 0) return false;

        for (int i = 0; i < targets.Length; i++)
            if (_needReliable.Contains(targets[i])) return true;
        return false;
    }

    // An invalid report: warn once per client, and count it. Past the limit within the window the client is removed.
    void NoteInvalidReport(uint senderId, string name, float now)
    {
        _stats.ReportsInvalid++;
        if (_warnedInvalid.Add(senderId))
        {
            Debug.LogWarning($"OIDDA: client {senderId} sent a metric report that was rejected ('{ShortName(name)}'): the name must be on the allowed list and the value a finite number that the game can believe." +
                             (_maxViolations > 0 ? " Repeated invalid reports remove the client from OIDDA." : ""));
        }

        if (_maxViolations <= 0) return;

        _violations.TryGetValue(senderId, out var violations);
        if (violations.Count > 0 && now - violations.WindowStart > _violationWindow) violations.Count = 0;
        if (violations.Count == 0) violations.WindowStart = now;
        violations.Count++;

        if (violations.Count > _maxViolations)
        {
            Kick(senderId, now);
            return;
        }

        _violations[senderId] = violations;
    }

    // Takes a client out of OIDDA. The engine can cut it off (NetworkPeer.Disconnect) but then keeps it in the list of the server, so it stays connected to the network: it gets
    // no state, its reports are ignored, and it is not registered again. Its state is not kept for a return and its profile is not saved.
    void Kick(uint id, float now)
    {
        // If the player connects again the next invalid report is enough.
        if (_keyByPlayer.TryGetValue(id, out var key)) RememberConduct(key, new Violations { Count = _maxViolations, WindowStart = now });
        _host.UnregisterPlayer(id);

        Unbind(id);
        Forget(id);
        _pendingKeys.Remove(id);

        _kicked.Add(id);
        _stats.Kicked++;

        // A place was freed: clients that were refused for lack of room may try again.
        _rejected.Clear();

        Debug.LogWarning($"OIDDA: client {id} was removed for repeated invalid metric reports. It stays connected to the network, but OIDDA ignores it from now on.");
    }

    // By the key or the profile of the player: the next connection has another client id. Whoever never said who it is starts clean.
    void RememberConduct(string key, Violations violations)
    {
        if (violations.Count == 0) return;

        var known = _conduct.ByPlayer;
        if (known.Count >= Conduct.MaxPlayers && !known.ContainsKey(key))
        {
            string oldest = null;
            float earliest = float.PositiveInfinity;
            foreach (var pair in known)
            {
                if (pair.Value.WindowStart >= earliest) continue;
                earliest = pair.Value.WindowStart;
                oldest = pair.Key;
            }
            if (oldest != null) known.Remove(oldest);
        }
        known[key] = violations;
    }

    void RecallConduct(uint id, string key)
    {
        if (!_conduct.ByPlayer.Remove(key, out var before)) return;

        // What it did before it said who it was counts too.
        if (_violations.TryGetValue(id, out var since))
        {
            before.Count += since.Count;
            before.WindowStart = System.Math.Min(before.WindowStart, since.WindowStart);
        }
        before.Count = System.Math.Min(before.Count, _maxViolations);
        if (before.Count > 0) _violations[id] = before;
    }

    void PurgeConduct(float now)
    {
        if (_conduct.ByPlayer.Count == 0) return;

        _keyScratch.Clear();
        foreach (var pair in _conduct.ByPlayer)
            if (now - pair.Value.WindowStart > _violationWindow) _keyScratch.Add(pair.Key);
        for (int i = 0; i < _keyScratch.Count; i++) _conduct.ByPlayer.Remove(_keyScratch[i]);
    }

    // A metric name as it may be shown in the log: cut to the longest allowed name, and only plain characters (others could pass for the end of the line).
    static string ShortName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";

        var cut = name.Length > OIDDAMetricGate.MaxNameLength ? name.Substring(0, OIDDAMetricGate.MaxNameLength) + "..." : name;
        var chars = cut.ToCharArray();
        for (int n = 0; n < chars.Length; n++)
            if (chars[n] < ' ' || chars[n] > '~') chars[n] = '?';
        return new string(chars);
    }
}
