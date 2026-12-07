namespace OIDDA.Data;

/// <summary>
/// What the style clauses of conditions read from the player profiling.
/// </summary>
internal interface IPlayerProfile
{
    float GetScore(PlayerStyle style);

    float GetConfidence(PlayerStyle style);

    bool IsStyle(PlayerStyle style);
}
