using FlaxEngine;
using OIDDA.Data;
using System.Collections.Generic;
using System.Linq;

namespace OIDDA;

/// <summary>
/// OIDDA Manager
/// </summary>
[Category(name: "OIDDA")]
public class OIDDAManager : Script
{
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("OIDDA Manager"), Range(0, 1)]
    public float DifficultThreshold = OIDDADefaults.DifficultThreshold;

    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("OIDDA Manager"), Range(0, 1)]
    public float EasyThreshold = OIDDADefaults.EasyThreshold;

    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("OIDDA Manager"), Tooltip("Enable debug logging")]
    public bool DebugMode = false;

    [EditorDisplay("Smoothing"), Tooltip("Cooldown between adjustments (seconds)")]
    public float AdjustmentCooldown = 10f;

    [Range(0, 1), EditorDisplay("Director"), Tooltip("Influence of pacing on difficulty adjustments (0-1)")]
    public float DirectorInfluence = 0.7f;

    [Range(0, 1), EditorDisplay("Director"), Tooltip("Blend between legacy and inverted pacing (0-1)")]
    public float InvertPacingBlend = 0.5f;

    /// <summary>
    /// The Director of the default player: the standard <see cref="DirectorManager"/>, or any class derived from <see cref="DDEE"/>. Every other player gets
    /// one of the same type, with the same settings, when they are registered. In the game it is never null: null puts the standard one back.
    /// In the editor, outside play mode, it can be left empty (Flax lists the types to choose from only then).
    /// It can be replaced while playing: the new one starts from its own state (Build, no emotions), and the players already registered keep theirs.
    /// </summary>
    [Tooltip("The Director in use, for every player. To choose another one, clear it and press +: Flax lists the standard one and every class of the game derived from DDEE. Empty = the standard one.")]
    public DDEE Director
    {
        get => _director;
        set
        {
            if (value == null && Engine.IsPlayMode) value = new DirectorManager();
            if (ReferenceEquals(value, _director)) return;

            _director = value;
            if (value != null) _default?.ReplaceDirector(value);
        }
    }
    private DDEE _director = new DirectorManager();

    /// <summary> Id of the default (local) player. Single-player always uses it. </summary>
    public const uint DefaultPlayerId = 0;

    /// <summary> Id of the default group: every player starts in it, and it always exists while a group is configured. </summary>
    public const uint DefaultGroupId = 0;

    /// <summary>
    /// False on a dedicated server, where the default player is not a person: the group then leaves it out of its aggregation.
    /// Set by the network layer; true everywhere else.
    /// </summary>
    public bool DefaultPlayerIsReal { get; set; } = true;

    [EditorDisplay("Multiplayer"), Range(1, 256), Tooltip("Maximum number of players OIDDA keeps a context for. The default player counts only while it is a person: on a dedicated server (DefaultPlayerIsReal is false) it is left out, so 8 means 8 clients. Size it to your game.")]
    public int MaxPlayers = 8;

    /// <summary>
    /// The players that count towards <see cref="MaxPlayers"/>: every context, except the default one while it is not a person.
    /// </summary>
    private int CountedPlayers
    {
        get
        {
            _ = DefaultContext; // make sure the default context exists, so it is always in the count
            return DefaultPlayerIsReal ? _players.Count : _players.Count - 1;
        }
    }

    [EditorDisplay("Multiplayer"), Tooltip("Enables the group Director: it paces the whole session from the aggregated state of every player. Leave empty for no group.")]
    public JsonAssetReference<OIDDAGroupConfig> GroupConfig;

    /// <summary>
    /// The Director of the default group, chosen like <see cref="Director"/>. The other groups get one of the same type, with the same settings, when they are created.
    /// </summary>
    [EditorDisplay("Multiplayer"), Tooltip("The group Director, with its thresholds and rates. Only used when a group config is assigned. To choose another one, clear it and press +. Empty = the standard one.")]
    public DDEE GroupDirector
    {
        get => _groupDirector;
        set
        {
            if (value == null && Engine.IsPlayMode) value = new DirectorManager();
            if (ReferenceEquals(value, _groupDirector)) return;

            _groupDirector = value;
            if (value != null) _group?.ReplaceDirector(value);
        }
    }
    private DDEE _groupDirector = new DirectorManager();

    [EditorDisplay("Multiplayer"), Range(0, 64), Tooltip("Maximum number of groups besides the default group (group 0, which always exists and does not count). A group is created when a player is first assigned to it with SetPlayerGroup; groups that are empty and waiting to be removed do not count. 0 means only the default group.")]
    public int MaxGroups = 8;

    [EditorDisplay("Multiplayer"), Range(0, 3600), Tooltip("Seconds an empty group (not the default one) is kept before it is removed with its values and Director state, so that a player who comes back finds it as it was. 0 removes it as soon as it is empty.")]
    public float GroupGraceSeconds = 120f;

    private OIDDAPlugin _pluginInstance;

    private Dictionary<string, IORSAgentD> _orsAgentDB = new();
    private Dictionary<string, IORSAgentS> _staticORSDB = new();

    // Loaded from the plugin settings; read by the contexts.
    internal float UpdateInterval, Delay;

    private OIDDAContext _default;

    // Every player's context by id (the default one included), and the same contexts without the default one in
    // registration order, so the update loop does not enumerate a dictionary.
    private readonly Dictionary<uint, OIDDAContext> _players = new();
    private readonly List<OIDDAContext> _extraContexts = new();

    // Variables as they were when the manager was initialized: what a newly registered player starts from.
    private Dictionary<string, object> _initialValues;

    // The default group (id 0), which uses GroupDirector. The other groups are created on demand and have a Director of their own.
    private OIDDAGroup _group;
    private readonly Dictionary<uint, OIDDAGroup> _otherGroups = new();
    private readonly List<OIDDAGroup> _extraGroups = new();
    private bool _warnedMaxGroups;

    /// <summary>
    /// The default group, id 0 (null unless a <see cref="GroupConfig"/> is assigned). Use <see cref="GetGroup"/> for the others.
    /// </summary>
    public OIDDAGroup Group => _group;

    /// <summary>
    /// The group with the given id, or null if it does not exist (or no group is configured).
    /// </summary>
    public OIDDAGroup GetGroup(uint groupId)
    {
        if (groupId == DefaultGroupId) return _group;
        return _otherGroups.TryGetValue(groupId, out var group) ? group : null;
    }

    /// <summary>
    /// Fills the list with the groups that exist: the default group first, then the others in the order they were created.
    /// The list is cleared first; it stays empty when no group is configured.
    /// </summary>
    public void GetGroups(List<OIDDAGroup> into)
    {
        into.Clear();
        if (_group == null) return;

        into.Add(_group);
        into.AddRange(_extraGroups);
    }

    /// <summary>
    /// Moves a player to a group, creating it if needed (up to <see cref="MaxGroups"/>). The player keeps their age, so there is no new
    /// warm-up. Without a group config only the id is stored: it takes effect when a group config is assigned.
    /// </summary>
    /// <returns>False if the player is not registered or the group cannot be created because <see cref="MaxGroups"/> is reached.</returns>
    public bool SetPlayerGroup(uint playerId, uint groupId)
    {
        var context = GetContext(playerId);
        if (context == null) return false;

        var previous = context.GroupId;
        if (previous == groupId) return true;

        if (_group != null)
        {
            var target = EnsureGroup(groupId);
            if (target == null) return false;

            context.GroupId = groupId;
            context.AttachGroup(target);
        }
        else
        {
            context.GroupId = groupId;
        }

        OnLeftGroup(previous);
        return true;
    }

    private void ConfigureGroup()
    {
        var config = GroupConfig ? GroupConfig.Instance : null;

        if (config == null)
        {
            _group = null;
            _otherGroups.Clear();
            _extraGroups.Clear();
            AttachGroups();
            return;
        }

        WarnIfExperienceClausesInGroup(config);
        _group ??= new OIDDAGroup(this, GroupDirector);
        _group.Configure(config, _initialValues);
        foreach (var group in _extraGroups) group.Configure(config, _initialValues);
        AttachGroups();
    }

    private void AttachGroups()
    {
        AttachPlayerGroup(DefaultContext);
        for (int i = 0; i < _extraContexts.Count; i++) AttachPlayerGroup(_extraContexts[i]);
    }

    // Connects a context to the group its GroupId names, creating the group if it is missing. A player whose group cannot be created
    // (MaxGroups reached) goes to the default group.
    private void AttachPlayerGroup(OIDDAContext player)
    {
        if (_group == null)
        {
            player.AttachGroup(null);
            return;
        }

        var group = EnsureGroup(player.GroupId);
        if (group == null)
        {
            player.GroupId = DefaultGroupId;
            group = _group;
        }
        player.AttachGroup(group);
    }

    // The group with this id, created if it does not exist yet. Null when there is no group level or MaxGroups is reached.
    private OIDDAGroup EnsureGroup(uint groupId)
    {
        var existing = GetGroup(groupId);
        if (existing != null || _group == null) return existing;

        if (CountActiveExtraGroups() >= MaxGroups)
        {
            if (!_warnedMaxGroups)
            {
                _warnedMaxGroups = true;
                Debug.LogWarning($"[OIDDA] Cannot create group {groupId}: MaxGroups ({MaxGroups}) reached.");
            }
            return null;
        }

        var created = new OIDDAGroup(this, GroupDirector.CreateCopy(), groupId);
        created.Configure(_group.Config, _initialValues);
        _otherGroups[groupId] = created;
        _extraGroups.Add(created);
        return created;
    }

    // Counts the players of every group besides the default one (into OIDDAGroup.Members).
    private void RecountMembers()
    {
        for (int i = 0; i < _extraGroups.Count; i++) _extraGroups[i].Members = 0;
        CountMember(DefaultContext);
        for (int i = 0; i < _extraContexts.Count; i++) CountMember(_extraContexts[i]);
    }

    private void CountMember(OIDDAContext player)
    {
        if (player.GroupId != DefaultGroupId && _otherGroups.TryGetValue(player.GroupId, out var group)) group.Members++;
    }

    // Groups that have players. Empty groups waiting to be removed are not counted.
    private int CountActiveExtraGroups()
    {
        if (_extraGroups.Count == 0) return 0;

        RecountMembers();
        var count = 0;
        for (int i = 0; i < _extraGroups.Count; i++)
            if (_extraGroups[i].Members > 0) count++;
        return count;
    }

    // A player left a group: with no grace time, a group that is now empty goes away at once.
    private void OnLeftGroup(uint groupId)
    {
        if (groupId == DefaultGroupId || GroupGraceSeconds > 0f) return;

        var group = GetGroup(groupId);
        if (group == null) return;

        RecountMembers();
        if (group.Members == 0) RemoveGroup(group);
    }

    private void RemoveGroup(OIDDAGroup group)
    {
        _otherGroups.Remove(group.Id);
        _extraGroups.Remove(group);
    }

    // Removes the groups that have been empty for longer than GroupGraceSeconds.
    private void UpdateGroupLifetimes(float deltaTime)
    {
        if (_extraGroups.Count == 0) return;

        RecountMembers();
        for (int i = _extraGroups.Count - 1; i >= 0; i--)
        {
            var group = _extraGroups[i];
            if (group.Members > 0)
            {
                group.EmptyFor = 0f;
                continue;
            }

            group.EmptyFor += deltaTime;
            if (group.EmptyFor >= GroupGraceSeconds) RemoveGroup(group);
        }
    }

    /// <summary>
    /// The context used by single-player and by the default (local) player. Its values live in the scene's GameplayGlobals.
    /// </summary>
    public OIDDAContext DefaultContext
    {
        get
        {
            if (_default == null)
            {
                _default = new OIDDAContext(this, Director) { PlayerId = DefaultPlayerId };
                _players[DefaultPlayerId] = _default;
            }
            return _default;
        }
    }

    #region State for clients

    /// <summary>
    /// The current state of a player, in the form clients receive. False if the player is not registered.
    /// </summary>
    public bool TryGetPlayerState(uint playerId, out OIDDAStateSnapshot snapshot)
    {
        var context = GetContext(playerId);
        if (context == null)
        {
            snapshot = default;
            return false;
        }

        snapshot = OIDDAStateSnapshot.From(context);
        return true;
    }

    /// <summary>
    /// The current state of the default group (the one that is replicated to clients), in the form clients receive. False when no group is configured.
    /// </summary>
    public bool TryGetGroupState(out OIDDAStateSnapshot snapshot) => TryGetGroupState(DefaultGroupId, out snapshot);

    /// <summary>
    /// The current state of a group, in the form clients receive. False if the group does not exist.
    /// </summary>
    public bool TryGetGroupState(uint groupId, out OIDDAStateSnapshot snapshot)
    {
        var group = GetGroup(groupId);
        if (group == null)
        {
            snapshot = default;
            return false;
        }

        snapshot = OIDDAStateSnapshot.From(group);
        return true;
    }

    #endregion

    #region Players

    /// <summary> Number of players with a context, the default one included. </summary>
    public int PlayerCount => System.Math.Max(1, _players.Count);

    /// <summary> Every player's context by id, the default one included. </summary>
    public IReadOnlyDictionary<uint, OIDDAContext> Players
    {
        get
        {
            _ = DefaultContext;
            return _players;
        }
    }

    public bool HasPlayer(uint playerId) => playerId == DefaultPlayerId || _players.ContainsKey(playerId);

    /// <summary>
    /// The context of a player, or null if that player is not registered.
    /// </summary>
    public OIDDAContext GetContext(uint playerId)
    {
        if (playerId == DefaultPlayerId) return DefaultContext;
        return _players.TryGetValue(playerId, out var context) ? context : null;
    }

    /// <summary>
    /// Creates the context of a player. Each player has their own values, personal Director and smoothing; the configuration
    /// and the manager settings are shared. Registering an existing player returns their context.
    /// </summary>
    /// <param name="playerId">Any id that is unique for the player (a local index, or a network client id).</param>
    /// <param name="initialValues">Starting values. When null, the variables as they were when the manager was initialized.</param>
    /// <returns>The context, or null if <see cref="MaxPlayers"/> has been reached.</returns>
    public OIDDAContext RegisterPlayer(uint playerId, IEnumerable<KeyValuePair<string, object>> initialValues = null)
    {
        var existing = GetContext(playerId);
        if (existing) return existing;

        if (CountedPlayers >= MaxPlayers)
        {
            Debug.LogWarning($"[OIDDA] Cannot register player {playerId}: MaxPlayers ({MaxPlayers}) reached.");
            return null;
        }

        var context = new OIDDAContext(this, Director.CreateCopy()) { PlayerId = playerId };
        context.SetStore(new DictionaryValueStore(initialValues ?? _initialValues));
        context.AttachGroup(_group);

        var config = DefaultContext.Director.currentConfig;
        if (config) context.ApplyConfig(config);

        // Spread the periodic analysis of the players over different frames (golden-ratio steps).
        context.StaggerTimers(((_extraContexts.Count + 1) * 0.6180339887f) % 1f);

        _players[playerId] = context;
        _extraContexts.Add(context);
        return context;
    }

    /// <summary>
    /// Takes a player out of play without losing their state: the context stops updating, no longer counts towards
    /// <see cref="MaxPlayers"/> and cannot be found by id. Hand it back with <see cref="ResumePlayer"/> (typically under a new id,
    /// when the player reconnects). The state is frozen while parked.
    /// </summary>
    /// <returns>The parked context, or null if the player is unknown or is the default player.</returns>
    public OIDDAContext ParkPlayer(uint playerId)
    {
        if (playerId == DefaultPlayerId || !_players.TryGetValue(playerId, out var context)) return null;

        _players.Remove(playerId);
        RemoveExtra(context);
        OnLeftGroup(context.GroupId);
        return context;
    }

    /// <summary>
    /// Puts a context taken out with <see cref="ParkPlayer"/> back in play under the given id. A fresh context that was
    /// already created under that id is replaced. The player's values, Director state and age are kept.
    /// </summary>
    /// <returns>The context, or null if it cannot be resumed (default player id, already in play, or <see cref="MaxPlayers"/> reached).</returns>
    public OIDDAContext ResumePlayer(uint playerId, OIDDAContext parked)
    {
        if (parked == null || playerId == DefaultPlayerId || _extraContexts.Contains(parked)) return null;

        if (_players.TryGetValue(playerId, out var fresh))
        {
            _players.Remove(playerId);
            RemoveExtra(fresh);
            OnLeftGroup(fresh.GroupId);
        }
        else if (CountedPlayers >= MaxPlayers)
        {
            Debug.LogWarning($"[OIDDA] Cannot resume player {playerId}: MaxPlayers ({MaxPlayers}) reached.");
            return null;
        }

        parked.PlayerId = playerId;
        AttachPlayerGroup(parked); // back in its own group, which is created again if it is gone

        _players[playerId] = parked;
        _extraContexts.Add(parked);
        return parked;
    }

    /// <summary>
    /// Removes a player's context. The default player cannot be removed.
    /// </summary>
    public bool UnregisterPlayer(uint playerId)
    {
        if (playerId == DefaultPlayerId || !_players.TryGetValue(playerId, out var context)) return false;

        _players.Remove(playerId);
        RemoveExtra(context);
        OnLeftGroup(context.GroupId);
        return true;
    }

    // The player being updated, as an index in _extraContexts. -1 outside of the update.
    private int _updating = -1;

    // A callback can remove players while they are being updated: the ones after it move back by one place, and none of them must miss its turn.
    private void RemoveExtra(OIDDAContext context)
    {
        int index = _extraContexts.IndexOf(context);
        if (index < 0) return;

        _extraContexts.RemoveAt(index);
        if (index <= _updating) _updating--;
    }

    #endregion

    public override void OnStart()
    {
        LoadSettings();
    }

    void LoadSettings()
    {
        // OnEnable runs before OnStart: never rely on OnStart having cached the plugin.
        if (!_pluginInstance) _pluginInstance = OIDDAPlugin.Instance;
        if (!_pluginInstance) return;

        var OIDDASettings = _pluginInstance.Settings;
        if (OIDDASettings == null) return;

        UpdateInterval = OIDDASettings.UpdateInterval;
        Delay = OIDDASettings.Delay;
    }

    private bool _isEnabled, _mustStart = true; // _mustStart: enabled, but the variables of its scene were not there yet

    // The plugin uses one manager at a time. OnEnable runs before the plugin knows the new scene: until then it holds what the previous one used.
    private bool IsInUse => _pluginInstance && ReferenceEquals(_pluginInstance.Manager, this);

    // False when the level has no variables: then there is nothing to send, read or change.
    internal bool HasGlobals => DefaultContext.HasStore;

    /// <summary> Called by the plugin when the variables and the config of this scene are known, and when the scene is in use again. </summary>
    internal void OnSceneReady()
    {
        if (_isEnabled && _mustStart) Initialize();
    }

    public override void OnEnable()
    {
        _isEnabled = _mustStart = true;
        if (_director == null) Director = new DirectorManager(); // left empty in the editor
        if (_groupDirector == null) GroupDirector = new DirectorManager();
        RuleValue.ForgetWarnings();
        Initialize();
    }

    /// <summary> False while the manager is off: the values of the players have then been reset. </summary>
    public bool IsRunning => _isEnabled;

    /// <summary> Raised when the manager is turned off (also when its scene ends), before the values of the players are reset: the last moment to save them. </summary>
    public event System.Action Stopping;

    public override void OnDisable()
    {
        Stopping?.Invoke();
        _isEnabled = false;
        OIDDAReset();
    }

    private void Initialize()
    {
        LoadSettings();

        var context = DefaultContext;

        if (IsInUse)
        {
            if (_pluginInstance.CurrentStaticORSAgents != null && _pluginInstance.CurrentStaticORSAgents.Count > 0)
                _pluginInstance.CurrentStaticORSAgents.ForEach(kv => _staticORSDB[kv.Key] = kv.Value);

            var globals = _pluginInstance.CurrentGlobals;
            context.SetStore(globals ? new GameplayGlobalsStore(globals) : null);
            _initialValues = globals ? new Dictionary<string, object>(globals.Values) : null;
            _mustStart = !globals;

            if (_pluginInstance.CurrentConfig != null)
                context.ApplyConfig(_pluginInstance.CurrentConfig);
        }
        context.ResetTimers();

        // Players registered before this point get the variables and configuration that were not available yet.
        var sharedConfig = context.Director.currentConfig;
        foreach (var player in _extraContexts.ToArray())
        {
            (player.Store as DictionaryValueStore)?.SeedMissing(_initialValues);
            if (sharedConfig != null) player.ApplyConfig(sharedConfig);
        }

        ConfigureGroup();
    }

    void OIDDAReset()
    {
        DefaultContext.Reset();
        if (_orsAgentDB.Count != 0) _orsAgentDB.Clear();
        if (_staticORSDB.Count != 0) _staticORSDB.Clear();
        // Copies: a reset closes the decisions still open, and a callback of the game can then remove a player.
        foreach (var player in _extraContexts.ToArray()) player.Reset();
        _group?.Reset();
        foreach (var group in _extraGroups.ToArray()) group.Reset();
    }

    void OIDDAUpdate()
    {
        // A remote client does not run OIDDA: the server does, and its state reaches the ORS through the state provider.
        if (ORS.IsRemoteClient) return;

        // Another scene with its own manager is on top of this one: wait until it is unloaded.
        if (_pluginInstance && !IsInUse) return;

        var context = DefaultContext;

        // The plugin fills CurrentGlobals on scene load, possibly after this script's OnEnable: retry until available.
        if (_mustStart)
        {
            Initialize();
            if (_mustStart) return;
        }

        var deltaTime = Time.DeltaTime;
        context.Update(deltaTime);

        // Index loop: a context can be registered or removed from a callback while the others update.
        try
        {
            for (_updating = 0; _updating < _extraContexts.Count; _updating++)
            {
                var player = _extraContexts[_updating];
                if (player.HasStore) player.Update(deltaTime);
            }
        }
        finally
        {
            _updating = -1;
        }

        _group?.Update(deltaTime, context, _extraContexts);
        for (int i = 0; i < _extraGroups.Count; i++) _extraGroups[i].Update(deltaTime, context, _extraContexts);
        UpdateGroupLifetimes(deltaTime);
    }

    #region Adaptive Learning

    // These follow the default player. For another player use GetContext(playerId): the same members are on OIDDAContext.

    /// <summary> Number of DDA decisions of the default player in the log (0 with adaptive learning off). </summary>
    public int DecisionCount => DefaultContext.DecisionCount;

    /// <summary> Replaces the content of <paramref name="result"/> with the logged DDA decisions of the default player, oldest first. </summary>
    public void GetDecisionHistory(List<DecisionRecord> result) => DefaultContext.GetDecisionHistory(result);

    /// <summary> Number of verdicts on the DDA decisions of the default player in the log (0 with adaptive learning off). </summary>
    public int EvaluationCount => DefaultContext.EvaluationCount;

    /// <summary> Replaces the content of <paramref name="result"/> with the verdicts on the DDA decisions of the default player, oldest first. </summary>
    public void GetEvaluationHistory(List<DecisionEvaluation> result) => DefaultContext.GetEvaluationHistory(result);

    /// <summary> Replaces the content of <paramref name="result"/> with what the learning knows about the rules of the default player. </summary>
    public void GetRuleTrust(List<RuleTrust> result) => DefaultContext.GetRuleTrust(result);

    /// <summary> Raised when a DDA decision of the default player has been judged. </summary>
    public event System.Action<DecisionEvaluation> OnDecisionEvaluated
    {
        add => DefaultContext.OnDecisionEvaluated += value;
        remove => DefaultContext.OnDecisionEvaluated -= value;
    }
    /// <summary> Replaces the content of <paramref name="result"/> with the effect of each rule measured with the holdouts of the default player. See <see cref="OIDDAContext.GetHoldoutEffects"/>. </summary>
    public void GetHoldoutEffects(List<HoldoutEffect> result) => DefaultContext.GetHoldoutEffects(result);

    /// <summary> Replaces the content of <paramref name="result"/> with the latest holdout cases of the default player. See <see cref="OIDDAContext.GetHoldoutCases"/>. </summary>
    public void GetHoldoutCases(List<HoldoutCase> result) => DefaultContext.GetHoldoutCases(result);

    private bool _warnedHoldouts, _warnedUnsavedRules;

    // Said once for every player: they all share the config.
    internal void WarnIfHoldoutsCannotRun(LearningSettings settings, bool isUseLearning, bool useHoldouts, bool isUseExperience)
    {
        if (_warnedHoldouts || settings == null || !settings.UseHoldouts) return;
        if (!isUseLearning)
        {
            _warnedHoldouts = true;
            Debug.LogWarning("[OIDDA] UseHoldouts is on, but UseAdaptiveLearning is off: no rule is held out. Turn UseAdaptiveLearning on in the OIDDA config.");
        }
        else if (useHoldouts && !isUseExperience)
        {
            _warnedHoldouts = true;
            Debug.LogWarning("[OIDDA] UseHoldouts is on, but UseExperienceModel is off: the frustration is not known, so rules that make the game easier, and those the Director runs too, are never held out " +
                             "and their effect is not measured. Turn UseExperienceModel on in the OIDDA config.");
        }
    }

    internal void WarnUnsavedRules()
    {
        if (_warnedUnsavedRules) return;

        _warnedUnsavedRules = true;
        Debug.LogWarning("[OIDDA] Some DDA rules have no name, or the same name as another: their holdouts are measured, but ExportLearningState leaves them out. Give each rule its own name.");
    }

    #endregion

    #region Saved learning

    // These follow the default player, who plays the level in single player. For another player use GetContext(playerId): the same members are on OIDDAContext.

    /// <summary>
    /// What OIDDA has learned about the default player, to be saved by the game: the skill and the holdouts of each session. Null when there is nothing to export from
    /// (the manager is off, or not started yet): then do not overwrite the save.
    /// </summary>
    public string ExportLearningState() => DefaultContext.ExportLearningState();

    /// <summary> What OIDDA has learned about a player. Null when the player is not registered, or there is nothing to export. </summary>
    public string ExportLearningState(uint playerId) => GetContext(playerId)?.ExportLearningState();

    /// <summary>
    /// The default player goes on from a state made by <see cref="ExportLearningState()"/>. Before the manager has started the state is kept, and read then.
    /// Data that cannot be read never throw: OIDDA starts from zero, with a warning.
    /// </summary>
    /// <returns><see langword="true"/> when the state was read.</returns>
    public bool ImportLearningState(string state) => DefaultContext.ImportLearningState(state);

    /// <summary> A player goes on from a state made by <see cref="ExportLearningState(uint)"/>. False when the player is not registered, or the state cannot be read. </summary>
    public bool ImportLearningState(uint playerId, string state) => GetContext(playerId)?.ImportLearningState(state) ?? false;

    /// <summary> Forgets everything learned about the default player. See <see cref="OIDDAContext.ClearLearningState"/>. </summary>
    public void ClearLearningState() => DefaultContext.ClearLearningState();

    /// <summary> Forgets everything learned about a player. See <see cref="OIDDAContext.ClearLearningState"/>. </summary>
    public void ClearLearningState(uint playerId) => GetContext(playerId)?.ClearLearningState();

    /// <summary> Reads a state, with a warning when something is wrong. No state at all is a player who starts now. </summary>
    internal static LearningState ReadLearningState(string state)
    {
        if (string.IsNullOrEmpty(state)) return null;
        var read = LearningState.FromJson(state, out var error);
        if (LearningCipher.IsEncrypted(state)) error = "it is encrypted: pass the secret to ImportLearningState";
        if (read == null) Debug.LogWarning($"[OIDDA] Saved learning: the state was not used, because {error}. OIDDA starts from zero.");
        return read;
    }

    #endregion

    #region Player Profiling

    /// <summary> Score (0-1) of a play style for the default player. Styles are independent: several can be high at once. </summary>
    public float GetStyleScore(PlayerStyle style) => DefaultContext.Profiler.GetScore(style);

    /// <summary> How much the score of a play style can be trusted (0-1): data available, time observed, stability. </summary>
    public float GetStyleConfidence(PlayerStyle style) => DefaultContext.Profiler.GetConfidence(style);

    /// <summary> True when both the score and the confidence of the style are over their thresholds. </summary>
    public bool IsStyle(PlayerStyle style) => DefaultContext.Profiler.IsStyle(style);

    /// <summary> The styles that count as the default player's, best score first. </summary>
    public IReadOnlyList<PlayerStyle> DominantStyles => DefaultContext.Profiler.DominantStyles;

    /// <summary> Raised when a style of the default player starts or stops counting as their style. </summary>
    public event System.Action<PlayerStyle, bool> OnStyleChanged
    {
        add => DefaultContext.Profiler.StyleChanged += value;
        remove => DefaultContext.Profiler.StyleChanged -= value;
    }

    private bool _warnedStyleClauses;

    // Style clauses are false while profiling is off, so rules that depend on them silently never fire: say it once.
    internal void WarnIfStyleClausesWithoutProfiling(OIDDAConfig config)
    {
        if (config.UseProfiling || _warnedStyleClauses || !ConfigUsesStyleClauses(config)) return;

        _warnedStyleClauses = true;
        Debug.LogWarning("[OIDDA] The config has rules with style conditions, but UseProfiling is off: those conditions are never met. Turn UseProfiling on in the OIDDA config.");
    }

    private bool _warnedNames, _warnedOperators;

    // A new metric, condition or value that is not filled in yet: it is left out, the rest works.
    internal void WarnIfNamesAreMissing(OIDDAConfig config)
    {
        if (_warnedNames) return;
        if (!(config.Metrics?.Any(m => m != null && string.IsNullOrEmpty(m.MetricName)) ?? false) &&
            !RulesUse(config.Rules, c => c?.Clauses?.Any(x => x != null && string.IsNullOrEmpty(x.MetricName)) ?? false) &&
            !(config.Rules?.Any(r => r != null && r.Type != RuleType.None && (HasNoTarget(r) || (r.RuleExceptions?.Any(HasNoTarget) ?? false))) ?? false)) return;

        _warnedNames = true;
        Debug.LogWarning("[OIDDA] The config has metrics, conditions or rule values with no name of a variable: they are left out (a condition with no name is never met).");
    }

    static bool HasNoTarget(Rule rule) => rule?.Values?.Any(v => v != null && string.IsNullOrEmpty(v.TargetGlobal)) ?? false;

    // The score filter lets only Add, Multiply, Subtract and Set through. The values of an exception are not filtered.
    internal void WarnIfOperatorsNeverAct(OIDDAConfig config)
    {
        if (_warnedOperators || config.Rules == null) return;

        var names = config.Rules.Where(r => r != null && r.Type != RuleType.None && !r.IgnoreScoreFilter && (r.Values?.Any(v => v != null &&
            v.Operator is AdjustmentOperator.Divide or AdjustmentOperator.Toggle or AdjustmentOperator.Append) ?? false)).Select(r => $"'{r.RuleName}'").ToList();
        if (names.Count == 0) return;

        _warnedOperators = true;
        Debug.LogWarning($"[OIDDA] Divide, Toggle and Append never act in these rules: {string.Join(", ", names)}. Turn IgnoreScoreFilter on in the rule, and choose with Context when it acts.");
    }

    static bool HasStyleClauses(ConditionBase condition) => condition?.StyleClauses != null && condition.StyleClauses.Count > 0;

    static bool ConfigUsesStyleClauses(OIDDAConfig config) => RulesUse(config.Rules, HasStyleClauses);

    private bool _warnedExperienceClauses, _warnedGroupExperienceClauses;

    // Experience clauses are false while the Player Experience Model is off, as style clauses without profiling: say it once.
    internal void WarnIfExperienceClausesWithoutModel(OIDDAConfig config)
    {
        if (config.UseExperienceModel || _warnedExperienceClauses || !RulesUse(config.Rules, HasExperienceClauses)) return;

        _warnedExperienceClauses = true;
        Debug.LogWarning("[OIDDA] The config has rules with experience conditions, but UseExperienceModel is off: those conditions are never met. Turn UseExperienceModel on in the OIDDA config.");
    }

    // The group Director has no Player Experience Model: experience clauses of the group rules are never met. Say it once.
    void WarnIfExperienceClausesInGroup(OIDDAGroupConfig config)
    {
        if (_warnedGroupExperienceClauses || !RulesUse(config.GroupRules, HasExperienceClauses)) return;

        _warnedGroupExperienceClauses = true;
        Debug.LogWarning("[OIDDA] The group config has rules with experience conditions: the group Director has no Player Experience Model, so those conditions are never met.");
    }

    private bool _warnedGroupFrustration;

    // UseGroupFrustration needs the players' experience model: without it the group frustration stays off. Say it once.
    internal void WarnGroupFrustrationWithoutModel()
    {
        if (_warnedGroupFrustration) return;

        _warnedGroupFrustration = true;
        Debug.LogWarning("[OIDDA] The group config has UseGroupFrustration on, but UseExperienceModel is off in the OIDDA config: the group frustration stays off. Turn UseExperienceModel on in the OIDDA config.");
    }

    static bool HasExperienceClauses(ConditionBase condition) => condition?.ExperienceClauses != null && condition.ExperienceClauses.Count > 0;

    static bool RulesUse(List<Rule> rules, System.Func<ConditionBase, bool> has)
    {
        if (rules == null) return false;

        foreach (var rule in rules)
        {
            if (rule == null || rule.Type == RuleType.None) continue;
            if (has(rule.Condition)) return true;
            if (rule.RuleExceptions == null) continue;

            foreach (var exception in rule.RuleExceptions)
                if (exception != null && has(exception.Condition)) return true;
        }

        return false;
    }

    #endregion

    #region Director Agent Management

    public void AddDirectorIntensity(float amount, string reason = "") => DefaultContext.AddDirectorIntensity(amount, reason);

    /// <summary> The default player is in a fight now. See <see cref="DDEE.ReportCombat"/>. </summary>
    public void ReportCombat() => DefaultContext.ReportCombat();

    public bool IsShouldSpawnEncounter => DefaultContext.IsShouldSpawnEncounter;
    public bool IsInFlowState => DefaultContext.IsInFlowState;
    public DirectorState DirectorState => DefaultContext.DirectorState;
    public float Intensity => DefaultContext.Intensity;
    public float PlayerStress => DefaultContext.PlayerStress;
    public float PlayerFatigue => DefaultContext.PlayerFatigue;

    #endregion

    #region Player Experience Model

    // The members without a player act on the default (local) player; every player has its own model (see OIDDAContext).

    /// <summary>
    /// The latest snapshot of the Player Experience Model of the default player: six dimensions (0-100) with their confidence (0-1).
    /// Default (every field 0, IsActive false) while UseExperienceModel is off.
    /// </summary>
    public PlayerExperience Experience => DefaultContext.Experience;

    /// <summary> Value (0-100) of a dimension of the Player Experience Model of the default player. 0 with the model off and for Overall. </summary>
    public float GetExperience(ExperienceDimension dimension) => DefaultContext.GetExperience(dimension);

    /// <summary> Confidence (0-1) of a dimension of the Player Experience Model of the default player. 0 with the model off and for Overall. </summary>
    public float GetExperienceConfidence(ExperienceDimension dimension) => DefaultContext.GetExperienceConfidence(dimension);

    /// <summary> Tells the Player Experience Model of the default player that the player failed. See <see cref="OIDDAContext.ReportFailure"/>. </summary>
    public void ReportFailure(string reason = "") => DefaultContext.ReportFailure(reason);

    /// <summary> Tells the Player Experience Model of the default player that the player succeeded. See <see cref="OIDDAContext.ReportSuccess"/>. </summary>
    public void ReportSuccess(string reason = "") => DefaultContext.ReportSuccess(reason);

    #endregion

    #region Forecasts

    /// <summary> How likely a resource of the default player is to run out soon. See <see cref="OIDDAContext.TryGetShortfallRisk"/>. </summary>
    public bool TryGetShortfallRisk(string variableName, out float risk) => DefaultContext.TryGetShortfallRisk(variableName, out risk);

    private readonly HashSet<string> _forecastWarnings = new();

    // Said once for every player: they all share the config.
    internal void WarnForecast(string warning)
    {
        if (_forecastWarnings.Add(warning)) Debug.LogWarning(warning);
    }

    #endregion

    #region Skill estimate

    // The members without a player act on the default player; each player has an estimate of their own (see OIDDAContext).

    /// <summary> Tells the skill estimate of the default player that they won or lost a challenge. See <see cref="OIDDAContext.ReportAttempt"/>. </summary>
    public void ReportAttempt(bool success, float? difficulty = null) => DefaultContext.ReportAttempt(success, difficulty);

    /// <summary> Starts a challenge for the default player. See <see cref="OIDDAContext.BeginAttempt"/>. </summary>
    public void BeginAttempt(string challengeId) => DefaultContext.BeginAttempt(challengeId);

    /// <summary> Ends a challenge of the default player. See <see cref="OIDDAContext.EndAttempt"/>. </summary>
    public void EndAttempt(string challengeId, bool success) => DefaultContext.EndAttempt(challengeId, success);

    /// <summary> Abandons a challenge of the default player. See <see cref="OIDDAContext.CancelAttempt"/>. </summary>
    public void CancelAttempt(string challengeId) => DefaultContext.CancelAttempt(challengeId);

    private bool _warnedNoAttempts, _warnedNoDifficulty, _warnedSkillWithoutModel, _warnedFlowLevel;

    internal void WarnNoDifficulty(string name, string what)
    {
        if (_warnedNoDifficulty) return;

        _warnedNoDifficulty = true;
        Debug.LogWarning($"[OIDDA] Skill: attempt{name} {what}, but there is no measured Difficulty and none was given, so nothing is learned from it. " +
                         "Add a metric with Dimension = Difficulty, or pass the difficulty to ReportAttempt. (Said once.)");
    }

    // The estimate is on but the game never reports an attempt: said once, by the first player who waited long enough.
    internal void WarnNoAttempts()
    {
        if (_warnedNoAttempts) return;

        _warnedNoAttempts = true;
        Debug.LogWarning("[OIDDA] UseSkillEstimate is on, but the game has not reported any attempt: the challenge gap is still Difficulty - Performance. " +
                         "Call ORS.Instance.BeginAttempt and EndAttempt (or ReportAttempt): see Docs/SkillEstimate.md.");
    }

    internal void WarnIfSkillWithoutModel(OIDDAConfig config)
    {
        if (config.UseExperienceModel || _warnedSkillWithoutModel || config.ExperienceSettings == null || !config.ExperienceSettings.UseSkillEstimate) return;

        _warnedSkillWithoutModel = true;
        Debug.LogWarning("[OIDDA] UseSkillEstimate is on, but UseExperienceModel is off: the skill is not estimated. Turn UseExperienceModel on in the OIDDA config.");
    }

    internal void WarnIfFlowLevelWithoutSkill(OIDDAConfig config)
    {
        var settings = config.ExperienceSettings;
        if (_warnedFlowLevel || settings == null || !(settings.FlowLevelWeight > 0f) || config.UseExperienceModel && settings.UseSkillEstimate) return;

        _warnedFlowLevel = true;
        Debug.LogWarning("[OIDDA] FlowLevelWeight is over 0, but the skill is not estimated: the flow keeps reading only the gap. Turn UseExperienceModel and UseSkillEstimate on in the OIDDA config.");
    }

    #endregion

    #region ORS Agent Management

    public bool Connect(string AgentName)
    {
        if (!string.IsNullOrEmpty(AgentName) && _staticORSDB.TryGetValue(AgentName, out var agent))
        {
            agent.TotalORSAgentsConnected++;
            _staticORSDB[AgentName] = agent;
            return true; 
        }
        return false;
    }

    public bool Connect(string ID, IORSAgentD agentD) => _orsAgentDB.TryAdd(ID, agentD);

    public bool Disconnect(string AgentName)
    {
        // Never under zero: a disconnection too many would make the next connection count for nothing.
        if (!string.IsNullOrEmpty(AgentName) && _staticORSDB.TryGetValue(AgentName, out var agent) && agent.TotalORSAgentsConnected > 0)
        {
            agent.TotalORSAgentsConnected--;
            _staticORSDB[AgentName] = agent;
            return true;
        }
        return false;
    }

    public bool Disconnect(string ID, ORSType type) => !string.IsNullOrEmpty(ID) && _orsAgentDB.Remove(ID);

    public bool ORSIsConnected(string ID) => _orsAgentDB.ContainsKey(ID);

    public bool StaticORSIsConnected(string name) => _staticORSDB.TryGetValue(name, out var agent) && agent.ORSStatus is ORSStatus.Connected;

    public bool VerifyIsReceiver(string ID) => _orsAgentDB[ID].ORSType.CanReceive();

    public bool VerifyIsStaticReceiver(string Name) => _staticORSDB[Name].ORSType.CanReceive();

    public bool VerifyIsSender(string ID) => _orsAgentDB[ID].ORSType.CanSend();

    public bool VerifyIsStaticSender(string Name) => _staticORSDB[Name].ORSType.CanSend();

    public void SetGlobal(string name, object value) => DefaultContext.SetGlobal(name, value);

    public void SetStaticGlobal(string NameAgent, object value) => DefaultContext.SetStaticGlobal(_staticORSDB[NameAgent].GlobalVariable, value);

    public void QuickSender(string name, object value) => DefaultContext.QuickSender(name, value);

    /// <summary>
    /// Writes a value without triggering an analysis (internal use by rules and smoothing).
    /// </summary>
    internal void WriteGlobal(string name, object value) => DefaultContext.WriteGlobal(name, value);

    public T GetGlobal<T>(string name) => DefaultContext.GetGlobal<T>(name);

    /// <summary> Name of the gameplay variable behind a static ORS agent. </summary>
    internal string StaticVariable(string agentName) => _staticORSDB[agentName].GlobalVariable;

    public T GetStaticGlobal<T>(string NameAgent) => DefaultContext.GetGlobal<T>(_staticORSDB[NameAgent].GlobalVariable);

    public T QuickReceiver<T>(string name) => DefaultContext.QuickReceiver<T>(name);
    #endregion

    public override void OnUpdate()
    {
        OIDDAUpdate();
    }
}
