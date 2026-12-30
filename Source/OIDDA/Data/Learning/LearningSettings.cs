using FlaxEngine;
using OIDDA.Data;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Tuning of the adaptive learning. Every field has a default, so a config saved without them keeps working.
/// </summary>
public class LearningSettings
{
    [Tooltip("How many of the latest DDA decisions (and their verdicts) are kept. One entry for each rule that fired. The oldest are dropped.")]
    [Range(1, 1000)]
    public int DecisionLogSize = DecisionLog.DefaultCapacity;

    [Tooltip("Seconds a decision is watched before it is judged. A newer decision cuts the window short: its verdict then counts less.")]
    [Range(5, 300)]
    public float OutcomeWindowSeconds = 30f;

    [Tooltip("Change of the base score (0-1) under which the situation counts as unchanged.")]
    [Range(0.001f, 1f)]
    public float OutcomeMinChange = 0.05f;

    [Tooltip("Change of the base score (0-1) that counts as a complete success. Never under the minimum change.")]
    [Range(0.01f, 1f)]
    public float OutcomeFullChange = 0.25f;

    [Tooltip("Lets the verdicts change how the rules act: stronger when a rule is ineffective, weaker when it is counterproductive, and less often when it keeps failing. " +
             "Off: the decisions are only logged and judged. Needs UseAdaptiveLearning.")]
    public bool ApplyLearning = false;

    [Tooltip("Weight of verdicts a situation needs before a rule can act stronger (a counterproductive rule acts weaker at once).")]
    [Range(0, 50)]
    public int MinSamples = 3;

    [Tooltip("Weakest a rule can act, as a multiple of its normal strength.")]
    [Range(0.01f, 1f)]
    public float MinStrength = 0.25f;

    [Tooltip("Strongest a rule can act, as a multiple of its normal strength. Pushes the value past what the rule computes.")]
    [Range(1f, 5f)]
    public float MaxStrength = 2f;

    [Tooltip("The strength is multiplied by this after an ineffective verdict.")]
    [Range(1.01f, 3f)]
    public float EscalationFactor = 1.5f;

    [Tooltip("The strength is multiplied by this after a counterproductive verdict.")]
    [Range(0.01f, 0.99f)]
    public float RetreatFactor = 0.5f;

    [Tooltip("Longest cooldown of a rule that keeps failing, as a multiple of the normal one. 1: it never fires less often.")]
    [Range(1f, 20f)]
    public float MaxCooldownFactor = 4f;

    [Tooltip("Seconds after which what was learned counts half. 0: it never fades.")]
    [Range(0f, 7200f)]
    public float HalfLifeSeconds = 600f;

    [Tooltip("When one counterproductive verdict may change the strategy of a rule alone, without a second independent verdict. " +
             "Standard (default): confidence of at least 0.8, cleanliness 1 and at least half of the credit. " +
             "Conservative: never alone (more prudent, reacts later: a harmful rule can take minutes longer to be weakened). " +
             "ControlsRequired: as Standard but only when the baseline comes from controls (same as Conservative where there are none, for instance with attribution off). " +
             "HighConfidenceException: as Standard with the confidence of ExceptionConfidence.")]
    public CounterproductivePolicy CounterproductivePolicy = CounterproductivePolicy.Standard;

    [Tooltip("Confidence a counterproductive verdict needs to change the strategy alone with HighConfidenceException (cleanliness 1 and half of the credit are still needed). " +
             "Only HighConfidenceException uses it. 0.8 is the same as Standard; lower values accept less evidence. Kept between 0.5 and 1.")]
    [Range(AdaptiveLearner.MinExceptionConfidence, 1f)]
    public float ExceptionConfidence = AdaptiveLearner.DefaultExceptionConfidence;

    [Tooltip("Judges a decision against what the score would have done without it (its trend and the typical level of the Director state), " +
             "not only against the score at the decision. Off: the score before and after, as it was.")]
    public bool UseAttribution = true;

    [Tooltip("Seconds before a decision that describe the moment before it (mean, slope and noise of the score). Few seconds mean few samples: noisy.")]
    [Range(2, 120)]
    public float PreWindowSeconds = 5f;

    [Tooltip("An effect counts only beyond this many standard deviations of its uncertainty (never under the minimum change).")]
    [Range(0f, 5f)]
    public float NoiseSigma = 1.5f;

    [Tooltip("About how many seconds the trend the score already had are allowed to continue. 0 (default): the trend is ignored. A bet: a score that was rising when the rule fired may keep rising, or may not.")]
    [Range(0f, 60f)]
    public float TrendHorizonSeconds = 0f;

    [Tooltip("Time constant, in seconds, of the score going back to the typical level of the Director state. 0 (default): it is ignored. A bet: it decides how much of a recovery counts as natural, and too short a value hides the effect of rules that work.")]
    [Range(0f, 600f)]
    public float ReversionSeconds = 0f;

    [Tooltip("Half-life, in seconds, of what the baseline remembers: the typical level of a Director state and the controls.")]
    [Range(10f, 7200f)]
    public float LevelHalfLifeSeconds = 600f;

    [Tooltip("Under this cleanliness (0 to 1) a decision is not judged: other decisions were still working in the moment before it or in the second half of its window, " +
             "so what it caused cannot be told. Nothing is learned from it. 0: always judged, with less confidence. With rules firing more often than the window is long, most decisions overlap.")]
    [Range(0f, 1f)]
    public float MinCleanliness = 0.5f;

    [Tooltip("Controls: stretches of time with no decision, started in a situation like the one of a decision (same Director state, same side of the band, " +
             "score rising, flat or falling), show what the score does by itself. A decision is then judged against them once there are this many. " +
             "0: controls are not used. They need stretches with no decision for twice the window, so rules that fire often have none.")]
    [Range(0, 50)]
    public int MinControls = 5;

    [Tooltip("Judges decisions of the same direction that come close together as one episode, one intervention, and shares its verdict between the rules that fired in it " +
             "(in proportion to how many times each fired). Needs UseAttribution. Off: every decision is judged on its own, and rules that fire more often than the window is long are mostly not judged at all.")]
    public bool UseEpisodes = false;

    [Tooltip("Seconds between two decisions of the same episode at most. 0: one observation window.")]
    [Range(0f, 300f)]
    public float EpisodeGapSeconds = 0f;

    [Tooltip("Seconds an episode can last before it is judged and a continuation starts. A continuation is only described, never learned from. 0: three observation windows.")]
    [Range(0f, 900f)]
    public float MaxEpisodeSeconds = 0f;

    [Tooltip("Holdouts: now and then a DDA rule that is about to fire is skipped at random, to measure what it really does against what the score does by itself. " +
             "It also tells apart rules that always fire together. Read the effects with ORS.GetHoldoutEffects. Needs UseAdaptiveLearning; " +
             "rules that make the game easier are held out only with UseExperienceModel on (it measures the frustration). Off by default: nothing changes.")]
    public bool UseHoldouts = false;

    [Tooltip("Probability that a rule about to fire is held out, for one observation window. Higher: the effects are known sooner, but the player goes without the rules more often.")]
    [Range(0f, HoldoutExperiment.MaxProbability)]
    public float HoldoutProbability = 0.1f;

    [Tooltip("Seed of the draws. The same seed and the same game give the same holdouts (for tests). 0 (default): different every time.")]
    public int HoldoutSeed = 0;

    [Tooltip("Safety: over this frustration (0-100) a rule that makes the game easier is never held out, and a holdout already started is interrupted. " +
             "An interrupted holdout still counts as one, so the comparison stays fair (the effect only looks smaller).")]
    [Range(0f, 100f)]
    public float HoldoutMaxFrustration = 50f;

    [Tooltip("Cases, both applied and held out, that a rule needs in a situation before its effect is stated. Fewer: the effect is declared not sufficient.")]
    [Range(2, 100)]
    public int MinHoldoutCases = 8;

    [Tooltip("Saved sessions (ORS.ExportLearningState, ImportLearningState): days of real time after which the cases of a session count half. 0: they never fade.")]
    [Range(0f, 3650f)]
    public float SessionHalfLifeDays = 30f;

    [Tooltip("Most sessions kept in a saved state. The oldest are dropped.")]
    [Range(1, 200)]
    public int MaxSavedSessions = 20;

    [Tooltip("Optional. Game variables that tell if a decision helped (deaths per minute, time alive...), besides the score. Numbers, bool and vectors only.")]
    public List<OutcomeVariable> OutcomeVariables = new();
}

/// <summary>
/// A game variable used to judge a decision, besides the overall score of the metrics.
/// </summary>
public class OutcomeVariable
{
    [Tooltip("Name of the game variable, as sent through the ORS.")]
    public string VariableName;

    [Tooltip("Which way is better for the player.")]
    public OutcomeDirection Direction = OutcomeDirection.HigherIsBetter;

    [Range(0, 1), Tooltip("How much it counts against the score, which counts 1.")]
    public float Weight = 0.5f;
}
