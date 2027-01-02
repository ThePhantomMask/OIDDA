using System.Collections.Generic;
using FlaxEngine;
using OIDDA.Data;

namespace OIDDA;

/// <summary>
/// OIDDA Config
/// </summary>
[Category(name: "OIDDA Data")]
public class OIDDAConfig
{
    public List<Metrics> Metrics = new();
    /// <summary>
    /// Every rule of the config, DDA and Director alike: the <see cref="Rule.Type"/> of each rule says which systems run it.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Rules")]
    public List<Rule> Rules = new();
    /// <summary>
    /// Gets or sets a value indicating whether DDA smoothing is enabled.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("DDA")]
    public bool UseDDASmoothing = true;
    /// <summary>
    /// Fuzzy logic for the DDA rules: near its thresholds a condition is met in part (<see cref="ConditionBase.Degree"/>, from 0 to 1, over the <c>FuzzyMargin</c> of its
    /// clauses), and the rule acts in proportion. The Director and the exceptions of the rules keep sharp conditions. Off by default: nothing changes without it.
    /// </summary>
    [EditorDisplay("DDA"), Tooltip("Near its thresholds a condition is met in part, and the DDA rule acts in proportion. It needs a FuzzyMargin in the clauses. The Director and the exceptions are not affected. Off by default.")]
    public bool UseFuzzyLogic = false;
    /// <summary>
    /// Turns on the Director (pacing and Director rules). The other settings of the Director are shown, and count, only while it is on.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Director"), Tooltip("Turns on the Director (pacing and Director rules). Its other settings count only while it is on.")]
    public bool UseDirector = true;
    /// <summary>
    /// Whether the changes of the Director rules are smoothed. It does not depend on <see cref="UseDDASmoothing"/>.
    /// </summary>
    [EditorDisplay("Director"), VisibleIf(nameof(UseDirector)), Tooltip("Whether the changes of the Director rules are smoothed. It does not depend on the DDA smoothing.")]
    public bool UseDirectorSmoothing = true;
    /// <summary>
    /// Optional. When off (default) the Director smooths at <see cref="SmoothingSpeed"/>, like the DDA.
    /// Turn it on to give the Director its own speed, <see cref="DirectorSmoothingSpeed"/>.
    /// </summary>
    [EditorDisplay("Director"), VisibleIf(nameof(hasDirectorSmoothing)), Tooltip("Gives the Director its own smoothing speed. Off: it uses SmoothingSpeed, like the DDA.")]
    public bool OverrideDirectorSmoothing = false;
    /// <summary>
    /// Smoothing speed of the Director, used only when <see cref="UseDirectorSmoothing"/> and <see cref="OverrideDirectorSmoothing"/> are on.
    /// </summary>
    [EditorDisplay("Director"), VisibleIf(nameof(hasDirectorSpeed)), Range(0, 1), Tooltip("Share of a change of the Director done in one second. 0: nothing changes. 1: all at once.")]
    public float DirectorSmoothingSpeed = 0.1f;
    /// <summary>
    /// Seconds between two evaluations of the Director (metrics, rules, pacing). It starts from the initial value of <see cref="OIDDASettings.UpdateInterval"/>,
    /// and then it is its own: changing one does not change the other. 0: at every frame. The timers and the smoothing always run at every frame.
    /// </summary>
    [EditorDisplay("Director"), VisibleIf(nameof(UseDirector)), Tooltip("Seconds between Director evaluations (metrics, rules, pacing). 0 = every frame.")]
    public float DirectorUpdateInterval = OIDDASettings.InitialUpdateInterval;
    [EditorOrder(2), EditorDisplay("Config"), Range(0, 1), Tooltip("Share of a change done in one second, when the smoothing is on. 0: nothing changes. 1: all at once.")]
    public float SmoothingSpeed = 0.1f;
    /// <summary>
    /// Turns on player profiling (play styles with score and confidence). Off by default: nothing changes without it.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Profiling")]
    public bool UseProfiling = false;
    /// <summary>
    /// Evidence for each play style: which game variable to read, how, and with what weight.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Profiling")]
    public List<ProfileRule> ProfileRules = new();
    [EditorDisplay("Profiling")]
    public PlayerProfilerSettings ProfileSettings = new();
    /// <summary>
    /// Turns on adaptive learning. It logs the DDA decisions and judges their outcome (read them with the ORS). It changes the rules only with
    /// <c>LearningSettings.ApplyLearning</c>, and skips some at random only with <c>LearningSettings.UseHoldouts</c>.
    /// Off by default: nothing runs and nothing changes without it.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Learning")]
    public bool UseAdaptiveLearning = false;
    [EditorDisplay("Learning")]
    public LearningSettings LearningSettings = new();
    /// <summary>
    /// Turns on the Player Experience Model: six separate dimensions (Difficulty, Performance, Stress, Engagement, Fatigue, Frustration)
    /// read with the ORS. With the Director on it changes the pacing: the stress follows the challenge gap, the engagement follows the flow,
    /// the frustration can send the Director to Relax, block Peak and new encounters, and <c>IsInFlowState</c> uses the PEM definition
    /// (engagement, frustration and challenge gap). The DDA rules read what <c>ExperienceSettings.DdaScoreSource</c> says. Off by default: nothing runs and nothing changes without it.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Experience")]
    [Tooltip("Turns on the Player Experience Model (six dimensions read with the ORS). With the Director on it changes stress, engagement, flow, " +
             "pacing transitions and encounters through the frustration and the challenge gap. The DDA rules read the score chosen by DdaScoreSource. Off by default.")]
    public bool UseExperienceModel = false;
    [EditorDisplay("Experience")]
    public ExperienceSettings ExperienceSettings = new();

    /// <summary>
    /// Turns on the forecasts: how likely each resource in <see cref="Forecasts"/> is to run out soon. Read them with the ORS, or in the rules
    /// through <see cref="ResourceForecast.OutputVariable"/>. Off by default: nothing runs and nothing changes without it.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Forecast")]
    public bool UseForecast = false;

    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Forecast")]
    public List<ResourceForecast> Forecasts = new();

    /// <summary>
    /// Each play segment (from <c>ORS.BeginAttempt</c> to <c>ORS.EndAttempt</c>) starts its forecasts from what was lost in the past ones of this level.
    /// Not the episodes of <c>LearningSettings.UseEpisodes</c>, which group decisions. Off by default: nothing changes without it.
    /// </summary>
    [EditorDisplay("Forecast")]
    [Tooltip("The forecasts of a fight start from what the player lost in the past ones of this level. It needs UseForecast, and a game that calls ORS.BeginAttempt and EndAttempt. Off by default.")]
    public bool UseSegmentHistory = false;

    [EditorDisplay("Forecast")]
    [Tooltip("How many past segments to keep (1-100). The recent ones count more.")]
    public int SegmentHistorySize = 10;

    [EditorDisplay("Forecast")]
    [Tooltip("How many seconds watched the history is worth at the start of a segment (at least 1). Higher: it counts for longer, also when the player has changed.")]
    public float SegmentPriorSeconds = 10f;

    [EditorDisplay("Forecast")]
    [Tooltip("A segment still open after this many seconds of game is closed and not kept: the game probably forgot to end an attempt. Set it over your longest fight. 0: never.")]
    public float SegmentMaxSeconds = 600f;

    /// <summary>
    /// The history counts less while the losses of the fight are far from those of the past ones, as when the player suddenly gets better or worse.
    /// It needs <see cref="UseSegmentHistory"/>. Off by default: nothing changes without it.
    /// </summary>
    [EditorDisplay("Forecast")]
    [Tooltip("The history counts less while what is lost in the fight is far from what was lost in the past ones: the player has changed. It needs UseSegmentHistory. Off by default.")]
    public bool UseAdaptiveSegmentHistory = false;

    private bool hasDirectorSmoothing => UseDirector && UseDirectorSmoothing;
    private bool hasDirectorSpeed => hasDirectorSmoothing && OverrideDirectorSmoothing;

    /// <summary> The smoothing speed the Director uses: its own with the override, otherwise the common one. </summary>
    internal float DirectorSpeedInUse => OverrideDirectorSmoothing ? DirectorSmoothingSpeed : SmoothingSpeed;

    /// <summary>
    /// True when at least one rule runs in <paramref name="system"/>.
    /// </summary>
    public bool HasRulesFor(RuleType system)
    {
        if (Rules == null) return false;

        foreach (var rule in Rules)
            if (rule != null && rule.RunsIn(system)) return true;

        return false;
    }
    
    public static implicit operator bool(OIDDAConfig config)
    {
        return config is not null;
    }
}
