using FlaxEngine.Json;
using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

// What is kept of a player between sessions. The fields start from values that are never written, so one that is missing in a save is found out.
// Sealed: a save cannot ask for another type in their place.

/// <summary> Count, mean and variance of a group of cases. </summary>
internal sealed class SavedStats
{
    public int Count = -1;
    public double Mean = double.NaN, Variance = double.NaN;

    public static SavedStats From(in SampleStats s) => new() { Count = s.Count, Mean = s.Mean, Variance = s.Variance };

    public SampleStats ToStats() => SampleStats.From(Count, Mean, Variance);

    // The scores are 0-1, so a mean of their changes is within -1 and 1, and a variance is not over 2 (two cases at the ends).
    public bool IsValid => Count is >= 0 and <= 10_000_000 && Mean is >= -1.0001 and <= 1.0001 && Variance is >= 0.0 and <= 2.0001;
}

/// <summary> The cases of one rule in one situation, in one session. </summary>
internal sealed class SavedGroup
{
    /// <summary> Name of the rule. </summary>
    public string Rule;
    /// <summary> Fingerprint of everything that makes the cases comparable (see <see cref="ConfigFingerprint"/>). </summary>
    public string Fingerprint;
    public int Direction = -1;
    /// <summary> 0 without Director, else Director state + 1. </summary>
    public int State = -1;
    public int StrengthClass = int.MinValue;
    public double Strength = double.NaN, Probability = double.NaN;
    public SavedStats Applied, HeldOut, HeldOutChange;
    /// <summary> How many of the held out were interrupted. </summary>
    public int Interrupted;

    public bool IsValid =>
        !string.IsNullOrEmpty(Rule) && !string.IsNullOrEmpty(Fingerprint) && Direction >= 0 && Enum.IsDefined(typeof(DecisionDirection), Direction) &&
        State >= 0 && (State == 0 || Enum.IsDefined(typeof(DirectorState), State - 1)) && StrengthClass is >= -50 and <= 50 &&
        Strength is > 0.0 and <= 1000.0 && Probability is > 0.0 and <= HoldoutExperiment.MaxProbability + 1e-6 &&
        Applied is { IsValid: true } && HeldOut is { IsValid: true } && HeldOutChange is { IsValid: true } && HeldOutChange.Count == HeldOut.Count &&
        Interrupted >= 0 && Interrupted <= HeldOut.Count;
}

/// <summary> The cases of one session. </summary>
internal sealed class SavedSession
{
    /// <summary> Made up at random: it only tells one session from another. </summary>
    public string Id;
    /// <summary> When its last cases were saved: seconds since 1970, UTC. </summary>
    public long EndedAt = -1;
    public List<SavedGroup> Groups;

    public bool IsValid => !string.IsNullOrEmpty(Id) && EndedAt >= 0 && Groups != null && Groups.TrueForAll(g => g is { IsValid: true });
}

internal sealed class SavedSkill
{
    public double Skill = double.NaN, Uncertainty = double.NaN;
    public int Attempts = -1;
    /// <summary> Fingerprint of the difficulty the skill is measured on. </summary>
    public string Fingerprint;
    public long EndedAt = -1;

    public bool IsValid => Skill is >= 0.0 and <= 100.0 && Uncertainty is > 0.0 and <= 1000.0 && Attempts > 0 && EndedAt >= 0 && !string.IsNullOrEmpty(Fingerprint);
}

/// <summary>
/// Everything OIDDA keeps of one player between sessions: the skill, and the holdouts as a summary for each session. No single event, and nothing that says who the player is.
/// </summary>
internal sealed class LearningState
{
    /// <summary> Version of the format. A save with another one is not read. </summary>
    public const int CurrentVersion = 1;

    public int Version;
    /// <summary> Null when no skill was estimated. </summary>
    public SavedSkill Skill;
    public List<SavedSession> Sessions;

    public string ToJson() => JsonSerializer.Serialize(this);

    /// <summary> Reads a save. Never throws: anything wrong, even in one field, refuses the whole save. </summary>
    /// <param name="error">What is wrong, when it returns null.</param>
    public static LearningState FromJson(string json, out string error)
    {
        error = null;
        LearningState state;
        try
        {
            state = JsonSerializer.Deserialize<LearningState>(json);
        }
        catch (Exception e)
        {
            error = "it cannot be read (" + e.GetType().Name + ")";
            return null;
        }

        if (state == null) error = "it is empty";
        else if (state.Version != CurrentVersion) error = $"its version is {state.Version}, this plugin reads version {CurrentVersion}";
        else if (state.Sessions == null || !state.Sessions.TrueForAll(s => s is { IsValid: true }) || state.Skill is { IsValid: false }) error = "some data are missing or not valid";
        else
        {
            var ids = new HashSet<string>();
            foreach (var s in state.Sessions)
                if (!ids.Add(s.Id)) error = "a session is there twice";
        }

        return error == null ? state : null;
    }
}

/// <summary>
/// What must outlive the manager, which is replaced at every level: the identity of the session, and a state imported before there was a manager to read it.
/// </summary>
internal static class LearningSession
{
    /// <summary> The session: the levels played one after the other are the same one. </summary>
    public static string Id { get; private set; } = NewId();

    /// <summary> Save waiting for a manager. </summary>
    public static string Pending;

    /// <summary> Real time, in seconds since 1970 (UTC). The tests set their own. </summary>
    public static Func<long> Now = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary> Another player, or the game started again. </summary>
    public static void Renew()
    {
        Id = NewId();
        Pending = null;
    }

    static string NewId() => Guid.NewGuid().ToString("N");
}
