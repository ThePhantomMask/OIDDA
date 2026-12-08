using FlaxEngine;

namespace OIDDA;

/// <summary>
/// Tuning of the adaptive learning. Every field has a default, so a config saved without them keeps working.
/// </summary>
public class LearningSettings
{
    [Tooltip("How many of the latest DDA decisions are kept (one entry for each rule that fired). The oldest are dropped.")]
    [Range(1, 1000)]
    public int DecisionLogSize = DecisionLog.DefaultCapacity;
}
