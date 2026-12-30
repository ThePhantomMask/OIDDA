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

    [Tooltip("Challenge gap (difficulty minus performance) at which the flow, and with it the engagement target, drops to 0. IsInFlowState also needs the gap within it.")]
    [Range(1f, 100f)]
    public float FlowBandWidth = 40f;

    [Tooltip("How much the flow drops when challenge and skill are both low (an easy game for a beginner is balanced, but may be dull). 0: only the gap counts, as before. " +
             "It works as much as the skill estimate can be trusted, so it needs UseSkillEstimate, reported attempts and a measured Difficulty. " +
             "With it a player of low skill is seldom in flow, even when enjoying the game.")]
    [Range(0f, 1f)]
    public float FlowLevelWeight = 0f;

    [Tooltip("Mean of challenge and skill (0-100) under which the flow starts to drop. Only used with FlowLevelWeight over 0.")]
    [Range(1f, 100f)]
    public float FlowLevelReference = 50f;

    [Tooltip("IsInFlowState is true only while the frustration is under this value.")]
    [Range(0f, 100f)]
    public float FlowFrustrationLimit = 50f;

    [Tooltip("Points added to the engagement target while the Director intensity is over 70 (action keeps the player involved).")]
    [Range(0f, 100f)]
    public float EngagementIntensityBonus = 15f;

    [Tooltip("How fast the Director engagement moves toward its target, per second (time constant 1/rate).")]
    [Range(0.01f, 10f)]
    public float EngagementResponseRate = 1f;

    [Tooltip("The Director goes from Build to Peak only while the frustration is under this value.")]
    [Range(0f, 100f)]
    public float PeakFrustrationLimit = 60f;

    [Tooltip("Over this frustration the Director goes from Build to Relax, before any other change (safety first).")]
    [Range(0f, 100f)]
    public float RelaxFrustrationThreshold = 70f;

    [Tooltip("The Director leaves Relax normally only while the frustration is under this value. " +
             "The forced exit after twice MinRelaxDuration also needs it under PeakFrustrationLimit, so a frustrated player is not sent back to Build. " +
             "Safety lock, with no time limit: Relax lasts while the frustration stays at or over that limit. Without new failure the frustration recovers by itself; " +
             "with failure faster than the recovery (defaults: performance under 35.5, a ReportFailure more often than every 17.8 s, or a measured Frustration metric " +
             "that stays high) Relax can last indefinitely. FrustrationRecoveryRate = 0 can make it permanent.")]
    [Range(0f, 100f)]
    public float RelaxExitFrustration = 40f;

    [Tooltip("Over this frustration the Director suggests no new encounter.")]
    [Range(0f, 100f)]
    public float SpawnFrustrationLimit = 85f;

    [Tooltip("Score the DDA rules read while the model is on. Model: the adjustment need N (0 = make it harder, 1 = make it easier), " +
             "pulled back toward the overall score as much as its data are uncertain. Overall: the overall score, as without the model.")]
    public OIDDA.Data.DdaScoreSource DdaScoreSource = OIDDA.Data.DdaScoreSource.Model;

    [Tooltip("Weight in N of the challenge gap, read as clamp(gap / 50, -1, 1): with nothing measured it is the overall score's own pull.")]
    [Range(0f, 5f)]
    public float GapWeight = 1f;

    [Tooltip("Weight in N of the frustration (0-100 read as 0-1): it always pushes toward easier.")]
    [Range(0f, 5f)]
    public float FrustrationWeight = 0.5f;

    [Tooltip("Weight in N of the stress over 70 (70-100 read as 0-1): it pushes toward easier.")]
    [Range(0f, 5f)]
    public float StressWeight = 0.25f;

    [Tooltip("Weight in N of the boredom, max(0, -gap / 100) x (1 - engagement / 100): it pushes toward harder.")]
    [Range(0f, 5f)]
    public float BoredomWeight = 0.5f;

    [Tooltip("Estimates the skill of the player from the attempts the game reports (ORS.ReportAttempt, or BeginAttempt and EndAttempt), and uses Difficulty - Skill " +
             "as the challenge gap instead of Difficulty - Performance, as much as the estimate can be trusted. Needs a measured Difficulty (a metric with that Dimension) " +
             "and both won and lost attempts. Off by default: nothing changes.")]
    public bool UseSkillEstimate = false;

    [Tooltip("Points of difficulty (0-100) that make one logit of the skill model. 15: a challenge 15 points under the skill is won 73% of the times, one 15 points over it 27%. " +
             "Smaller: the outcome depends more sharply on the difficulty.")]
    [Range(1f, 100f)]
    public float SkillScale = 15f;

    [Tooltip("Uncertainty of the skill before any attempt, in points (one standard deviation). Larger: the first attempts move the estimate more.")]
    [Range(1f, 50f)]
    public float SkillInitialUncertainty = 25f;

    [Tooltip("Uncertainty of the skill gained in one minute of game, in points (n minutes give the square root of n times this). " +
             "Larger: the estimate follows a player who changes sooner, and is noisier. 0: it only shrinks.")]
    [Range(0f, 20f)]
    public float SkillUncertaintyGrowth = 3f;

    [Tooltip("Uncertainty of the skill gained in one day of real time between two sessions, in points (n days give the square root of n times this). " +
             "Only used by ORS.ImportLearningState. 0: a break changes nothing.")]
    [Range(0f, 50f)]
    public float SkillUncertaintyGrowthPerDay = 5f;
}
