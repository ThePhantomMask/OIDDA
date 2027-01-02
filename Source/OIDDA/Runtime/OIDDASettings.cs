using FlaxEngine;
using System.Collections.Generic;
using OIDDA.Data;

namespace OIDDA;

/// <summary>
/// OIDDA Settings
/// </summary>
[Category(name: "OIDDA Data")]
public class OIDDASettings : SettingsBase
{
    bool isSingle => GlobalType == GlobalType.Single;
    bool isMultiple => GlobalType == GlobalType.Multiple;

    /// <summary> The initial value of <see cref="UpdateInterval"/>, and of <see cref="OIDDAConfig.DirectorUpdateInterval"/>. </summary>
    internal const float InitialUpdateInterval = 1.0f;

    /// <summary>
    /// Select the mode.
    /// </summary>
    [EditorOrder(0), EditorDisplay("OIDDA Config")]
    public GlobalType GlobalType;
    /// <summary>
    /// Folder name
    /// </summary>
    [EditorOrder(0), EditorDisplay("OIDDA Config")]
    public string FolderName = "OIDDA";
    /// <summary>
    /// Gameplay Globals for the game.
    /// </summary>
    [VisibleIf(nameof(isSingle)), EditorOrder(1), EditorDisplay("DDA Config")]
    public GameplayGlobals Global;
    /// <summary>
    /// List of all Gameplay Globals for the game.
    /// </summary>
    [VisibleIf(nameof(isMultiple)), EditorOrder(1), EditorDisplay("DDA Config")]
    public List<MultipleGlobals> Globals;
    /// <summary>
    /// OIDDA Configuration.
    /// </summary>
    [VisibleIf(nameof(isSingle)), EditorOrder(1), EditorDisplay("DDA Config")]
    public JsonAssetReference<OIDDAConfig> Config;
    /// <summary>
    /// List of OIDDA Configurations.
    /// </summary>
    [VisibleIf(nameof(isMultiple)), EditorOrder(1), EditorDisplay("DDA Config")]
    public List<JsonAssetReference<OIDDAConfig>> Configs;
    /// <summary>
    /// Metrics update interval of the DDA. The Director has its own, <see cref="OIDDAConfig.DirectorUpdateInterval"/>, which starts from the same value.
    /// </summary>
    [EditorOrder(1), EditorDisplay("DDA Config"), Tooltip("Metrics update interval (seconds)")]
    public float UpdateInterval = InitialUpdateInterval;
    /// <summary>
    /// Collection of Static ORS (OIDDA Receiver Sender) agents for managing the OIDDA data.
    /// </summary>
    [EditorOrder(3), EditorDisplay("ORS Config")]
    public List<List<StaticORSAgentEntry>> StaticORSGroup;
    /// <summary>
    /// Delay for ORS Agents
    /// </summary>
    [EditorOrder(2), Range(0, 1), EditorDisplay("ORS Config")]
    public float Delay;
}


public struct StaticORSAgentEntry
{
    public string Key;
    public IORSAgentS Value;
}