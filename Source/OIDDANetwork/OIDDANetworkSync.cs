using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA.Data;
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

    [EditorDisplay("Client metrics"), Tooltip("On: a metric of a client is used only if the game's OIDDAClientMetrics.Validator verified it, as if every metric of the list had Require Verification. Then no score, rule, Director or group ever works on what a client only says. Without a validator no report is used. Turn it on in a competitive game. Off by default. Read when the script starts.")]
    public bool OnlyVerifiedMetrics = false;

    [EditorDisplay("Client metrics"), Tooltip("With Only Verified Metrics: what to do with a saved profile that has, or may have, values that a client said and nobody verified (saved while it was off, or by an older OIDDA). Clean: the player keeps what only the server writes, and the rest starts over. Start Over: the profile is not used, and the next save replaces it. Keep: it is used as it is (never in a competitive game). Read when a level starts.")]
    public OIDDAUnverifiedProfiles UnverifiedProfiles = OIDDAUnverifiedProfiles.Clean;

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

    // Between OnEnable and OnDisable. The code of the game that this script calls may turn it off.
    private bool _running;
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

    // How the clients behaved in this run of the server: a client that was removed stays out when the level changes.
    private static readonly OIDDAServerSession.Conduct _conduct = new();

    // The credentials travel in clear unless the game says otherwise: said once.
    private static bool _warnedClear;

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
        _conduct.Clear();
        _active = null;
        _warnedOff = _warnedClear = false;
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
        _queue.Open();

        // The editor limits these, but values loaded from a scene are not checked.
        if (!(StateSendInterval >= 0.02f)) StateSendInterval = 0.02f;
        if (!(ReconnectGraceSeconds >= 0f)) ReconnectGraceSeconds = 0f;
        if (!(ProfileAutosaveSeconds >= 0f)) ProfileAutosaveSeconds = 0f;
        if (MaxReportsPerSecond < 1) MaxReportsPerSecond = 1;
        if (MaxMetricViolations < 0) MaxMetricViolations = 0;
        if (!(MetricViolationWindowSeconds >= 1f)) MetricViolationWindowSeconds = 1f;

        NetworkReplicator.AddObject(this);

        _gate = AllowClientMetrics ? new OIDDAMetricGate(AllowedClientMetrics, MaxReportsPerSecond, ServerOnlyMetrics) { RequireVerification = VerifiedOnly } : null;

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

        _running = true;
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

        // What is waiting is done now: a client sends its key once, and the next level must still find it. Nothing is done after this.
        _queue.Run();
        _queue.Close();
        _running = false;
        DropSession();
    }

    // The session ends but the clients can stay connected: their profiles are saved, and their keys kept for the next session.
    private void DropSession()
    {
        // Let go first: saving calls the code of the game, which may come back here.
        var (session, host) = (_session, _host);
        _session = null;
        _host = null;
        _mustRestore = false;

        if (host != null) host.Manager.Stopping -= OnManagerStopping;
        if (session == null) return;

        session.FlushProfiles();
        if (NetworkManager.IsOffline) return;
        session.CopyKeys(_keptKeys);
        session.CopyIdentities(_keptIdentities);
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
        if (!_running) return;
        if (_identified || !SendPlayerKey || NetworkManager.State != NetworkConnectionState.Connected) return;

        if (!OIDDATransport.Allows(OIDDANetworkIds.Server))
        {
            // Asked again: a protected tunnel can take a moment.
            if (Time.UnscaledGameTime < _nextIdentify) return;
            _nextIdentify = Time.UnscaledGameTime + 1f;
            if (_warnedClear) return;
            _warnedClear = true;
            Debug.LogError("[OIDDA Network] OIDDATransport.RequireProtected is on, and OIDDATransport.Security does not say that the connection to the server is protected: this client does not send its key or credential.");
            return;
        }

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
    public OIDDAMetricOrigin GetMetricOrigin(uint clientId, string name) => _session?.GetMetricOrigin(clientId, name) ?? OIDDAMetricOrigin.Untrusted;

    /// <summary> Server side: a metric of a client, only if it can be used as a proof (see <see cref="OIDDAServerSession.TryGetTrustedMetric"/>). </summary>
    public bool TryGetTrustedMetric(uint clientId, string name, out float value)
    {
        value = 0f;
        return _session != null && _session.TryGetTrustedMetric(clientId, name, out value);
    }

    /// <summary>
    /// Server side: whether values that this client said, and nobody verified, have ever been used for its state, also before its profile was saved (see <see cref="OIDDAServerSession.GetProfileOrigin"/>).
    /// </summary>
    public OIDDAProfileOrigin GetProfileOrigin(uint clientId) => _session?.GetProfileOrigin(clientId) ?? OIDDAProfileOrigin.Unknown;

    // In a competitive game it counts as on, and no profile is kept as it is.
    private bool VerifiedOnly => OnlyVerifiedMetrics || OIDDACompetitive.IsOn;

    private OIDDAUnverifiedProfiles ProfilePolicy =>
        !VerifiedOnly ? OIDDAUnverifiedProfiles.Keep : OIDDACompetitive.IsOn && UnverifiedProfiles != OIDDAUnverifiedProfiles.StartOver ? OIDDAUnverifiedProfiles.Clean : UnverifiedProfiles;

    private List<string> ReportableNames()
    {
        var names = new List<string>();
        if (AllowedClientMetrics != null)
            foreach (var metric in AllowedClientMetrics)
                if (!string.IsNullOrEmpty(metric?.Name)) names.Add(metric.Name);
        return names;
    }

    private bool IsGameThread => _gameThread == 0 || Environment.CurrentManagedThreadId == _gameThread;

    private void OnNetworkStateChanged()
    {
        // As they are now: the next change may come before the update.
        var state = NetworkManager.State;
        var mode = NetworkManager.Mode;
        if (!IsGameThread)
        {
            _queue.Post(() => OnNetworkStateChanged(state, mode), OIDDAQueueLane.Control);
            return;
        }

        // What was waiting belongs to the run that is ending, but for the changes that came before this one: the server may have stopped in between.
        if (state != NetworkConnectionState.Connected && state != NetworkConnectionState.Connecting)
        {
            _queue.Clear(keepControl: true);
            _queue.Run();
        }
        OnNetworkStateChanged(state, mode);
    }

    private void OnNetworkStateChanged(NetworkConnectionState state, NetworkManagerMode mode)
    {
        if (state != NetworkConnectionState.Connected)
        {
            _identified = false;
            ForgetKeys();
        }

        if (state is NetworkConnectionState.Offline or NetworkConnectionState.Connecting) _conduct.Clear(); // another run gives out the same client ids again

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
        if (!_running) return;

        var manager = OIDDAPlugin.Instance?.Manager;
        if (!manager) return;

        // A new scene brings a new manager: start over with it.
        if (_host == null || _host.Manager != manager)
        {
            DropSession();
            if (!_running) return;
            _host = new ManagerPlayerHost(manager);
            manager.Stopping += OnManagerStopping;
            OIDDAPlayerAuth.Shared.Configure(OIDDAPlayerAuth.Limits);
            // Room for everybody: when the connection of the server drops, every player leaves at once.
            _session = new OIDDAServerSession(_host, _gate, ReconnectGraceSeconds, Math.Max(64, manager.MaxPlayers), SaveProfiles, ProfileAutosaveSeconds, MaxMetricViolations, MetricViolationWindowSeconds)
            {
                Authenticator = OIDDAPlayerAuth.Authenticator,
                Logins = OIDDAPlayerAuth.Shared,
                ClientConduct = _conduct,
                MetricValidator = OIDDAClientMetrics.Validator,
                UnverifiedProfiles = ProfilePolicy,
                ReportableMetrics = ReportableNames() // also with the reports off now: they may have been on when a profile was saved
            };
            WarnAboutSettings(manager);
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

        var session = _session;
        FillConnectedRemoteIds(_remoteIds);
        session.Reconcile(_remoteIds, defaultPlayerIsReal, Time.UnscaledGameTime);
        if (_session != session) return; // the code of the game turned this script off

        ReportProblems(manager);

        if (manager.DebugMode && !_logged)
        {
            _logged = true;
            Debug.Log($"[OIDDA Network] Mode={NetworkManager.Mode}, LocalClientId={NetworkManager.LocalClientId}, remote clients=[{string.Join(", ", _session.Players)}]");
        }

        session.GroupVisibility = GroupVisibility;
        var messages = session.BuildMessages(ReplicateStateToAll, defaultPlayerIsReal, StateChannel == OIDDAStateChannel.Unreliable, OnlyOwnGroup);
        if (_session != session) return;
        foreach (var message in messages) SendState(message.Payload, message.Targets, message.Reliable);
    }

    // Settings that work but leave the game open, said when a level starts.
    private void WarnAboutSettings(OIDDAManager manager)
    {
        if (OIDDAPlayerAuth.Authenticator != null && !_warnedClear && OIDDATransport.Security == null)
        {
            _warnedClear = true;
            Debug.LogWarning("[OIDDA Network] Nothing says that the connection is protected (OIDDATransport.Security): the default driver of the engine sends the credentials in clear, and whoever reads the traffic can copy them. Use tickets that are short-lived and good for one use, or a protected transport.");
        }

        if (_gate == null) return;

        if (OIDDAClientMetrics.Validator == null)
        {
            var never = new List<string>();
            foreach (var name in _gate.AllowedNames)
                if (_gate.RequiresVerification(name)) never.Add(name);
            if (never.Count > 0)
                Debug.LogError($"[OIDDA Network] The allowed client metrics '{string.Join("', '", never)}' must be verified, and OIDDAClientMetrics.Validator is not set: no report of them is ever used.");
        }

        var config = manager.Director?.currentConfig;
        WarnAboutRules(config?.Rules);

        var metrics = config?.Metrics;
        if (metrics == null) return;
        foreach (var metric in metrics)
            if (metric != null && metric.Dimension == ExperienceDimension.Performance && _gate.IsAllowed(metric.MetricName) && !_gate.RequiresVerification(metric.MetricName))
                Debug.LogWarning($"[OIDDA Network] '{metric.MetricName}' measures the performance of the player, and clients may report it without any check: a modified client can choose its own difficulty. Turn on its Require Verification, or compute it on the server.");
    }

    // A rule that decides on what a client only says is in the hands of that client.
    private void WarnAboutRules(List<Rule> rules)
    {
        if (rules == null) return;

        foreach (var rule in rules)
        {
            if (rule == null) continue;
            WarnAboutCondition(rule.RuleName, rule.Condition);
            if (rule.RuleExceptions == null) continue;
            foreach (var exception in rule.RuleExceptions) WarnAboutCondition(rule.RuleName, exception?.Condition);
        }
    }

    private void WarnAboutCondition(string rule, RuleCondition condition)
    {
        if (condition?.Clauses == null) return;

        foreach (var clause in condition.Clauses)
            if (clause != null && _gate.IsAllowed(clause.MetricName) && !_gate.RequiresVerification(clause.MetricName))
                Debug.LogWarning($"[OIDDA Network] The rule '{rule}' depends on '{clause.MetricName}', and clients may report it without any check: a modified client decides when the rule acts. Turn on Only Verified Metrics, or the Require Verification of the metric, or compute it on the server.");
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
        if (stats.Parked != _lastStats.Parked || stats.Resumed != _lastStats.Resumed || stats.Expired != _lastStats.Expired || stats.Evicted != _lastStats.Evicted || stats.Saved != _lastStats.Saved || stats.Restored != _lastStats.Restored || stats.StartedOver != _lastStats.StartedOver || stats.Kicked != _lastStats.Kicked || stats.Authenticated != _lastStats.Authenticated || stats.Refused != _lastStats.Refused || stats.Lapsed != _lastStats.Lapsed || stats.Revoked != _lastStats.Revoked || stats.Replayed != _lastStats.Replayed || stats.ReportsInvalid != _lastStats.ReportsInvalid || stats.ReportsUnverified != _lastStats.ReportsUnverified || stats.ReportsServerOwned != _lastStats.ReportsServerOwned)
        {
            Debug.Log($"[OIDDA Network] Reconnection: kept={_session.ParkedCount}, parked={stats.Parked}, resumed={stats.Resumed}, expired={stats.Expired}, evicted={stats.Evicted}; profiles: saved={stats.Saved}, restored={stats.Restored} (cleaned={stats.Cleaned}), started over={stats.StartedOver}; kicked={stats.Kicked}; identities: recognised={stats.Authenticated}, refused={stats.Refused} (used again={stats.Replayed}), expired={stats.Lapsed}, withdrawn={stats.Revoked}; refused reports: invalid={stats.ReportsInvalid}, too many={stats.ReportsLimited}, not verified={stats.ReportsUnverified}, server only={stats.ReportsServerOwned}");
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

    private void PostState(byte[] payload, uint senderId) => _queue.Post(() => ApplyState(payload, senderId), OIDDAQueueLane.Droppable, senderId, payload?.Length ?? 0);

    private void PostReport(uint senderId, string name, float value)
    {
        // A name that is too long is refused anyway, and counted: what waits need not be longer than that.
        if (name != null && name.Length > OIDDAMetricGate.MaxNameLength) name = name.Substring(0, OIDDAMetricGate.MaxNameLength + 1);
        _queue.Post(() => HandleReport(senderId, name, value), OIDDAQueueLane.Droppable, senderId);
    }

    private void PostIdentify(uint senderId, string key)
    {
        if (key == null || key.Length > OIDDAPlayerCredential.MaxLength) return; // neither a key nor a credential
        _queue.Post(() => HandleIdentify(senderId, key), OIDDAQueueLane.Important, senderId);
    }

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
        if (!_running || senderId == OIDDANetworkIds.Server) return IdentifyResult.Rejected;
        if (OIDDAPlayerAuth.Authenticator != null ? !OIDDAPlayerCredential.IsValid(key) : !OIDDAPlayerKey.IsValid(key)) return IdentifyResult.Rejected;

        _keptKeys[senderId] = key;
        return IdentifyResult.Pending;
    }

    internal bool ApplyState(byte[] payload, uint senderId) => OIDDANetworkPlugin.Cache?.Apply(payload, senderId) ?? false;

    internal bool HandleReport(uint senderId, string name, float value)
        => _session != null && _session.HandleReport(senderId, name, value, Time.UnscaledGameTime);

    // The id is read at once: by the next update the engine may have destroyed the client.
    private void OnClientConnected(NetworkClient client)
    {
        uint id = client.ClientId;
        if (IsGameThread) OnClientConnected(id);
        else _queue.Post(() => OnClientConnected(id), OIDDAQueueLane.Droppable);
    }

    // The players follow the list of the connected clients at each state update (see OIDDAServerSession.Reconcile), so nothing is lost with these two.
    private void OnClientConnected(uint id)
    {
        var manager = OIDDAPlugin.Instance?.Manager;
        if (manager && manager.DebugMode)
            Debug.Log($"[OIDDA Network] Client connected: ClientId={id} (LocalClientId={NetworkManager.LocalClientId}, Mode={NetworkManager.Mode})");
    }

    private void OnClientDisconnected(NetworkClient client)
    {
        uint id = client.ClientId;
        if (IsGameThread) OnClientDisconnected(id);
        else _queue.Post(() => OnClientDisconnected(id), OIDDAQueueLane.Important);
    }

    private void OnClientDisconnected(uint id)
    {
        // What it sent before there was a session: nobody will ask for it.
        _keptKeys.Remove(id);
        _keptIdentities.Remove(id);
        if (_session == null) _conduct.ByClient.Remove(id); // a session does it by itself, and remembers the player

        var manager = OIDDAPlugin.Instance?.Manager;
        if (manager && manager.DebugMode)
            Debug.Log($"[OIDDA Network] Client disconnected: ClientId={id}");
    }
}
