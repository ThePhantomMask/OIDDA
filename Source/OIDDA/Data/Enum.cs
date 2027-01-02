using System;

namespace OIDDA.Data;

public enum GlobalType
{
    Single,
    Multiple
}

[Flags]
public enum RuleType
{
    None = 0,
    DDA = 1 << 0,
    Director = 1 << 1,
    All = DDA | Director
}

#region Profiling enums

/// <summary>
/// Play styles recognised by the <see cref="OIDDA.PlayerProfiler"/>. A player can match several of them at the same time.
/// </summary>
public enum PlayerStyle
{
    /// <summary> Attacks often and takes risks. </summary>
    Aggressive,
    /// <summary> Avoids fights and protects resources. </summary>
    Defensive,
    /// <summary> Tries to finish quickly. </summary>
    Speedrunner,
    /// <summary> Plans and optimises actions. </summary>
    Strategic,
    /// <summary> Explores and looks for content. </summary>
    Exploratory,
    /// <summary> Has trouble getting through the challenges. </summary>
    Struggling,
    /// <summary> Changes strategy with the situation. Derived: it has no rules of its own. </summary>
    Adaptive
}

/// <summary>
/// How a <see cref="OIDDA.ProfileRule"/> reads its variable.
/// </summary>
public enum ProfileReadMode
{
    /// <summary> The current value. </summary>
    Value,
    /// <summary> Change per minute of a growing counter (kills, shots, items...). </summary>
    RatePerMinute,
    /// <summary> The variable divided by a second variable. </summary>
    Ratio
}

#endregion

#region Adaptive Learning enums

/// <summary>
/// Which way a decision pushed the difficulty, judged by the score the rules saw when they fired.
/// </summary>
public enum DecisionDirection
{
    /// <summary> The score was over the difficult threshold: the rule made the game easier. </summary>
    Easier,
    /// <summary> The score was under the easy threshold: the rule made the game harder. </summary>
    Harder,
    /// <summary> The score was in the balanced band (only possible for rules that ignore the score filter). </summary>
    Neutral
}

/// <summary>
/// What a decision turned out to cause, once its observation window is over.
/// </summary>
public enum DecisionOutcome
{
    /// <summary> The situation improved: the score moved towards the balanced band, or the outcome variables got better. </summary>
    Effective,
    /// <summary> Nothing changed and nothing needed to: the score is in the balanced band. </summary>
    Neutral,
    /// <summary> Nothing changed and the problem is still there: the score is still outside the balanced band. </summary>
    Ineffective,
    /// <summary> The situation got worse, or the score crossed over to the opposite side of the balanced band. </summary>
    Counterproductive,
    /// <summary> Other decisions overlap this one too much to tell what it caused: nothing is learned from it. </summary>
    Inconclusive
}

/// <summary>
/// Why a verdict is not <see cref="DecisionEvaluation.IsActionable"/>: it may be reported and logged, but it cannot change a strategy.
/// A verdict can have several reasons.
/// </summary>
[System.Flags]
public enum NotActionableReason
{
    None = 0,
    /// <summary> No measurement of what the score did (see <see cref="MeasurementStatus"/>). </summary>
    NotMeasured = 1,
    /// <summary> The outcome is <see cref="DecisionOutcome.Inconclusive"/>. </summary>
    Inconclusive = 2,
    /// <summary> An episode too long to be compared with what the score does by itself (<see cref="AttributionConfounds.HorizonMismatch"/>). </summary>
    HorizonMismatch = 4,
    /// <summary> A continuation of an episode that reached its maximum length: it describes, it does not judge. </summary>
    Continuation = 8,
    /// <summary> Decisions of earlier cycles were still working in the moment before this one (the baseline is not clean). </summary>
    ContaminatedBaseline = 16,
    /// <summary> Cleanliness under the minimum of the attribution options. </summary>
    LowCleanliness = 32,
    /// <summary> Fewer than <c>MinBaselineSamples</c> samples before the decision. </summary>
    ThinBaseline = 64,
    /// <summary> Confidence under <c>MinActionableConfidence</c>. </summary>
    LowConfidence = 128,
    /// <summary> The rule's share of the episode's credit is under <c>MinActionableShare</c>. </summary>
    LowShare = 256,
    /// <summary> The rule's activations in the episode were not all in the Director state of its first one. </summary>
    MixedState = 512,
    /// <summary> It would be Effective, but the expectation did not come from controls: what the score does by itself was guessed, not observed. </summary>
    NoControls = 1024
}

/// <summary>
/// Whether a verdict holds a measurement of what the score did.
/// </summary>
public enum MeasurementStatus
{
    /// <summary> Enough of the window was seen: the numbers describing what the score did are measurements. </summary>
    Valid,
    /// <summary> Some samples were seen, too few or too sparse to measure anything. What they said is only in the <c>Diagnostic*</c> fields. </summary>
    Insufficient,
    /// <summary> Nothing was seen (no sample in the window, or the observation was interrupted). There are no numbers. </summary>
    None
}

/// <summary>
/// Things other than the decision that may have moved the score, found while it was being watched.
/// </summary>
[System.Flags]
public enum AttributionConfounds
{
    None = 0,
    /// <summary> The Director changed state after the decision. </summary>
    DirectorStateChanged = 1,
    /// <summary> The style the profiling found for the player changed after the decision. </summary>
    StyleChanged = 2,
    /// <summary> An earlier decision was still working during the second half of the window. </summary>
    OverlappingDecision = 4,
    /// <summary> An earlier decision was still working in the moment before this decision, so the baseline is not clean. </summary>
    ContaminatedBaseline = 8,
    /// <summary> Other rules fired in the same cycle: their effects cannot be told apart. </summary>
    SimultaneousRules = 16,
    /// <summary>
    /// The episode lasted longer than the controls (which are one window long), or was cut at its maximum: what the score would have done by itself over
    /// that time is not known, so a recovery cannot be told from an effect. Such a verdict can say the rules did not help or made things worse, never that they worked.
    /// </summary>
    HorizonMismatch = 32,
    /// <summary> The episode goes on from one that reached its maximum length: the earlier part already worked on the score, so it is described and not judged. </summary>
    ContinuedEpisode = 64,
    /// <summary>
    /// Too few samples of the score where the verdict needed them (fewer than three, or under half of those expected in the time judged), or a verdict cut short that
    /// watched less than the minimum: nothing is concluded from it.
    /// </summary>
    InsufficientData = 128,
    /// <summary> The configuration was applied again, or the learning was reset, while the episode (or decision) was being watched: nothing was judged. </summary>
    Interrupted = 256,
    /// <summary> Fewer than three samples describe the moment before the decision: the baseline is too thin to rest a verdict on. </summary>
    ThinBaseline = 512
}

/// <summary>
/// Which way an outcome variable has to move to count as an improvement.
/// </summary>
public enum OutcomeDirection
{
    /// <summary> A higher value is better (for example score, time alive). </summary>
    HigherIsBetter,
    /// <summary> A lower value is better (for example deaths per minute, retries). </summary>
    LowerIsBetter
}

/// <summary>
/// A change of strategy the learning made for a rule, after a verdict.
/// </summary>
public enum StrategyChange
{
    None,
    /// <summary> The rule will act stronger: it was ineffective. </summary>
    Escalated,
    /// <summary> The rule will act weaker: it was counterproductive. </summary>
    Retreated,
    /// <summary> Trust in the rule went low: it will fire less often, only to check it again now and then. </summary>
    LowTrust,
    /// <summary> An effective verdict brought a rule with low trust back to normal. </summary>
    Recovered
}

/// <summary>
/// When a single counterproductive verdict may change the strategy of a rule without a second, independent one (step S3).
/// Every mode keeps the other rules of the learning: only actionable verdicts count, 60 seconds between changes, late verdicts are ignored.
/// A verdict that is not measured or not actionable is never strong, whatever the mode.
/// </summary>
public enum CounterproductivePolicy
{
    /// <summary>
    /// The default, and exactly what step S3 delivered: a verdict with confidence of at least 0.8, cleanliness 1 and at least half of the credit changes the strategy alone.
    /// The value of <see cref="LearningSettings.ExceptionConfidence"/> is not used.
    /// </summary>
    Standard = 0,
    /// <summary> No exception: a counterproductive verdict needs a second independent verdict, like every other. More prudent, but it reacts later than <see cref="Standard"/>. </summary>
    Conservative = 1,
    /// <summary>
    /// As <see cref="Standard"/> (confidence 0.8, cleanliness 1, half of the credit), but only when the baseline of the verdict comes from controls.
    /// Without controls (attribution off, <c>MinControls</c> 0, rules that never stop firing) it acts as <see cref="Conservative"/>.
    /// </summary>
    ControlsRequired = 2,
    /// <summary>
    /// As <see cref="Standard"/>, but with the confidence of <see cref="LearningSettings.ExceptionConfidence"/> (0.9 by default) instead of 0.8.
    /// With the value 0.8 it is the same as <see cref="Standard"/>; below 0.8 it reacts to less evidence than <see cref="Standard"/> does.
    /// </summary>
    HighConfidenceException = 3
}

/// <summary>
/// What the change expected without a decision was worked out from.
/// </summary>
public enum BaselineSource
{
    /// <summary> No baseline: the score at the decision was compared with the score after it, as is. </summary>
    None,
    /// <summary> The score expected without the decision is the score before it (the line through the window before the decision, taken at the decision). </summary>
    PreWindowOnly,
    /// <summary> That, plus the trend the score already had in the moment before the decision, damped. </summary>
    TrendOnly,
    /// <summary> That trend, and the score going back towards the typical level of the Director state. </summary>
    TrendAndLevel,
    /// <summary> What the score did by itself over stretches of time that started like this one but had no decision (controls). </summary>
    Controls,
    /// <summary> What the score did in the same situation when chance decided to skip this very rule (holdouts, see <see cref="OIDDA.HoldoutExperiment"/>). Used before the controls. </summary>
    Holdout
}

/// <summary> What became of a case of the holdout experiment. </summary>
public enum HoldoutCaseStatus
{
    /// <summary> Its window is not over yet. </summary>
    Watching,
    /// <summary> Measured: it counts in the effect of its rule. </summary>
    Measured,
    /// <summary> Too few samples of the score in its window: it does not count. </summary>
    Missing
}

#endregion

#region DDA enums

public enum ComparisonOperator
{
    Greater,          // >
    Less,             // 
    GreaterOrEqual,   // >=
    LessOrEqual,      // <=
    Equal,            // ==
    NotEqual,         // !=
    Contains
}

/// <summary>
/// Specifies the types of adjustment operations that can be applied to a value, such as addition, subtraction, multiplication, division, assignment, toggling a boolean, or appending a string.
/// </summary>
public enum AdjustmentOperator
{
    /// <summary>
    /// Adds two values.
    /// </summary>
    Add,
    /// <summary>
    /// Subtracts one number from another.
    /// </summary>
    Subtract,
    /// <summary>
    /// Calculates the product of two values.
    /// </summary>
    Multiply,
    /// <summary>
    /// Divides two values.
    /// </summary>
    Divide,
    /// <summary>
    /// Sets the new value
    /// </summary>
    Set,
    /// <summary>
    /// Only for the Bool type value
    /// </summary>
    Toggle,
    /// <summary>
    /// Only for the String type value
    /// </summary>
    Append
}

/// <summary>
/// Specifies the contexts in which a rule can be applied during evaluation.
/// </summary>
public enum RuleApplicationContext
{
    /// <summary>
    /// When the rule is always applied
    /// </summary>
    Always,
    /// <summary>
    /// When the rule is applied when the game is hard
    /// </summary>
    WhenTooDifficult,
    /// <summary>
    /// When the rule is applied when the game is easy
    /// </summary>
    WhenTooEasy,
    /// <summary>
    /// When the rule is applied when the game is balanced
    /// </summary>
    WhenBalanced,
    /// <summary>
    /// When the rule is applied when didn't none context
    /// </summary>
    None
}

public enum ExceptionType
{
    Tutorial,
    BossFight,
    FinalLevel,
    DirectorOverride,
    StoryMoment,
    Custom
}

public enum MetricState
{
    Good,
    Normal,
    Warning,
    Critical
}

public enum DifficultyState
{
    TooEasy,
    Balanced,
    TooDifficult
}

public enum ORSType
{
    ReceiverSender,
    Receiver,
    Sender
}

public enum ORSStatus
{
    Disconnected,
    Connected,
}

public static class ORSTypeExtensions
{
    public static bool CanReceive(this ORSType type) => type is ORSType.ReceiverSender or ORSType.Receiver;

    public static bool CanSend(this ORSType type) => type is ORSType.ReceiverSender or ORSType.Sender;
}

#endregion

#region Group enums

/// <summary>
/// How the values of the individual players are combined into one value for the group.
/// </summary>
public enum GroupAggregation
{
    /// <summary> Plain average of every player. </summary>
    Average,
    /// <summary> The highest value: the group follows its most affected player. </summary>
    Max,
    /// <summary> Average weighted by each player's group weight (<see cref="OIDDAContext.GroupWeight"/>). </summary>
    Weighted,
    /// <summary> A percentile of the players' values (see <see cref="OIDDAGroupConfig.Percentile"/>). </summary>
    Percentile
}

#endregion

#region Director enums

public enum DirectorState
{
    /// <summary> Tension build-up </summary>
    Build,
    /// <summary> Peak intensity </summary>
    Peak,
    /// <summary> Tension decrease </summary>
    Fade,
    /// <summary> Recovery/rest </summary>
    Relax
}

public enum EmotionType
{
    Stress,
    Fatigue
}

#endregion

#region Player Experience Model enums

/// <summary>
/// Dimensions of the Player Experience Model, and what a metric measures (<see cref="OIDDA.Metrics.Dimension"/>).
/// Each dimension is 0-100: <see cref="Performance"/> 100 = the player does very well, the others 100 = as high as it gets.
/// </summary>
public enum ExperienceDimension
{
    /// <summary> Not a dimension of the model: the metric feeds the overall score, as metrics always did. </summary>
    Overall,
    /// <summary> How hard the game pushes, whatever the player does (enemies, damage, spawn rate). </summary>
    Difficulty,
    /// <summary> How well the player does (accuracy, health kept, time). 100 = very well. </summary>
    Performance,
    /// <summary> Short-term tension. </summary>
    Stress,
    /// <summary> Involvement: high in flow, low when bored. </summary>
    Engagement,
    /// <summary> Accumulated tiredness. </summary>
    Fatigue,
    /// <summary> Negative feeling that builds up with failure: rises slowly and falls slowly. </summary>
    Frustration
}

/// <summary> Which score the DDA rules read while the Player Experience Model is on. </summary>
public enum DdaScoreSource
{
    /// <summary> The adjustment need N built from the model (gap, frustration, stress, boredom), trusted as much as its data. </summary>
    Model,
    /// <summary> The overall score of the metrics, as without the model. </summary>
    Overall
}

#endregion

#region Saved profile

/// <summary> What is known about where the values of a player, or of a saved profile, come from. Written to disk: never renumber. The later one is the less known. </summary>
public enum OIDDAProfileOrigin : byte
{
    /// <summary> No value that a client only said has ever been used. </summary>
    Clean = 0,

    /// <summary> There were some, or it was not known: what could be told apart was taken out. What the code of the game computed from them meanwhile cannot be seen. </summary>
    Cleaned = 1,

    /// <summary> Values that a client said, and nobody verified, have been used: by the rules and the Director too. </summary>
    Unverified = 2,

    /// <summary> The profile was written before OIDDA kept its origin. </summary>
    Unknown = 3
}

/// <summary> What came of putting a saved profile back into a player. </summary>
public enum ProfileRestoreResult
{
    /// <summary> It was applied. </summary>
    Restored,

    /// <summary> The block is not a valid profile of this version. Nothing was written. </summary>
    Invalid,

    /// <summary> There is no player, or its values are not there (the asset was unloaded). Nothing was written. </summary>
    NoPlayer,

    /// <summary> The profile adds variables, and the store cannot take a variable away if something goes wrong (see <see cref="IRemovableValueStore"/>). Nothing was written. </summary>
    NotSupported,

    /// <summary> Something failed, and the player is exactly as it was before. </summary>
    RolledBack,

    /// <summary> Something failed, and the store did not take all of the old values back: the player has some values of the profile. It is an error in the log. </summary>
    RollbackFailed
}

#endregion
