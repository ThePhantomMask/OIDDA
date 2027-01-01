using FlaxEngine;

namespace OIDDA;

/// <summary>
/// A resource of the player (health, ammo...) whose shortfall is forecast: how likely it is to run out soon, if the player goes on losing it as now.
/// See Docs/Forecast.md.
/// </summary>
[Category(name: "OIDDA Data")]
public class ResourceForecast
{
    [Tooltip("Name of the game variable with the resource (the same names used with the ORS). It goes down when the player loses or spends it.")]
    public string VariableName;

    [Tooltip("The resource has run out at this level.")]
    public float EmptyLevel = 0f;

    [Tooltip("How far ahead to look, in seconds (at least 1). The method is meant for the near future.")]
    public float HorizonSeconds = 10f;

    [Tooltip("After this many seconds a past loss counts half (at least 1). Shorter: follows the action sooner, and is less steady.")]
    public float HalfLifeSeconds = 20f;

    [Tooltip("Seconds to watch before giving a forecast. Until then the risk is not known.")]
    public float MinObservedSeconds = 10f;

    [Tooltip("Optional. A Float game variable where OIDDA writes the risk (0-1), so that rules can use it in their conditions. 0 while the risk is not known.")]
    public string OutputVariable;
}
