namespace OIDDA;

/// <summary>
/// Scales how far a rule moves a value. Used when the learning makes a rule act weaker or stronger than normal.
/// </summary>
internal static class StrengthScaler
{
    /// <summary>
    /// Fuzzy logic: how far the rule goes from <paramref name="current"/> towards <paramref name="target"/> (what it would do with its condition fully met, learned
    /// strength included) when the condition is met with this <paramref name="degree"/> (0 to 1). 1 gives the target, 0 the current value.
    /// </summary>
    public static GameplayValue ScaleByDegree(in GameplayValue current, in GameplayValue target, float degree) => Scale(current, target, degree);

    /// <summary>
    /// Moves from <paramref name="current"/> towards <paramref name="target"/> (what the rule computed) by <paramref name="strength"/> times the
    /// normal distance: 1 gives the target, 0.5 half way, 2 twice as far.
    /// </summary>
    /// <remarks>
    /// Under 1 it blends like <see cref="GameplayValueOperations.Lerp"/> (every type; bool and string cannot be blended and take the target).
    /// Over 1 it goes past the target for float, int, vectors and color; the other types take the target.
    /// </remarks>
    public static GameplayValue Scale(in GameplayValue current, in GameplayValue target, float strength)
    {
        if (strength == 1f) return target;
        if (strength < 1f) return GameplayValueOperations.Lerp(current, target, strength);
        if (current.Type != target.Type) return target;

        switch (current.Type)
        {
            case ValueType.Float:
                return new GameplayValue(current.FloatValue + (target.FloatValue - current.FloatValue) * strength);
            case ValueType.Int:
            {
                var next = current.IntValue + (int)System.MathF.Round((target.IntValue - current.IntValue) * strength);
                // Like Lerp: always move at least one unit towards the target.
                if (next == current.IntValue && current.IntValue != target.IntValue)
                    next = current.IntValue + System.Math.Sign(target.IntValue - current.IntValue);
                return new GameplayValue(next);
            }
            case ValueType.Vector2:
                return new GameplayValue(current.Vector2Value + (target.Vector2Value - current.Vector2Value) * strength);
            case ValueType.Vector3:
                return new GameplayValue(current.Vector3Value + (target.Vector3Value - current.Vector3Value) * strength);
            case ValueType.Vector4:
                return new GameplayValue(current.Vector4Value + (target.Vector4Value - current.Vector4Value) * strength);
            case ValueType.Color:
                return new GameplayValue(current.ColorValue + (target.ColorValue - current.ColorValue) * strength);
            default:
                return target;
        }
    }
}
