#if PEM
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// The code of the game that OIDDA calls, when it fails: the key of a client, the profiles, the codec. Nothing may stop the game, lose a profile or put a secret in the log.
static partial class PemTests
{
    sealed class FakeDatabase : IOIDDAProfileProvider
    {
        public readonly Dictionary<string, byte[]> Data = new(); public bool LoadThrows, SaveThrows, SaveRefuses, DeleteThrows; public int Loads, Saves, Deletes;
        static Exception Secret(string key) => new InvalidOperationException($"password=hunter2 key={key}");
        public bool TrySave(string key, byte[] data) { Saves++; if (SaveThrows) throw Secret(key); if (SaveRefuses) return false; Data[key] = data; return true; }
        public bool TryLoad(string key, out byte[] data) { Loads++; data = null; if (LoadThrows) throw Secret(key); return Data.TryGetValue(key, out data); }
        public bool TryDelete(string key) { Deletes++; if (DeleteThrows) throw Secret(key); return Data.Remove(key); }
    }

    sealed class BrokenCodec : IOIDDANetworkCodec
    {
        public bool Throws, Null; public int Calls;
        public byte[] Encode(IReadOnlyList<(uint Id, uint GroupId, OIDDAStateSnapshot State)> p, IReadOnlyList<KeyValuePair<uint, OIDDAStateSnapshot>> g, ushort s)
        {
            Calls++; if (Throws) throw new InvalidOperationException("password=hunter2"); return Null ? null : OIDDAStandardCodec.Instance.Encode(p, g, s);
        }
        public bool TryDecode(byte[] d, OIDDAStateFrame f) => OIDDAStandardCodec.Instance.TryDecode(d, f);
    }

    static void ProviderTests()
    {
        void Silent(string name) => Check(name, !Debug.Lines.Any(l => l.Contains("hunter2") || l.Contains("player-key") || l.Contains("password")), string.Join("\n", Debug.Lines));
        int Errors(string text) => Debug.Lines.Count(l => l.StartsWith("E ") && l.Contains(text));

        // ---- The guard.
        {
            double clock = 100; OIDDAProviderGuard.Clock = () => clock; Debug.Lines.Clear(); var g = new OIDDAProviderGuard("The thing", "nothing happens"); var e = new InvalidOperationException("password=hunter2");
            g.Failed(e); g.Failed(e); bool two = g.CanCall && Debug.Lines.Count == 1; g.Failed(e); bool three = !g.CanCall;
            Check("PROVIDER A1 two failures are only logged (once), the third one pauses", two && three && Debug.Lines.Count == 2, $"{two} {three} {Debug.Lines.Count}");
            var pauses = new List<double>(); for (int i = 0; i < 6; i++) { double from = clock; while (!g.CanCall) clock += 0.25; pauses.Add(clock - from); g.Failed(e); }
            Check("PROVIDER A2 the pauses get longer: 5, 10, 20, 40, 60, 60 seconds", pauses.SequenceEqual(new double[] { 5, 10, 20, 40, 60, 60 }), string.Join(" ", pauses));
            Check("PROVIDER A3 the log has the type of the exception and not its text", Debug.Lines.All(l => l.StartsWith("E ") && l.Contains("InvalidOperationException") && l.Contains("nothing happens")) && !Debug.Lines.Any(l => l.Contains("hunter2")));
            while (!g.CanCall) clock += 1; Debug.Lines.Clear(); g.Succeeded(); Check("PROVIDER A4 it works again: said once, and it starts from zero", Debug.Lines.Count == 1 && Debug.Lines[0].Contains("works again"));
            g.Succeeded(); g.Failed(e); g.Failed(e); bool free = g.CanCall; g.Failed(e); double at = clock; while (!g.CanCall) clock += 0.25; Check("PROVIDER A5 ... also the length of the pause", free && clock - at == 5, $"{clock - at}");
            g = new OIDDAProviderGuard("The thing", "nothing"); Debug.Lines.Clear(); for (int i = 0; i < 600; i++) { g.Failed(e); g.Succeeded(); clock += 0.1; }
            Check("PROVIDER A6 one that fails every other time is never paused, and does not fill the log", g.CanCall && Debug.Lines.Count is >= 1 and <= 2, $"{Debug.Lines.Count}");
            Debug.Lines.Clear(); for (int i = 0; i < 600; i++) { g.Report(e); clock += 0.1; } Check("PROVIDER A7 Report never pauses, and logs once a minute", g.CanCall && Debug.Lines.Count is >= 1 and <= 2, $"{Debug.Lines.Count}");
            OIDDAProviderGuard.Clock = OIDDAProviderGuard.DefaultClock;
        }

        // ---- The key of a client.
        {
            using var s = new Server(false); var folder = Path.Combine(OIDDAProfileStore.ProfilesFolder, "key"); OIDDAPlayerKey.ResetCache(); Debug.Lines.Clear();
            var generated = OIDDAPlayerKey.Current(folder); OIDDAPlayerKey.ResetCache();
            Check("PROVIDER B1 the generated key is 32 hexadecimal digits, and is the same the next time", generated.Length == 32 && generated.All(Uri.IsHexDigit) && OIDDAPlayerKey.Current(folder) == generated && OIDDAPlayerKey.LoadOrCreate(Path.Combine(folder, "other")) != generated);
            var sent = new List<string>(); s.Sync.IdentifySender = sent.Add; NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Connected);
            foreach (var (name, provider) in new (string, Func<string>)[] { ("throws", () => throw new Exception("password=hunter2")), ("gives null", () => null), ("gives something that is not a key", () => "not a key!") })
            {
                NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Disconnected); NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Connected); OIDDAPlayerKey.Provider = provider; sent.Clear(); bool threw = false;
                try { for (int i = 0; i < 5; i++) s.Sync.ClientTick(); NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Disconnected); NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Connected); s.Sync.ClientTick(); } catch { threw = true; }
                Check($"PROVIDER B2 a key provider that {name}: the client identifies itself with the generated key, at each connection", !threw && sent.SequenceEqual(new[] { generated, generated }), $"{threw} {sent.Count}");
            }
            int calls = 0; OIDDAPlayerKey.Provider = () => { calls++; throw new Exception("hunter2"); }; bool broke = false;
            try { NetworkManager.Set(NetworkManagerMode.Offline, NetworkConnectionState.Offline); for (int i = 0; i < 20; i++) s.Sync.OnUpdate(); } catch { broke = true; }
            Check("PROVIDER B3 offline it is not even asked", !broke && calls == 0); for (int i = 0; i < 20; i++) OIDDAPlayerKey.Current(); Check("PROVIDER B4 one that goes on failing is not called every time", calls == 3, $"{calls}");
            OIDDAPlayerKey.Provider = () => "player-key-of-the-game"; Check("PROVIDER B5 a new provider is asked at once", OIDDAPlayerKey.Current() == "player-key-of-the-game");
            Check("PROVIDER B6 the log has no key in it", !Debug.Lines.Any(l => l.Contains(generated) || l.Contains("player-key-of") || l.Contains("hunter2") || l.Contains("not a key")));
            Directory.CreateDirectory(folder); var file = Path.Combine(folder, "file"); File.WriteAllText(file, ""); Debug.Lines.Clear(); var lost = OIDDAPlayerKey.LoadOrCreate(file);
            Check("PROVIDER B7 a key that cannot be saved still works, with a warning that does not show it", OIDDAPlayerKey.IsValid(lost) && Debug.Lines.Count(l => l.StartsWith("W ")) == 1 && !Debug.Lines.Any(l => l.Contains(lost)));
            OIDDAPlayerKey.Provider = null; OIDDAPlayerKey.ResetCache();
        }

        // ---- The database of the game.
        float Value(Server s, byte[] data) { if (data == null) return float.NaN; var p = s.Manager.RegisterPlayer(900); bool ok = OIDDAProfile.TryRestore(p, data); float v = p.Store.GetValue<float>("v0"); s.Manager.UnregisterPlayer(900); return ok ? v : float.NaN; }
        string FileOf() => Directory.Exists(OIDDAProfileStore.ProfilesFolder) ? Directory.GetFiles(OIDDAProfileStore.ProfilesFolder, "*.oidp").SingleOrDefault() : null;
        (Server, FakeDatabase) Start(float grace = 0f)
        {
            var s = new Server(true, 1) ; var db = new FakeDatabase(); OIDDAProviderGuard.Clock = () => Time.UnscaledGameTime; OIDDAProfileStore.Provider = db; s.Sync.ReconnectGraceSeconds = grace;
            s.Run(0.2f); s.Sync.HandleIdentify(1, Server.Key); s.Set(1, 42f); s.EndLevel(false); s.Connect(); s.LoadManager(); s.LoadSync(); s.Sync.ReconnectGraceSeconds = grace; s.Run(0.2f); Debug.Lines.Clear(); return (s, db);
        }
        IdentifyResult Join(Server s, uint id) { s.Connect(id); s.Run(0.2f); return s.Sync.HandleIdentify(id, Server.Key); }
        {
            var (s, db) = Start(); using var _ = s; db.LoadThrows = true; var r = Join(s, 2); s.Set(2, 5f); s.Run(4f); s.Connect(); s.Run(0.3f);
            Check("PROVIDER C1 the database does not answer: the player plays, and its profile is not replaced by the new one", r == IdentifyResult.Identified && Value(s, db.Data[Server.Key]) == 42f && FileOf() == null, $"{r} {Value(s, db.Data[Server.Key])} {FileOf()}");
            r = Join(s, 3); db.LoadThrows = false; s.Run(1f); bool early = s.Get(3) == 42f; s.Run(25f); Check("PROVIDER C2 ... it is asked again, and the player gets its profile when it answers", !early && s.Get(3) == 42f, $"{s.Get(3)}");
            s.Set(3, 43f); s.Run(2.5f); Check("PROVIDER C3 ... and from then on it is saved", Value(s, db.Data[Server.Key]) == 43f); Check("PROVIDER C4 ... with an error in the log", Errors("InvalidOperationException") >= 1); Silent("PROVIDER C5 ... that has no secret in it");
        }
        {
            var (s, db) = Start(); using var _ = s; db.LoadThrows = true; Join(s, 2); db.Loads = 0; s.Run(300f); Check("PROVIDER C6 a database that is down for long is asked less and less", db.Loads is >= 3 and <= 12, $"{db.Loads}");
        }
        {
            var (s, db) = Start(120f); using var _ = s; db.LoadThrows = true; Join(s, 2); s.Set(2, 5f); var back = Join(s, 3); bool same = s.Get(3) == 5f; s.Run(3f); bool kept = Value(s, db.Data[Server.Key]) == 42f;
            Check("PROVIDER C7 a player that leaves and comes back while its profile is still to be looked for: it goes on, and is still not saved", back == IdentifyResult.Resumed && same && kept, $"{back} {same} {kept}");
            db.LoadThrows = false; s.Run(70f); Check("PROVIDER C8 ... and gets its profile later", s.Get(3) == 42f);
        }
        foreach (var refuses in new[] { false, true })
        {
            var how = refuses ? "refuses" : "throws"; var (s, db) = Start(); using var _ = s; var r = Join(s, 2); db.SaveThrows = !refuses; db.SaveRefuses = refuses; s.Set(2, 50f); s.Run(20f); int saves = db.Saves; s.Connect(); s.Run(0.3f);
            Check($"PROVIDER D1 a database that {how} to save: the encrypted file is used", r == IdentifyResult.Restored && Value(s, db.Data[Server.Key]) == 42f && FileOf() != null && Errors("saving a profile") >= 1, $"{r} {FileOf()}");
            Check($"PROVIDER D2 ... and the file, which is newer, is what the player finds ({how})", Join(s, 3) == IdentifyResult.Restored && s.Get(3) == 50f, $"{s.Get(3)}");
            db.SaveThrows = db.SaveRefuses = false; s.Set(3, 51f); s.Run(70f); Check($"PROVIDER D3 ... when it works again the profile goes there, and the file is gone ({how})", Value(s, db.Data[Server.Key]) == 51f && FileOf() == null, $"{Value(s, db.Data[Server.Key])}");
            Check($"PROVIDER D4 ... it was not called for every save meanwhile ({how})", saves < 12, $"{saves}"); Silent($"PROVIDER D5 ... no secret in the log ({how})");
        }
        {
            var (s, db) = Start(); using var _ = s; Join(s, 2); db.LoadThrows = true; for (int i = 0; i < 5; i++) OIDDAProfileStore.TryLoad("player-key-other", out byte[] x); int loads = db.Loads; s.Set(2, 60f); s.Run(2.5f);
            Check("PROVIDER D6 while loading is paused, saving goes on in the database", Value(s, db.Data[Server.Key]) == 60f && FileOf() == null && OIDDAProfileStore.Load("player-key-other", out byte[] _) == ProfileLoad.Failed && db.Loads == loads, $"{loads} {db.Loads}");
        }
        foreach (var garbage in new[] { Array.Empty<byte>(), new byte[] { 9, 9, 9 }, new byte[100000] })
        {
            var (s, db) = Start(); using var _ = s; db.Data[Server.Key] = garbage; var r = Join(s, 2); Check($"PROVIDER D7 {garbage.Length} bytes that are not a profile: the player starts from scratch, with a warning", r == IdentifyResult.Identified && s.Get(2) == 0f && Debug.Lines.Any(l => l.StartsWith("W ") && l.Contains("not a valid profile")));
        }
        {
            // The header is good, a value is not.
            var (s, db) = Start(); using var _ = s; db.Data[Server.Key] = RawProfile(new[] { ("v0", TFloat, Floats(77f)), ("v1", TFloat, Floats(float.NaN)) }); var r = Join(s, 2);
            Check("PROVIDER D8 a profile with one bad value: nothing of it is used, with a warning", r == IdentifyResult.Identified && s.Get(2) == 0f && Debug.Lines.Any(l => l.StartsWith("W ") && l.Contains("not a valid profile")), $"{r} {s.Get(2)}"); Silent("PROVIDER D9 ... that does not show the key");
        }

        // ---- The files.
        byte[] One() => Enumerable.Repeat((byte)1, 32).ToArray(); byte[] Two() => Enumerable.Repeat((byte)2, 32).ToArray();
        {
            var (s, db) = Start(); using var _ = s; OIDDAProfileStore.Provider = null; OIDDAProfileStore.EncryptionKey = One(); OIDDAProfileStore.Save(Server.Key, db.Data[Server.Key]); Debug.Lines.Clear();
            OIDDAProfileStore.EncryptionKey = Two(); var r = Join(s, 2); s.Set(2, 7f); s.Run(3f); s.Connect(); s.Run(0.3f); bool aside = File.Exists(FileOf() + ".unreadable");
            Check("PROVIDER E1 the server runs once with another encryption key: the player starts from scratch, and the old file is put aside with a warning", r == IdentifyResult.Identified && aside && Debug.Lines.Any(l => l.StartsWith("W ") && l.Contains("unreadable")), $"{r} {aside}");
            OIDDAProfileStore.EncryptionKey = One(); r = Join(s, 3); Check("PROVIDER E2 ... with the right key again the old profile is found", r == IdentifyResult.Restored && s.Get(3) == 42f, $"{r} {s.Get(3)}");
            s.Set(3, 44f); s.Connect(); s.Run(0.3f); r = Join(s, 4); Check("PROVIDER E3 ... and goes on from there", r == IdentifyResult.Restored && s.Get(4) == 44f, $"{r} {s.Get(4)}"); Silent("PROVIDER E4 no key in the log");

            var file = FileOf(); s.Connect(); s.Run(0.3f); var bytes = File.ReadAllBytes(file); bytes[^20] ^= 1; File.Delete(file + ".unreadable"); File.WriteAllBytes(file, bytes); r = Join(s, 5); s.Run(2.5f);
            Check("PROVIDER E5 a damaged file: the player starts from scratch, and the file is kept aside", r == IdentifyResult.Identified && s.Get(5) == 0f && File.Exists(file + ".unreadable") && File.ReadAllBytes(file + ".unreadable").SequenceEqual(bytes) && OIDDAProfileStore.TryLoad(Server.Key, out byte[] _), $"{r}");
            s.Connect(); s.Run(0.3f); OIDDAProfileStore.Delete(Server.Key); Check("PROVIDER E6 Delete removes both", !File.Exists(file) && !File.Exists(file + ".unreadable") && OIDDAProfileStore.Load(Server.Key, out byte[] _) == ProfileLoad.NotFound);
        }
        {
            var (s, db) = Start(); using var _ = s; OIDDAProfileStore.Provider = null; OIDDAProfileStore.Save(Server.Key, db.Data[Server.Key]); var file = FileOf(); IdentifyResult r; byte[] before = File.ReadAllBytes(file);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) { r = Join(s, 2); s.Set(2, 5f); s.Run(3f); }
            bool same = File.ReadAllBytes(file).SequenceEqual(before); s.Run(6f);
            Check("PROVIDER E7 a file that another program holds is not replaced, and is read when it is free", r == IdentifyResult.Identified && same && s.Get(2) == 42f, $"{r} {same} {s.Get(2)}");
            s.Connect(); s.Run(0.3f); Debug.Lines.Clear(); db.DeleteThrows = true; OIDDAProfileStore.Provider = db;
            // Something that cannot be deleted: on Windows a file in use; elsewhere that can be, and a folder with its name cannot.
            if (OperatingSystem.IsWindows()) { using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) OIDDAProfileStore.Delete(Server.Key); }
            else { File.Delete(file); Directory.CreateDirectory(file); OIDDAProfileStore.Delete(Server.Key); Directory.Delete(file); }
            Check("PROVIDER E8 what cannot be deleted, in the database or in the file, is an error in the log", db.Deletes == 1 && Errors("deleting a profile") == 1 && Errors("could not be deleted") == 1, string.Join("\n", Debug.Lines)); Silent("PROVIDER E9 ... without the key");
        }

        // ---- The codec.
        foreach (var isNull in new[] { false, true })
        {
            var how = isNull ? "gives null" : "throws"; var codec = new BrokenCodec(); OIDDANetworkCodec.Current = codec; using var s = new Server(false, 1); OIDDAProviderGuard.Clock = () => Time.UnscaledGameTime; s.Run(1f); int sent = s.Sent; bool threw = false;
            codec.Null = isNull; codec.Throws = !isNull; codec.Calls = 0; Debug.Lines.Clear(); try { s.Run(4f); } catch { threw = true; }
            Check($"PROVIDER F1 a codec that {how}: the game goes on, no message is sent, and it is left alone for a while", !threw && sent > 5 && s.Sent == sent && codec.Calls == 3 && Errors("codec") >= 1, $"{threw} {sent} {s.Sent} {codec.Calls}");
            codec.Null = codec.Throws = false; s.Run(6f); Check($"PROVIDER F2 ... and the states go out again when it works ({how})", s.Sent > sent && s.Received == s.Sent && s.Client.TryGetPlayerState(1, out OIDDAStateSnapshot _)); Silent($"PROVIDER F3 ... no secret in the log ({how})");
        }

        // ---- Everybody leaves at once.
        {
            using var s = new Server(false); s.LoadManager(201); var ids = Enumerable.Range(1, 200).Select(i => (uint)i).ToArray(); s.Connect(ids); s.Run(0.2f);
            bool all = ids.All(i => s.Sync.HandleIdentify(i, $"player-key-{i:D4}") == IdentifyResult.Identified); foreach (var i in ids) s.Set(i, i);
            s.Connect(); s.Run(0.3f); var back = ids.Select(i => i + 1000).ToArray(); s.Connect(back); s.Run(0.2f); int found = ids.Count(i => s.Sync.HandleIdentify(i + 1000, $"player-key-{i:D4}") == IdentifyResult.Resumed && s.Get(i + 1000) == i);
            Check("PROVIDER G1 200 players lose the connection at once: every one of them finds its state again", all && found == 200, $"{found}");
        }
    }
}
#endif
