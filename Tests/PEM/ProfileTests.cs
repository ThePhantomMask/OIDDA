#if PEM
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// The saved profile of a player as untrusted data: every type there and back, every kind of damage, and nothing applied unless all of it is good.
static partial class PemTests
{
    const byte TFloat = 1, TInt = 2, TBool = 3, TString = 4, TVector2 = 5, TVector3 = 6, TVector4 = 7, TColor = 8, TQuaternion = 9, TTransform = 10, TBox = 11, TSphere = 12, TRectangle = 13, TMatrix = 14, TTexture = 15, TCube = 16;

    static byte[] Floats(params float[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();

    /// <summary> A profile written by hand, so it can hold what Capture would never write. </summary>
    static byte[] RawProfile(IEnumerable<(string Name, byte Tag, byte[] Data)> values, int? count = null, float age = 5f, byte state = 1, float stress = 30f, long? savedAt = null, byte version = 1, byte origin = 0)
    {
        var list = values.ToList();
        using var m = new MemoryStream(); using var w = new BinaryWriter(m);
        w.Write(version); w.Write(savedAt ?? DateTime.UtcNow.Ticks); w.Write(age); w.Write(state);
        foreach (var f in new[] { 20f, stress, 40f, 50f, 6f }) w.Write(f);
        if (version >= 2) w.Write(origin);
        w.Write((ushort)(count ?? list.Count));
        foreach (var (name, tag, data) in list) { w.Write(name); w.Write(tag); w.Write(data); }
        w.Flush(); return m.ToArray();
    }

    sealed class BrokenStore : IValueStore
    {
        public readonly Dictionary<string, object> Data = new() { ["a"] = 1f, ["b"] = 2f, ["c"] = 3f }; public string Breaks;
        public bool IsValid => true; public Dictionary<string, object> Values => new(Data);
        public T GetValue<T>(string n) => Data.TryGetValue(n, out var v) && v is T t ? t : default;
        public void SetValue(string n, object v) { if (n == Breaks) { Breaks = null; throw new InvalidOperationException("secret-detail"); } Data[n] = v; }
        public void ResetValues() { }
    }

    sealed class MemoryProfiles : IOIDDAProfileProvider
    {
        public readonly Dictionary<string, byte[]> Data = new();
        public bool TrySave(string key, byte[] data) { Data[key] = data; return true; }
        public bool TryLoad(string key, out byte[] data) => Data.TryGetValue(key, out data);
        public bool TryDelete(string key) => Data.Remove(key);
    }

    static void ProfileTests()
    {
        var manager = new World(3, 0f, 0f).Start().Manager; uint next = 100; manager.MaxPlayers = 10000;
        OIDDAContext Fresh() => manager.RegisterPlayer(next++);
        // Everything that a restore can change.
        string Image(OIDDAContext c) => string.Join(";", c.Store.Values.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}={x.Value}")) + $"|{c.Age}|{c.Director.CurrentState}|{c.Director.CurrentIntensity}|{c.Director.StressLevel}|{c.Director.FatigueLevel}|{c.Director.EngagementLevel}|{c.Director.StateTimer}";

        // ---- Every type, there and back.
        var q = new Quaternion(0.5f, 0.5f, 0.5f, 0.5f); var texture = new Texture { ID = Guid.NewGuid() }; var cube = new CubeTexture { ID = Guid.NewGuid() };
        Content.Loader = (id, type) => id == texture.ID && type == typeof(Texture) ? texture : id == cube.ID && type == typeof(CubeTexture) ? cube : null;
        var all = new Dictionary<string, object>
        {
            ["float"] = -1.5f, ["int"] = int.MinValue, ["bool"] = true, ["string"] = "città 🎮", ["empty"] = "", ["v2"] = new Vector2(1, 2), ["v3"] = new Vector3(1, 2, 3), ["v4"] = new Vector4(1, 2, 3, 4),
            ["f2"] = new Float2(1, 2), ["f3"] = new Float3(1, 2, 3), ["f4"] = new Float4(1, 2, 3, 4), ["d2"] = new Double2(1, 2), ["d3"] = new Double3(1, 2, 3), ["d4"] = new Double4(1, 2, 3, 4),
            ["color"] = new Color(2f, 0f, 0f, 1f), ["quaternion"] = q, ["transform"] = new Transform(new Vector3(1, 2, 3), q, new Float3(1, -1, 0)), ["box"] = new BoundingBox(new Vector3(-1, -1, -1), new Vector3(1, 1, 1)),
            ["sphere"] = new BoundingSphere(new Vector3(1, 2, 3), 0f), ["rectangle"] = new Rectangle(1, 2, 3, 4), ["matrix"] = new Matrix(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16), ["texture"] = texture, ["cube"] = cube
        };
        {
            var a = Fresh(); foreach (var (k, v) in all) a.Store.SetValue(k, v);
            var data = OIDDAProfile.Capture(a);
            var b = Fresh(); foreach (var (k, v) in all) b.Store.SetValue(k, v is Asset or string ? v : Activator.CreateInstance(v.GetType()));
            bool ok = OIDDAProfile.TryRestore(b, data);
            foreach (var (k, v) in all) { var got = b.Store.Values[k]; Check($"PROFILE A1 {k} comes back as it was, with the same type", ok && got.GetType() == v.GetType() && got.Equals(v), $"{ok} {got}"); }
            var c = Fresh(); Check("PROFILE A2 ... also into a player that does not have the variables yet", OIDDAProfile.TryRestore(c, data) && all.Keys.All(c.Store.Values.ContainsKey));
            Check("PROFILE A3 IsValid says the same without applying anything", OIDDAProfile.IsValid(data) && !OIDDAProfile.IsValid(null) && !OIDDAProfile.IsValid(new byte[3]));
        }

        // ---- One bad value, in the middle of good ones: the whole profile is refused and the player does not change.
        float nan = float.NaN, inf = float.PositiveInfinity, ninf = float.NegativeInfinity;
        void Refused(string name, byte[] data)
        {
            var p = Fresh(); var before = Image(p); bool threw = false, ok = true;
            try { ok = OIDDAProfile.TryRestore(p, data); } catch { threw = true; }
            Check($"PROFILE B {name}: refused, and the player is as before", !ok && !threw && Image(p) == before, $"{ok} {threw}");
        }
        byte[] Middle(byte tag, byte[] data) => RawProfile(new[] { ("v0", TFloat, Floats(77f)), ("x", tag, data), ("v1", TFloat, Floats(78f)) });
        {
            var p = Fresh(); Check("PROFILE B0 a profile written by hand is good", OIDDAProfile.TryRestore(p, Middle(TFloat, Floats(1f))) && p.Store.GetValue<float>("v0") == 77f && p.Director.CurrentState == DirectorState.Peak && p.Age == 5f);
        }
        foreach (var (type, tag, n) in new[] { ("float", TFloat, 1), ("Vector2", TVector2, 2), ("Vector3", TVector3, 3), ("Vector4", TVector4, 4), ("Color", TColor, 4), ("Quaternion", TQuaternion, 4), ("Transform", TTransform, 10), ("BoundingBox", TBox, 6), ("BoundingSphere", TSphere, 4), ("Rectangle", TRectangle, 4), ("Matrix", TMatrix, 16) })
        {
            bool bad = false; var p = Fresh(); var before = Image(p);
            for (int i = 0; i < n; i++) foreach (var x in new[] { nan, inf, ninf }) { var v = Enumerable.Repeat(1f, n).ToArray(); v[i] = x; bad |= OIDDAProfile.TryRestore(p, Middle(tag, Floats(v))); }
            Check($"PROFILE B1 {type}: NaN and infinities in any component are refused", !bad && Image(p) == before);
            Refused($"{type} cut short", RawProfile(new[] { ("v0", TFloat, Floats(77f)), ("x", tag, Floats(Enumerable.Repeat(1f, n).ToArray())[..^1]) }));
        }
        foreach (var (type, tag, size) in new[] { ("int", TInt, 4), ("bool", TBool, 1), ("string", TString, 1), ("Texture", TTexture, 16), ("CubeTexture", TCube, 16) })
            Refused($"{type} cut short", RawProfile(new[] { ("v0", TFloat, Floats(77f)), ("x", tag, new byte[size - 1]) }));
        Refused("bool that is neither 0 nor 1", Middle(TBool, new byte[] { 2 }));
        Refused("string that is not UTF-8", Middle(TString, new byte[] { 2, 0xC3, 0x28 }));
        Refused("string too long", Middle(TString, new byte[] { 0x81, 0x20 }.Concat(Enumerable.Repeat((byte)'a', 4097)).ToArray()));
        Refused("string that says it is 2 GB long", Middle(TString, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x07 }));
        Refused("string with a negative length", Middle(TString, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x0F }));
        Refused("sphere with a negative radius", Middle(TSphere, Floats(0, 0, 0, -0.01f)));
        for (int axis = 0; axis < 3; axis++) { var v = new[] { 0f, 0, 0, 1, 1, 1 }; v[axis] = 2f; Refused($"box with the minimum above the maximum on axis {axis}", Middle(TBox, Floats(v))); }
        Refused("rotation that is almost zero", Middle(TQuaternion, Floats(0, 0, 0, 1e-8f)));
        Refused("transform with a rotation that is almost zero", Middle(TTransform, Floats(1, 1, 1, 0, 0, 1e-8f, 0, 1, 1, 1)));
        foreach (byte tag in new byte[] { 0, 17, 255 }) Refused($"unknown type {tag}", Middle(tag, Floats(1f)));
        Refused("the same name twice", RawProfile(new[] { ("v0", TFloat, Floats(1f)), ("v0", TFloat, Floats(2f)) }));
        Refused("empty name", RawProfile(new[] { ("v0", TFloat, Floats(1f)), ("", TFloat, Floats(2f)) }));
        Refused("name too long", RawProfile(new[] { ("v0", TFloat, Floats(1f)), (new string('n', 65), TFloat, Floats(2f)) }));
        Refused("more values than it says", RawProfile(new[] { ("v0", TFloat, Floats(1f)), ("v1", TFloat, Floats(1f)) }, count: 1));
        Refused("fewer values than it says", RawProfile(new[] { ("v0", TFloat, Floats(1f)) }, count: 2));
        Refused("too many values", RawProfile(Enumerable.Range(0, 257).Select(i => ($"n{i}", TFloat, Floats(1f)))));
        Refused("another version", RawProfile(new[] { ("v0", TFloat, Floats(1f)) }, version: OIDDAProfile.Version + 1));
        Refused("unknown Director state", RawProfile(new[] { ("v0", TFloat, Floats(1f)) }, state: 9));
        Refused("age that is not a number", RawProfile(new[] { ("v0", TFloat, Floats(1f)) }, age: nan));
        Refused("infinite stress", RawProfile(new[] { ("v0", TFloat, Floats(1f)) }, stress: inf));
        foreach (long ticks in new[] { 0L, -1L, long.MaxValue }) Refused($"date {ticks}", RawProfile(new[] { ("v0", TFloat, Floats(1f)) }, savedAt: ticks));
        Refused("more than 64 KB", RawProfile(Enumerable.Range(0, 20).Select(i => ($"n{i}", TString, new byte[] { 0x80, 0x20 }.Concat(Enumerable.Repeat((byte)'a', 4096)).ToArray()))));
        {
            var p = Fresh(); foreach (var (k, v) in all) p.Store.SetValue(k, v); var full = OIDDAProfile.Capture(p); var target = Fresh(); var before = Image(target); bool any = false;
            for (int i = 0; i < full.Length; i++) any |= OIDDAProfile.TryRestore(target, full[..i]);
            Check("PROFILE B2 a profile cut anywhere is refused and changes nothing", !any && Image(target) == before);

            // Seeded, so a failure can be repeated.
            var r = new Random(FuzzSeed); int applied = 0, wrong = 0, threw = 0; target = Fresh(); before = Image(target);
            for (int i = 0; i < 20000; i++)
            {
                var d = (byte[])full.Clone(); for (int k = r.Next(1, 4); k > 0; k--) d[r.Next(d.Length)] = (byte)r.Next(256);
                bool ok = false; try { ok = OIDDAProfile.TryRestore(target, d); } catch { threw++; }
                if (!ok) { if (Image(target) != before) wrong++; continue; }
                applied++;
                // What was accepted must be fit to be saved again: no number in it can be wrong.
                if (!OIDDAProfile.IsValid(OIDDAProfile.Capture(target))) wrong++;
                manager.UnregisterPlayer(target.PlayerId); target = Fresh(); before = Image(target);
            }
            Check($"PROFILE B3 damaged at random (seed {FuzzSeed}): never an exception, never half applied", threw == 0 && wrong == 0 && applied > 0, $"{applied} {wrong} {threw}");
        }

        // ---- What is put right, and what is left out.
        {
            var p = Fresh(); bool ok = OIDDAProfile.TryRestore(p, RawProfile(new[] { ("long", TQuaternion, Floats(0, 0, 0, 2)), ("huge", TQuaternion, Floats(3e30f, 0, 0, 0)), ("unset", TQuaternion, Floats(0, 0, 0, 0)), ("t", TTransform, Floats(1, 2, 3, 0, 3, 0, 4, 1, 1, 1)) }));
            var t = (Transform)p.Store.Values["t"]; var h = (Quaternion)p.Store.Values["huge"];
            Check("PROFILE C1 a rotation that is not normalized is normalized, one never set becomes no rotation", ok && p.Store.Values["long"].Equals(Quaternion.Identity) && Near(h.X, 1f) && p.Store.Values["unset"].Equals(Quaternion.Identity) && Near(t.Orientation.Length, 1f) && Near(t.Orientation.Y, 0.6f));
            var almost = new Quaternion(0.1f, 0.2f, 0.3f, 0.9274f); var s = Fresh(); s.Store.SetValue("q", almost); var b = Fresh(); OIDDAProfile.TryRestore(b, OIDDAProfile.Capture(s));
            Check("PROFILE C2 one that is already normalized keeps its exact numbers", b.Store.Values["q"].Equals(almost));
        }
        {
            var p = Fresh(); var wrong = new Dictionary<string, object> { ["nan"] = nan, ["inf"] = new Vector3(0, inf, 0), ["big"] = new Double3(1e300, 0, 0), ["radius"] = new BoundingSphere(default, -1f), ["nanRadius"] = new BoundingSphere(default, nan), ["inverted"] = new BoundingBox(new Vector3(1, 1, 1), default), ["thin"] = new Quaternion(0, 0, 0, 1e-9f), ["half\uD800"] = 1f, ["long"] = new string('a', 4097), [new string('n', 65)] = 1f, ["object"] = new object() };
            foreach (var (k, v) in wrong) p.Store.SetValue(k, v); p.Store.SetValue("good", 5f);
            var data = OIDDAProfile.Capture(p); var b = Fresh(); bool ok = OIDDAProfile.TryRestore(b, data); var got = b.Store.Values;
            Check("PROFILE C3 values that make no sense are not saved, so the rest of the profile stays good", ok && got["good"].Equals(5f) && !wrong.Keys.Any(got.ContainsKey));
        }
        {
            var p = Fresh(); p.Store.SetValue("was", 3); bool ok = OIDDAProfile.TryRestore(p, RawProfile(new[] { ("was", TFloat, Floats(9f)), ("v0", TFloat, Floats(4f)), ("vec", TVector3, Floats(1, 2, 3)) })); p.Store.SetValue("vec", new Float2(1, 1));
            Check("PROFILE C4 a variable that has another type now is left alone, the others are restored", ok && p.Store.Values["was"].Equals(3) && p.Store.GetValue<float>("v0") == 4f);
        }

        // ---- Assets.
        {
            int asked = 0; Content.Loader = (_, _) => { asked++; return null; };
            var p = Fresh(); bool bad = OIDDAProfile.TryRestore(p, RawProfile(new[] { ("t", TTexture, Guid.NewGuid().ToByteArray()), ("x", TFloat, Floats(nan)) })); int early = asked;
            bool good = OIDDAProfile.TryRestore(p, RawProfile(new[] { ("t", TTexture, Guid.NewGuid().ToByteArray()), ("v0", TFloat, Floats(6f)) }));
            Check("PROFILE D1 a profile that is refused loads no texture; one that is missing is left out", !bad && early == 0 && good && asked == 1 && !p.Store.Values.ContainsKey("t") && p.Store.GetValue<float>("v0") == 6f, $"{early} {asked}");
            Content.Loader = (_, _) => throw new IOException("x"); var before = Image(p);
            Check("PROFILE D2 a texture that fails to load changes nothing", !OIDDAProfile.TryRestore(p, RawProfile(new[] { ("v0", TFloat, Floats(1f)), ("t", TTexture, Guid.NewGuid().ToByteArray()) })) && Image(p) == before);
            Content.Loader = null;
        }

        // ---- A store that fails half way.
        {
            var p = Fresh(); var store = new BrokenStore { Breaks = "c" }; p.SetStore(store); Debug.Lines.Clear(); var director = p.Director.StressLevel;
            bool ok = OIDDAProfile.TryRestore(p, RawProfile(new[] { ("a", TFloat, Floats(10f)), ("b", TFloat, Floats(20f)), ("c", TFloat, Floats(30f)) }));
            Check("PROFILE E1 the store fails at the third value: the first two are put back, and the Director does not change", !ok && store.Data["a"].Equals(1f) && store.Data["b"].Equals(2f) && store.Data["c"].Equals(3f) && p.Director.StressLevel == director);
            Check("PROFILE E2 ... and it is in the log, without the text of the exception", Debug.Lines.Any(l => l.StartsWith("E ") && l.Contains("InvalidOperationException")) && !Debug.Lines.Any(l => l.Contains("secret-detail")));
        }

        // ---- The server: a good profile is not lost because it cannot be used now.
        {
            using var s = new Server(true, 1); var db = new MemoryProfiles(); OIDDAProfileStore.Provider = db; var asset = Guid.NewGuid();
            var good = RawProfile(new[] { ("v0", TFloat, Floats(42f)), ("t", TTexture, asset.ToByteArray()) }); db.Data[Server.Key] = good;
            Content.Loader = (_, _) => throw new IOException("x"); s.Run(0.2f); var r = s.Sync.HandleIdentify(1, Server.Key); s.Set(1, 1f); s.Run(3f);
            Check("PROFILE F1 a profile that cannot be applied now: the player plays on, and nothing is saved over it", r == IdentifyResult.Identified && ReferenceEquals(db.Data[Server.Key], good) && s.Get(1) == 1f);
            Content.Loader = null; s.Run(8f); Check("PROFILE F2 ... and it is applied when it can be, then saved again", s.Get(1) == 42f && !ReferenceEquals(db.Data[Server.Key], good), $"{s.Get(1)}");
        }
        {
            using var s = new Server(true, 1); var db = new MemoryProfiles(); OIDDAProfileStore.Provider = db; var newer = RawProfile(new[] { ("v0", TFloat, Floats(42f)) }, version: OIDDAProfile.Version + 1); db.Data[Server.Key] = newer;
            s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Run(30f); s.Connect(); s.Run(0.3f);
            Check("PROFILE F3 a profile of a newer version is not replaced by an older server", ReferenceEquals(db.Data[Server.Key], newer));
        }
        {
            using var s = new Server(true, 1); var db = new MemoryProfiles(); OIDDAProfileStore.Provider = db; db.Data[Server.Key] = RawProfile(new[] { ("v0", TFloat, Floats(float.NaN)) });
            Debug.Lines.Clear(); s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); bool clean = s.Get(1) == 0f; s.Set(1, 5f); s.Run(3f); OIDDAProfileStore.TryLoad(Server.Key, out var now);
            Check("PROFILE F4 one that is damaged is refused with a warning, and the player starts a new one", clean && OIDDAProfile.IsValid(now) && Debug.Lines.Any(l => l.StartsWith("W ") && l.Contains("not a valid profile")));
        }
    }
}
#endif
