namespace OIDDA.Data;

/// <summary>
/// What the style clauses of conditions, and the Director, read from the player profiling.
/// </summary>
public interface IPlayerProfile
{
    float GetScore(PlayerStyle style);

    float GetConfidence(PlayerStyle style);

    bool IsStyle(PlayerStyle style);
}
