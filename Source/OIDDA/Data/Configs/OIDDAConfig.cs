using System.Collections.Generic;
using System.Runtime.Serialization;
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
    /// When off (default) the Director follows <see cref="UseDDASmoothing"/>, as it always did.
    /// Turn it on to give the Director its own smoothing setting.
    /// </summary>
    [EditorDisplay("Director")]
    public bool OverrideDirectorSmoothing = false;
    /// <summary>
    /// Director smoothing, used only when <see cref="OverrideDirectorSmoothing"/> is on.
    /// </summary>
    [EditorDisplay("Director"), VisibleIf(nameof(OverrideDirectorSmoothing))]
    public bool UseDirectorSmoothing = true;
    /// <summary>
    /// Gets or sets a value indicating whether Director pacing is enabled.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Director")]
    public bool UseDirector = true;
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
