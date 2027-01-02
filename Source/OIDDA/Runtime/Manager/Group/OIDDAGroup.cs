using FlaxEngine;
using OIDDA.Data;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Values the group Director takes from the players.
/// </summary>
public readonly struct GroupInputs
{
    public readonly float Score, Intensity, Stress, Fatigue;

    /// <summary> Highest frustration of the players (0-100), with <see cref="OIDDAGroupConfig.UseGroupFrustration"/>. </summary>
    public readonly float Frustration;

    /// <summary> False while the group frustration is off or no player has an active experience model. </summary>
    public readonly bool HasFrustration;

    /// <summary> False when no player of the group has emotions (<see cref="DDEE.UseEmotions"/>): stress and fatigue are then not known. </summary>
    public readonly bool HasEmotions;

    /// <summary> True while some player of the group is in a fight (<see cref="DDEE.InCombat"/>). </summary>
    public readonly bool InCombat;

    public GroupInputs(float score, float intensity, float stress, float fatigue, float frustration = 0f, bool hasFrustration = false, bool hasEmotions = true, bool inCombat = false)
    {
        Score = score;
        Intensity = intensity;
        Stress = stress;
        Fatigue = fatigue;
        Frustration = frustration;
        HasFrustration = hasFrustration;
        HasEmotions = hasEmotions;
        InCombat = inCombat;
    }
}

/// <summary>
/// Names of the read-only variables the group publishes. Metrics and rule conditions of every player can use them like any
/// other variable (for example "Group.Intensity" greater than 50).
/// </summary>
public static class OIDDAGroupVariables
{
    /// <summary> How the name of every one of them begins. </summary>
    public const string Prefix = "Group.";

    /// <summary> Aggregated difficulty score of the players (0 easy .. 1 difficult). </summary>
    public const string Score = "Group.Score";
    /// <summary> Group intensity (aggregated players' intensity plus group boosts). </summary>
    public const string Intensity = "Group.Intensity";
    public const string Stress = "Group.Stress";
    public const string Fatigue = "Group.Fatigue";
    /// <summary> Group pacing state as an integer: 0 Build, 1 Peak, 2 Fade, 3 Relax. </summary>
    public const string State = "Group.State";
    /// <summary> Difficulty multiplier suggested by the group pacing. </summary>
    public const string Multiplier = "Group.Multiplier";
    /// <summary> Number of players taken into account. </summary>
    public const string PlayerCount = "Group.PlayerCount";
    /// <summary> Highest frustration of the players (0-100). Only with <see cref="OIDDAGroupConfig.UseGroupFrustration"/>. </summary>
    public const string Frustration = "Group.Frustration";
    /// <summary>
    /// Followed by the name of a resource (for example "Group.Risk.Health"): the highest risk of the players that it runs out (0-1). 0 while it is not known for any of them.
    /// Only with <see cref="OIDDAConfig.UseForecast"/>, for each of the <see cref="OIDDAConfig.Forecasts"/>.
    /// </summary>
    public const string RiskPrefix = "Group.Risk.";
}

/// <summary>
/// The group (party) level: a Director that paces the whole session from the aggregated state of every player, and a set of
/// group-level variables that group rules act on. Enabled by assigning a <see cref="OIDDAGroupConfig"/> to the manager.
/// </summary>
public sealed class OIDDAGroup
{
    readonly OIDDAManager _owner;
    DDEE _director;
    readonly DictionaryValueStore _store = new();
    readonly Dictionary<string, object> _variables = new();
    readonly List<float> _scores = new(), _intensities = new(), _stresses = new(), _fatigues = new(), _weights = new(), _scratch = new();

    OIDDAGroupConfig _config;
    float _accumulator;

    // Group frustration of this cycle: the highest one of the players that count, unknown while none of them has an active model.
    bool _useFrustration, _hasFrustration;
    float _frustration;

    // True when some player of this cycle has emotions, or is in a fight.
    bool _hasEmotions, _inCombat;

    // The highest risk of the players in this cycle, for each forecast of the players' config.
    sealed class SharedRisk
    {
        public string Variable, Published;
        public float Value;
        public bool IsKnown;
    }

    readonly List<SharedRisk> _risks = new();
    OIDDAConfig _risksOf;

    internal OIDDAGroup(OIDDAManager owner, DDEE director, uint id = OIDDAManager.DefaultGroupId)
    {
        _owner = owner;
        _director = director;
        Id = id;
    }

    /// <summary> Id of this group. 0 is the default group, where every player starts. </summary>
    public uint Id { get; }

    // Players that belong to the group (set by the manager each time it counts them) and seconds the group has been empty.
    internal int Members;
    internal float EmptyFor;

    public OIDDAGroupConfig Config => _config;

    public DDEE Director => _director;

    // The GroupDirector of the manager was replaced.
    internal void ReplaceDirector(DDEE director)
    {
        if (_config != null) director.TakeOver(_director);
        _director = director;
    }

    /// <summary> Group-level variables: what group rules read and write. </summary>
    public IValueStore Store => _store;

    // Read-only variables published to the players (Group.*).
    internal Dictionary<string, object> Variables => _variables;

    /// <summary> Aggregated difficulty score of the players at the last evaluation. </summary>
    public float Score { get; private set; } = 0.5f;

    /// <summary> Number of players taken into account at the last evaluation. </summary>
    public int PlayerCount { get; private set; }

    /// <summary>
    /// Highest frustration (0-100) of the players at the last evaluation, with <see cref="OIDDAGroupConfig.UseGroupFrustration"/>.
    /// 0 while it is off or no player has an active experience model.
    /// </summary>
    public float Frustration { get; private set; }

    // True when Frustration is a real value (see GroupInputs.HasFrustration).
    internal bool HasFrustration { get; private set; }

    public DirectorState State => _director.CurrentState;
    public float Intensity => _director.CurrentIntensity;
    public float Stress => _director.StressLevel;
    public float Fatigue => _director.FatigueLevel;
    public float DifficultyMultiplier => _director.DifficultyMultiplier;
    public bool ShouldSpawnEncounter => _director.ShouldSpawnEncounter();
    public bool IsInFlowState => _director.IsInFlowState;

    /// <summary> Adds intensity that belongs to the group itself. </summary>
    public void AddIntensity(float amount, string reason = "")
    {
        _director.AddGroupBoost(amount, reason);

        if (_owner.DebugMode) Debug.Log($"[{(Id == OIDDAManager.DefaultGroupId ? "Group" : $"Group {Id}")}] Intensity added: + {amount} ({reason})");
    }

    public T GetValue<T>(string name) => _store.GetValue<T>(name);

    public void SetValue(string name, object value) => _store.SetValue(name, value);

    internal void Configure(OIDDAGroupConfig config, IEnumerable<KeyValuePair<string, object>> initialValues)
    {
        _config = config;

        // Group rules can target the same variable names as the players; new names are added when they show up.
        _store.SeedMissing(initialValues);

        var directorConfig = new OIDDAConfig
        {
            UseDirectorSmoothing = config.UseSmoothing,
            SmoothingSpeed = config.SmoothingSpeed,
            UseDirector = true,
            DirectorUpdateInterval = 0f, // at every update of the group, which has its own interval
            Rules = config.GroupRules ?? new List<Rule>()
        };
        _director.currentConfig = directorConfig;
        _director.RuleTypes = RuleType.All;
    }

    internal void Reset()
    {
        _store.ResetValues();
        _director.ResetSmoothing();
        _accumulator = 0f;
        Frustration = 0f;
        HasFrustration = false;
    }

    internal void Update(float deltaTime, OIDDAContext defaultContext, List<OIDDAContext> extraContexts)
    {
        if (_config == null) return;

        _accumulator += deltaTime;
        if (_config.UpdateInterval > 0f && _accumulator < _config.UpdateInterval) return;

        var dt = _accumulator;
        _accumulator = 0f;

        _director.DebugMode = _owner.DebugMode;

        // The group frustration needs the players' experience model; its thresholds are the players' ones (the config is shared).
        var playerConfig = defaultContext?.Director.currentConfig;
        _useFrustration = _config.UseGroupFrustration && playerConfig != null && playerConfig.UseExperienceModel && playerConfig.ExperienceSettings != null;
        if (_config.UseGroupFrustration && !_useFrustration && playerConfig != null) _owner.WarnGroupFrustrationWithoutModel();
        if (_useFrustration) _director.currentConfig.ExperienceSettings = playerConfig.ExperienceSettings;
        _hasFrustration = _hasEmotions = _inCombat = false;
        ResetRisks(playerConfig);
        _frustration = 0f;

        _scores.Clear(); _intensities.Clear(); _stresses.Clear(); _fatigues.Clear(); _weights.Clear();
        if (_config.IncludeDefaultPlayer && _owner.DefaultPlayerIsReal) Collect(defaultContext);
        for (int i = 0; i < extraContexts.Count; i++) Collect(extraContexts[i]);

        var mode = _config.Aggregation;
        var percentile = _config.Percentile;
        var inputs = new GroupInputs(
            GroupAggregator.Aggregate(_scores, _weights, mode, percentile, 0.5f, _scratch),
            GroupAggregator.Aggregate(_intensities, _weights, mode, percentile, 0f, _scratch),
            GroupAggregator.Aggregate(_stresses, _weights, mode, percentile, 0f, _scratch),
            GroupAggregator.Aggregate(_fatigues, _weights, mode, percentile, 0f, _scratch),
            _frustration, _hasFrustration, _hasEmotions || _scores.Count == 0, _inCombat);

        Score = inputs.Score;
        PlayerCount = _scores.Count;
        Frustration = _frustration;
        HasFrustration = _hasFrustration;

        // Rules of the group Director see the aggregated inputs of this cycle...
        Publish(OIDDAGroupVariables.Score, inputs.Score);
        Publish(OIDDAGroupVariables.Stress, inputs.Stress);
        Publish(OIDDAGroupVariables.Fatigue, inputs.Fatigue);
        Publish(OIDDAGroupVariables.PlayerCount, PlayerCount);
        if (_config.UseGroupFrustration) Publish(OIDDAGroupVariables.Frustration, Frustration);
        foreach (var risk in _risks) Publish(risk.Published, risk.Value);

        _director.OnGroupUpdate(dt, _store, inputs);

        // ...and the players see the resulting group state.
        Publish(OIDDAGroupVariables.Intensity, _director.CurrentIntensity);
        Publish(OIDDAGroupVariables.Stress, _director.StressLevel);
        Publish(OIDDAGroupVariables.Fatigue, _director.FatigueLevel);
        Publish(OIDDAGroupVariables.State, (int)_director.CurrentState);
        Publish(OIDDAGroupVariables.Multiplier, _director.DifficultyMultiplier);
    }

    void Collect(OIDDAContext player)
    {
        if (player == null || !player.HasStore || player.GroupId != Id || player.ExcludedFromGroup) return;

        _weights.Add(Mathf.Max(0f, player.GroupWeight));
        _hasEmotions |= player.Director.UseEmotions;

        if (player.Age < _config.JoinWarmupSeconds)
        {
            // A player who just joined is neutral for the group until the warm-up is over.
            _scores.Add(0.5f);
            _intensities.Add(0f);
            _stresses.Add(0f);
            _fatigues.Add(0f);
            return;
        }

        _scores.Add(player.EvaluateScore());
        _intensities.Add(player.Intensity);
        _stresses.Add(player.PlayerStress);
        _fatigues.Add(player.PlayerFatigue);
        _inCombat |= player.Director.InCombat;
        foreach (var risk in _risks)
        {
            if (!player.TryGetShortfallRisk(risk.Variable, out var value)) continue;
            risk.Value = Mathf.Max(risk.Value, value);
            risk.IsKnown = true;
        }

        // A player in the warm-up does not count; one without an active model has no frustration to give.
        var experience = player.Experience;
        if (!_useFrustration || !experience.IsActive) return;

        _frustration = _hasFrustration ? Mathf.Max(_frustration, experience.Frustration) : experience.Frustration;
        _hasFrustration = true;
    }

    void ResetRisks(OIDDAConfig config)
    {
        if (!ReferenceEquals(config, _risksOf))
        {
            foreach (var risk in _risks) _variables.Remove(risk.Published);
            _risks.Clear();
            _risksOf = config;
            if (config != null && config.UseForecast && config.Forecasts != null)
                foreach (var f in config.Forecasts)
                    if (f != null && !string.IsNullOrEmpty(f.VariableName) && !_risks.Exists(r => r.Variable == f.VariableName))
                        _risks.Add(new SharedRisk { Variable = f.VariableName, Published = OIDDAGroupVariables.RiskPrefix + f.VariableName });
        }

        foreach (var risk in _risks)
        {
            risk.Value = 0f;
            risk.IsKnown = false;
        }
    }

    // For the snapshot. Null when none is known.
    internal ResourceRisk[] KnownShortfallRisks()
    {
        int count = 0;
        foreach (var risk in _risks) if (risk.IsKnown) count++;
        if (count == 0) return null;

        var known = new ResourceRisk[count];
        count = 0;
        foreach (var risk in _risks) if (risk.IsKnown) known[count++] = new ResourceRisk(risk.Variable, risk.Value);
        return known;
    }

    /// <summary>
    /// The highest risk (0-1), at the last evaluation, that a resource of <c>OIDDAConfig.Forecasts</c> runs out for a player of the group.
    /// False, with a risk of 0, while it is not known for any of them.
    /// </summary>
    public bool TryGetShortfallRisk(string variableName, out float value)
    {
        foreach (var risk in _risks)
        {
            if (risk.Variable != variableName) continue;
            value = risk.Value;
            return risk.IsKnown;
        }

        value = 0f;
        return false;
    }

    void Publish(string name, object value)
    {
        _variables[name] = value;
        _store.SetValue(name, value);
    }
}
