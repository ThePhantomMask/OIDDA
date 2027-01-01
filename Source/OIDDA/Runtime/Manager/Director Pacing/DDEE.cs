using FlaxEngine;
using FlaxEngine.Utilities;
using OIDDA.Data;
using System.Collections.Generic;
using System.Reflection;

namespace OIDDA;

/// <summary>
/// DDEE (Dynamic Director Emotion Engine): the base of every Director. It holds the state of the pacing, runs the evaluation and applies the Director rules;
/// each function of the Director is on its own and can be replaced alone. Derive from it to make a custom Director, override only what must change, and
/// choose it in <see cref="OIDDAManager.Director"/>. <see cref="DirectorManager"/> is the standard one. See Docs/CustomDirector.md.
/// </summary>
public abstract class DDEE
{
    // Configuration
    public float IntensityDecayRate = 0.5f;
    public float PeakThreshold = 80f;
    public float RelaxThreshold = 20f;
    public float MinRelaxDuration = 10f;
    public float MaxPeakDuration = 30f;

    /// <summary> Seconds between two evaluations (metrics, rules, pacing), 0 = every frame: the <see cref="OIDDAConfig.DirectorUpdateInterval"/> of the config in use. </summary>
    public float UpdateInterval => currentConfig?.DirectorUpdateInterval ?? 0f;

    [Tooltip("Stress gained per second when the overall score is at its maximum (and lost at its minimum). A neutral score of 0.5 changes nothing.")]
    public float StressRiseRate = 5f;
    [Tooltip("Stress lost per second regardless of difficulty, so it settles back on its own.")]
    public float StressDecayRate = 0.5f;
    [Tooltip("Fatigue gained per second while in Build or Peak.")]
    public float FatigueGainRate = 0.5f;
    [Tooltip("Fatigue lost per second while in Relax.")]
    public float FatigueRecoveryRate = 2f;
    [Tooltip("When on, the overall score also raises the intensity while in Build or Peak, so the pacing cycle runs without calling AddIntensity. Off by default.")]
    public bool IntensityFromMetrics = false;
    [Tooltip("Intensity gained per second when the overall score is at its maximum. A neutral or easy score adds nothing: the intensity then only decays.")]
    public float IntensityRiseRate = 10f;
    [Tooltip("When off, the Director paces without stress, fatigue and engagement: they stay at 0, and its rules use the default thresholds (0.3 and 0.7).")]
    public bool UseEmotions = true;
    [Tooltip("When off, the Director does not read the play styles (Player Profiler): the style clauses of its rules are never met. The DDA goes on reading them.")]
    public bool UsePlayerProfile = true;
    [Tooltip("The intensity does not decay during a fight, and for this many seconds after the game last called ReportCombat. 0 (default): it always decays.")]
    public float CombatHoldSeconds = 0f;
    [HideInEditor] public bool DebugMode;
    [HideInEditor] public OIDDAConfig currentConfig;

    // Which rules of the config this Director runs: the ones whose Type includes the Director. A group Director runs every rule
    // that is not off (RuleType.All), because a group has no DDA of its own.
    internal RuleType RuleTypes = RuleType.Director;

    // Current state
    public DirectorState CurrentState { get; private set; }
    public float CurrentIntensity { get; protected set; }
    /// <summary> Seconds spent in the current pacing state. </summary>
    public float StateTimer => timeInCurrentState;
    /// <summary> Seconds since the last Peak ended (since the start, before the first one). </summary>
    public float TimeSinceLastPeak => timeSinceLastPeak;
    /// <summary> True from a <see cref="ReportCombat"/> until <see cref="CombatHoldSeconds"/> have gone by without another. Always false when that is 0. </summary>
    public bool InCombat => combatTimeLeft > 0f;

    //  Historical data for analysis
    const int MaxHistory = 50;
    const float FadeBlendSeconds = 10f;
    Queue<IntensityEvent> intensityHistory = new(MaxHistory);
    float lastHistoryTime;
    float intervalAccumulator;
    float timeSinceLastPeak = 0f, timeInCurrentState = 0f;
    float combatTimeLeft, combatTime; // combatTime: seconds of combat since the last evaluation
    float stressRate => StressLevel * 0.01f; float fatigueRate => FatigueLevel * 0.01f;
    SmoothingManager smoothingManager = new();
    IValueStore _store;

    // The psychological parameters of a player (0-100). Always 0 when UseEmotions is off.
    public float StressLevel { get => HasEmotions ? stress : 0f; protected set => stress = value; }
    public float FatigueLevel { get => HasEmotions ? fatigue : 0f; protected set => fatigue = value; }
    public float EngagementLevel { get => HasEmotions ? engagement : 0f; protected set => engagement = value; }
    float stress, fatigue, engagement;

    // Group Director: false while no player of the group has emotions. The group then has none either: a 0 would look like calm players.
    bool _playersHaveEmotions = true;

    /// <summary> True when the emotions are in use and somebody measures them. </summary>
    internal bool HasEmotions => UseEmotions && _playersHaveEmotions;

    /// <summary>
    /// The play styles of the player (Player Profiler), read by the style clauses of the Director rules. Set by the manager; not serialized.
    /// Null when profiling is off, or when <see cref="UsePlayerProfile"/> is.
    /// </summary>
    protected internal IPlayerProfile Profile { get => UsePlayerProfile ? profile : null; internal set => profile = value; }
    IPlayerProfile profile;

    /// <summary>
    /// Player Experience Model of the same player. Set by the player's context (null when the model is off, and always for the group
    /// Director, which then paces as without the model); not serialized.
    /// Once it has a snapshot it drives the stress load, the engagement, the frustration rules of the pacing and the encounters.
    /// </summary>
    protected internal PlayerExperienceModel Experience { get; internal set; }

    /// <summary>
    /// Tells if a rule, by its place in the list, is held out now: the Director must not run it either. Set by the manager (null when holdouts are off); not serialized.
    /// </summary>
    internal System.Func<int, bool> IsHeldOut { get; set; }

    // The model is used only when on and after its first update: before that, everything runs as without it.
    /// <summary> True when <see cref="Experience"/> can be read: the model is on and has its first snapshot. </summary>
    protected bool UsesExperience => Experience != null && Experience.IsReady;

    /// <summary> Engagement over this intensity gets the model's bonus (same limit as the legacy formula). </summary>
    const float EngagementActionIntensity = 70f;

    // Group Director: the group frustration of the last group update (OIDDAGroupConfig.UseGroupFrustration), unknown while not in use.
    bool _hasGroupFrustration;
    float _groupFrustration;

    /// <summary>
    /// True when the safety rules of the pacing (Relax, Peak, encounters) have a frustration to read: the player's model for a personal Director,
    /// the group frustration for the group Director. <see cref="PacingFrustration"/> and <see cref="PacingSettings"/> are valid only then.
    /// </summary>
    protected bool HasPacingFrustration => UsesExperience || _hasGroupFrustration;
    /// <summary> The frustration (0-100) of the player, or of the group. </summary>
    protected float PacingFrustration => UsesExperience ? Experience.Current.Frustration : _groupFrustration;
    /// <summary> The thresholds of the frustration: those of the same model, or of the players' config for the group. </summary>
    protected ExperienceSettings PacingSettings => UsesExperience ? Experience.Settings : currentConfig.ExperienceSettings;

    protected DDEE()
    {
        CurrentState = DirectorState.Build;
        CurrentIntensity = 0f;
    }

    /// <summary>
    /// A new Director of the same type and with the same settings, for another player or another group. It starts from its own state.
    /// </summary>
    internal DDEE CreateCopy()
    {
        DDEE copy;
        try { copy = (DDEE)System.Activator.CreateInstance(GetType(), true); }
        catch (System.MissingMethodException)
        {
            Debug.LogWarning($"[OIDDA] {GetType().Name} has no constructor without parameters: the other players and groups use the standard Director.");
            copy = new DirectorManager();
        }
        copy.CopySettingsFrom(this);
        return copy;
    }

    /// <summary>
    /// Copies the settings (not the runtime state) from another Director. Used to give every player's personal Director, and every group's, the same
    /// settings as the one configured on the manager. It copies what Flax saves: the public fields and properties, also those added by a custom Director,
    /// except the ones with [NoSerialize]. Lists and other objects are shared, not cloned: override it to clone them, or to copy something else.
    /// </summary>
    public virtual void CopySettingsFrom(DDEE other)
    {
        for (var type = GetType(); type != null && type != typeof(object); type = type.BaseType)
        {
            if (!type.IsInstanceOfType(other)) continue; // another type of Director: only what the two have in common

            const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var field in type.GetFields(Declared))
            {
                if (field.IsInitOnly || !(field.IsPublic || field.IsDefined(typeof(SerializeAttribute))) || field.IsDefined(typeof(NoSerializeAttribute)) || IsGivenByOwner(field.Name)) continue;
                field.SetValue(this, field.GetValue(other));
            }
            foreach (var property in type.GetProperties(Declared))
            {
                if (property.GetIndexParameters().Length > 0 || property.IsDefined(typeof(NoSerializeAttribute)) ||
                    property.GetGetMethod() == null || property.GetSetMethod() == null) continue;
                property.SetValue(this, property.GetValue(other));
            }
        }
    }

    // Public, but not settings: the player's context or the group sets them.
    static bool IsGivenByOwner(string field) => field is nameof(currentConfig) or nameof(DebugMode);

    /// <summary>
    /// Puts back the pacing state saved in a player's profile (see <see cref="OIDDAProfile"/>). The values have been checked by the caller.
    /// </summary>
    internal void RestoreState(DirectorState state, float intensity, float stress, float fatigue, float engagement, float stateTimer)
    {
        CurrentState = state;
        CurrentIntensity = intensity;
        StressLevel = stress;
        FatigueLevel = fatigue;
        EngagementLevel = engagement;
        timeInCurrentState = stateTimer;
    }

    /// <summary>
    /// Updates the pacing director's internal state and psychological metrics based on the elapsed time and current gameplay values.
    /// </summary>
    /// <remarks>It only passes the variables to <see cref="OnDirectorUpdate(float, IValueStore)"/>, the one OIDDA calls: override that one.</remarks>
    /// <param name="deltaTime">The amount of time, in seconds, that has elapsed since the last update. Must be non-negative.</param>
    /// <param name="GameplayValues">A dictionary containing current gameplay values that influence pacing and psychological metrics. Keys represent value names;
    /// values provide the corresponding data.</param>
    public void OnDirectorUpdate(float deltaTime, GameplayGlobals GameplayValues)
    {
        if (!GameplayValues)
            return;

        OnDirectorUpdate(deltaTime, new GameplayGlobalsStore(GameplayValues));
    }

    /// <summary>
    /// Same as <see cref="OnDirectorUpdate(float, GameplayGlobals)"/>, reading and writing through any <see cref="IValueStore"/>.
    /// </summary>
    /// <remarks>Called every frame, for a player; a group is updated by <see cref="OnGroupUpdate"/>. An override must call the base method: the timers, the smoothing, <see cref="UpdateInterval"/> and the evaluation are there.
    /// To change only the evaluation override <see cref="Evaluate"/>.</remarks>
    public virtual void OnDirectorUpdate(float deltaTime, IValueStore store)
    {
        if (!Advance(ref deltaTime, store)) return;

        Evaluate(deltaTime, store.Values);
        combatTime = 0f;
        RecordIntensityEvent();
    }

    // What every update does, of a player or of a group. False when there is nothing to evaluate now; otherwise deltaTime becomes the time since the last evaluation.
    bool Advance(ref float deltaTime, IValueStore store)
    {
        if (store == null || !store.IsValid)
            return false;

        smoothingManager.Store = _store = store;

        timeInCurrentState += deltaTime;
        timeSinceLastPeak += deltaTime;
        if (InCombat)
        {
            combatTime += Mathf.Min(combatTimeLeft, deltaTime);
            combatTimeLeft -= deltaTime;
        }

        smoothingManager.SmoothUpdate(deltaTime);

        // Smoothing and timers run every frame; the heavier evaluation can be throttled.
        if (UpdateInterval > 0f)
        {
            intervalAccumulator += deltaTime;
            if (intervalAccumulator < UpdateInterval) return false;

            deltaTime = intervalAccumulator;
            intervalAccumulator = 0f;
        }

        return true;
    }

    /// <summary>
    /// One evaluation of the Director: the emotions (and the rules), then the pacing state, then the decay of the intensity.
    /// Override it to change the order or to add a step.
    /// </summary>
    /// <param name="deltaTime">Seconds since the last evaluation (more than a frame when <see cref="UpdateInterval"/> is over 0).</param>
    /// <param name="values">The gameplay variables. Can be null or empty.</param>
    protected virtual void Evaluate(float deltaTime, Dictionary<string, object> values)
    {
        UpdatePsychologicalMetrics(deltaTime, values);
        UpdatePacingState();
        ApplyIntensityDecay(Mathf.Max(0f, deltaTime - combatTime));
    }

    /// <summary>
    /// The player is in a fight now. Call it again while the fight goes on: there is no end to report. Does nothing when <see cref="CombatHoldSeconds"/> is 0.
    /// </summary>
    public virtual void ReportCombat() => combatTimeLeft = Mathf.Max(0f, CombatHoldSeconds);

    /// <summary>
    /// Increases the current intensity by the specified amount and records the change in the intensity history.
    /// </summary>
    /// <remarks>If the intensity history exceeds the maximum of 50 entries, the oldest entry is removed. This method
    /// maintains a bounded history of recent intensity changes for tracking or auditing purposes.</remarks>
    /// <param name="amount">The amount by which to increase the current intensity. Can be negative to decrease intensity. The resulting
    /// intensity is clamped between 0 and 100.</param>
    /// <param name="reason">An optional description of the reason for the intensity change. This value is recorded in the intensity history.
    /// Can be null or empty.</param>
    public virtual void AddIntensity(float amount, string reason = "")
    {
        var oldIntensity = CurrentIntensity;
        CurrentIntensity = Mathf.Clamp(oldIntensity + amount, 0f, 100f);

        PushHistory(new IntensityEvent
        {
            Time = Time.GameTime,
            Intensity = CurrentIntensity,
            Delta = amount,
            Reason = reason
        });
    }

    private void PushHistory(IntensityEvent evt)
    {
        intensityHistory.Enqueue(evt);
        lastHistoryTime = evt.Time;

        if (intensityHistory.Count > MaxHistory) intensityHistory.Dequeue();
    }

    // Extra intensity that belongs to the group itself (an event that affects everyone). Decays like normal intensity.
    float _groupBoost;

    /// <summary>
    /// Group Director only: adds intensity on top of the aggregated players' intensity.
    /// </summary>
    public virtual void AddGroupBoost(float amount, string reason = "")
    {
        _groupBoost = Mathf.Clamp(_groupBoost + amount, 0f, 100f);

        PushHistory(new IntensityEvent
        {
            Time = Time.GameTime,
            Intensity = Mathf.Clamp(CurrentIntensity + amount, 0f, 100f),
            Delta = amount,
            Reason = reason
        });
    }

    /// <summary>
    /// Group Director update: instead of building up its own intensity, stress and fatigue, it takes the values aggregated
    /// from the players. The pacing state machine, the rules and the smoothing work as for a single player.
    /// </summary>
    public void OnGroupUpdate(float deltaTime, IValueStore store, GroupInputs inputs)
    {
        if (inputs.InCombat)
        {
            ReportCombat();
            // A group can be updated less often than its hold lasts: all of this update was in combat.
            if (InCombat) combatTimeLeft = Mathf.Max(combatTimeLeft, deltaTime);
        }
        if (!Advance(ref deltaTime, store)) return;

        _groupBoost = Mathf.Max(0f, _groupBoost - IntensityDecay * Mathf.Max(0f, deltaTime - combatTime));
        combatTime = 0f;
        _playersHaveEmotions = inputs.HasEmotions;
        _hasGroupFrustration = inputs.HasFrustration && currentConfig?.ExperienceSettings != null;
        _groupFrustration = _hasGroupFrustration ? Mathf.Clamp(inputs.Frustration, 0f, 100f) : 0f;

        StressLevel = Mathf.Clamp(inputs.Stress, 0f, 100f);
        FatigueLevel = Mathf.Clamp(inputs.Fatigue, 0f, 100f);
        CurrentIntensity = Mathf.Clamp(inputs.Intensity + _groupBoost, 0f, 100f);

        EvaluateGroup(deltaTime, store.Values, inputs);
        RecordIntensityEvent();
    }

    /// <summary>
    /// One evaluation of a group Director, in place of <see cref="Evaluate"/>: the rules, the engagement, then the pacing state.
    /// The stress, the fatigue and the intensity are already those of the players.
    /// </summary>
    /// <param name="deltaTime">Seconds since the last evaluation.</param>
    /// <param name="values">The variables of the group.</param>
    /// <param name="inputs">What comes from the players.</param>
    protected virtual void EvaluateGroup(float deltaTime, Dictionary<string, object> values, GroupInputs inputs)
    {
        if (currentConfig != null && currentConfig.HasRulesFor(RuleTypes))
            ApplyRules(values, inputs.Score, deltaTime);

        if (HasEmotions) UpdateEngagement(deltaTime);
        UpdatePacingState();
    }

    /// <summary>
    /// Updates the psychological metrics such as stress, fatigue, and engagement levels based on the elapsed time and provided contextual values.
    /// </summary>
    /// <remarks>This method adjusts internal psychological state variables according to the current pacing state and intensity. 
    /// The specific effects on each metric depend on the current state and may be influenced by the provided values. 
    /// Call this method regularly to ensure psychological metrics remain up to date with the simulation or game loop.</remarks>
    /// <param name="deltaTime">The amount of time, in seconds, since the last update. Must be a non-negative value.</param>
    /// <param name="values">A dictionary containing contextual values that may influence the update of psychological metrics. The expected
    /// keys and value types depend on the implementation context.</param>
    protected virtual void UpdatePsychologicalMetrics(float deltaTime, Dictionary<string, object> values)
    {
        bool canScore = values != null && values.Count > 0 &&
                        currentConfig != null && currentConfig.Metrics != null && currentConfig.Metrics.Count > 0;

        float? score = null;
        if (canScore)
        {
            // Overall score: 0 = very easy, 1 = very difficult. Also drives the Director rules.
            score = CalculateScoreByData(values, deltaTime);
            UpdateIntensityFromScore(score.Value, deltaTime);
        }

        if (UseEmotions) UpdateEmotions(score, values, deltaTime);
    }

    /// <summary>
    /// Moves stress, fatigue and engagement. Called once for each evaluation, after the rules, only when <see cref="UseEmotions"/> is on.
    /// </summary>
    /// <param name="overallScore">0 = very easy, 1 = very difficult. Null when there is nothing to measure.</param>
    protected virtual void UpdateEmotions(float? overallScore, Dictionary<string, object> values, float deltaTime)
    {
        UpdateStress(StressLoad(overallScore, values), deltaTime);
        UpdateFatigue(deltaTime);
        UpdateEngagement(deltaTime);
    }

    /// <summary>
    /// Load (-1 very easy .. +1 very difficult) that moves the stress. Legacy: (score - 0.5) x 2.
    /// With the Player Experience Model: clamp(gap / 50, -1, 1), which is the same number while neither Difficulty nor Performance is measured.
    /// </summary>
    protected virtual float StressLoad(float? overallScore, Dictionary<string, object> values)
    {
        // No score: neutral, only the natural decay applies (with the model, a measured gap still counts).
        if (!overallScore.HasValue) return UsesExperience ? Experience.StressLoad(0f, 0f) : 0f;
        if (!UsesExperience) return (overallScore.Value - 0.5f) * 2f;

        return Experience.StressLoad(MetricsAggregator.OverallCoverage(currentConfig.Metrics, values), overallScore.Value);
    }

    /// <summary>
    /// Stress rises with the load, falls when it is negative, and always decays slowly on its own.
    /// Scaled by time, so it does not depend on the frame rate.
    /// </summary>
    protected virtual void UpdateStress(float load, float deltaTime)
    {
        var change = (load * StressRiseRate - StressDecayRate) * deltaTime;
        StressLevel = Mathf.Clamp(StressLevel + change, 0f, 100f);
    }

    /// <summary>
    /// Fatigue builds up slowly in Build/Peak, recovers in Relax and holds during Fade.
    /// </summary>
    protected virtual void UpdateFatigue(float deltaTime)
    {
        float rate = CalculateFatigueScore(deltaTime);
        FatigueLevel = Mathf.Clamp(FatigueLevel + rate, 0f, 100f);
    }

    /// <summary> Fatigue gained (or lost, when negative) in <paramref name="time"/> seconds. </summary>
    protected virtual float CalculateFatigueScore(float time)
    {
        float fatigueScore = 0f;
        if (CurrentIntensity > 0)
        {
            switch (CurrentState)
            {
                case DirectorState.Build or DirectorState.Peak:
                    fatigueScore = FatigueGainRate;
                    break;
                case DirectorState.Relax:
                    fatigueScore = -FatigueRecoveryRate;
                    break;
                case DirectorState.Fade:
                    fatigueScore = 0f;
                    break;
            }
            return fatigueScore * time;
        }
        return -FatigueRecoveryRate * time;
    }

    /// <summary>
    /// Moves the engagement: from the flow of the Player Experience Model when it can be read, otherwise from the intensity and the stress.
    /// </summary>
    protected virtual void UpdateEngagement(float deltaTime)
    {
        if (UsesExperience)
        {
            UpdateEngagementFromFlow(deltaTime);
            return;
        }

        EngagementLevel = (CurrentIntensity, StressLevel) switch
        {
            ( > 70f, _) and (_, < 80f) => Mathf.Lerp(EngagementLevel, 100f, deltaTime * 2f),
            ( < 20f, _) or (_, > 90f) => Mathf.Lerp(EngagementLevel, 30f, deltaTime),
            _ => Mathf.Lerp(EngagementLevel, 60f, deltaTime)
        };
    }

    /// <summary>
    /// Engagement with the Player Experience Model: target = 100 x flow x (1 - 0.5 x frustration / 100), plus a bonus while the
    /// intensity is over 70, limited to 0-100; flow = 1 - |gap| / FlowBandWidth, lower when challenge and skill
    /// are both low if <see cref="ExperienceSettings.FlowLevelWeight"/> is over 0. Moves toward the target with the real elapsed time.
    /// </summary>
    private void UpdateEngagementFromFlow(float deltaTime)
    {
        var settings = Experience.Settings;
        var experience = Experience.Current;

        float flow = Mathf.Saturate(1f - Mathf.Abs(experience.ChallengeGap) / Mathf.Max(1f, settings.FlowBandWidth)) * Experience.FlowLevelFactor;
        float target = 100f * flow * (1f - 0.5f * Mathf.Saturate(experience.Frustration / 100f));
        if (CurrentIntensity > EngagementActionIntensity) target += settings.EngagementIntensityBonus;
        target = Mathf.Clamp(target, 0f, 100f);

        float alpha = 1f - (float)System.Math.Exp(-Mathf.Max(0f, deltaTime) * Mathf.Max(0f, settings.EngagementResponseRate));
        EngagementLevel = Mathf.Clamp(EngagementLevel + (target - EngagementLevel) * alpha, 0f, 100f);
    }

    /// <summary>
    /// Raises the intensity while the overall score indicates difficulty (the legacy stress load, (score - 0.5) x 2, also with the Player Experience Model).
    /// Only in Build and Peak, so Fade and Relax can bring the tension down; never lowers the intensity (the decay does that).
    /// Does nothing unless <see cref="IntensityFromMetrics"/> is on.
    /// </summary>
    protected virtual void UpdateIntensityFromScore(float overallScore, float deltaTime)
    {
        if (!IntensityFromMetrics || IntensityRiseRate <= 0f) return;
        if (CurrentState != DirectorState.Build && CurrentState != DirectorState.Peak) return;

        var load = (overallScore - 0.5f) * 2f; // -1 (very easy) .. +1 (very difficult)
        if (load <= 0f) return;

        CurrentIntensity = Mathf.Clamp(CurrentIntensity + load * IntensityRiseRate * deltaTime, 0f, 100f);
    }

    /// <summary>
    /// Asks <see cref="NextState"/> which state comes now, and goes there.
    /// </summary>
    private void UpdatePacingState() => ChangeState(NextState());

    /// <summary>
    /// Goes to a pacing state: its timer starts over and <see cref="OnStateChanged"/> is called. Does nothing when it is already the current one.
    /// </summary>
    protected void ChangeState(DirectorState newState)
    {
        if (newState == CurrentState) return;

        var oldState = CurrentState;
        CurrentState = newState;
        timeInCurrentState = 0f;
        if (oldState == DirectorState.Peak) timeSinceLastPeak = 0f;
        OnStateChanged(oldState, newState);
    }

    /// <summary>
    /// The pacing cycle: the state that comes now, from the intensity, the fatigue, the stress and the time spent in the current one.
    /// Return <see cref="CurrentState"/> to stay. It only decides: the change is made by <see cref="ChangeState"/>.
    /// </summary>
    protected virtual DirectorState NextState()
    {
        DirectorState newState = CurrentState;

        bool experience = HasPacingFrustration;
        float frustration = experience ? PacingFrustration : 0f;
        var settings = experience ? PacingSettings : null;

        switch(CurrentState)
        {
            case DirectorState.Build:
                // Safety first: a frustrated player rests before any pacing preference.
                if (experience && frustration > settings.RelaxFrustrationThreshold)
                    newState = DirectorState.Relax;
                else if (CurrentIntensity >= PeakThreshold && (!experience || frustration < settings.PeakFrustrationLimit))
                    newState = DirectorState.Peak;
                else if (FatigueLevel > 70f)
                    newState = DirectorState.Relax;
            break;

            case DirectorState.Peak:
                if (timeInCurrentState >= MaxPeakDuration || CurrentIntensity < (PeakThreshold * 0.8f))
                    newState = DirectorState.Fade;
            break;

            case DirectorState.Fade:
                if (CurrentIntensity <= RelaxThreshold)
                    newState = DirectorState.Relax;
            break;

            case DirectorState.Relax:
                if (!experience)
                {
                    if (timeInCurrentState >= MinRelaxDuration && FatigueLevel < 30f && StressLevel < 30f ||
                        timeInCurrentState >= MinRelaxDuration * 2f)
                        newState = DirectorState.Build;
                }
                // Hysteresis: the normal exit needs the frustration under RelaxExitFrustration, the forced one under PeakFrustrationLimit,
                // both under the RelaxFrustrationThreshold that sent the player here, so Build and Relax cannot flip back and forth.
                // Safety lock (deliberate change from the plain timed exit): while the frustration stays at or over that limit, Relax goes on
                // past 2 x MinRelaxDuration, with no flip to Build. Without new failure the frustration recovers by itself (at least 30% of
                // FrustrationRecoveryRate, all of it once the performance is over FrustrationPerformanceThreshold), so Relax ends.
                // There is NO time limit: Relax lasts as long as failure keeps coming faster than that recovery (approved design).
                // With the default settings: measured performance under 35.5, or ReportFailure more often than every 17.8 s with the
                // performance unknown, or a measured Frustration metric that stays high. FrustrationRecoveryRate = 0 can make it permanent:
                // without recovery the frustration never falls by itself. Leaving early would send the player straight back.
                else if (timeInCurrentState >= MinRelaxDuration && FatigueLevel < 30f && StressLevel < 30f && frustration < settings.RelaxExitFrustration ||
                         timeInCurrentState >= MinRelaxDuration * 2f && frustration < Mathf.Min(settings.PeakFrustrationLimit, settings.RelaxFrustrationThreshold))
                    newState = DirectorState.Build;
            break;
        }

        return newState;
    }

    /// <summary>
    /// Intensity lost per second in the current pacing state. In a group it is the extra intensity of the group that goes away.
    /// </summary>
    protected virtual float IntensityDecay => CurrentState switch
    {
        DirectorState.Peak => IntensityDecayRate * 0.3f,
        DirectorState.Fade => IntensityDecayRate * 2f,
        DirectorState.Relax => IntensityDecayRate * 1.5f,
        _ => IntensityDecayRate
    };

    /// <summary>
    /// Lowers the intensity by <see cref="IntensityDecay"/>. Not called for a group, whose intensity comes from the players.
    /// </summary>
    /// <param name="deltaTime">The time, in seconds, since the last update, without the time in combat (see <see cref="CombatHoldSeconds"/>). Must be non-negative.</param>
    protected virtual void ApplyIntensityDecay(float deltaTime)
    {
        CurrentIntensity = Mathf.Max(0f, (CurrentIntensity - IntensityDecay * deltaTime));
    }

    /// <summary>
    /// Handles changes in the pacing state by responding to transitions between states.
    /// </summary>
    /// <param name="oldState">The previous pacing state before the transition occurred.</param>
    /// <param name="newState">The new pacing state after the transition.</param>
    protected virtual void OnStateChanged(DirectorState oldState, DirectorState newState)
    {
        if (DebugMode)
            Debug.Log($"[Director] State: {oldState} -> {newState} (Intensity: {CurrentIntensity:F1}, Stress: {StressLevel:F1})");
    }

    /// <summary>
    /// Stops every smoothing currently in progress.
    /// </summary>
    public void ResetSmoothing() => smoothingManager.Clear();

    /// <summary> The DDA and the Director do not pull the same variable two ways. </summary>
    internal void ShareSmoothing(SmoothingManager dda)
    {
        smoothingManager.Other = dda;
        dda.Other = smoothingManager;
    }

    /// <summary> Takes the place of another Director: what its player or its group had given to that one goes to this one. The emotions and the state do not. </summary>
    internal void TakeOver(DDEE previous, SmoothingManager dda = null)
    {
        currentConfig = previous.currentConfig;
        DebugMode = previous.DebugMode;
        profile = previous.profile;
        Experience = previous.Experience;
        IsHeldOut = previous.IsHeldOut;
        RuleTypes = previous.RuleTypes;
        previous.ResetSmoothing();
        if (dda != null) ShareSmoothing(dda); // a group has no DDA
    }

    /// <summary>
    /// Records the current intensity event and adds it to the intensity history if sufficient time has elapsed since the last event.
    /// </summary>
    /// <remarks>This method enforces a minimum interval of one second between recorded intensity events. 
    /// The intensity history is capped at 50 events; when this limit is exceeded, the oldest event is removed. 
    /// This helps maintain a recent history of intensity changes for further analysis or processing.</remarks>
    private void RecordIntensityEvent()
    {
        if (intensityHistory.Count > 0 && Time.GameTime - lastHistoryTime < 1f) return;

        PushHistory(new IntensityEvent
        {
            Time = Time.GameTime,
            Intensity = CurrentIntensity,
            Delta = 0f,
            Reason = $"State: {CurrentState}"
        });
    }

    /// <summary> The overall score (0 = very easy, 1 = very difficult). Also runs the Director rules on it. </summary>
    protected float CalculateScoreByData(Dictionary<string,object> values, float deltatime)
    {
        var score = MetricsAggregator.CalculateOverallScore(currentConfig.Metrics, values);
        if (currentConfig.HasRulesFor(RuleTypes))
            ApplyRules(values, score, deltatime);
        return score;
    }

    /// <summary>
    /// The thresholds (0-1) of the Director rules: under <paramref name="easy"/> the game is too easy, over <paramref name="difficult"/> too difficult.
    /// The lower and the higher of stress and fatigue; without emotions, the default thresholds of the DDA.
    /// </summary>
    protected virtual void GetRuleThresholds(out float easy, out float difficult)
    {
        if (!HasEmotions)
        {
            easy = OIDDADefaults.EasyThreshold;
            difficult = OIDDADefaults.DifficultThreshold;
            return;
        }

        easy = Mathf.Min(stressRate, fatigueRate);
        difficult = Mathf.Max(stressRate, fatigueRate);
    }

    /// <summary>
    /// Runs the Director rules of the config. It cannot be overridden: the holdouts and the smoothing shared with the DDA depend on it.
    /// Change <see cref="GetRuleThresholds"/> and <see cref="CalculateScoreByEmotion"/> instead.
    /// </summary>
    /// <returns>How many rules have been applied.</returns>
    protected int ApplyRules(Dictionary<string, object> currentValues, float overallScore, float deltaTime)
    {
        GetRuleThresholds(out var easy, out var difficult);

        int rulesApplied = 0;
        smoothingManager.BeginCycle();
        for (int i = 0; i < currentConfig.Rules.Count; i++)
        {
            var rule = currentConfig.Rules[i];
            if (rule == null || !rule.RunsIn(RuleTypes)) continue;
            // A rule of both systems is held out as a whole, or its holdouts would measure nothing.
            if (IsHeldOut != null && IsHeldOut(i)) continue;

            var score = overallScore + CalculateScoreByEmotion(rule);
            var ctx = new DifficultyContext(score, easy, difficult, Profile, UsesExperience ? Experience.Current : default);

            if (RuleApplier.ApplyRule(rule, currentValues, ctx, currentConfig.UseDirectorSmoothing, _store, smoothingManager, currentConfig.DirectorSpeedInUse, false, hold: true))
                rulesApplied++;
        }
        return rulesApplied;
    }

    /// <summary>
    /// Fixed time step used to scale the emotional score offset (60 Hz). The offset used to scale with the
    /// real delta time, so raising <see cref="UpdateInterval"/> multiplied it (up to ~5 on a 0..1 score).
    /// A fixed step keeps the same strength as the old 60 fps default for any interval or frame rate.
    /// </summary>
    const float EmotionReferenceStep = 1f / 60f;

    /// <summary> How much the emotion of a rule moves the score the rule reads, in the current state. </summary>
    protected virtual float CalculateScoreByEmotion(Rule rule)
    {
        const float step = EmotionReferenceStep;
        return rule.Emotion switch
        {
            EmotionType.Stress => CurrentState switch
            {
                DirectorState.Build => step * 2f,
                DirectorState.Peak => step * 5f,
                DirectorState.Fade => -step * 1f,
                DirectorState.Relax => -step * 3f,
                _ => 0f
            },
            EmotionType.Fatigue => (CurrentState == DirectorState.Relax) ? -step * 2f : step * 0.5f,
            _ => 0f
        };
    }

    /// <summary>
    /// Gets the current difficulty multiplier based on the pacing state and intensity.
    /// </summary>
    /// <remarks>The multiplier reflects the current challenge level, adjusting dynamically according to the
    /// pacing state and relevant parameters such as intensity and elapsed time. Typical values range from 0.5 during
    /// relaxed states up to 1.3 at peak intensity.</remarks>
    public virtual float DifficultyMultiplier => CurrentState switch
    {
        DirectorState.Build => Mathf.Lerp(0.8f, 1.0f, CurrentIntensity / PeakThreshold),
        DirectorState.Peak => Mathf.Lerp(1.0f, 1.3f, timeInCurrentState / MaxPeakDuration),
        DirectorState.Fade => Mathf.Lerp(1.0f, 0.7f, Mathf.Saturate(timeInCurrentState / FadeBlendSeconds)),
        DirectorState.Relax => 0.5f,
        _ => 1.0f
    };

    /// <summary>
    /// Suggests whether to spawn enemies/events: never when <see cref="CanSpawnEncounter"/> says no, otherwise at random with <see cref="EncounterProbability"/>.
    /// </summary>
    public virtual bool ShouldSpawnEncounter() => CanSpawnEncounter() && RandomUtil.Random.NextFloat() < EncounterProbability();

    /// <summary>
    /// False when the player must be left alone: in Relax, at the start of a Peak, too tired or too frustrated.
    /// </summary>
    protected virtual bool CanSpawnEncounter()
    {
        if (CurrentState == DirectorState.Relax ||
            CurrentState == DirectorState.Peak && timeInCurrentState < 5f || 
            FatigueLevel > 85f) return false;

        return !HasPacingFrustration || PacingFrustration <= PacingSettings.SpawnFrustrationLimit;
    }

    /// <summary>
    /// Probability (0-1) of an encounter each time the game asks, when <see cref="CanSpawnEncounter"/> allows it.
    /// </summary>
    protected virtual float EncounterProbability()
    {
        // Probability based on intensity and time since last peak
        float probability = CurrentState switch
        {
            DirectorState.Build => Mathf.Saturate(CurrentIntensity / 100f),
            DirectorState.Peak => 0.3f,
            DirectorState.Fade => 0.1f,
            _ => 0f
        };

        // Increases probability if it has been a long time since the last peak
        if (timeSinceLastPeak > 60f) probability *= 1.5f;

        return probability;
    }

    /// <summary>
    /// Returns debug information
    /// </summary>
    public virtual string DebugInfo =>
       $"State: {CurrentState} | Intensity: {CurrentIntensity:F1} | " +
       $"Stress: {StressLevel:F1} | Fatigue: {FatigueLevel:F1} | " +
       $"Engagement: {EngagementLevel:F1} | Time in State: {timeInCurrentState:F1}s" +
       (Experience != null && Experience.IsActive
           ? $" | Frustration: {Experience.Current.Frustration:F1} | Gap: {Experience.Current.ChallengeGap:F1}" +
             (Experience.Current.SkillConfidence > 0f ? $" | Skill: {Experience.Current.Skill:F1} ({Experience.Current.SkillConfidence:F2})" : "")
           : _hasGroupFrustration ? $" | Frustration: {_groupFrustration:F1}" : "");

    /// <summary>
    /// Calculates the average intensity of events that occurred within the specified number of seconds before the current game time.
    /// </summary>
    /// <param name="seconds">The time window, in seconds, over which to calculate the average intensity. Must be greater than zero. The
    /// default is 30 seconds.</param>
    /// <returns>The average intensity of events within the specified time window. Returns 0 if there are no recorded events, or the current intensity if no events occurred within the time window.</returns>
    public float AverageIntensity(float seconds = 30f)
    {
        if (intensityHistory.Count == 0) return 0f;

        var cutOffTime = Time.GameTime - seconds;
        float sum = 0f;
        int count = 0;

        foreach (var evt in intensityHistory)
        {
            if (evt.Time < cutOffTime) continue;
            sum += evt.Intensity;
            count++;
        }

        return count == 0 ? CurrentIntensity : sum / count;
    }

    /// <summary>
    /// Gets a value indicating whether the current state meets the criteria for being considered "in flow".
    /// Always false without emotions: the engagement is not known.
    /// Without the Player Experience Model: engagement over 70, stress under 70 and fatigue under 60.
    /// With the model (once it has a snapshot) the PEM definition replaces it: engagement over 70, frustration under
    /// <see cref="ExperienceSettings.FlowFrustrationLimit"/> and a challenge gap within <see cref="ExperienceSettings.FlowBandWidth"/>;
    /// stress and fatigue no longer count here (they already shape the pacing).
    /// </summary>
    public virtual bool IsInFlowState
    {
        get
        {
            if (!UsesExperience) return EngagementLevel > 70f && StressLevel < 70f && FatigueLevel < 60f;

            var experience = Experience.Current;
            var settings = Experience.Settings;
            return EngagementLevel > 70f && experience.Frustration < settings.FlowFrustrationLimit &&
                   Mathf.Abs(experience.ChallengeGap) < settings.FlowBandWidth;
        }
    }

    /// <summary>
    /// The settings a custom Director adds, as a text (for example <c>$"{CalmSeconds}"</c>). When it changes, the saved holdouts of the rules that both the DDA
    /// and the Director run are discarded: they were measured with another Director. The type of the Director and the settings of <see cref="DDEE"/> already count.
    /// Write numbers with the invariant culture, or a save made on another system will not match.
    /// </summary>
    protected internal virtual string LearningFingerprint => "";

    /// <summary>
    /// Gets the current pacing statistics, including intensity, stress, fatigue, engagement, and flow state information.
    /// </summary>
    /// <remarks>The returned statistics provide a snapshot of the current pacing metrics, which can be used
    /// to monitor and analyze user performance or engagement over time. The values reflect the most recent state and
    /// are updated each time the property is accessed.</remarks>
    public DirectorStatistics Statistics => new DirectorStatistics
    {
        CurrentIntensity = CurrentIntensity,
        AverageIntensity30s = AverageIntensity(),
        StressLevel = StressLevel,
        FatigueLevel = FatigueLevel,
        EngagementLevel = EngagementLevel,
        CurrentState = CurrentState,
        TimeInCurrentState = timeInCurrentState,
        TimeSinceLastPeak = timeSinceLastPeak,
        IsInFlowState = IsInFlowState,
        EventCount = intensityHistory.Count,
        FrustrationLevel = Experience != null ? Experience.Current.Frustration : _groupFrustration,
        ChallengeGap = Experience != null ? Experience.Current.ChallengeGap : 0f
    };
}

/// <summary>
/// Intensity event for historical tracking
/// </summary>
public struct IntensityEvent
{
    public float Time;
    public float Intensity;
    public float Delta;
    public string Reason;
}

/// <summary>
/// Director statistics for analysis and debugging
/// </summary>
public struct DirectorStatistics
{
    public float CurrentIntensity;
    public float AverageIntensity30s;
    public float StressLevel;
    public float FatigueLevel;
    public float EngagementLevel;
    public DirectorState CurrentState;
    public float TimeInCurrentState;
    public float TimeSinceLastPeak;
    public bool IsInFlowState;
    public int EventCount;
    /// <summary> Frustration of the Player Experience Model (0-100). 0 with the model off. </summary>
    public float FrustrationLevel;
    /// <summary> Challenge gap of the Player Experience Model (-100..100): see <see cref="PlayerExperience.ChallengeGap"/>. 0 with the model off. </summary>
    public float ChallengeGap;
}
