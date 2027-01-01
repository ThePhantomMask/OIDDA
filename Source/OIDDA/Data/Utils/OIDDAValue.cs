using FlaxEngine;

namespace OIDDA.Data;

/// <summary>
/// Turns a game value into the single number OIDDA works with. The same conversion is used when a metric is scored on the
/// server and when a client reports a metric to the server, so a value gives the same number on both paths.
/// </summary>
/// <remarks>
/// Conversions: float and int as they are; bool is 1 or 0; Vector2, Vector3, Vector4 and Quaternion use their length; Color uses
/// the sum of its channels; Transform and Matrix use the length of their translation. Quaternion length is about 1 for any unit
/// quaternion, so it carries little information. Any other type has no number.
/// </remarks>
public static class OIDDAValue
{
    /// <summary>
    /// Converts a value to a float. Returns false (and 0) when the type has no numeric meaning.
    /// </summary>
    public static bool TryToFloat(object value, out float number)
    {
        // Lengths are cast because the engine's vector length is a double in projects built with large worlds.
        switch (value)
        {
            case float f: number = f; return true;
            case int i: number = i; return true;
            case bool b: number = b ? 1f : 0f; return true;
            // What the engine really gives for a vector variable: Float ones, or Double ones.
            case Float2 f2: number = f2.Length; return true;
            case Float3 f3: number = f3.Length; return true;
            case Float4 f4: number = f4.Length; return true;
            case Double2 d2: number = (float)d2.Length; return true;
            case Double3 d3: number = (float)d3.Length; return true;
            case Double4 d4: number = (float)d4.Length; return true;
            case Vector2 v2: number = (float)v2.Length; return true;
            case Vector3 v3: number = (float)v3.Length; return true;
            case Vector4 v4: number = (float)v4.Length; return true;
            case Quaternion q: number = (float)q.Length; return true;
            case Color c: number = c.ValuesSum; return true;
            case Transform t: number = (float)t.Translation.Length; return true;
            case Matrix m: number = (float)m.TranslationVector.Length; return true;
            default: number = 0f; return false;
        }
    }

    /// <summary>
    /// Converts a value to a float, or 0 when the type has no numeric meaning.
    /// </summary>
    public static float ToFloat(object value) => TryToFloat(value, out var number) ? number : 0f;

    /// <summary> True for a vector of any kind: what <see cref="VectorAs"/> can convert. </summary>
    internal static bool IsVector(object value) =>
        value is Vector2 or Vector3 or Vector4 or Float2 or Float3 or Float4 or Double2 or Double3 or Double4;

    /// <summary>
    /// A vector as another type with the same number of components (Vector3, Float3, Double3 are the same to the game, not to C#). Null when it is not one, or the type is not.
    /// </summary>
    internal static object VectorAs(object value, System.Type type)
    {
        // One type at a time: in a chain of ?: C# would turn them all into one of the three.
        switch (value)
        {
            case Vector2 v: return As(v, type);
            case Float2 v: return As(v, type);
            case Double2 v: return As(v, type);
            case Vector3 v: return As(v, type);
            case Float3 v: return As(v, type);
            case Double3 v: return As(v, type);
            case Vector4 v: return As(v, type);
            case Float4 v: return As(v, type);
            case Double4 v: return As(v, type);
            default: return null;
        }
    }

    static object As(Double2 v, System.Type type)
    {
        if (type == typeof(Vector2)) return (Vector2)v;
        if (type == typeof(Float2)) return (Float2)v;
        if (type == typeof(Double2)) return v;
        return null;
    }

    static object As(Double3 v, System.Type type)
    {
        if (type == typeof(Vector3)) return (Vector3)v;
        if (type == typeof(Float3)) return (Float3)v;
        if (type == typeof(Double3)) return v;
        return null;
    }

    static object As(Double4 v, System.Type type)
    {
        if (type == typeof(Vector4)) return (Vector4)v;
        if (type == typeof(Float4)) return (Float4)v;
        if (type == typeof(Double4)) return v;
        return null;
    }
}
