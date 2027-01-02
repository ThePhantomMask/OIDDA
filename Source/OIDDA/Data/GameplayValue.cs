using FlaxEngine;
using OIDDA.Data;
using System;

namespace OIDDA;

/// <summary>
/// OIDDA Gameplay Value struct. It has a field for every type, so it is large: pass it with <c>in</c>.
/// </summary>
public struct GameplayValue
{
    public ValueType Type;

    bool IsFloat => Type is ValueType.Float;
    bool IsInt => Type is ValueType.Int;
    bool IsBool => Type is ValueType.Bool;
    bool IsVector2 => Type is ValueType.Vector2;
    bool IsVector3 => Type is ValueType.Vector3;
    bool IsVector4 => Type is ValueType.Vector4;
    bool IsColor => Type is ValueType.Color;
    bool IsString => Type is ValueType.String;
    bool IsQuaternion => Type is ValueType.Quaternion;
    bool IsTransform => Type is ValueType.Transform;
    bool IsBoundingBox => Type is ValueType.BoundingBox;
    bool IsBoundingSphere => Type is ValueType.BoundingSphere;
    bool IsRectangle => Type is ValueType.Rectangle;
    bool IsMatrix => Type is ValueType.Matrix;
    bool IsTexture => Type is ValueType.Texture;
    bool IsCubeTexture => Type is ValueType.CubeTexture;

    [VisibleIf(nameof(IsFloat))]
    public float FloatValue;
    [VisibleIf(nameof(IsInt))]
    public int IntValue;
    [VisibleIf(nameof(IsBool))]
    public bool BoolValue;
    [VisibleIf(nameof(IsVector2))]
    public Vector2 Vector2Value;
    [VisibleIf(nameof(IsVector3))]
    public Vector3 Vector3Value;
    [VisibleIf(nameof(IsVector4))]
    public Vector4 Vector4Value;
    [VisibleIf(nameof(IsColor))]
    public Color ColorValue;
    [VisibleIf(nameof(IsString))]
    public string StringValue;
    [VisibleIf(nameof(IsQuaternion))]
    public Quaternion QuaternionValue;
    [VisibleIf(nameof(IsTransform))]
    public Transform TransformValue;
    [VisibleIf(nameof(IsBoundingBox))]
    public BoundingBox BoundingBoxValue;
    [VisibleIf(nameof(IsBoundingSphere))]
    public BoundingSphere BoundingSphereValue;
    [VisibleIf(nameof(IsRectangle))]
    public Rectangle RectangleValue;
    [VisibleIf(nameof(IsMatrix))]
    public Matrix MatrixValue;
    [VisibleIf(nameof(IsTexture))]
    public Texture TextureValue;
    [VisibleIf(nameof(IsCubeTexture))]
    public CubeTexture CubeTextureValue;

    public GameplayValue(float value) : this()
    {
        Type = ValueType.Float;
        FloatValue = value;
    }

    public GameplayValue(int value) : this()
    {
        Type = ValueType.Int;
        IntValue = value;
    }

    public GameplayValue(bool value) : this()
    {
        Type = ValueType.Bool;
        BoolValue = value;
    }

    public GameplayValue(Vector2 value) : this()
    {
        Type = ValueType.Vector2;
        Vector2Value = value;
    }

    public GameplayValue(Vector3 value) : this()
    {
        Type = ValueType.Vector3;
        Vector3Value = value;
    }

    public GameplayValue(Vector4 value) : this()
    {
        Type = ValueType.Vector4;
        Vector4Value = value;
    }

    public GameplayValue(Color value) : this()
    {
        Type = ValueType.Color;
        ColorValue = value;
    }

    public GameplayValue(string value) : this()
    {
        Type = ValueType.String;
        StringValue = value ?? string.Empty;
    }

    public GameplayValue(Quaternion value) : this()
    {
        Type = ValueType.Quaternion;
        QuaternionValue = value;
    }

    public GameplayValue(Transform value) : this()
    {
        Type = ValueType.Transform;
        TransformValue = value;
    }

    public GameplayValue(BoundingBox value) : this()
    {
        Type = ValueType.BoundingBox;
        BoundingBoxValue = value;
    }

    public GameplayValue(BoundingSphere value) : this()
    {
        Type = ValueType.BoundingSphere;
        BoundingSphereValue = value;
    }

    public GameplayValue(Rectangle value) : this()
    {
        Type = ValueType.Rectangle;
        RectangleValue = value;
    }

    public GameplayValue(Matrix value) : this()
    {
        Type = ValueType.Matrix;
        MatrixValue = value;
    }

    public GameplayValue(Texture value): this()
    {
        Type = ValueType.Texture;
        TextureValue = value;
    }

    public GameplayValue(CubeTexture value) : this()
    {
        Type = ValueType.CubeTexture;
        CubeTextureValue = value;
    }

    public readonly object Value => Type switch
    {
        ValueType.Float => FloatValue,
        ValueType.Int => IntValue,
        ValueType.Bool => BoolValue,
        ValueType.Vector2 => Vector2Value,
        ValueType.Vector3 => Vector3Value,
        ValueType.Vector4 => Vector4Value,
        ValueType.Color => ColorValue,
        ValueType.String => StringValue,
        ValueType.Quaternion => QuaternionValue,
        ValueType.Transform => TransformValue,
        ValueType.BoundingBox => BoundingBoxValue,
        ValueType.BoundingSphere => BoundingSphereValue,
        ValueType.Rectangle => RectangleValue,
        ValueType.Matrix => MatrixValue,
        ValueType.Texture => TextureValue,
        ValueType.CubeTexture => CubeTextureValue,
        _ => null
    };

    public static GameplayValue ConvertObject(object value)
    {
        return value switch
        {
            float f => new GameplayValue(f),
            int i => new GameplayValue(i),
            bool b => new GameplayValue(b),
            Float2 f2 => new GameplayValue((Vector2)f2),
            Float3 f3 => new GameplayValue((Vector3)f3),
            Float4 f4 => new GameplayValue((Vector4)f4),
            Double2 d2 => new GameplayValue((Vector2)d2),
            Double3 d3 => new GameplayValue((Vector3)d3),
            Double4 d4 => new GameplayValue((Vector4)d4),
            Vector2 v2 => new GameplayValue(v2),
            Vector3 v3 => new GameplayValue(v3),
            Vector4 v4 => new GameplayValue(v4),
            Color c => new GameplayValue(c),
            string s => new GameplayValue(s),
            Quaternion q => new GameplayValue(q),
            Transform t => new GameplayValue(t),
            BoundingBox bb => new GameplayValue(bb),
            BoundingSphere bs => new GameplayValue(bs),
            Rectangle r => new GameplayValue(r),
            Matrix m => new GameplayValue(m),
            Texture t => new GameplayValue(t),
            CubeTexture ct => new GameplayValue(ct),
            _ => default
        };
    }

    // The value a rule starts from. False when there is none, or OIDDA does not know its type: then the variable must be left as it is.
    // Only a text or a texture can be null in the game: a rule can still set it.
    internal static bool TryConvert(object value, ValueType wanted, out GameplayValue result)
    {
        if (value == null && (wanted is ValueType.String or ValueType.Texture or ValueType.CubeTexture))
        {
            result = new GameplayValue(string.Empty) { Type = wanted };
            return true;
        }

        result = ConvertObject(value);
        return result.Type != ValueType.Float || value is float;
    }

    /// <summary>
    /// Reads the value as <typeparamref name="T"/>. Returns true only if the value holds exactly that type (no conversion: an Int is not a
    /// Float). Otherwise it returns false and <paramref name="value"/> is the default for <typeparamref name="T"/> (0, false, a zero
    /// vector, <see cref="Color.White"/>, <see cref="Quaternion.Identity"/>, an empty string...). A null string or texture holds no object,
    /// so it is not a match.
    /// </summary>
    public bool TryGetGameplayValueAs<T>(out T value)
    {
        // Value boxes the stored value: read it once. A value that holds no object (a null string or texture) is not a match either.
        if (Value is T typed)
        {
            value = typed;
            return true;
        }

        value = GetDefaultForType<T>();
        return false;
    }

    // The value as T, or the default for T when it holds another type.
    private T GetOrDefault<T>()
    {
        TryGetGameplayValueAs<T>(out var value);
        return value;
    }

    private static T GetDefaultForType<T>()
    {
        var type = typeof(T);

        object boxed = type == typeof(float) ? (object)0f
                     : type == typeof(int) ? 0
                     : type == typeof(bool) ? false
                     : type == typeof(Vector2) ? Vector2.Zero
                     : type == typeof(Vector3) ? Vector3.Zero
                     : type == typeof(Vector4) ? Vector4.Zero
                     : type == typeof(string) ? string.Empty
                     : type == typeof(Color) ? Color.White
                     : type == typeof(Quaternion) ? Quaternion.Identity
                     : type == typeof(Transform) ? Transform.Default
                     : type == typeof(BoundingBox) ? BoundingBox.Default
                     : type == typeof(BoundingSphere) ? BoundingSphere.Default
                     : type == typeof(Texture) ? new Texture()
                     : type == typeof(CubeTexture) ? new CubeTexture()
                     : null;

        return boxed is T t ? t : default;
    }

    public float AsFloat() => GetOrDefault<float>();
    public int AsInt() => GetOrDefault<int>();
    public bool AsBool() => GetOrDefault<bool>();
    public Vector2 AsVector2() => GetOrDefault<Vector2>();
    public Vector3 AsVector3() => GetOrDefault<Vector3>();
    public Vector4 AsVector4() => GetOrDefault<Vector4>();
    public string AsString() => GetOrDefault<string>();
    public Color AsColor() => GetOrDefault<Color>();
    public Quaternion AsQuaternion() => GetOrDefault<Quaternion>();
    public Transform AsTransform() => GetOrDefault<Transform>();
    public BoundingBox AsBoundingBox() => GetOrDefault<BoundingBox>();
    public BoundingSphere AsBoundingSphere() => GetOrDefault<BoundingSphere>();
    public Texture AsTexture() => GetOrDefault<Texture>();
    public CubeTexture AsCubeTexture() => GetOrDefault<CubeTexture>();

}
public enum ValueType
{
    Float,
    Int,
    Bool,
    Vector2,
    Vector3,
    Vector4,
    Color,
    String,
    Quaternion,
    Transform,
    BoundingBox,
    BoundingSphere,
    Rectangle,
    Matrix,
    Texture,
    CubeTexture
}

public static class GameplayValueOperations
{
    public static GameplayValue Apply(in GameplayValue current, in GameplayValue adjustment, AdjustmentOperator op)
    {
        // Type mismatch check (Toggle ignores the adjustment value, so it is exempt)
        if (op != AdjustmentOperator.Toggle && current.Type != adjustment.Type)
        {
            Debug.LogWarning($"Type mismatch: {current.Type} vs {adjustment.Type}");
            return current;
        }

        return current.Type switch
        {
            ValueType.Float => new GameplayValue(op switch
            {
                AdjustmentOperator.Add => current.FloatValue + adjustment.FloatValue,
                AdjustmentOperator.Subtract => current.FloatValue - adjustment.FloatValue,
                AdjustmentOperator.Multiply => current.FloatValue * adjustment.FloatValue,
                AdjustmentOperator.Divide => adjustment.FloatValue != 0 ? current.FloatValue / adjustment.FloatValue : current.FloatValue,
                AdjustmentOperator.Set => adjustment.FloatValue,
                _ => current.FloatValue
            }),
            ValueType.Int => new GameplayValue(op switch
            {
                AdjustmentOperator.Add => current.IntValue + adjustment.IntValue,
                AdjustmentOperator.Subtract => current.IntValue - adjustment.IntValue,
                AdjustmentOperator.Multiply => current.IntValue * adjustment.IntValue,
                AdjustmentOperator.Divide => adjustment.IntValue != 0 ? current.IntValue / adjustment.IntValue : current.IntValue,
                AdjustmentOperator.Set => adjustment.IntValue,
                _ => current.IntValue
            }),
            ValueType.Bool => new GameplayValue(op switch
            {
                AdjustmentOperator.Set => adjustment.BoolValue,
                AdjustmentOperator.Toggle => !current.BoolValue,
                _ => current.BoolValue
            }),
            ValueType.Vector2 => new GameplayValue(op switch
            {
                AdjustmentOperator.Add => current.Vector2Value + adjustment.Vector2Value,
                AdjustmentOperator.Subtract => current.Vector2Value - adjustment.Vector2Value,
                AdjustmentOperator.Multiply => current.Vector2Value * adjustment.Vector2Value,
                AdjustmentOperator.Divide => SafeDivide(current.Vector2Value, adjustment.Vector2Value),
                AdjustmentOperator.Set => adjustment.Vector2Value,
                _ => current.Vector2Value
            }),
            ValueType.Vector3 => new GameplayValue(op switch
            {
                AdjustmentOperator.Add => current.Vector3Value + adjustment.Vector3Value,
                AdjustmentOperator.Subtract => current.Vector3Value - adjustment.Vector3Value,
                AdjustmentOperator.Multiply => current.Vector3Value * adjustment.Vector3Value,
                AdjustmentOperator.Divide => SafeDivide(current.Vector3Value, adjustment.Vector3Value),
                AdjustmentOperator.Set => adjustment.Vector3Value,
                _ => current.Vector3Value
            }),
            ValueType.Vector4 => new GameplayValue(op switch
            {
                AdjustmentOperator.Add => current.Vector4Value + adjustment.Vector4Value,
                AdjustmentOperator.Subtract => current.Vector4Value - adjustment.Vector4Value,
                AdjustmentOperator.Multiply => current.Vector4Value * adjustment.Vector4Value,
                AdjustmentOperator.Divide => SafeDivide(current.Vector4Value, adjustment.Vector4Value),
                AdjustmentOperator.Set => adjustment.Vector4Value,
                _ => current.Vector4Value
            }),
            ValueType.String => new GameplayValue(op switch
            {
                AdjustmentOperator.Set => adjustment.StringValue,
                AdjustmentOperator.Append => current.StringValue + adjustment.StringValue,
                _ => current.StringValue
            }),
            ValueType.Color => new GameplayValue(op switch
            {
                AdjustmentOperator.Set => adjustment.ColorValue,
                _ => current.ColorValue
            }),
            ValueType.Quaternion => new GameplayValue(op switch
            {
                AdjustmentOperator.Add => current.QuaternionValue + adjustment.QuaternionValue,
                AdjustmentOperator.Subtract => current.QuaternionValue - adjustment.QuaternionValue,
                AdjustmentOperator.Multiply => current.QuaternionValue * adjustment.QuaternionValue,
                AdjustmentOperator.Set => adjustment.QuaternionValue,
                _ => current.QuaternionValue
            }),
            ValueType.Transform => new GameplayValue(op switch
            {
                AdjustmentOperator.Add => current.TransformValue + adjustment.TransformValue,
                AdjustmentOperator.Subtract => current.TransformValue - adjustment.TransformValue,
                AdjustmentOperator.Set => adjustment.TransformValue,
                _ => current.TransformValue
            }),
            ValueType.BoundingBox => new GameplayValue(op switch
            {
                AdjustmentOperator.Set => adjustment.BoundingBoxValue,
                _ => current.BoundingBoxValue
            }),
            ValueType.BoundingSphere => new GameplayValue(op switch
            {
                AdjustmentOperator.Set => adjustment.BoundingSphereValue,
                _ => current.BoundingSphereValue
            }),
            ValueType.Rectangle => new GameplayValue(op switch
            {
                AdjustmentOperator.Set => adjustment.RectangleValue,
                _ => current.RectangleValue
            }),
            ValueType.Matrix => new GameplayValue(op switch
            {
                AdjustmentOperator.Add => current.MatrixValue + adjustment.MatrixValue,
                AdjustmentOperator.Subtract => current.MatrixValue - adjustment.MatrixValue,
                AdjustmentOperator.Multiply => current.MatrixValue * adjustment.MatrixValue,
                AdjustmentOperator.Divide => adjustment.MatrixValue != Matrix.Zero ? current.MatrixValue / adjustment.MatrixValue : current.MatrixValue,
                AdjustmentOperator.Set => adjustment.MatrixValue,
                _ => current.MatrixValue
            }),
            ValueType.Texture => new GameplayValue(op switch
            {
                AdjustmentOperator.Set => adjustment.TextureValue,
                _ => current.TextureValue
            }),
            ValueType.CubeTexture => new GameplayValue(op switch
            {
                AdjustmentOperator.Set => adjustment.CubeTextureValue,
                _ => current.CubeTextureValue
            }),
            _ => current
        };
    }

    // Component-wise division: a zero component in the divisor leaves that component unchanged instead of producing Inf/NaN.
    static Vector2 SafeDivide(Vector2 a, Vector2 b) => new(b.X != 0f ? a.X / b.X : a.X, b.Y != 0f ? a.Y / b.Y : a.Y);

    static Vector3 SafeDivide(Vector3 a, Vector3 b) => new(b.X != 0f ? a.X / b.X : a.X, b.Y != 0f ? a.Y / b.Y : a.Y, b.Z != 0f ? a.Z / b.Z : a.Z);

    static Vector4 SafeDivide(Vector4 a, Vector4 b) => new(b.X != 0f ? a.X / b.X : a.X, b.Y != 0f ? a.Y / b.Y : a.Y, b.Z != 0f ? a.Z / b.Z : a.Z, b.W != 0f ? a.W / b.W : a.W);

    public static GameplayValue Clamp(in GameplayValue value, in GameplayValue min, in GameplayValue max)
    {
        // Type mismatch, no clamp
        if (value.Type != min.Type || value.Type != max.Type)
            return value;

        return value.Type switch
        {
            ValueType.Float => new GameplayValue(Mathf.Clamp(value.FloatValue, min.FloatValue, max.FloatValue)),
            ValueType.Int => new GameplayValue(Mathf.Clamp(value.IntValue, min.IntValue, max.IntValue)),
            ValueType.Vector2 => new GameplayValue(new Vector2(
                    Mathf.Clamp(value.Vector2Value.X, min.Vector2Value.X, max.Vector2Value.X),
                    Mathf.Clamp(value.Vector2Value.Y, min.Vector2Value.Y, max.Vector2Value.Y))),
            ValueType.Vector3 => new GameplayValue(new Vector3(
                    Mathf.Clamp(value.Vector3Value.X, min.Vector3Value.X, max.Vector3Value.X),
                    Mathf.Clamp(value.Vector3Value.Y, min.Vector3Value.Y, max.Vector3Value.Y),
                    Mathf.Clamp(value.Vector3Value.Z, min.Vector3Value.Z, max.Vector3Value.Z))),
            ValueType.Vector4 => new GameplayValue(new Vector4(
                    Mathf.Clamp(value.Vector4Value.X, min.Vector4Value.X, max.Vector4Value.X),
                    Mathf.Clamp(value.Vector4Value.Y, min.Vector4Value.Y, max.Vector4Value.Y),
                    Mathf.Clamp(value.Vector4Value.Z, min.Vector4Value.Z, max.Vector4Value.Z),
                    Mathf.Clamp(value.Vector4Value.W, min.Vector4Value.W, max.Vector4Value.W))),
            ValueType.Quaternion => new GameplayValue(new Quaternion(
                    Mathf.Clamp(value.QuaternionValue.X, min.QuaternionValue.X, max.QuaternionValue.X),
                    Mathf.Clamp(value.QuaternionValue.Y, min.QuaternionValue.Y, max.QuaternionValue.Y),
                    Mathf.Clamp(value.QuaternionValue.Z, min.QuaternionValue.Z, max.QuaternionValue.Z),
                    Mathf.Clamp(value.QuaternionValue.W, min.QuaternionValue.W, max.QuaternionValue.W))),
            ValueType.Matrix => new GameplayValue(new Matrix(
                     Mathf.Clamp(value.MatrixValue.M11, min.MatrixValue.M11, max.MatrixValue.M11),
                     Mathf.Clamp(value.MatrixValue.M12, min.MatrixValue.M12, max.MatrixValue.M12),
                     Mathf.Clamp(value.MatrixValue.M13, min.MatrixValue.M13, max.MatrixValue.M13),
                     Mathf.Clamp(value.MatrixValue.M14, min.MatrixValue.M14, max.MatrixValue.M14),
                     Mathf.Clamp(value.MatrixValue.M21, min.MatrixValue.M21, max.MatrixValue.M21),
                     Mathf.Clamp(value.MatrixValue.M22, min.MatrixValue.M22, max.MatrixValue.M22),
                     Mathf.Clamp(value.MatrixValue.M23, min.MatrixValue.M23, max.MatrixValue.M23),
                     Mathf.Clamp(value.MatrixValue.M24, min.MatrixValue.M24, max.MatrixValue.M24),
                     Mathf.Clamp(value.MatrixValue.M31, min.MatrixValue.M31, max.MatrixValue.M31),
                     Mathf.Clamp(value.MatrixValue.M32, min.MatrixValue.M32, max.MatrixValue.M32),
                     Mathf.Clamp(value.MatrixValue.M33, min.MatrixValue.M33, max.MatrixValue.M33),
                     Mathf.Clamp(value.MatrixValue.M34, min.MatrixValue.M34, max.MatrixValue.M34),
                     Mathf.Clamp(value.MatrixValue.M41, min.MatrixValue.M41, max.MatrixValue.M41),
                     Mathf.Clamp(value.MatrixValue.M42, min.MatrixValue.M42, max.MatrixValue.M42),
                     Mathf.Clamp(value.MatrixValue.M43, min.MatrixValue.M43, max.MatrixValue.M43),
                     Mathf.Clamp(value.MatrixValue.M44, min.MatrixValue.M44, max.MatrixValue.M44))),
            ValueType.Color => new GameplayValue(new Color(
                    Mathf.Clamp(value.ColorValue.R, min.ColorValue.R, max.ColorValue.R),
                    Mathf.Clamp(value.ColorValue.G, min.ColorValue.G, max.ColorValue.G),
                    Mathf.Clamp(value.ColorValue.B, min.ColorValue.B, max.ColorValue.B),
                    Mathf.Clamp(value.ColorValue.A, min.ColorValue.A, max.ColorValue.A))),
            _ => value // No clamp for other types
        };
    }

    // double: with Large Worlds the vectors of the engine have 64 bit components.
    static bool CompareScalar(double a, double b, ComparisonOperator op) => op switch
    {
        ComparisonOperator.Greater => a > b,
        ComparisonOperator.Less => a < b,
        ComparisonOperator.GreaterOrEqual => a >= b,
        ComparisonOperator.LessOrEqual => a <= b,
        ComparisonOperator.Equal => a == b,
        ComparisonOperator.NotEqual => a != b,
        _ => false
    };

    public static bool Compare(in GameplayValue a, in GameplayValue b, ComparisonOperator op)
    {
        if (a.Type != b.Type) 
            return false;

        return a.Type switch
        {
            ValueType.Float => op switch
            {
                ComparisonOperator.Greater => a.FloatValue > b.FloatValue,
                ComparisonOperator.Less => a.FloatValue < b.FloatValue,
                ComparisonOperator.GreaterOrEqual => a.FloatValue >= b.FloatValue,
                ComparisonOperator.LessOrEqual => a.FloatValue <= b.FloatValue,
                ComparisonOperator.Equal => Math.Abs(a.FloatValue - b.FloatValue) < 0.001f,
                ComparisonOperator.NotEqual => Math.Abs(a.FloatValue - b.FloatValue) >= 0.001f,
                _ => false
            },
            ValueType.Int => op switch
            {
                ComparisonOperator.Greater => a.IntValue > b.IntValue,
                ComparisonOperator.Less => a.IntValue < b.IntValue,
                ComparisonOperator.GreaterOrEqual => a.IntValue >= b.IntValue,
                ComparisonOperator.LessOrEqual => a.IntValue <= b.IntValue,
                ComparisonOperator.Equal => a.IntValue == b.IntValue,
                ComparisonOperator.NotEqual => a.IntValue != b.IntValue,
                _ => false
            },
            ValueType.Bool => op switch
            {
                ComparisonOperator.Equal => a.BoolValue == b.BoolValue,
                ComparisonOperator.NotEqual => a.BoolValue != b.BoolValue,
                _ => false
            },
            ValueType.String => op switch
            {
                ComparisonOperator.Equal => a.StringValue == b.StringValue,
                ComparisonOperator.NotEqual => a.StringValue != b.StringValue,
                ComparisonOperator.Contains => a.StringValue.Contains(b.StringValue),
                _ => false
            },
            ValueType.Vector2 => CompareScalar(a.Vector2Value.ValuesSum, b.Vector2Value.ValuesSum, op),
            ValueType.Vector3 => CompareScalar(a.Vector3Value.ValuesSum, b.Vector3Value.ValuesSum, op),
            ValueType.Vector4 => CompareScalar(a.Vector4Value.ValuesSum, b.Vector4Value.ValuesSum, op),
            ValueType.Color => CompareScalar(a.ColorValue.ValuesSum, b.ColorValue.ValuesSum, op),
            ValueType.Quaternion => op switch
            {
                ComparisonOperator.Greater => a.QuaternionValue.Angle > b.QuaternionValue.Angle &&
                a.QuaternionValue.Axis.ValuesSum > b.QuaternionValue.Axis.ValuesSum,
                ComparisonOperator.Less => a.QuaternionValue.Angle < b.QuaternionValue.Angle &&
                a.QuaternionValue.Axis.ValuesSum < b.QuaternionValue.Axis.ValuesSum,
                ComparisonOperator.GreaterOrEqual => a.QuaternionValue.Angle >= b.QuaternionValue.Angle &&
                a.QuaternionValue.Axis.ValuesSum >= b.QuaternionValue.Axis.ValuesSum,
                ComparisonOperator.LessOrEqual => a.QuaternionValue.Angle <= b.QuaternionValue.Angle &&
                a.QuaternionValue.Axis.ValuesSum <= b.QuaternionValue.Axis.ValuesSum,
                ComparisonOperator.Equal => a.QuaternionValue.Angle == b.QuaternionValue.Angle &&
                a.QuaternionValue.Axis.ValuesSum == b.QuaternionValue.Axis.ValuesSum,
                ComparisonOperator.NotEqual => a.QuaternionValue.Angle != b.QuaternionValue.Angle ||
                a.QuaternionValue.Axis.ValuesSum != b.QuaternionValue.Axis.ValuesSum,
                _ => false
            },
            _ => false
        };
    }

    public static GameplayValue Lerp(in GameplayValue current, in GameplayValue target, float t)
    {
        t = Mathf.Saturate(t);

        if (current.Type != target.Type) 
            return target;

        return current.Type switch
        {
            ValueType.Float => new GameplayValue(Mathf.Lerp(current.FloatValue, target.FloatValue, t)),
            ValueType.Int => new GameplayValue(LerpInt(current.IntValue, target.IntValue, t)),
            ValueType.Vector2 => new GameplayValue(Vector2.Lerp(current.Vector2Value, target.Vector2Value, t)),
            ValueType.Vector3 => new GameplayValue(Vector3.Lerp(current.Vector3Value, target.Vector3Value, t)),
            ValueType.Vector4 => new GameplayValue(Vector4.Lerp(current.Vector4Value, target.Vector4Value, t)),
            ValueType.Color => new GameplayValue(Color.Lerp(current.ColorValue, target.ColorValue, t)),
            ValueType.Quaternion => new GameplayValue(Quaternion.Lerp(current.QuaternionValue, target.QuaternionValue, t)),
            ValueType.Matrix => new GameplayValue(LerpMatrix(current.MatrixValue, target.MatrixValue, t)),
            ValueType.Transform => new GameplayValue(Transform.Lerp(current.TransformValue, target.TransformValue, t)),
            // Booleans and strings cannot be blended: apply the target immediately.
            _ => target
        };
    }

    // Plain rounding stalls when the per-frame step is below 0.5, so always move at least one unit towards the target.
    static int LerpInt(int current, int target, float t)
    {
        var next = (int)MathF.Round(Mathf.Lerp(current, target, t));
        return next == current && current != target ? current + Math.Sign(target - current) : next;
    }

    // Under this (about 0.2 degrees) the two rotations are the same: element by element gives the same result, and ends exactly at the target.
    const float SameRotation = 1e-6f;

    // Element by element an object that turns would shrink on the way (to nothing, at half of a turn of 180 degrees): position, rotation and scale are blended apart.
    // What is not made of those three (a projection, a skew, a mirror, a scale of 0) is still blended element by element.
    static Matrix LerpMatrix(in Matrix current, in Matrix target, float t)
    {
        if (t <= 0f) return current;
        if (t >= 1f) return target;

        // Quaternion.Lerp and not Slerp: the one of the engine loses the target when the turn is of exactly 180 degrees.
        if (TryDecompose(current, out var scaleA, out var rotationA, out var positionA) && TryDecompose(target, out var scaleB, out var rotationB, out var positionB) &&
            Math.Abs(Quaternion.Dot(rotationA, rotationB)) < 1f - SameRotation)
            return Matrix.Transformation(Float3.Lerp(scaleA, scaleB, t), Quaternion.Lerp(rotationA, rotationB, t), Float3.Lerp(positionA, positionB, t));

        return Matrix.Lerp(current, target, t);
    }

    // False when the three parts put together do not give the matrix back.
    static bool TryDecompose(in Matrix matrix, out Float3 scale, out Quaternion rotation, out Float3 position)
    {
        const float tolerance = 1e-3f;
        matrix.Decompose(out scale, out rotation, out position);
        if (matrix.M14 != 0f || matrix.M24 != 0f || matrix.M34 != 0f || matrix.M44 != 1f) return false;

        var back = Matrix.Transformation(scale, rotation, position);
        return NearRow(matrix.M11, matrix.M12, matrix.M13, back.M11, back.M12, back.M13, tolerance * scale.X) &&
               NearRow(matrix.M21, matrix.M22, matrix.M23, back.M21, back.M22, back.M23, tolerance * scale.Y) &&
               NearRow(matrix.M31, matrix.M32, matrix.M33, back.M31, back.M32, back.M33, tolerance * scale.Z);
    }

    // Under, and not equal: a row of zeros has no direction. With NaN it is false too.
    static bool NearRow(float x, float y, float z, float backX, float backY, float backZ, float th) =>
        Math.Abs(x - backX) < th && Math.Abs(y - backY) < th && Math.Abs(z - backZ) < th;

    static bool NearColor(Color a, Color b, float th) =>
        Math.Abs(a.R - b.R) < th && Math.Abs(a.G - b.G) < th && Math.Abs(a.B - b.B) < th && Math.Abs(a.A - b.A) < th;

    static bool NearMatrix(in Matrix a, in Matrix b, float th) =>
        Math.Abs(a.M11 - b.M11) < th && Math.Abs(a.M12 - b.M12) < th && Math.Abs(a.M13 - b.M13) < th && Math.Abs(a.M14 - b.M14) < th &&
        Math.Abs(a.M21 - b.M21) < th && Math.Abs(a.M22 - b.M22) < th && Math.Abs(a.M23 - b.M23) < th && Math.Abs(a.M24 - b.M24) < th &&
        Math.Abs(a.M31 - b.M31) < th && Math.Abs(a.M32 - b.M32) < th && Math.Abs(a.M33 - b.M33) < th && Math.Abs(a.M34 - b.M34) < th &&
        Math.Abs(a.M41 - b.M41) < th && Math.Abs(a.M42 - b.M42) < th && Math.Abs(a.M43 - b.M43) < th && Math.Abs(a.M44 - b.M44) < th;

    public static bool IsNearTarget(in GameplayValue current, in GameplayValue target, float threshold = 0.01f)
    {
        if (current.Type != target.Type) 
            return false;

        return current.Type switch
        {
            ValueType.Float => Math.Abs(current.FloatValue - target.FloatValue) < threshold,
            ValueType.Vector2 => Vector2.Distance(current.Vector2Value, target.Vector2Value) < threshold,
            ValueType.Vector3 => Vector3.Distance(current.Vector3Value, target.Vector3Value) < threshold,
            ValueType.Vector4 => Vector4.Distance(current.Vector4Value, target.Vector4Value) < threshold,
            // q and -q are the same rotation
            ValueType.Quaternion => Math.Abs(Quaternion.Dot(current.QuaternionValue, target.QuaternionValue)) > 1.0f - threshold,
            ValueType.Int => current.IntValue == target.IntValue,
            ValueType.Color => NearColor(current.ColorValue, target.ColorValue, threshold),
            ValueType.Transform => Vector3.Distance(current.TransformValue.Translation, target.TransformValue.Translation) < threshold
                && Vector3.Distance(current.TransformValue.Scale, target.TransformValue.Scale) < threshold
                && Math.Abs(Quaternion.Dot(current.TransformValue.Orientation, target.TransformValue.Orientation)) > 1.0f - threshold,
            ValueType.Matrix => NearMatrix(current.MatrixValue, target.MatrixValue, threshold),
            ValueType.Bool => current.BoolValue == target.BoolValue,
            ValueType.String => current.StringValue == target.StringValue,
            ValueType.Texture => current.TextureValue == target.TextureValue,
            ValueType.CubeTexture => current.CubeTextureValue == target.CubeTextureValue,
            _ => true
        };
    }
}