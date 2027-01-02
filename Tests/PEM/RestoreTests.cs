#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// Putting a profile back is all or nothing, also when the store that holds the values fails: at any write, and while the writes are taken back.
static partial class PemTests
{
    /// <summary> A store of a game, as it was possible before <see cref="IRemovableValueStore"/>. It gives out its own values, not a copy, and can fail where a test says. </summary>
    class GameStore : IValueStore
    {
        public readonly Dictionary<string, object> Data = new(); public int Writes, FailAt = -1, FailFrom = int.MaxValue; public bool WritesBeforeFailing, Valid = true, ValuesFail; public string Ignores;
        public bool IsValid => Valid; public Dictionary<string, object> Values => ValuesFail ? throw new TimeoutException("secret-detail") : Data;
        public T GetValue<T>(string n) => Data.TryGetValue(n, out var v) && v is T t ? t : default;
        public void SetValue(string n, object v)
        {
            Writes++; bool fails = Writes == FailAt || Writes >= FailFrom; if (fails && !WritesBeforeFailing) throw new InvalidOperationException("secret-detail");
            if (n != Ignores || Writes <= FailAt) Data[n] = v; if (fails) throw new InvalidOperationException("secret-detail");
        }
        public void ResetValues() { }
    }
    sealed class RemovableGameStore : GameStore, IRemovableValueStore
    {
        public int Removed; public bool RemoveFails; public void Remove(string n) { Removed++; if (RemoveFails) throw new NotSupportedException("secret-detail"); Data.Remove(n); }
    }

    static void RestoreTests()
    {
        var manager = new World(3, 0f, 0f).Start().Manager; uint next = 100; manager.MaxPlayers = 10000; var texture = new Texture { ID = Guid.NewGuid() }; Content.Loader = (_, _) => texture;
        string Image(OIDDAContext c, Dictionary<string, object> values) => string.Join(";", values.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}={x.Value ?? "null"}:{x.Value?.GetType().Name}")) + $"|{c.Age}|{c.Director.CurrentState}|{c.Director.CurrentIntensity}|{c.Director.StressLevel}|{c.Director.FatigueLevel}|{c.Director.EngagementLevel}|{c.Director.StateTimer}";
        // A player with these values; some are there but are null.
        (OIDDAContext, T) Player<T>() where T : GameStore, new() { var c = manager.RegisterPlayer(next++); var s = new T(); foreach (var (k, v) in Start()) s.Data[k] = v; c.SetStore(s); c.Director.RestoreState(DirectorState.Fade, 11f, 12f, 13f, 14f, 15f); c.RestoreAge(16f); return (c, s); }
        static Dictionary<string, object> Start() => new() { ["f"] = 1f, ["i"] = 2, ["v"] = new Float3(1, 2, 3), ["none"] = null, ["other"] = "stays" };
        // Two that are there, a null one, and three new ones, mixed.
        var mixed = RawProfile(new[] { ("new1", TFloat, Floats(10f)), ("f", TFloat, Floats(20f)), ("new2", TTexture, texture.ID.ToByteArray()), ("none", TFloat, Floats(30f)), ("v", TVector3, Floats(7, 8, 9)), ("new3", TInt, BitConverter.GetBytes(40)) });
        var known = RawProfile(new[] { ("f", TFloat, Floats(20f)), ("i", TInt, BitConverter.GetBytes(3)), ("none", TFloat, Floats(30f)), ("v", TVector3, Floats(7, 8, 9)) }); const int MixedWrites = 6, KnownWrites = 4;
        ProfileRestoreResult Try(OIDDAContext c, byte[] data) { OIDDAProfile.TryRestore(c, data, out var r); return r; }

        // ---- The stores of OIDDA.
        {
            var c = manager.RegisterPlayer(next++); foreach (var (k, v) in Start()) c.Store.SetValue(k, v); var r = Try(c, mixed); var s = c.Store.Values;
            Check("RESTORE A1 the store of a player: what is there, what was null and what is new are all restored", r == ProfileRestoreResult.Restored && s["f"].Equals(20f) && s["none"].Equals(30f) && s["v"].Equals(new Float3(7, 8, 9)) && s["new1"].Equals(10f) && ReferenceEquals(s["new2"], texture) && s["new3"].Equals(40) && s["other"].Equals("stays") && c.Age == 5f && c.Director.CurrentState == DirectorState.Peak);
            var own = new DictionaryValueStore(new Dictionary<string, object> { ["a"] = 1f }); own.SetValue("a", null); bool still = own.Values.ContainsKey("a"); own.Remove("a"); bool gone = !own.Values.ContainsKey("a") && own.GetValue<object>("a") == null; own.Remove("a"); own.Remove(null); own.ResetValues();
            Check("RESTORE A2 writing null is not removing, and a reset brings back what belongs to the initial state", still && gone && own.Values["a"].Equals(1f));
            var globals = new GameplayGlobals(); globals.Values["a"] = 1f; globals.Values["b"] = 2f; var g = new GameplayGlobalsStore(globals); g.Remove("a"); g.Remove("zzz"); g.Remove(null); Check("RESTORE A3 the store of the engine's globals can take a variable away too", g.Values.Count == 1 && g.Values["b"].Equals(2f) && g is IRemovableValueStore);
            var p = manager.RegisterPlayer(next++); p.SetStore(new GameplayGlobalsStore(globals)); r = Try(p, RawProfile(new[] { ("b", TFloat, Floats(5f)), ("c", TFloat, Floats(6f)) })); Check("RESTORE A4 ... and take a profile", r == ProfileRestoreResult.Restored && g.Values["b"].Equals(5f));
            p.SetStore(new GameplayGlobalsStore(null)); Check("RESTORE A5 globals that were unloaded: nothing happens", Try(p, mixed) == ProfileRestoreResult.NoPlayer && Try(null, mixed) == ProfileRestoreResult.NoPlayer && Try(c, new byte[5]) == ProfileRestoreResult.Invalid);
        }

        // ---- A store of the game that cannot remove.
        {
            var (c, s) = Player<GameStore>(); var before = Image(c, s.Data); Debug.Lines.Clear(); var r = Try(c, mixed);
            Check("RESTORE B1 a store that cannot remove, and a profile that adds variables: refused before the first write", r == ProfileRestoreResult.NotSupported && s.Writes == 0 && Image(c, s.Data) == before, $"{r} {s.Writes}");
            Check("RESTORE B2 ... and the log says what is missing", Debug.Lines.Count(l => l.StartsWith("E ") && l.Contains("IRemovableValueStore") && l.Contains("GameStore")) == 1, string.Join("|", Debug.Lines));
            Check("RESTORE B3 ... the same store takes a profile that only changes what is there", Try(c, known) == ProfileRestoreResult.Restored && s.Data["f"].Equals(20f) && s.Data["i"].Equals(3) && s.Data["none"].Equals(30f) && s.Data.Count == 5);
            bool right = true; for (int at = 1; at <= KnownWrites; at++) foreach (bool half in new[] { false, true }) { (c, s) = Player<GameStore>(); before = Image(c, s.Data); s.FailAt = at; s.WritesBeforeFailing = half; r = Try(c, known); right &= r == ProfileRestoreResult.RolledBack && Image(c, s.Data) == before; }
            Check("RESTORE B4 ... and a failure at any write, before or after the value is in, leaves it as it was", right, $"{r}");
        }

        // ---- One that can: a failure at the first write, in the middle, at the last one.
        for (int at = 1; at <= MixedWrites; at++)
            foreach (bool half in new[] { false, true })
            {
                var (c, s) = Player<RemovableGameStore>(); var before = Image(c, s.Data); s.FailAt = at; s.WritesBeforeFailing = half; Debug.Lines.Clear(); var r = Try(c, mixed);
                Check($"RESTORE C1 write {at} of {MixedWrites} fails ({(half ? "after" : "before")} the value is in): every value, its type, the nulls, the Director and the age are as before, and no new variable is left", r == ProfileRestoreResult.RolledBack && Image(c, s.Data) == before, $"{r} {Image(c, s.Data)}");
                if (at == 1 && !half) Check("RESTORE C2 ... one error in the log, with the type of the exception and not its text", Debug.Lines.Count == 1 && Debug.Lines[0].StartsWith("E ") && Debug.Lines[0].Contains("InvalidOperationException") && !Debug.Lines[0].Contains("secret-detail"));
            }
        {
            var (c, s) = Player<RemovableGameStore>(); s.FailAt = 2; var r = Try(c, mixed); Check("RESTORE C3 only what was written is taken back: the rest of the store is not touched", r == ProfileRestoreResult.RolledBack && s.Writes == 3 && s.Removed == 1, $"{s.Writes} {s.Removed}");
            s.FailAt = -1; Check("RESTORE C4 ... and the same profile can be tried again", Try(c, mixed) == ProfileRestoreResult.Restored && s.Data["new3"].Equals(40));
            (c, s) = Player<RemovableGameStore>(); var before = Image(c, s.Data); Content.Loader = (_, _) => throw new TimeoutException("x"); r = Try(c, mixed); Check("RESTORE C5 a texture that cannot be loaded: nothing was written", r == ProfileRestoreResult.RolledBack && s.Writes == 0 && Image(c, s.Data) == before); Content.Loader = (_, _) => texture;
            s.ValuesFail = true; r = Try(c, mixed); s.ValuesFail = false; Check("RESTORE C6 ... nor when the values cannot be read", r == ProfileRestoreResult.RolledBack && s.Writes == 0 && Image(c, s.Data) == before); s.Valid = false; Check("RESTORE C7 ... nor in a store that is not valid any more", Try(c, mixed) == ProfileRestoreResult.NoPlayer && s.Writes == 0);
        }

        // ---- The store fails again while the values are put back: it is not hidden.
        {
            var (c, s) = Player<RemovableGameStore>(); s.FailFrom = 3; Debug.Lines.Clear(); var r = Try(c, mixed);
            Check("RESTORE D1 from some point on the store fails at everything: the result says that the player is not as before", r == ProfileRestoreResult.RollbackFailed && s.Data["f"].Equals(20f) && !s.Data.ContainsKey("new1"), $"{r}");
            Check("RESTORE D2 ... the Director and the age are as before anyway", c.Director.CurrentState == DirectorState.Fade && c.Director.StressLevel == 12f && c.Age == 16f);
            Check("RESTORE D3 ... and it is an error in the log, without the text of the exception", Debug.Lines.Count == 1 && Debug.Lines[0].StartsWith("E ") && Debug.Lines[0].Contains("did not take the old values back") && Debug.Lines[0].Contains("1 wrong") && !Debug.Lines[0].Contains("secret-detail"), string.Join("|", Debug.Lines));
            (c, s) = Player<RemovableGameStore>(); s.FailAt = 4; s.RemoveFails = true; r = Try(c, mixed); Check("RESTORE D4 what was added cannot be removed: said, and the other values are still put back", r == ProfileRestoreResult.RollbackFailed && s.Data["f"].Equals(1f) && s.Data.ContainsKey("new1") && s.Removed == 2, $"{r} {s.Removed}");
            (c, s) = Player<RemovableGameStore>(); s.FailAt = 4; s.Ignores = "f"; r = Try(c, mixed); Check("RESTORE D5 a store that says nothing but does not put a value back is found out", r == ProfileRestoreResult.RollbackFailed && s.Data["f"].Equals(20f), $"{r}");
        }

        // ---- Every place where it can fail, with profiles at random.
        {
            var r = new Random(FuzzSeed); int rolled = 0, restored = 0, wrong = 0;
            for (int n = 0; n < 4000; n++)
            {
                var (c, s) = Player<RemovableGameStore>(); for (int i = 0; i < 6; i++) if (r.Next(2) == 0) s.Data["x" + i] = r.Next(3) == 0 ? null : (float)r.Next(100); var before = Image(c, s.Data);
                var values = Enumerable.Range(0, 8).Where(_ => r.Next(3) > 0).Select(i => ("x" + i, TFloat, Floats(r.Next(1000, 2000)))).ToArray(); s.FailAt = r.Next(1, 10); s.WritesBeforeFailing = r.Next(2) == 0; var result = Try(c, RawProfile(values));
                if (result == ProfileRestoreResult.RolledBack) { rolled++; if (Image(c, s.Data) != before) wrong++; } else if (result == ProfileRestoreResult.Restored) { restored++; if (values.Any(v => !s.Data[v.Item1].Equals(BitConverter.ToSingle(v.Item3)))) wrong++; } else wrong++;
                manager.UnregisterPlayer(c.PlayerId);
            }
            Check($"RESTORE E1 4000 profiles and failures at random (seed {FuzzSeed}): all of it or nothing", wrong == 0 && rolled > 1000 && restored > 500, $"{wrong} {rolled} {restored}");
        }

        // ---- On the server: a profile that could not be applied is never saved over the good one.
        {
            using var s = new Server(true, 1); var db = new MemoryProfiles(); OIDDAProfileStore.Provider = db; var good = RawProfile(new[] { ("v0", TFloat, Floats(42f)), ("v1", TFloat, Floats(43f)) }); db.Data[Server.Key] = good; s.Run(0.2f);
            var store = new RemovableGameStore { FailFrom = 2 }; store.Data["v0"] = 1f; store.Data["v1"] = 2f; s.Manager.GetContext(1).SetStore(store); s.Sync.HandleIdentify(1, Server.Key); s.Run(3f); bool kept = ReferenceEquals(db.Data[Server.Key], good) && store.Data["v0"].Equals(42f);
            store.FailFrom = int.MaxValue; s.Run(8f); Check("RESTORE F1 a player left with half a profile is not saved, and gets all of it when the store works again", kept && store.Data["v0"].Equals(42f) && store.Data["v1"].Equals(43f) && !ReferenceEquals(db.Data[Server.Key], good), $"{kept}");
        }
        Content.Loader = null;
    }
}
#endif
