namespace OIDDA.Data;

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
