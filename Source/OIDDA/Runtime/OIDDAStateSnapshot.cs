using OIDDA.Data;

namespace OIDDA;

/// <summary>
/// What a client needs to know about a player's (or the group's) pacing state: enough for a HUD, music or effects.
/// Built on the server (<see cref="From(OIDDAContext)"/>, <see cref="From(OIDDAGroup)"/>) and handed to clients by an
/// <see cref="IOIDDAStateProvider"/>. It is a small plain struct, easy to send over the network.
/// </summary>
public struct OIDDAStateSnapshot
{
    public DirectorState State;
    public float Intensity;
    public float Stress;
    public float Fatigue;

    /// <summary> Difficulty score, 0 = very easy .. 1 = very difficult. </summary>
    public float Score;

    /// <summary> Difficulty multiplier suggested by the pacing. </summary>
    public float DifficultyMultiplier;

    public bool ShouldSpawnEncounter;

    /// <summary> The player, or the group, is in a flow state (see <see cref="DirectorManager.IsInFlowState"/>). </summary>
    public bool IsInFlowState;

    /// <summary> Players taken into account: 1 for a player, the group size for the group. </summary>
    public int PlayerCount;

    /// <summary>
    /// True when <see cref="Frustration"/> and <see cref="ChallengeGap"/> are known: for a player, its Player Experience Model is on and
    /// has a snapshot; for the group, the group frustration is on and some player counts (see <c>OIDDAGroupConfig.UseGroupFrustration</c>).
    /// </summary>
    public bool HasExperience;

    /// <summary> Frustration (0-100) of the player, or the group frustration. 0 without <see cref="HasExperience"/>. </summary>
    public float Frustration;

    /// <summary> Challenge gap (Difficulty - Performance, -100..100) of the player; always 0 for the group, which has no model. </summary>
    public float ChallengeGap;

    public static OIDDAStateSnapshot From(OIDDAContext player) => new()
    {
        State = player.DirectorState,
        Intensity = player.Intensity,
        Stress = player.PlayerStress,
        Fatigue = player.PlayerFatigue,
        Score = player.EvaluateScore(),
        DifficultyMultiplier = player.Director.DifficultyMultiplier,
        ShouldSpawnEncounter = player.IsShouldSpawnEncounter,
        IsInFlowState = player.IsInFlowState,
        PlayerCount = 1,
        HasExperience = player.Experience.IsActive,
        Frustration = player.Experience.IsActive ? player.Experience.Frustration : 0f,
        ChallengeGap = player.Experience.IsActive ? player.Experience.ChallengeGap : 0f
    };

    public static OIDDAStateSnapshot From(OIDDAGroup group) => new()
    {
        State = group.State,
        Intensity = group.Intensity,
        Stress = group.Stress,
        Fatigue = group.Fatigue,
        Score = group.Score,
        DifficultyMultiplier = group.DifficultyMultiplier,
        ShouldSpawnEncounter = group.ShouldSpawnEncounter,
        IsInFlowState = group.IsInFlowState,
        PlayerCount = group.PlayerCount,
        HasExperience = group.HasFrustration,
        Frustration = group.HasFrustration ? group.Frustration : 0f,
        ChallengeGap = 0f
    };
}
