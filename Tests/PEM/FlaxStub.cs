// Minimal stand-in for the FlaxEngine API used by OIDDA (compile + behaviour checks only). Not the engine.
using System;
using System.Collections.Generic;

namespace FlaxEditor.Content.Settings
{
    public class GameSettings { public string CompanyName = "C", ProductName = "P"; public static GameSettings Load() => new(); public static T Load<T>() where T : class => typeof(T) == typeof(NetworkSettings) ? NetworkSettings.Current as T : null; }
    public class NetworkSettings { public static NetworkSettings Current; public string NetworkDriver; }
}

namespace FlaxEngine.Json
{
    // The engine uses Newtonsoft: public fields, invariant numbers, an exception for a text that cannot be read, null for an empty one.
    public static class JsonSerializer
    {
        static readonly System.Text.Json.JsonSerializerOptions O = new() { IncludeFields = true, IgnoreReadOnlyProperties = true, WriteIndented = true,
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
        public static string Serialize(object obj, bool isManagedOnly = false) => System.Text.Json.JsonSerializer.Serialize(obj, obj.GetType(), O);
        public static T Deserialize<T>(string json) => string.IsNullOrEmpty(json) ? default : System.Text.Json.JsonSerializer.Deserialize<T>(json, O);
    }
}

namespace FlaxEngine.Utilities { public static class RandomUtil { public static Random Random = new(1); } public static class RandomExt { public static float NextFloat(this Random r) => (float)r.NextDouble(); } }

namespace FlaxEngine
{
    [AttributeUsage(AttributeTargets.All)] public class TooltipAttribute : Attribute { public TooltipAttribute(string t) { } }
    [AttributeUsage(AttributeTargets.All)] public class RangeAttribute : Attribute { public RangeAttribute(float a, float b) { } }
    [AttributeUsage(AttributeTargets.All)] public class VisibleIfAttribute : Attribute { public VisibleIfAttribute(string n, bool invert = false) { } }
    [AttributeUsage(AttributeTargets.All)] public class EditorDisplayAttribute : Attribute { public EditorDisplayAttribute(string g = null, string n = null) { } }
    [AttributeUsage(AttributeTargets.All)] public class EditorOrderAttribute : Attribute { public EditorOrderAttribute(int o) { } }
    [AttributeUsage(AttributeTargets.All)] public class HideInEditorAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.All)] public class SerializeAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.All)] public class NoSerializeAttribute : Attribute { }
    [AttributeUsage(AttributeTargets.All)] public class CategoryAttribute : Attribute { public CategoryAttribute(string name) { } }
    [AttributeUsage(AttributeTargets.All)] public class CollectionAttribute : Attribute { public enum DisplayType { Default, Header, Inline } public DisplayType Display; }

    public static class Mathf
    {
        public static float Clamp(float v, float a, float b) => v < a ? a : v > b ? b : v;
        public static int Clamp(int v, int a, int b) => v < a ? a : v > b ? b : v;
        public static float Saturate(float v) => Clamp(v, 0f, 1f);
        public static float Lerp(float a, float b, float t) => a + (b - a) * t;
        public static float Max(float a, float b) => Math.Max(a, b);
        public static float Min(float a, float b) => Math.Min(a, b);
        public static float Abs(float a) => Math.Abs(a);
        public static float Pow(float a, float b) => (float)Math.Pow(a, b);
        public static float SmoothStep(float from, float to, float t) { t = Saturate(t); t = -2f * t * t * t + 3f * t * t; return to * t + from * (1f - t); }
    }

    public static class Time { public static float GameTime; public static float DeltaTime = 1f / 60f; public static float UnscaledGameTime, UnscaledDeltaTime = 1f / 60f; }
    public static class Debug
    {
        public static List<string> Lines = new();
        public static void Log(object m) => Lines.Add("L " + m);
        public static void LogWarning(object m) => Lines.Add("W " + m);
        public static void LogError(object m) => Lines.Add("E " + m);
    }

    public class Object { public static implicit operator bool(Object o) => o is not null; }
    public class Asset : Object { public Guid ID; public bool IsVirtual; }
    // A test decides which assets there are, and sees which ones are asked for.
    public static class Content { public static Func<Guid, Type, Asset> Loader; public static T LoadAsync<T>(Guid id) where T : Asset => Loader?.Invoke(id, typeof(T)) as T; }
    public class Texture : Asset { }
    public class CubeTexture : Asset { }
    public class JsonAsset : Asset { public T CreateInstance<T>() where T : new() => new T(); }
    public struct JsonAssetReference<T> where T : class
    {
        public T Instance;
        public static implicit operator bool(JsonAssetReference<T> r) => r.Instance != null;
    }
    public class GameplayGlobals : Asset
    {
        public Dictionary<string, object> Values = new();
        public void ResetValues() { }
        public object GetValue(string n) => Values.TryGetValue(n, out var v) ? v : null;
        public T GetValue<T>(string n) => Values.TryGetValue(n, out var v) && v is T t ? t : default;
        // The engine has no Vector type of its own: what goes in as a Vector3 comes out as a Float3 (Variant.h, MUtils.cpp).
        // ... and a name that is not there is ignored (seen in the engine, 1.13).
        public void SetValue(string n, object v) { if (Values.ContainsKey(n)) Values[n] = v switch { Vector2 a => (Float2)a, Vector3 b => (Float3)b, Vector4 c => (Float4)c, _ => v }; }
    }
    // The main thread is the one that loads the program (its id is not always 1). Scripting.Update is called by a test, where the engine would do it at each update.
    public static class Platform
    {
        static int _main; [System.Runtime.CompilerServices.ModuleInitializer] internal static void Remember() => _main = Environment.CurrentManagedThreadId;
        public static bool IsInMainThread => Environment.CurrentManagedThreadId == _main;
    }
    public static class Scripting
    {
        static readonly List<Action> Waiting = new();
        public static void InvokeOnUpdate(Action action) { lock (Waiting) Waiting.Add(action); }
        public static void Update() { Action[] now; lock (Waiting) { now = Waiting.ToArray(); Waiting.Clear(); } foreach (var a in now) a(); }
    }
    public class SettingsBase { }
    public class Actor : Object { public string Name = "A"; }
    public class Scene : Actor { public string SceneTag; public Script Found; public bool HasTag(Tag t) => SceneTag != null && SceneTag == t.Name; public T FindScript<T>() where T : Script => Found as T; }
    public struct Tag { public string Name; }
    public static class Tags { public static Tag Get(string s) => new Tag { Name = s }; }
    public class Script : Object
    {
        public virtual void OnStart() { } public virtual void OnEnable() { } public virtual void OnDisable() { }
        public virtual void OnUpdate() { } public virtual void OnFixedUpdate() { } public virtual void OnDestroy() { } public virtual void OnAwake() { }
    }
    public static class Level
    {
        public static event Action<Scene, Guid> SceneLoaded, SceneUnloaded;
        public static T[] GetScripts<T>(Actor a) where T : Script => Array.Empty<T>();
    }
    public static class Engine { public static bool IsPlayMode = true, IsEditor; public static int? Exit; public static void RequestExit(int exitCode = 0) => Exit = exitCode; public static JsonAsset GetCustomSettings(string k) => null; }
    public class PluginDescription { public string Name, Category, Author, RepositoryUrl, Description; public Version Version; public bool IsAlpha, IsBeta; }
    public class Plugin : Object { protected PluginDescription _description; public virtual void Initialize() { } public virtual void Deinitialize() { } }
    public class GamePlugin : Plugin { }
    public static class PluginManager { public static T GetPlugin<T>() where T : Plugin => null; }

    public struct Vector2
    {
        public float X, Y; public Vector2(float x, float y) { X = x; Y = y; }
        public float Length => MathF.Sqrt(X * X + Y * Y);
        public static readonly Vector2 Zero = default;
        public float ValuesSum => X + Y;
        public static Vector2 operator +(Vector2 a, Vector2 b) => new(a.X + b.X, a.Y + b.Y);
        public static Vector2 operator -(Vector2 a, Vector2 b) => new(a.X - b.X, a.Y - b.Y);
        public static Vector2 operator *(Vector2 a, Vector2 b) => new(a.X * b.X, a.Y * b.Y);
        public static Vector2 operator /(Vector2 a, Vector2 b) => new(a.X / b.X, a.Y / b.Y);
        public static Vector2 operator *(Vector2 a, float s) => new(a.X * s, a.Y * s);
        public static Vector2 operator /(Vector2 a, float s) => new(a.X / s, a.Y / s);
        public static bool operator ==(Vector2 a, Vector2 b) => a.X == b.X && a.Y == b.Y;
        public static bool operator !=(Vector2 a, Vector2 b) => !(a == b);
        public override bool Equals(object o) => o is Vector2 v && v == this; public override int GetHashCode() => 0;
        public static Vector2 Lerp(Vector2 a, Vector2 b, float t) => a + (b - a) * t;
        public static float Distance(Vector2 a, Vector2 b) => (a - b).Length;
        public static Vector2 Clamp(Vector2 v, Vector2 a, Vector2 b) => new(Mathf.Clamp(v.X, a.X, b.X), Mathf.Clamp(v.Y, a.Y, b.Y));
        public static Vector2 Min(Vector2 a, Vector2 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y));
        public static Vector2 Max(Vector2 a, Vector2 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }
    public struct Vector3
    {
        public float X, Y, Z; public Vector3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z);
        public static readonly Vector3 Zero = default;
        public float ValuesSum => X + Y + Z;
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vector3 operator *(Vector3 a, Vector3 b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);
        public static Vector3 operator /(Vector3 a, Vector3 b) => new(a.X / b.X, a.Y / b.Y, a.Z / b.Z);
        public static Vector3 operator *(Vector3 a, float s) => new(a.X * s, a.Y * s, a.Z * s);
        public static Vector3 operator /(Vector3 a, float s) => new(a.X / s, a.Y / s, a.Z / s);
        public static bool operator ==(Vector3 a, Vector3 b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;
        public static bool operator !=(Vector3 a, Vector3 b) => !(a == b);
        public override bool Equals(object o) => o is Vector3 v && v == this; public override int GetHashCode() => 0;
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => a + (b - a) * t;
        public static float Distance(Vector3 a, Vector3 b) => (a - b).Length;
        public static Vector3 Clamp(Vector3 v, Vector3 a, Vector3 b) => new(Mathf.Clamp(v.X, a.X, b.X), Mathf.Clamp(v.Y, a.Y, b.Y), Mathf.Clamp(v.Z, a.Z, b.Z));
        public static Vector3 Min(Vector3 a, Vector3 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
        public static Vector3 Max(Vector3 a, Vector3 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
    }
    public struct Vector4
    {
        public float X, Y, Z, W; public Vector4(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
        public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z + W * W);
        public static readonly Vector4 Zero = default;
        public float ValuesSum => X + Y + Z + W;
        public static Vector4 operator +(Vector4 a, Vector4 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.W + b.W);
        public static Vector4 operator -(Vector4 a, Vector4 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z, a.W - b.W);
        public static Vector4 operator *(Vector4 a, Vector4 b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z, a.W * b.W);
        public static Vector4 operator /(Vector4 a, Vector4 b) => new(a.X / b.X, a.Y / b.Y, a.Z / b.Z, a.W / b.W);
        public static Vector4 operator *(Vector4 a, float s) => new(a.X * s, a.Y * s, a.Z * s, a.W * s);
        public static Vector4 operator /(Vector4 a, float s) => new(a.X / s, a.Y / s, a.Z / s, a.W / s);
        public static bool operator ==(Vector4 a, Vector4 b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.W == b.W;
        public static bool operator !=(Vector4 a, Vector4 b) => !(a == b);
        public override bool Equals(object o) => o is Vector4 v && v == this; public override int GetHashCode() => 0;
        public static Vector4 Lerp(Vector4 a, Vector4 b, float t) => a + (b - a) * t;
        public static float Distance(Vector4 a, Vector4 b) => (a - b).Length;
        public static Vector4 Clamp(Vector4 v, Vector4 a, Vector4 b) => new(Mathf.Clamp(v.X, a.X, b.X), Mathf.Clamp(v.Y, a.Y, b.Y), Mathf.Clamp(v.Z, a.Z, b.Z), Mathf.Clamp(v.W, a.W, b.W));
        public static Vector4 Min(Vector4 a, Vector4 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z), Math.Min(a.W, b.W));
        public static Vector4 Max(Vector4 a, Vector4 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z), Math.Max(a.W, b.W));
    }
    public struct Float3
    {
        public float X, Y, Z; public Float3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z);
        public static implicit operator Float3(Vector3 v) => new(v.X, v.Y, v.Z); public static implicit operator Vector3(Float3 v) => new(v.X, v.Y, v.Z);
        public static Float3 Lerp(Float3 a, Float3 b, float t) => new(Mathf.Lerp(a.X, b.X, t), Mathf.Lerp(a.Y, b.Y, t), Mathf.Lerp(a.Z, b.Z, t));
    }
    public struct Float2
    {
        public float X, Y; public Float2(float x, float y) { X = x; Y = y; }
        public float Length => (float)Math.Sqrt(X * X + Y * Y);
        public static implicit operator Float2(Vector2 v) => new((float)v.X, (float)v.Y); public static implicit operator Vector2(Float2 v) => new((float)v.X, (float)v.Y);
    }
    public struct Double2
    {
        public double X, Y; public Double2(double x, double y) { X = x; Y = y; }
        public double Length => (double)Math.Sqrt(X * X + Y * Y);
        public static implicit operator Double2(Vector2 v) => new(v.X, v.Y); public static implicit operator Vector2(Double2 v) => new((float)v.X, (float)v.Y);
        public static implicit operator Float2(Double2 v) => new((float)v.X, (float)v.Y); public static implicit operator Double2(Float2 v) => new(v.X, v.Y);
    }
    public struct Double3
    {
        public double X, Y, Z; public Double3(double x, double y, double z) { X = x; Y = y; Z = z; }
        public double Length => (double)Math.Sqrt(X * X + Y * Y + Z * Z);
        public static implicit operator Double3(Vector3 v) => new(v.X, v.Y, v.Z); public static implicit operator Vector3(Double3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
        public static implicit operator Float3(Double3 v) => new((float)v.X, (float)v.Y, (float)v.Z); public static implicit operator Double3(Float3 v) => new(v.X, v.Y, v.Z);
    }
    public struct Float4
    {
        public float X, Y, Z, W; public Float4(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
        public float Length => (float)Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
        public static implicit operator Float4(Vector4 v) => new((float)v.X, (float)v.Y, (float)v.Z, (float)v.W); public static implicit operator Vector4(Float4 v) => new((float)v.X, (float)v.Y, (float)v.Z, (float)v.W);
    }
    public struct Double4
    {
        public double X, Y, Z, W; public Double4(double x, double y, double z, double w) { X = x; Y = y; Z = z; W = w; }
        public double Length => (double)Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
        public static implicit operator Double4(Vector4 v) => new(v.X, v.Y, v.Z, v.W); public static implicit operator Vector4(Double4 v) => new((float)v.X, (float)v.Y, (float)v.Z, (float)v.W);
        public static implicit operator Float4(Double4 v) => new((float)v.X, (float)v.Y, (float)v.Z, (float)v.W); public static implicit operator Double4(Float4 v) => new(v.X, v.Y, v.Z, v.W);
    }
    public struct Quaternion
    {
        public float X, Y, Z, W; public Quaternion(float x, float y, float z, float w) { X = x; Y = y; Z = z; W = w; }
        public float Length => MathF.Sqrt(X * X + Y * Y + Z * Z + W * W);
        public static readonly Quaternion Identity = new(0, 0, 0, 1);
        public float Angle => 0f; public Vector3 Axis => default;
        public static float Dot(Quaternion a, Quaternion b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
        // As the engine: the shortest way, and the result is normalized.
        public static Quaternion Lerp(Quaternion a, Quaternion b, float t)
        {
            float i = 1f - t, s = Dot(a, b) >= 0f ? t : -t;
            var q = new Quaternion(i * a.X + s * b.X, i * a.Y + s * b.Y, i * a.Z + s * b.Z, i * a.W + s * b.W);
            float length = q.Length;
            return length > 0f ? new(q.X / length, q.Y / length, q.Z / length, q.W / length) : q;
        }
        public static Quaternion operator *(Quaternion a, Quaternion b) => a;
        public static Quaternion operator +(Quaternion a, Quaternion b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.W + b.W);
        public static Quaternion operator -(Quaternion a, Quaternion b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z, a.W - b.W);
        public static bool operator ==(Quaternion a, Quaternion b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.W == b.W;
        public static bool operator !=(Quaternion a, Quaternion b) => !(a == b);
        public override bool Equals(object o) => o is Quaternion v && v == this; public override int GetHashCode() => 0;
    }
    public struct Color
    {
        public float R, G, B, A; public Color(float r, float g, float b, float a = 1f) { R = r; G = g; B = b; A = a; }
        public float ValuesSum => R + G + B + A;
        public static readonly Color White = new(1, 1, 1, 1);
        public static Color operator +(Color a, Color b) => new(a.R + b.R, a.G + b.G, a.B + b.B, a.A + b.A);
        public static Color operator -(Color a, Color b) => new(a.R - b.R, a.G - b.G, a.B - b.B, a.A - b.A);
        public static Color operator *(Color a, Color b) => new(a.R * b.R, a.G * b.G, a.B * b.B, a.A * b.A);
        public static Color operator /(Color a, Color b) => new(a.R / b.R, a.G / b.G, a.B / b.B, a.A / b.A);
        public static Color operator *(Color a, float s) => new(a.R * s, a.G * s, a.B * s, a.A * s);
        public static bool operator ==(Color a, Color b) => a.R == b.R && a.G == b.G && a.B == b.B && a.A == b.A;
        public static bool operator !=(Color a, Color b) => !(a == b);
        public override bool Equals(object o) => o is Color v && v == this; public override int GetHashCode() => 0;
        public static Color Lerp(Color a, Color b, float t) => a + (b - a) * t;
    }
    public struct Transform
    {
        public Vector3 Translation; public Quaternion Orientation; public Vector3 Scale;
        public Transform(Vector3 translation, Quaternion orientation, Float3 scale) { Translation = translation; Orientation = orientation; Scale = new Vector3(scale.X, scale.Y, scale.Z); }
        public static readonly Transform Default = new() { Orientation = Quaternion.Identity, Scale = new Vector3(1, 1, 1) };
        public static Transform operator +(Transform a, Transform b) => new() { Translation = a.Translation + b.Translation, Orientation = a.Orientation, Scale = a.Scale };
        public static Transform operator -(Transform a, Transform b) => new() { Translation = a.Translation - b.Translation, Orientation = a.Orientation, Scale = a.Scale };
        public static Transform Lerp(Transform a, Transform b, float t) => new() { Translation = Vector3.Lerp(a.Translation, b.Translation, t), Orientation = Quaternion.Lerp(a.Orientation, b.Orientation, t), Scale = Vector3.Lerp(a.Scale, b.Scale, t) };
        public static bool operator ==(Transform a, Transform b) => a.Translation == b.Translation && a.Orientation == b.Orientation && a.Scale == b.Scale;
        public static bool operator !=(Transform a, Transform b) => !(a == b);
        public override bool Equals(object o) => o is Transform v && v == this; public override int GetHashCode() => 0;
    }
    public struct Matrix
    {
        public Float3 TranslationVector { get => new(M41, M42, M43); set { M41 = value.X; M42 = value.Y; M43 = value.Z; } }
        public float M11, M12, M13, M14, M21, M22, M23, M24, M31, M32, M33, M34, M41, M42, M43, M44;
        public Matrix(float m11, float m12, float m13, float m14, float m21, float m22, float m23, float m24, float m31, float m32, float m33, float m34, float m41, float m42, float m43, float m44) { M11 = m11; M12 = m12; M13 = m13; M14 = m14; M21 = m21; M22 = m22; M23 = m23; M24 = m24; M31 = m31; M32 = m32; M33 = m33; M34 = m34; M41 = m41; M42 = m42; M43 = m43; M44 = m44; }
        public static Matrix operator /(Matrix a, Matrix b) => a;
        public static readonly Matrix Zero = default;
        public static readonly Matrix Identity = new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
        float[] Values => new[] { M11, M12, M13, M14, M21, M22, M23, M24, M31, M32, M33, M34, M41, M42, M43, M44 };
        // Element by element, as the engine.
        public static Matrix Lerp(Matrix a, Matrix b, float t)
        {
            float[] x = a.Values, y = b.Values, v = new float[16];
            for (int i = 0; i < 16; i++) v[i] = Mathf.Lerp(x[i], y[i], t);
            return new Matrix(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
        }
        // The same steps as Matrix.Transformation and Matrix.Decompose of the engine (rows are the axes).
        public static Matrix Transformation(Float3 s, Quaternion q, Float3 t) => new(
            (1f - 2f * (q.Y * q.Y + q.Z * q.Z)) * s.X, 2f * (q.X * q.Y + q.Z * q.W) * s.X, 2f * (q.Z * q.X - q.Y * q.W) * s.X, 0f,
            2f * (q.X * q.Y - q.Z * q.W) * s.Y, (1f - 2f * (q.Z * q.Z + q.X * q.X)) * s.Y, 2f * (q.Y * q.Z + q.X * q.W) * s.Y, 0f,
            2f * (q.Z * q.X + q.Y * q.W) * s.Z, 2f * (q.Y * q.Z - q.X * q.W) * s.Z, (1f - 2f * (q.Y * q.Y + q.X * q.X)) * s.Z, 0f,
            t.X, t.Y, t.Z, 1f);
        public void Decompose(out Float3 scale, out Quaternion rotation, out Float3 translation)
        {
            translation = TranslationVector;
            scale = new Float3(new Float3(M11, M12, M13).Length, new Float3(M21, M22, M23).Length, new Float3(M31, M32, M33).Length);
            rotation = Quaternion.Identity;
            if (scale.X < 1e-6f || scale.Y < 1e-6f || scale.Z < 1e-6f) return;
            float a = M11 / scale.X, b = M12 / scale.X, c = M13 / scale.X, d = M21 / scale.Y, e = M22 / scale.Y, f = M23 / scale.Y, g = M31 / scale.Z, h = M32 / scale.Z, i = M33 / scale.Z;
            float r, k;
            if (a + e + i > 0f) { r = MathF.Sqrt(a + e + i + 1f); k = 0.5f / r; rotation = new((f - h) * k, (g - c) * k, (b - d) * k, r * 0.5f); }
            else if (a >= e && a >= i) { r = MathF.Sqrt(1f + a - e - i); k = 0.5f / r; rotation = new(0.5f * r, (b + d) * k, (c + g) * k, (f - h) * k); }
            else if (e > i) { r = MathF.Sqrt(1f + e - a - i); k = 0.5f / r; rotation = new((d + b) * k, 0.5f * r, (h + f) * k, (g - c) * k); }
            else { r = MathF.Sqrt(1f + i - a - e); k = 0.5f / r; rotation = new((g + c) * k, (h + f) * k, 0.5f * r, (b - d) * k); }
        }
        public static Matrix operator +(Matrix a, Matrix b) => a;
        public static Matrix operator -(Matrix a, Matrix b) => a;
        public static Matrix operator *(Matrix a, Matrix b) => a;
        public static Matrix operator *(Matrix a, float s) => a;
        public static bool operator ==(Matrix a, Matrix b) => a.Values.AsSpan().SequenceEqual(b.Values);
        public static bool operator !=(Matrix a, Matrix b) => !(a == b);
        public override bool Equals(object o) => o is Matrix v && v == this; public override int GetHashCode() => 0;
    }
    public struct BoundingBox { public Vector3 Minimum, Maximum; public BoundingBox(Vector3 minimum, Vector3 maximum) { Minimum = minimum; Maximum = maximum; } public static readonly BoundingBox Default = default; }
    public struct BoundingSphere { public Vector3 Center; public float Radius; public BoundingSphere(Vector3 center, float radius) { Center = center; Radius = radius; } public static readonly BoundingSphere Default = default; }
    public struct Rectangle
    {
        public Vector2 Location, Size;
        public Rectangle(float x, float y, float width, float height) { Location = new Vector2(x, y); Size = new Vector2(width, height); }
        public float X => Location.X; public float Y => Location.Y; public float Width => Size.X; public float Height => Size.Y;
    }
}
