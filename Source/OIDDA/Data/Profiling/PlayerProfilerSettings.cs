using FlaxEngine;

namespace OIDDA;

/// <summary>
/// Tuning of the <see cref="PlayerProfiler"/>. Every field has a default, so a config saved without them keeps working.
/// </summary>
public class PlayerProfilerSettings
{
    [Tooltip("Seconds between two profile updates (0 = every frame).")]
    public float UpdateInterval = 1f;

    [Tooltip("Seconds a style score takes to cover half the distance to a new reading (0 = no smoothing).")]
    public float HalfLifeSeconds = 120f;

    [Tooltip("Seconds over which a RatePerMinute rule measures a counter.")]
    public float RateWindowSeconds = 10f;

    [Tooltip("Seconds of data a style needs before its confidence can reach 1.")]
    public float MinObservationSeconds = 60f;

    [Range(0, 1), Tooltip("Score a style needs to count as the player's style.")]
    public float StyleThreshold = 0.6f;

    [Range(0, 1), Tooltip("Confidence a style needs to count as the player's style.")]
    public float ConfidenceThreshold = 0.5f;

    [Tooltip("Seconds over which Adaptive counts changes of the leading style.")]
    public float AdaptiveWindowSeconds = 300f;

    [Tooltip("Changes of the leading style inside the window that give Adaptive a score of 1.")]
    public int AdaptiveFullSwitches = 4;

    [Tooltip("Adds the difficulty score of the metrics, and the Director stress and fatigue, as evidence for Struggling.")]
    public bool UseDirectorSignalsForStruggling = false;

    [VisibleIf(nameof(UseDirectorSignalsForStruggling)), Range(0, 1)]
    [Tooltip("With the Player Experience Model on: weight of the Performance (100 - performance) as Struggling evidence. It replaces the overall score, " +
             "from which the estimated Performance already comes.")]
    public float PerformanceSignalWeight = 0.4f;

    [VisibleIf(nameof(UseDirectorSignalsForStruggling)), Range(0, 1)]
    [Tooltip("With the Player Experience Model on: weight of the Frustration as Struggling evidence.")]
    public float FrustrationSignalWeight = 0.4f;
}
