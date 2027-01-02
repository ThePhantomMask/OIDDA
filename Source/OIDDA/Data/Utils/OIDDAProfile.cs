using FlaxEngine;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OIDDA.Data;

/// <summary>
/// The part of a player's state that is kept between sessions: their values, their personal Director and their age. It is written
/// as one small, versioned block of bytes. Group state and the group weight are not part of it (the game sets those at run time),
/// and neither are the smoothing, the delays and the timers.
/// </summary>
/// <remarks>
/// Numbers are stored as 32-bit floats, so a position keeps float precision even with large worlds. A texture is stored as its
/// asset id and loaded again when the profile is restored; a texture that was created at run time (virtual) or is missing is left out.
/// On restore a value is applied only if the player already has a value of the same type under that name, or none at all.
/// A value that makes no sense is neither saved nor accepted: a number that is not finite, a sphere with a negative radius, a box whose minimum is above its
/// maximum, a rotation that is almost zero. A rotation that is not normalized is normalized; one that is all zeros (never set) becomes no rotation.
/// With the values it is written which of them a client only said (see <see cref="OIDDAStateOrigin"/>). A block of version 1 does not have that, so its origin is <see cref="OIDDAProfileOrigin.Unknown"/>.
/// </remarks>
public static class OIDDAProfile
{
    /// <summary> Version of the byte format that is written. Those from <see cref="OldestVersion"/> on can be read; a block with another version is ignored. </summary>
    public const byte Version = 2;

    public const byte OldestVersion = 1;

    public const int MaxValues = 256;
    public const int MaxNameLength = 64;
    public const int MaxStringLength = 4096;

    /// <summary> Biggest profile, in bytes: a bigger one is not written and is not read. </summary>
    public const int MaxBytes = 64 * 1024;

    // Throws on bytes that are not text, instead of replacing them.
    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // Next to the tag of a value, from version 2: a client said it, and nobody verified it.
    const byte UnverifiedBit = 0x80;

    // Written to disk: never renumber.
    enum Tag : byte
    {
        Float = 1, Int = 2, Bool = 3, String = 4, Vector2 = 5, Vector3 = 6, Vector4 = 7, Color = 8, Quaternion = 9, Transform = 10,
        BoundingBox = 11, BoundingSphere = 12, Rectangle = 13, Matrix = 14, Texture = 15, CubeTexture = 16
    }

    /// <summary>
    /// The profile of a player, or null if it cannot be made (no store, or bigger than <see cref="MaxBytes"/>). Values of a type
    /// that cannot be saved, that make no sense (see the remarks of <see cref="OIDDAProfile"/>), with a name that is empty, too long or not valid text, or beyond
    /// <see cref="MaxValues"/>, are left out.
    /// </summary>
    public static byte[] Capture(OIDDAContext context)
    {
        if (context == null || context.Store == null || !context.Store.IsValid || context.Director == null) return null;

        var director = context.Director;
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);

        w.Write(Version);
        w.Write(DateTime.UtcNow.Ticks);
        w.Write(FiniteOr0(context.Age));
        w.Write((byte)director.CurrentState);
        w.Write(FiniteOr0(director.CurrentIntensity));
        w.Write(FiniteOr0(director.StressLevel));
        w.Write(FiniteOr0(director.FatigueLevel));
        w.Write(FiniteOr0(director.EngagementLevel));
        w.Write(FiniteOr0(director.StateTimer));
        w.Write((byte)context.Origin.Profile);

        w.Flush();
        long countAt = stream.Position;
        w.Write((ushort)0);

        int count = 0;
        foreach (var pair in context.Store.Values)
        {
            if (count >= MaxValues) break;
            if (string.IsNullOrEmpty(pair.Key) || pair.Key.Length > MaxNameLength || !IsText(pair.Key)) continue;

            w.Flush();
            long start = stream.Position;
            if (TryWrite(w, pair.Key, pair.Value, context.Origin.IsUnverified(pair.Key)))
            {
                count++;
                continue;
            }

            w.Flush();
            stream.SetLength(start);
            stream.Position = start;
        }

        w.Flush();
        stream.Position = countAt;
        w.Write((ushort)count);
        w.Flush();

        return stream.Length > MaxBytes ? null : stream.ToArray();
    }

    /// <summary>
    /// Puts a profile back into a player: the Director state, the age and the values. The block is first read and checked as a whole (version, sizes, names,
    /// types, and that every number makes sense): if anything in it is wrong false is returned and the player is left as it was.
    /// If a write fails, those before it are undone. A store that could not undo them (see <see cref="IRemovableValueStore"/>) is not written to at all.
    /// </summary>
    public static bool TryRestore(OIDDAContext context, byte[] data) => TryRestore(context, data, out _);

    /// <summary> Same as the other overload, and tells what happened. Every result but <see cref="ProfileRestoreResult.RollbackFailed"/> leaves the player either restored or untouched. </summary>
    public static bool TryRestore(OIDDAContext context, byte[] data, out ProfileRestoreResult result)
    {
        result = Restore(context, data, null);
        return result == ProfileRestoreResult.Restored;
    }

    /// <summary>
    /// Same as <see cref="TryRestore(OIDDAContext, byte[], out ProfileRestoreResult)"/> for a profile that is clean. From one that is <see cref="OIDDAProfileOrigin.Unverified"/> or
    /// <see cref="OIDDAProfileOrigin.Unknown"/> only the age and the values that can be trusted are taken: not those a client said, not those that <paramref name="leaveOut"/> names, and not the Director,
    /// which worked on them. The player then has what it had for them, and its state counts as <see cref="OIDDAProfileOrigin.Cleaned"/>.
    /// </summary>
    public static bool TryRestoreCleaned(OIDDAContext context, byte[] data, Func<string, bool> leaveOut, out ProfileRestoreResult result)
    {
        result = Restore(context, data, leaveOut ?? (_ => false));
        return result == ProfileRestoreResult.Restored;
    }

    /// <summary> What is known about the values of a profile. False if the block is not a profile. </summary>
    public static bool TryReadOrigin(byte[] data, out OIDDAProfileOrigin origin)
    {
        bool valid = TryDecode(data, out var profile);
        origin = valid ? profile.Origin : OIDDAProfileOrigin.Unknown;
        return valid;
    }

    static ProfileRestoreResult Restore(OIDDAContext context, byte[] data, Func<string, bool> leaveOut)
    {
        if (context == null || context.Store == null || context.Director == null) return ProfileRestoreResult.NoPlayer;
        if (!TryDecode(data, out var profile)) return ProfileRestoreResult.Invalid;

        var store = context.Store;
        bool clean = leaveOut != null && profile.Origin is OIDDAProfileOrigin.Unverified or OIDDAProfileOrigin.Unknown;
        var origins = new List<(string, bool)>(profile.Values.Count);
        var writes = new List<(string Name, object Value)>(profile.Values.Count);
        Dictionary<string, object> before;
        bool adds = false;
        try
        {
            if (!store.IsValid) return ProfileRestoreResult.NoPlayer;

            // What can be applied is decided, and the textures loaded, before anything is written. A copy: a store may give out the very values it is going to change.
            before = new Dictionary<string, object>(store.Values);
            foreach (var (name, value, unverified) in profile.Values)
            {
                if (clean && (unverified || leaveOut(name))) continue;
                bool exists = before.TryGetValue(name, out var existing);
                if (!TryFit(value, existing, out var fitted)) continue;
                writes.Add((name, fitted));
                origins.Add((name, unverified));
                adds |= !exists;
            }
        }
        catch (Exception e)
        {
            Debug.LogError($"[OIDDA] A profile could not be applied to player {context.PlayerId} ({e.GetType().Name}): nothing was written, the player keeps its values.");
            return ProfileRestoreResult.RolledBack;
        }

        if (adds && store is not IRemovableValueStore)
        {
            Debug.LogError($"[OIDDA] A profile was not applied to player {context.PlayerId}: it adds variables, and {store.GetType().Name} could not take them away if a write failed (it does not implement IRemovableValueStore).");
            return ProfileRestoreResult.NotSupported;
        }

        var director = context.Director;
        var (state, intensity, stress, fatigue, engagement, timer, age) = (director.CurrentState, director.CurrentIntensity, director.StressLevel, director.FatigueLevel, director.EngagementLevel, director.StateTimer, context.Age);
        int attempted = 0;
        try
        {
            foreach (var (name, value) in writes)
            {
                attempted++; // also the one that throws: it may have written something
                store.SetValue(name, value);
            }

            if (!clean) director.RestoreState(profile.State, Mathf.Clamp(profile.Intensity, 0f, 100f), Mathf.Clamp(profile.Stress, 0f, 100f),
                Mathf.Clamp(profile.Fatigue, 0f, 100f), Mathf.Clamp(profile.Engagement, 0f, 100f), Mathf.Clamp(profile.StateTimer, 0f, 1000000f));
            context.RestoreAge(Mathf.Clamp(profile.Age, 0f, 1000000000f));
            context.RestartForecasts();
            context.Origin.Add(clean ? OIDDAProfileOrigin.Cleaned : profile.Origin, origins);
            return ProfileRestoreResult.Restored;
        }
        catch (Exception e)
        {
            director.RestoreState(state, intensity, stress, fatigue, engagement, timer);
            context.RestoreAge(age);

            int wrong = Undo(store, writes, attempted, before, out var undoError);
            if (wrong == 0)
            {
                Debug.LogError($"[OIDDA] A profile could not be applied to player {context.PlayerId} ({e.GetType().Name}): the player keeps its values.");
                return ProfileRestoreResult.RolledBack;
            }

            Debug.LogError($"[OIDDA] A profile could not be applied to player {context.PlayerId} ({e.GetType().Name}), and the store did not take the old values back ({undoError}; {wrong} wrong): " +
                           "the player has some values of the profile. Do not save it, and reset it or restore the profile again.");
            return ProfileRestoreResult.RollbackFailed;
        }
    }

    /// <summary> True if <see cref="TryRestore(OIDDAContext, byte[])"/> would accept the block. Nothing is applied. </summary>
    public static bool IsValid(byte[] data) => TryDecode(data, out _);

    sealed class Decoded
    {
        public DirectorState State;
        public OIDDAProfileOrigin Origin = OIDDAProfileOrigin.Unknown;
        public float Age, Intensity, Stress, Fatigue, Engagement, StateTimer;
        public readonly List<(string Name, object Value, bool Unverified)> Values = new();
    }

    // A texture that has not been loaded yet: nothing is loaded for a block that turns out to be wrong.
    readonly struct AssetId
    {
        public readonly Guid Id;
        public readonly bool IsCube;

        public AssetId(Guid id, bool isCube)
        {
            Id = id;
            IsCube = isCube;
        }

        public object Load() => IsCube ? Content.LoadAsync<CubeTexture>(Id) : Content.LoadAsync<Texture>(Id);
    }

    static bool TryDecode(byte[] data, out Decoded profile)
    {
        profile = null;
        if (data == null || data.Length < 2 || data.Length > MaxBytes) return false;

        try
        {
            using var r = new BinaryReader(new MemoryStream(data, false), StrictUtf8);
            byte version = r.ReadByte();
            if (version is < OldestVersion or > Version) return false;
            if (!IsDate(r.ReadInt64())) return false;

            var p = new Decoded { Age = r.ReadSingle() };
            byte state = r.ReadByte();
            p.Intensity = r.ReadSingle();
            p.Stress = r.ReadSingle();
            p.Fatigue = r.ReadSingle();
            p.Engagement = r.ReadSingle();
            p.StateTimer = r.ReadSingle();

            if (!AreFinite(p.Age, p.Intensity, p.Stress, p.Fatigue, p.Engagement, p.StateTimer)) return false;
            if (!Enum.IsDefined(typeof(DirectorState), (int)state)) return false;
            p.State = (DirectorState)state;

            if (version >= 2)
            {
                p.Origin = (OIDDAProfileOrigin)r.ReadByte();
                if (p.Origin > OIDDAProfileOrigin.Unknown) return false;
            }

            int count = r.ReadUInt16();
            if (count > MaxValues) return false;

            var names = new HashSet<string>();
            for (int i = 0; i < count; i++)
            {
                var name = r.ReadString();
                if (name.Length == 0 || name.Length > MaxNameLength || !names.Add(name)) return false;
                byte tag = r.ReadByte();
                bool unverified = version >= 2 && (tag & UnverifiedBit) != 0;
                if (unverified)
                {
                    if (p.Origin < OIDDAProfileOrigin.Unverified) return false; // it says that there are none
                    tag &= unchecked((byte)~UnverifiedBit);
                }
                if (!TryRead(r, (Tag)tag, out var value)) return false;
                p.Values.Add((name, value, unverified));
            }

            if (r.BaseStream.Position != r.BaseStream.Length) return false;

            profile = p;
            return true;
        }
        catch (Exception e) when (e is IOException or DecoderFallbackException or ArgumentException or FormatException)
        {
            return false; // cut short, or not text where text should be
        }
    }

    // The value to write in place of the existing one. False if the variable now has another type, or the texture is gone: then it is skipped.
    static bool TryFit(object value, object existing, out object fitted)
    {
        fitted = null;
        if (value is AssetId asset)
        {
            if (existing != null && !(asset.IsCube ? existing is CubeTexture : existing is Texture)) return false;
            fitted = asset.Load();
        }
        else if (existing == null || existing.GetType() == value.GetType()) fitted = value;
        else fitted = OIDDAValue.VectorAs(value, existing.GetType()); // Vector3, Float3 and Double3 are the same to the game

        return fitted != null;
    }

    // Takes back the first writes, the last one first, then looks at what the store really has: how many values are not as they were. The store may fail here too, so nothing is taken for granted.
    static int Undo(IValueStore store, List<(string Name, object Value)> writes, int attempted, Dictionary<string, object> before, out string error)
    {
        error = null;
        for (int i = attempted - 1; i >= 0; i--)
        {
            var name = writes[i].Name;
            try
            {
                if (before.TryGetValue(name, out var old)) store.SetValue(name, old);
                else ((IRemovableValueStore)store).Remove(name); // checked before the first write
            }
            catch (Exception e)
            {
                error ??= e.GetType().Name; // the others are still put back
            }
        }

        try
        {
            var after = store.Values;
            int wrong = 0;
            foreach (var pair in before)
                if (!after.TryGetValue(pair.Key, out var value) || !Equals(value, pair.Value)) wrong++;
            foreach (var name in after.Keys)
                if (!before.ContainsKey(name)) wrong++;

            if (wrong > 0) error ??= "no error, but other values";
            return wrong;
        }
        catch (Exception e)
        {
            error ??= e.GetType().Name;
            return Math.Max(1, attempted); // it cannot be known
        }
    }

    /// <summary> When a profile was saved (UTC ticks), or false if the block is not a profile of this version. </summary>
    public static bool TryReadSavedAt(byte[] data, out long utcTicks)
    {
        utcTicks = 0;
        if (data == null || data.Length < 9 || data[0] is < OldestVersion or > Version) return false;

        utcTicks = BitConverter.ToInt64(data, 1);
        return IsDate(utcTicks);
    }

    static bool IsDate(long utcTicks) => utcTicks > 0 && utcTicks <= DateTime.MaxValue.Ticks;

    static float FiniteOr0(float value) => float.IsFinite(value) ? value : 0f;

    static bool AreFinite(params float[] values)
    {
        foreach (var v in values)
            if (!float.IsFinite(v)) return false;
        return true;
    }

    // False for half of a surrogate pair: it cannot be written as UTF-8, and two such names would become the same one.
    static bool IsText(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (!char.IsSurrogate(s[i])) continue;
            if (i + 1 >= s.Length || !char.IsSurrogatePair(s[i], s[i + 1])) return false;
            i++;
        }
        return true;
    }

    // Makes a rotation usable. False if it has no direction. One that is already normalized keeps its exact numbers.
    static bool TryNormalize(ref Quaternion q)
    {
        if (!AreFinite(q.X, q.Y, q.Z, q.W)) return false;
        if (q.X == 0f && q.Y == 0f && q.Z == 0f && q.W == 0f)
        {
            q = Quaternion.Identity;
            return true;
        }

        double length = Math.Sqrt((double)q.X * q.X + (double)q.Y * q.Y + (double)q.Z * q.Z + (double)q.W * q.W);
        if (length < 1e-6) return false;
        if (Math.Abs(length - 1.0) > 1e-4) q = new Quaternion((float)(q.X / length), (float)(q.Y / length), (float)(q.Z / length), (float)(q.W / length));
        return true;
    }

    static bool IsBox(float minX, float minY, float minZ, float maxX, float maxY, float maxZ) => minX <= maxX && minY <= maxY && minZ <= maxZ;

    static void Head(BinaryWriter w, string name, Tag tag, bool unverified)
    {
        w.Write(name);
        w.Write((byte)((byte)tag | (unverified ? UnverifiedBit : 0)));
    }

    // False if a number is not finite: the caller then takes back what was written.
    static bool Floats(BinaryWriter w, params float[] values)
    {
        foreach (var v in values) w.Write(v);
        return AreFinite(values);
    }

    static bool TryWrite(BinaryWriter w, string name, object value, bool unverified)
    {
        // The engine gives its vector variables back as Float or Double ones: they are all saved the same way.
        value = OIDDAValue.VectorAs(value, typeof(Vector2)) ?? OIDDAValue.VectorAs(value, typeof(Vector3)) ?? OIDDAValue.VectorAs(value, typeof(Vector4)) ?? value;

        switch (value)
        {
            case float f: Head(w, name, Tag.Float, unverified); return Floats(w, f);
            case int i: Head(w, name, Tag.Int, unverified); w.Write(i); return true;
            case bool b: Head(w, name, Tag.Bool, unverified); w.Write(b); return true;
            case string s:
                if (s.Length > MaxStringLength) return false;
                Head(w, name, Tag.String, unverified); w.Write(s); return true;
            case Vector2 v2: Head(w, name, Tag.Vector2, unverified); return Floats(w, (float)v2.X, (float)v2.Y);
            case Vector3 v3: Head(w, name, Tag.Vector3, unverified); return Floats(w, (float)v3.X, (float)v3.Y, (float)v3.Z);
            case Vector4 v4: Head(w, name, Tag.Vector4, unverified); return Floats(w, (float)v4.X, (float)v4.Y, (float)v4.Z, (float)v4.W);
            case Color c: Head(w, name, Tag.Color, unverified); return Floats(w, c.R, c.G, c.B, c.A);
            case Quaternion q:
                if (!TryNormalize(ref q)) return false;
                Head(w, name, Tag.Quaternion, unverified); return Floats(w, q.X, q.Y, q.Z, q.W);
            case Transform t:
                var o = t.Orientation;
                if (!TryNormalize(ref o)) return false;
                Head(w, name, Tag.Transform, unverified);
                return Floats(w, (float)t.Translation.X, (float)t.Translation.Y, (float)t.Translation.Z, o.X, o.Y, o.Z, o.W, (float)t.Scale.X, (float)t.Scale.Y, (float)t.Scale.Z);
            case BoundingBox bb:
                float minX = (float)bb.Minimum.X, minY = (float)bb.Minimum.Y, minZ = (float)bb.Minimum.Z, maxX = (float)bb.Maximum.X, maxY = (float)bb.Maximum.Y, maxZ = (float)bb.Maximum.Z;
                if (!IsBox(minX, minY, minZ, maxX, maxY, maxZ)) return false;
                Head(w, name, Tag.BoundingBox, unverified);
                return Floats(w, minX, minY, minZ, maxX, maxY, maxZ);
            case BoundingSphere bs:
                if (!((float)bs.Radius >= 0f)) return false;
                Head(w, name, Tag.BoundingSphere, unverified);
                return Floats(w, (float)bs.Center.X, (float)bs.Center.Y, (float)bs.Center.Z, (float)bs.Radius);
            case Rectangle rc: Head(w, name, Tag.Rectangle, unverified); return Floats(w, rc.X, rc.Y, rc.Width, rc.Height);
            case Matrix m:
                Head(w, name, Tag.Matrix, unverified);
                return Floats(w, m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
            case Texture tex:
                if (!tex || tex.IsVirtual) return false;
                Head(w, name, Tag.Texture, unverified); w.Write(tex.ID.ToByteArray()); return true;
            case CubeTexture cube:
                if (!cube || cube.IsVirtual) return false;
                Head(w, name, Tag.CubeTexture, unverified); w.Write(cube.ID.ToByteArray()); return true;
            default:
                return false;
        }
    }

    static float[] ReadFloats(BinaryReader r, int count)
    {
        var values = new float[count];
        for (int i = 0; i < count; i++) values[i] = r.ReadSingle();
        return values;
    }

    // False when the value is not valid. A texture is only named here (AssetId): it is loaded when the whole block has been read.
    static bool TryRead(BinaryReader r, Tag tag, out object value)
    {
        value = null;
        switch (tag)
        {
            case Tag.Int:
                value = r.ReadInt32();
                return true;
            case Tag.Bool:
                byte b = r.ReadByte();
                value = b == 1;
                return b <= 1;
            case Tag.String:
                var s = r.ReadString();
                value = s;
                return s.Length <= MaxStringLength;
            case Tag.Texture:
            case Tag.CubeTexture:
                value = new AssetId(new Guid(r.ReadBytes(16)), tag == Tag.CubeTexture);
                return true;
        }

        // The others are only made of numbers.
        int count = tag switch
        {
            Tag.Float => 1,
            Tag.Vector2 => 2,
            Tag.Vector3 => 3,
            Tag.Vector4 or Tag.Color or Tag.Quaternion or Tag.BoundingSphere or Tag.Rectangle => 4,
            Tag.BoundingBox => 6,
            Tag.Transform => 10,
            Tag.Matrix => 16,
            _ => 0
        };
        if (count == 0) return false;

        var v = ReadFloats(r, count);
        if (!AreFinite(v)) return false;

        switch (tag)
        {
            case Tag.Float: value = v[0]; return true;
            case Tag.Vector2: value = new Vector2(v[0], v[1]); return true;
            case Tag.Vector3: value = new Vector3(v[0], v[1], v[2]); return true;
            case Tag.Vector4: value = new Vector4(v[0], v[1], v[2], v[3]); return true;
            case Tag.Color: value = new Color(v[0], v[1], v[2], v[3]); return true;
            case Tag.Rectangle: value = new Rectangle(v[0], v[1], v[2], v[3]); return true;
            case Tag.Quaternion:
                var q = new Quaternion(v[0], v[1], v[2], v[3]);
                if (!TryNormalize(ref q)) return false;
                value = q;
                return true;
            case Tag.Transform:
                var rotation = new Quaternion(v[3], v[4], v[5], v[6]);
                if (!TryNormalize(ref rotation)) return false;
                value = new Transform(new Vector3(v[0], v[1], v[2]), rotation, new Float3(v[7], v[8], v[9]));
                return true;
            case Tag.BoundingBox:
                value = new BoundingBox(new Vector3(v[0], v[1], v[2]), new Vector3(v[3], v[4], v[5]));
                return IsBox(v[0], v[1], v[2], v[3], v[4], v[5]);
            case Tag.BoundingSphere:
                value = new BoundingSphere(new Vector3(v[0], v[1], v[2]), v[3]);
                return v[3] >= 0f;
            default:
                value = new Matrix(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
                return true;
        }
    }
}
