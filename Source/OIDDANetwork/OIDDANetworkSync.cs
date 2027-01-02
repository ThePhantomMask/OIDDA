using FlaxEngine;
using FlaxEngine.Networking;
using System;
using System.Collections.Generic;

namespace OIDDA.Network;

/// <summary>
/// Place one in the scene (on the same actor as the OIDDAManager works), on every peer. 
/// On the server or host it keeps OIDDA's players in step with the connected clients and sends each client the state it may see; 
/// on a client it receives that state and, if enabled, sends metrics measured on the client.
/// </summary>
public class OIDDANetworkSync : Script
{
    [EditorDisplay("State"), Tooltip("Off: each client only receives its own player's state (and the group's). On: every client also receives the state of other players, for example to show teammates in the UI (see Only Own Group).")]
    public bool ReplicateStateToAll = false;

    [EditorDisplay("State"), Tooltip("With Replicate State To All: each client only receives the players of its own group (the state of every group is still sent). Off: every client receives every player, whatever the group.")]
    public bool OnlyOwnGroup = true;

    [EditorDisplay("State"), Tooltip("The groups each client is told about. All Groups: every one. Own Group: only the one it is in. Authorized Groups: those that OIDDAGroupAccess.Authorizer allows. What a client may not see is never sent to it, whatever the other settings say. In a competitive game use Own Group or Authorized Groups.")]
    public OIDDAGroupVisibility GroupVisibility = OIDDAGroupVisibility.AllGroups;

    [EditorDisplay("State"), Tooltip("Channel of the periodic state messages. Unreliable: a lost message is replaced by the next one and a late one is dropped, so there is no waiting for resends. The first message to each client and messages too big for one packet still use the reliable channel.")]
    public OIDDAStateChannel StateChannel = OIDDAStateChannel.Reliable;

    [EditorDisplay("State"), Range(0.02f, 2f), Tooltip("Seconds between state messages to the clients.")]
    public float StateSendInterval = 0.1f;

    [EditorDisplay("Reconnection"), Range(0f, 3600f), Tooltip("Seconds the server keeps a disconnected player's state so they get it back when they reconnect (they are recognised by the secret key their client sends, or by the game's OIDDAPlayerAuth.Authenticator). 0 turns reconnection off.")]
    public float ReconnectGraceSeconds = 120f;

    [EditorDisplay("Profiles"), Tooltip("Server side: keep each player's profile (their values, pacing state and age) between sessions, under the profile id given by OIDDAPlayerAuth.Authenticator, or under their player key without one. It is saved when they leave and when the server stops, through OIDDAProfileStore.Provider if the game set one, or an encrypted file. Needs players to send their key (Send Player Key). Off by default.")]
    public bool SaveProfiles = false;

    [EditorDisplay("Profiles"), Range(0f, 3600f), Tooltip("Seconds between saves of the profiles of the connected players. 0: only when they leave and when the server stops.")]
    public float ProfileAutosaveSeconds = 60f;

    [EditorDisplay("Reconnection"), Tooltip("Client side: send the player key to the server so a reconnection is recognised, or the credential of OIDDAPlayerCredential.Provider if the game set one. Turn off to never identify this client.")]
    public bool SendPlayerKey = true;

    [EditorDisplay("Client metrics"), Tooltip("Lets clients report metrics that only exist on the client (for example a reaction time). Off by default: the server is the only source of metrics.")]
    public bool AllowClientMetrics = false;

    [EditorDisplay("Client metrics"), Range(1, 100), Tooltip("Reports per second accepted from each client.")]
    public int MaxReportsPerSecond = 10;

    [EditorDisplay("Client metrics"), Range(0, 1000), Tooltip("A client that sends more than this many invalid reports (a name that is not allowed or is server only, a value that is not a number, or a report that the game's OIDDAClientMetrics.Validator refused) within the time window is removed from OIDDA: it stays connected to the network, but gets no state and its reports are ignored. Reports over the rate limit do not count. 0 never removes anyone.")]
    public int MaxMetricViolations = 10;

    [EditorDisplay("Client metrics"), Range(1f, 3600f), Tooltip("Seconds, counted from a client's first invalid report, in which its invalid reports add up.")]
    public float MetricViolationWindowSeconds = 60f;

    [EditorDisplay("Client metrics"), Collection(Display = CollectionAttribute.DisplayType.Header), Tooltip("The only metrics clients may report. Values are clamped to the range given here.")]
    public List<AllowedClientMetric> AllowedClientMetrics = new();

    [EditorDisplay("Client metrics"), Tooltip("Metrics that no client may ever report, even if they are in the list above. Put here what decides who wins.")]
    public List<string> ServerOnlyMetrics = new();

    // Test seams: where state and reports go when they are not sent through the network.
    internal Action<byte[], uint[], bool> StateSender; // payload, targets, reliable
    internal Func<string, float, bool> ReportSender;
    internal Action<string> IdentifySender;

    private OIDDAServerSession _session;
    private ManagerPlayerHost _host;
    private OIDDAMetricGate _gate;
    private Func<string, float, bool> _reporter;
    private readonly List<uint> _remoteIds = new();
    private float _timer;
    private bool _logged;
    private bool _identified;
    private float _nextIdentify;

    // OIDDA belongs to the game thread: what arrives on another one waits for the next update.
    private readonly OIDDAGameThreadQueue _queue = new();
    private int _gameThread;
    private bool _duplicate;
    private bool _off;
    private int _lastRejected;
    private OIDDASessionStats _lastStats;

    // Only one script may run: two would send every client the state twice and register players twice.
    private static OIDDANetworkSync _active;

    // The network is off in the OIDDA settings: say it once, not for every scene.
    private static bool _warnedOff;

    // Keys of connected clients that no session has now: between two levels, or sent before the first state update. They belong to one run of the
    // server, because the next one gives out the same client ids again.
    private static readonly Dictionary<uint, string> _keptKeys = new();

    // With an authenticator, the clients it recognised. Same life as the keys.
    private static readonly Dictionary<uint, OIDDAServerSession.ClientIdentity> _keptIdentities = new();

    // The manager was turned off: once it is on again the players get their profiles back.
    private bool _mustRestore;

    internal static void ForgetKeys()
    {
        _keptKeys.Clear();
        _keptIdentities.Clear();
    }

    internal static void ForgetActive()
    {
        ForgetKeys();
        _active = null;
        _warnedOff = false;
    }

    /// <inheritdoc />
    public override void OnEnable()
    {
        // Off in the OIDDA settings (Network Config): do nothing, so the game behaves as in single player.
        if (!OIDDANetworkPlugin.IsEnabled)
        {
            _off = true;
            if (!_warnedOff)
            {
                _warnedOff = true;
                Debug.LogWarning("[OIDDA Network] The network is off in the OIDDA settings (Network Config > Enable Network). OIDDANetworkSync does nothing.");
            }
            return;
        }

        _off = false;

        if (_active && _active != this)
        {
            _duplicate = true;
            Debug.LogWarning("[OIDDA Network] There is already an active OIDDANetworkSync. Keep only one in the scene; this one does nothing.");
            return;
        }

        _active = this;
        _duplicate = false;
        _gameThread = Environment.CurrentManagedThreadId;
        _queue.Clear();

        // The editor limits these, but values loaded from a scene are not checked.
        if (!(StateSendInterval >= 0.02f)) StateSendInterval = 0.02f;
        if (!(ReconnectGraceSeconds >= 0f)) ReconnectGraceSeconds = 0f;
        if (!(ProfileAutosaveSeconds >= 0f)) ProfileAutosaveSeconds = 0f;
        if (MaxReportsPerSecond < 1) MaxReportsPerSecond = 1;
        if (MaxMetricViolations < 0) MaxMetricViolations = 0;
        if (!(MetricViolationWindowSeconds >= 1f)) MetricViolationWindowSeconds = 1f;

        NetworkReplicator.AddObject(this);

        _gate = AllowClientMetrics ? new OIDDAMetricGate(AllowedClientMetrics, MaxReportsPerSecond, ServerOnlyMetrics) : null;

        NetworkManager.ClientConnected += OnClientConnected;
        NetworkManager.ClientDisconnected += OnClientDisconnected;
        NetworkManager.StateChanged += OnNetworkStateChanged;
        _identified = false;
        _nextIdentify = 0f;

        var cache = OIDDANetworkPlugin.Cache;
        if (cache != null && AllowClientMetrics)
        {
            _reporter = SendMetric;
            cache.MetricReporter = _reporter;
        }
    }

    /// <inheritdoc />
    public override void OnDisable()
    {
        if (_off)
        {
            _off = false;
            return;
        }

        if (_duplicate)
        {
            _duplicate = false;
            return;
        }

        if (_active == this) _active = null;

        NetworkManager.ClientConnected -= OnClientConnected;
        NetworkManager.ClientDisconnected -= OnClientDisconnected;
        NetworkManager.StateChanged -= OnNetworkStateChanged;

        var cache = OIDDANetworkPlugin.Cache;
        if (cache != null && _reporter != null && cache.MetricReporter == _reporter) cache.MetricReporter = null;
        _reporter = null;

        NetworkReplicator.RemoveObject(this);

        // What is waiting is done now: a client sends its key once, and the next level must still find it.
        _queue.Run();
        _queue.Clear();
        DropSession();
    }

    // The session ends but the clients can stay connected: their profiles are saved, and their keys kept for the next session.
    private void DropSession()
    {
        if (_host != null) _host.Manager.Stopping -= OnManagerStopping;
        if (_session != null)
        {
            _session.FlushProfiles();
            if (!NetworkManager.IsOffline)
            {
                _session.CopyKeys(_keptKeys);
                _session.CopyIdentities(_keptIdentities);
            }
        }
        _session = null;
        _host = null;
        _mustRestore = false;
    }

    // The values of the players are about to be reset, and this script can be turned off after the manager.
    private void OnManagerStopping()
    {
        _session?.FlushProfiles();
        _mustRestore = true;
    }

    /// <inheritdoc />
    public override void OnUpdate()
    {
        _queue.Run();

        var mode = NetworkManager.Mode;

        if (mode == NetworkManagerMode.Client) ClientTick();
        else if (mode == NetworkManagerMode.Server || mode == NetworkManagerMode.Host) ServerTick(Time.UnscaledDeltaTime);
    }

    // Once per connection, tell the server who we are so that a reconnection can be recognised.
    internal void ClientTick()
    {
        if (_duplicate || _off) return;
        if (_identified || !SendPlayerKey || NetworkManager.State != NetworkConnectionState.Connected) return;

        if (OIDDAPlayerCredential.Provider == null)
        {
            _identified = true;
            SendIdentify(OIDDAPlayerKey.Current());
            return;
        }

        // The player may not have logged in yet: ask again later.
        if (Time.UnscaledGameTime < _nextIdentify) return;
        _nextIdentify = Time.UnscaledGameTime + 1f;

        if (!OIDDAPlayerCredential.TryGet(out var credential)) return;
        _identified = true;
        SendIdentify(credential);
    }

    /// <summary>
    /// Client side: sends what <see cref="OIDDAPlayerCredential.Provider"/> gives once more, at the next update. Call it when the credential has been renewed, before the old one expires.
    /// </summary>
    public void ResendCredential()
    {
        _identified = false;
        _nextIdentify = 0f;
    }

    /// <summary> Server side: what is known about the identity of a client (see <see cref="OIDDAServerSession.GetAuthStatus"/>). </summary>
    public OIDDAAuthStatus GetAuthStatus(uint clientId) => _session?.GetAuthStatus(clientId) ?? OIDDAAuthStatus.None;

    /// <summary> Server side: the profile of a client the authenticator recognised (see <see cref="OIDDAServerSession.TryGetProfileId"/>). </summary>
    public bool TryGetProfileId(uint clientId, out string profileId)
    {
        profileId = null;
        return _session != null && _session.TryGetProfileId(clientId, out profileId);
    }

    /// <summary> Server side: takes a profile away from whoever is using it, at once (see <see cref="OIDDAServerSession.RevokeProfile"/>). </summary>
    public bool RevokeProfile(string profileId) => _session != null && _session.RevokeProfile(profileId);

    /// <summary> Server side: how far a metric of a client can be trusted (see <see cref="OIDDAServerSession.GetMetricOrigin"/>). </summary>
    public OIDDAMetricOrigin GetMetricOrigin(uint clientId, string name) => _session?.GetMetricOrigin(clientId, name) ?? OIDDAMetricOrigin.ServerComputed;

    private bool IsGameThread => _gameThread == 0 || Environment.CurrentManagedThreadId == _gameThread;

    private void OnNetworkStateChanged()
    {
        // As they are now: the next change may come before the update.
        var state = NetworkManager.State;
        var mode = NetworkManager.Mode;
        if (!IsGameThread)
        {
            _queue.Post(() => OnNetworkStateChanged(state, mode), false);
            return;
        }

        // What was waiting belongs to the run that is ending.
        if (state != NetworkConnectionState.Connected && state != NetworkConnectionState.Connecting) _queue.Clear();
        OnNetworkStateChanged(state, mode);
    }

    private void OnNetworkStateChanged(NetworkConnectionState state, NetworkManagerMode mode)
    {
        if (state != NetworkConnectionState.Connected)
        {
            _identified = false;
            ForgetKeys();
        }

        // The engine ignores AddObject while it is offline and forgets every object when it stops, so the script registers itself
        // each time the network starts (Connecting comes before any message). Adding it twice does nothing.
        if (!NetworkManager.IsOffline) NetworkReplicator.AddObject(this);

        // The server is stopping: its clients are all leaving. ServerTick no longer runs once it is offline, so the players are let go
        // now (profiles saved, state kept for the grace period), and the next run cannot take its new clients for these ones.
        if (state == NetworkConnectionState.Disconnecting && mode != NetworkManagerMode.Client && _session != null && _host != null && _host.Manager)
        {
            _session.LeaveAll(Time.UnscaledGameTime);
            _timer = 0f;
            _logged = false;
        }
    }

    private void SendIdentify(string key)
    {
        if (IdentifySender != null)
        {
            IdentifySender(key);
            return;
        }

        Identify(key);
    }

    internal void ServerTick(float deltaTime)
    {
        if (_duplicate || _off) return;

        var manager = OIDDAPlugin.Instance?.Manager;
        if (!manager) return;

        // A new scene brings a new manager: start over with it.
        if (_host == null || _host.Manager != manager)
        {
            DropSession();
            _host = new ManagerPlayerHost(manager);
            manager.Stopping += OnManagerStopping;
            // Room for everybody: when the connection of the server drops, every player leaves at once.
            _session = new OIDDAServerSession(_host, _gate, ReconnectGraceSeconds, Math.Max(64, manager.MaxPlayers), SaveProfiles, ProfileAutosaveSeconds, MaxMetricViolations, MetricViolationWindowSeconds)
            {
                Authenticator = OIDDAPlayerAuth.Authenticator,
                MetricValidator = OIDDAClientMetrics.Validator
            };
            _session.ExpectKeys(_keptKeys);
            _session.ExpectIdentities(_keptIdentities);
            ForgetKeys();
            _timer = 0f;
            _lastRejected = 0;
            _lastStats = default;
        }

        if (_mustRestore && manager.IsRunning)
        {
            _mustRestore = false;
            _session.RestoreProfiles();
        }

        _timer += deltaTime;
        if (_timer < StateSendInterval) return;
        _timer = 0f;

        bool defaultPlayerIsReal = NetworkManager.Mode != NetworkManagerMode.Server;

        FillConnectedRemoteIds(_remoteIds);
        _session.Reconcile(_remoteIds, defaultPlayerIsReal, Time.UnscaledGameTime);

        ReportProblems(manager);

        if (manager.DebugMode && !_logged)
        {
            _logged = true;
            Debug.Log($"[OIDDA Network] Mode={NetworkManager.Mode}, LocalClientId={NetworkManager.LocalClientId}, remote clients=[{string.Join(", ", _session.Players)}]");
        }

        _session.GroupVisibility = GroupVisibility;
        foreach (var message in _session.BuildMessages(ReplicateStateToAll, defaultPlayerIsReal, StateChannel == OIDDAStateChannel.Unreliable, OnlyOwnGroup))
            SendState(message.Payload, message.Targets, message.Reliable);
    }

    // Clients the manager refused are a configuration problem worth a warning (once per change, not every tick).
    private void ReportProblems(OIDDAManager manager)
    {
        int rejected = _session.Rejected.Count;
        if (rejected != _lastRejected)
        {
            if (rejected > _lastRejected)
                Debug.LogWarning($"[OIDDA Network] {rejected} client(s) have no player: OIDDAManager.MaxPlayers ({manager.MaxPlayers}) is reached. Raise it to fit your game.");
            _lastRejected = rejected;
        }

        if (!manager.DebugMode) return;

        var stats = _session.Stats;
        if (stats.Parked != _lastStats.Parked || stats.Resumed != _lastStats.Resumed || stats.Expired != _lastStats.Expired || stats.Evicted != _lastStats.Evicted || stats.Saved != _lastStats.Saved || stats.Restored != _lastStats.Restored || stats.Kicked != _lastStats.Kicked || stats.Authenticated != _lastStats.Authenticated || stats.Refused != _lastStats.Refused || stats.Lapsed != _lastStats.Lapsed || stats.Revoked != _lastStats.Revoked)
        {
            Debug.Log($"[OIDDA Network] Reconnection: kept={_session.ParkedCount}, parked={stats.Parked}, resumed={stats.Resumed}, expired={stats.Expired}, evicted={stats.Evicted}; profiles: saved={stats.Saved}, restored={stats.Restored}; kicked={stats.Kicked}; identities: recognised={stats.Authenticated}, refused={stats.Refused}, expired={stats.Lapsed}, withdrawn={stats.Revoked}");
            _lastStats = stats;
        }
    }

    private static void FillConnectedRemoteIds(List<uint> ids)
    {
        ids.Clear();

        var clients = NetworkManager.Clients;
        for (int i = 0; i < clients.Length; i++)
        {
            var client = clients[i];
            if (client == null || client.State != NetworkConnectionState.Connected) continue;
            if (client.ClientId == NetworkManager.ServerClientId) continue;

            ids.Add(client.ClientId);
        }
    }

    private void SendState(byte[] payload, uint[] targets, bool reliable)
    {
        if (StateSender != null)
        {
            StateSender(payload, targets, reliable);
            return;
        }

        var rpc = new NetworkRpcParams { TargetIds = targets };
        if (reliable) ReceiveState(payload, rpc);
        else ReceiveStateUnreliable(payload, rpc);
    }

    private bool SendMetric(string name, float value)
    {
        if (ReportSender != null) return ReportSender(name, value);

        ReportMetric(name, value, new NetworkRpcParams());
        return true;
    }

    // RPCs are declared as in the engine documentation (public, context parameter with a default value).
    // They are called by this script only: the engine generates the code that sends them to the other peers.

    /// <summary>
    /// Server to client: the state a client may see. Runs on the clients that were targeted.
    /// </summary>
    [NetworkRpc(Client = true)]
    public void ReceiveState(byte[] payload, NetworkRpcParams rpc = new NetworkRpcParams())
    {
        TakeState(payload, rpc.SenderId);
    }

    /// <summary>
    /// Same as <see cref="ReceiveState"/>, on an unreliable channel: it may be lost, and the receiver drops it if a newer one has already arrived.
    /// </summary>
    [NetworkRpc(Client = true, Channel = NetworkChannelType.Unreliable)]
    public void ReceiveStateUnreliable(byte[] payload, NetworkRpcParams rpc = new NetworkRpcParams())
    {
        TakeState(payload, rpc.SenderId);
    }

    /// <summary>
    /// Client to server: a metric measured on the client. Runs on the server, with the sender's client id filled in by the engine.
    /// </summary>
    [NetworkRpc(Server = true)]
    public void ReportMetric(string name, float value, NetworkRpcParams rpc = new NetworkRpcParams())
    {
        TakeReport(rpc.SenderId, name, value);
    }

    /// <summary>
    /// Client to server: the player key, or the credential for the authenticator, when it connects and when the credential is renewed. Runs on the server, with the sender's client id filled in by the engine.
    /// </summary>
    [NetworkRpc(Server = true)]
    public void Identify(string key, NetworkRpcParams rpc = new NetworkRpcParams())
    {
        TakeIdentify(rpc.SenderId, key);
    }

    // What an RPC does: at once on the game thread, which is the normal case, or at the next update. States and reports may be lost when too much is waiting.
    // The Post methods are apart because a lambda costs an allocation as soon as its method is called.

    internal void TakeState(byte[] payload, uint senderId)
    {
        if (IsGameThread) ApplyState(payload, senderId);
        else PostState(payload, senderId);
    }

    internal void TakeReport(uint senderId, string name, float value)
    {
        if (IsGameThread) HandleReport(senderId, name, value);
        else PostReport(senderId, name, value);
    }

    internal void TakeIdentify(uint senderId, string key)
    {
        if (IsGameThread) HandleIdentify(senderId, key);
        else PostIdentify(senderId, key);
    }

    private void PostState(byte[] payload, uint senderId) => _queue.Post(() => ApplyState(payload, senderId), true);

    private void PostReport(uint senderId, string name, float value) => _queue.Post(() => HandleReport(senderId, name, value), true);

    private void PostIdentify(uint senderId, string key) => _queue.Post(() => HandleIdentify(senderId, key), false);

    internal IdentifyResult HandleIdentify(uint senderId, string key)
    {
        var result = _session?.HandleIdentify(senderId, key, Time.UnscaledGameTime) ?? KeepKey(senderId, key);

        var manager = OIDDAPlugin.Instance?.Manager;
        if (manager && manager.DebugMode && result != IdentifyResult.Rejected)
            Debug.Log(result == IdentifyResult.Pending
                ? $"[OIDDA Network] Client {senderId} sent its key before it had a player: it is applied at the next update."
                : $"[OIDDA Network] Client {senderId} identified: {result}");

        return result;
    }

    // No session yet (the level is still loading): the client does not send its key again, so it waits here.
    private IdentifyResult KeepKey(uint senderId, string key)
    {
        if (_duplicate || _off || senderId == OIDDANetworkIds.Server) return IdentifyResult.Rejected;
        if (OIDDAPlayerAuth.Authenticator != null ? !OIDDAPlayerCredential.IsValid(key) : !OIDDAPlayerKey.IsValid(key)) return IdentifyResult.Rejected;

        _keptKeys[senderId] = key;
        return IdentifyResult.Pending;
    }

    internal bool ApplyState(byte[] payload, uint senderId) => OIDDANetworkPlugin.Cache?.Apply(payload, senderId) ?? false;

    internal bool HandleReport(uint senderId, string name, float value)
        => _session != null && _session.HandleReport(senderId, name, value, Time.UnscaledGameTime);

    private void OnClientConnected(NetworkClient client)
    {
        if (!IsGameThread)
        {
            _queue.Post(() => OnClientConnected(client), true);
            return;
        }

        var manager = OIDDAPlugin.Instance?.Manager;
        if (manager && manager.DebugMode)
            Debug.Log($"[OIDDA Network] Client connected: ClientId={client.ClientId} (LocalClientId={NetworkManager.LocalClientId}, Mode={NetworkManager.Mode})");
    }

    private void OnClientDisconnected(NetworkClient client)
    {
        if (!IsGameThread)
        {
            _queue.Post(() => OnClientDisconnected(client), true);
            return;
        }

        var manager = OIDDAPlugin.Instance?.Manager;
        if (manager && manager.DebugMode)
            Debug.Log($"[OIDDA Network] Client disconnected: ClientId={client.ClientId}");
    }
}
