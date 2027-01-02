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
    /// <remarks>
    /// An int moves by the nearest whole number, which can be 0: unlike in <see cref="Scale"/> there is no minimum of 1, or a degree of 0.01 would act like 1.
    /// What cannot be blended (bool, string, boxes, spheres, rectangles, textures) takes the target from a degree of 0.5 up, and stays as it is under it.
    /// </remarks>
    public static GameplayValue ScaleByDegree(in GameplayValue current, in GameplayValue target, float degree)
    {
        // Written this way so that NaN changes nothing too.
        if (!(degree > 0f)) return current;
        if (degree >= 1f) return target;

        switch (target.Type)
        {
            case ValueType.Float or ValueType.Vector2 or ValueType.Vector3 or ValueType.Vector4 or ValueType.Color or ValueType.Matrix when current.Type == target.Type:
                return GameplayValueOperations.Lerp(current, target, degree);
            case ValueType.Quaternion or ValueType.Transform when current.Type == target.Type:
                // The engine normalizes what it blends: a rotation already at the target could come out a little different, and count as a change.
                return Equals(current.Value, target.Value) ? current : GameplayValueOperations.Lerp(current, target, degree);
            case ValueType.Int when current.Type == ValueType.Int:
            {
                // In long and double: the distance between two ints can be over the largest int, and a float does not hold them exactly.
                var change = System.Math.Round(((long)target.IntValue - current.IntValue) * (double)degree, System.MidpointRounding.AwayFromZero);
                return new GameplayValue((int)(current.IntValue + (long)change));
            }
            default:
                return degree >= 0.5f ? target : current;
        }
    }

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
