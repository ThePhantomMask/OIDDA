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
