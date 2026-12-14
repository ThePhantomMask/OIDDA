using FlaxEngine;

namespace OIDDA;

/// <summary>
/// Tuning of the Player Experience Model. Every field has a default, so a config saved without them keeps working.
/// </summary>
public class ExperienceSettings
{
    [Tooltip("Seconds between two updates of the model. The game variables are read once per update (they can be a copy), " +
             "and every rate and smoothing uses the real time elapsed, so the result does not depend on this value or on the frame rate. 0 = every frame.")]
    [Range(0f, 2f)]
    public float UpdateInterval = 0.1f;

    [Tooltip("Share of a measured dimension (its metrics) against its estimate when both exist. Each side also counts as much as it is trusted (its confidence).")]
    [Range(0f, 1f)]
    public float MeasuredWeight = 0.7f;

    [Tooltip("Seconds of smoothing of the measured Difficulty (exponential moving average). 0 = no smoothing.")]
    [Range(0f, 30f)]
    public float DifficultySmoothingSeconds = 2f;

    [Tooltip("Seconds of smoothing of the measured Performance (exponential moving average). 0 = no smoothing.")]
    [Range(0f, 60f)]
    public float PerformanceSmoothingSeconds = 5f;

    [Tooltip("Performance (0-100) under which frustration builds up. Above it the player is succeeding and frustration recovers at full rate.")]
    [Range(1f, 100f)]
    public float FrustrationPerformanceThreshold = 40f;

    [Tooltip("Frustration gained per second when the performance is 0 (less the closer it is to the threshold).")]
    [Range(0f, 50f)]
    public float FrustrationRiseRate = 4f;

    [Tooltip("Frustration lost per second while the performance is over the threshold (30% of it otherwise, or while the performance is unknown).")]
    [Range(0f, 50f)]
    public float FrustrationRecoveryRate = 1.5f;

    [Tooltip("Frustration added by each ORS.ReportFailure.")]
    [Range(0f, 100f)]
    public float FrustrationPerFailure = 8f;

    [Tooltip("Frustration removed by each ORS.ReportSuccess.")]
    [Range(0f, 100f)]
    public float FrustrationPerSuccess = 5f;
}
