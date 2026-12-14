using FlaxEngine;
using OIDDA.Data;

namespace OIDDA;

/// <summary>
/// OIDDA Metrics
/// </summary>
[Category(name: "OIDDA Data")]
public class Metrics : MetricBase
{
    private bool isExperienceMetric => Dimension != ExperienceDimension.Overall;

    /// <summary>
    /// What this metric measures. <see cref="ExperienceDimension.Overall"/> (default): the overall score, as always.
    /// Any other value: a dimension of the Player Experience Model (read only with <c>UseExperienceModel</c> on);
    /// the metric then stays out of the overall score unless <see cref="CountInOverallScore"/> is on.
    /// For <see cref="ExperienceDimension.Performance"/> set the thresholds (and InverseLogic) so that 1 = the player does very well.
    /// </summary>
    [Tooltip("What this metric measures. Overall (default): the overall score, as always. Any other value: a dimension of the Player Experience Model. " +
             "For Performance, 1 must mean the player does very well (use InverseLogic where needed).")]
    public ExperienceDimension Dimension = ExperienceDimension.Overall;

    /// <summary>
    /// Also counts a metric of a model dimension in the overall score. Ignored for <see cref="ExperienceDimension.Overall"/> metrics, which always count.
    /// </summary>
    [VisibleIf(nameof(isExperienceMetric)), Tooltip("Also count this metric in the overall score.")]
    public bool CountInOverallScore = false;

    /// <summary> True when the metric is part of the overall score. </summary>
    public bool CountsInOverallScore => Dimension == ExperienceDimension.Overall || CountInOverallScore;

    public bool IndicatesDifficulty(object currentValue, float threshold = OIDDADefaults.DifficultThreshold) => CalculateScore(currentValue) > threshold;
    public bool IndicatesEasy(object currentValue, float threshold = OIDDADefaults.EasyThreshold) => CalculateScore(currentValue) < threshold;

    // Director-oriented wording of the same checks, used by Director rules (stress / relax).
    public bool IndicatesTooStress(object currentValue, float threshold = OIDDADefaults.DifficultThreshold) => CalculateScore(currentValue) > threshold;
    public bool IndicatesRelax(object currentValue, float threshold = OIDDADefaults.EasyThreshold) => CalculateScore(currentValue) < threshold;
}
