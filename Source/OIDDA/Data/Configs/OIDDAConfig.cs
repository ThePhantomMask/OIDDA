using System.Collections.Generic;
using FlaxEngine;

namespace OIDDA;

/// <summary>
/// OIDDA Config
/// </summary>
[Category(name: "OIDDA Data")]
public class OIDDAConfig
{
    public List<Metrics> Metrics = new();
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("DDA")]
    public List<Rule> Rules = new();
    /// <summary>
    /// Gets or sets a value indicating whether DDA smoothing is enabled.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("DDA")]
    public bool UseDDASmoothing = true;
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Director")]
    public List<DirectorRule> DirectorRules = new();
    /// <summary>
    /// When off (default) the Director follows <see cref="UseDDASmoothing"/>, as it always did.
    /// Turn it on to give the Director its own smoothing setting.
    /// </summary>
    [EditorDisplay("Director")]
    public bool OverrideDirectorSmoothing = false;
    /// <summary>
    /// Director smoothing, used only when <see cref="OverrideDirectorSmoothing"/> is on.
    /// </summary>
    [EditorDisplay("Director"), VisibleIf(nameof(OverrideDirectorSmoothing))]
    public bool UseDirectorSmoothing = true;
    /// <summary>
    /// Gets or sets a value indicating whether Director pacing is enabled.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Director")]
    public bool UseDirector = true;
    [EditorOrder(2), EditorDisplay("Config")]
    public float SmoothingSpeed = 0.1f;
    /// <summary>
    /// Turns on player profiling (play styles with score and confidence). Off by default: nothing changes without it.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Profiling")]
    public bool UseProfiling = false;
    /// <summary>
    /// Evidence for each play style: which game variable to read, how, and with what weight.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Profiling")]
    public List<ProfileRule> ProfileRules = new();
    [EditorDisplay("Profiling")]
    public PlayerProfilerSettings ProfileSettings = new();
    /// <summary>
    /// Turns on adaptive learning. For now it only keeps a log of the DDA decisions (read it with the ORS); it changes nothing in the game.
    /// Off by default: nothing runs and nothing changes without it.
    /// </summary>
    [Collection(Display = CollectionAttribute.DisplayType.Header), EditorDisplay("Learning")]
    public bool UseAdaptiveLearning = false;
    [EditorDisplay("Learning")]
    public LearningSettings LearningSettings = new();
    public static implicit operator bool(OIDDAConfig config)
    {
        return config is not null;
    }
}
