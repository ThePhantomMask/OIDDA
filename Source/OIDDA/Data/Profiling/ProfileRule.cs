using FlaxEngine;
using OIDDA.Data;

namespace OIDDA;

/// <summary>
/// One piece of evidence for a play style: it reads a game variable, normalises it to 0-1 and gives it a weight.
/// </summary>
[Category(name: "OIDDA Data")]
public class ProfileRule
{
    private bool isRatio => Mode == ProfileReadMode.Ratio;

    [Tooltip("Style this rule gives evidence for. Adaptive is derived and ignores rules.")]
    public PlayerStyle Style = PlayerStyle.Aggressive;

    [Tooltip("Name of the game variable to read (the same names used with the ORS).")]
    public string VariableName;

    [Tooltip("Value: the variable as it is. RatePerMinute: its change per minute (for counters). Ratio: Variable / Denominator.")]
    public ProfileReadMode Mode = ProfileReadMode.Value;

    [VisibleIf(nameof(isRatio)), Tooltip("Second variable for Ratio. A rule with a denominator of 0 or less has no data.")]
    public string DenominatorName;

    [Tooltip("Reading that maps to 0.")]
    public float InputMin = 0f;

    [Tooltip("Reading that maps to 1.")]
    public float InputMax = 1f;

    [Tooltip("When on, a high reading means a low contribution (for example seconds per level for a Speedrunner).")]
    public bool Invert;

    [Range(0, 1)] public float Weight = 0.5f;

    /// <summary>
    /// Maps a reading to 0-1. A range of zero or less becomes a step at <see cref="InputMin"/>, like <see cref="MetricBase"/>.
    /// </summary>
    internal float Normalize(float reading)
    {
        var range = InputMax - InputMin;

        if (range <= 0f)
        {
            float step = reading > InputMin ? 1f : 0f;
            return Invert ? 1f - step : step;
        }

        float t = (reading - InputMin) / range;
        t = t < 0f ? 0f : t > 1f ? 1f : t;
        return Invert ? 1f - t : t;
    }
}
