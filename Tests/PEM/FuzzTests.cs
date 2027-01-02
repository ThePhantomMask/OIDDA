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

// The state messages as untrusted bytes. The random ones have a seed (see FuzzSeed), so a failure can be repeated.
static partial class PemTests
{
    /// <summary> A message written by hand, so it can hold what Encode would never write. </summary>
    sealed class RawMessage
    {
        public byte Flags; public int? Players, Groups, Names; public ushort Sequence = 1;
        public readonly List<byte[]> NameList = new(); public readonly List<(uint Id, uint Group, byte[] Snapshot)> PlayerList = new(); public readonly List<(uint Id, byte[] Snapshot)> GroupList = new();

        public static byte[] Snapshot(byte state = 1, ushort number = 1000, byte flags = 4, ushort count = 1, ushort frustration = 5, short gap = 5)
        {
            using var m = new MemoryStream(); using var w = new BinaryWriter(m); w.Write(state); for (int i = 0; i < 5; i++) w.Write(number); w.Write(flags); w.Write(count); w.Write(frustration); w.Write(gap); return m.ToArray();
        }

        public byte[] Bytes()
        {
            using var m = new MemoryStream(); using var w = new BinaryWriter(m);
            w.Write(Flags); w.Write((ushort)(Players ?? PlayerList.Count)); w.Write(Sequence); w.Write((byte)(Groups ?? GroupList.Count)); w.Write((byte)(Names ?? NameList.Count));
            foreach (var n in NameList) { w.Write((byte)n.Length); w.Write(n); }
            foreach (var (id, g, s) in PlayerList) { w.Write(id); w.Write(g); w.Write(s); w.Write(Enumerable.Repeat((byte)100, NameList.Count).ToArray()); }
            foreach (var (id, s) in GroupList) { w.Write(id); w.Write(s); w.Write(Enumerable.Repeat((byte)100, NameList.Count).ToArray()); }
            w.Flush(); return m.ToArray();
        }

        public static RawMessage Good()
        {
            var m = new RawMessage(); m.NameList.Add(Encoding.UTF8.GetBytes("vita")); m.NameList.Add(Encoding.UTF8.GetBytes("più")); m.PlayerList.Add((1, 5, Snapshot())); m.PlayerList.Add((2, 5, Snapshot())); m.GroupList.Add((5, Snapshot())); m.GroupList.Add((6, Snapshot())); return m;
        }
    }

    static void FuzzTests()
    {
        var codec = OIDDAStandardCodec.Instance; var frame = new OIDDAStateFrame();
        bool Empty(OIDDAStateFrame f) => f.Players.Count == 0 && f.PlayerGroups.Count == 0 && f.Groups.Count == 0 && f.Sequence == 0;
        bool In(float v, float min, float max) => float.IsFinite(v) && v >= min && v <= max;
        bool Sane(OIDDAStateSnapshot s) => Enum.IsDefined(s.State) && In(s.Intensity, 0, 100) && In(s.Stress, 0, 100) && In(s.Fatigue, 0, 100) && In(s.Score, 0, 1) && In(s.DifficultyMultiplier, 0, 10) && In(s.Frustration, 0, 100) && In(s.ChallengeGap, -100, 100) &&
            s.PlayerCount is >= 0 and <= 65535 && (s.ShortfallRisks == null || s.ShortfallRisks.All(r => !string.IsNullOrEmpty(r.VariableName) && In(r.Risk, 0, 1)));
        bool SaneFrame(OIDDAStateFrame f) => f.Players.Values.All(Sane) && f.Groups.Values.All(Sane) && f.Players.Count == f.PlayerGroups.Count && f.Players.Count <= 256 && f.Groups.Count <= 255;
        void Refused(string name, byte[] data)
        {
            bool threw = false, ok = true, left = true; var direct = new OIDDAStateFrame();
            try { ok = codec.TryDecode(data, direct) | OIDDANetworkCodec.TryDecode(data, frame); left = !Empty(direct) || !Empty(frame); } catch { threw = true; }
            Check($"FUZZ A {name}: refused, and nothing is left in the frame", !ok && !threw && !left, $"{ok} {threw} {left}");
        }
        byte[] With(Action<RawMessage> change) { var m = RawMessage.Good(); change(m); return m.Bytes(); }

        // ---- One thing wrong at a time.
        var good = RawMessage.Good().Bytes(); Check("FUZZ A0 a message written by hand is good", codec.TryDecode(good, frame) && frame.Players.Count == 2 && frame.Groups.Count == 2 && SaneFrame(frame));
        Refused("null", null); Refused("empty", Array.Empty<byte>()); Refused("one byte too many", good.Append((byte)0).ToArray()); Refused("longer than any message", new byte[OIDDAStandardCodec.MaxMessageBytes + 1]); Refused("100 MB", new byte[100_000_000]);
        {
            bool bad = false; for (int i = 0; i < good.Length; i++) { var f = new OIDDAStateFrame(); bad |= codec.TryDecode(good[..i], f) || !Empty(f); } Check("FUZZ A1 cut at any length: refused, and nothing is left in the frame", !bad);
        }
        foreach (byte flags in new byte[] { 1, 2, 128, 255 }) Refused($"unknown message flags {flags}", With(m => m.Flags = flags));
        foreach (int n in new[] { 0, 1, 3, 256, 257, 65535 }) Refused($"{n} players declared, 2 there", With(m => m.Players = n));
        foreach (int n in new[] { 0, 1, 3, 255 }) Refused($"{n} groups declared, 2 there", With(m => m.Groups = n));
        foreach (int n in new[] { 0, 1, 3, 255 }) Refused($"{n} names declared, 2 there", With(m => m.Names = n));
        Refused("257 players, all there", With(m => { for (uint i = 10; m.PlayerList.Count < 257; i++) m.PlayerList.Add((i, 0, RawMessage.Snapshot())); }));
        foreach (var (what, bytes) in new[] { ("a lone continuation byte", new byte[] { 0x80 }), ("a cut sequence", new byte[] { 0x61, 0xC3 }), ("an overlong slash", new byte[] { 0xC0, 0xAF }), ("half of a surrogate pair", new byte[] { 0xED, 0xA0, 0x80 }), ("beyond Unicode", new byte[] { 0xF5, 0x80, 0x80, 0x80 }), ("0xFF", new byte[] { 0xFF }) })
            Refused($"a name that is not UTF-8 ({what})", With(m => m.NameList[1] = bytes));
        Refused("an empty name", With(m => m.NameList[1] = Array.Empty<byte>())); Refused("the same name twice", With(m => m.NameList[1] = m.NameList[0]));
        Refused("the same player twice", With(m => m.PlayerList[1] = (1, 9, RawMessage.Snapshot(0)))); Refused("the same group twice", With(m => m.GroupList[1] = (5, RawMessage.Snapshot(0))));
        foreach (byte state in new byte[] { 4, 5, 127, 255 }) { Refused($"player with unknown state {state}", With(m => m.PlayerList[1] = (2, 5, RawMessage.Snapshot(state)))); Refused($"group with unknown state {state}", With(m => m.GroupList[1] = (6, RawMessage.Snapshot(state)))); }
        foreach (byte flags in new byte[] { 8, 16, 32, 64, 128, 255 }) Refused($"snapshot with unknown flags {flags}", With(m => m.GroupList[1] = (6, RawMessage.Snapshot(flags: flags))));
        Refused("a frustration without the model", With(m => m.PlayerList[1] = (2, 5, RawMessage.Snapshot(flags: 0, gap: 0)))); Refused("a gap without the model", With(m => m.PlayerList[1] = (2, 5, RawMessage.Snapshot(flags: 0, frustration: 0))));

        // ---- Extreme numbers.
        {
            bool ok = true; foreach (ushort n in new ushort[] { 0, 1, 32767, 32768, 65535 }) foreach (short gap in new short[] { short.MinValue, -short.MaxValue, 0, short.MaxValue })
                ok &= codec.TryDecode(With(m => { m.PlayerList[0] = (uint.MaxValue, uint.MaxValue, RawMessage.Snapshot(3, n, 7, n, n, gap)); m.GroupList[0] = (uint.MaxValue, RawMessage.Snapshot(0, n, 7, n, n, gap)); }), Cleared(frame)) && SaneFrame(frame) && frame.PlayerGroups[uint.MaxValue] == uint.MaxValue;
            Check("FUZZ B1 the largest and smallest numbers a message can hold are read inside their range", ok);
            ok = true; foreach (float x in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.MaxValue, float.MinValue, float.Epsilon, -0f })
            {
                var s = new OIDDAStateSnapshot { State = DirectorState.Fade, Intensity = x, Stress = x, Fatigue = x, Score = x, DifficultyMultiplier = x, PlayerCount = x > 0 ? int.MaxValue : int.MinValue, HasExperience = true, Frustration = x, ChallengeGap = x, ShortfallRisks = new[] { new ResourceRisk("a", x) } };
                ok &= codec.TryDecode(codec.Encode(new[] { (1u, 0u, s) }, new[] { new KeyValuePair<uint, OIDDAStateSnapshot>(0, s) }, 3), Cleared(frame)) && SaneFrame(frame);
            }
            Check("FUZZ B2 ... and wrong numbers on the server never leave it", ok);
        }

        // ---- The biggest message.
        {
            var risks = Enumerable.Range(0, 255).Select(i => new ResourceRisk(i.ToString("D3") + new string('n', 252), i / 254f)).ToArray(); var s = new OIDDAStateSnapshot { State = DirectorState.Peak, HasExperience = true, ShortfallRisks = risks };
            var players = Enumerable.Range(0, 300).Select(i => ((uint)i, (uint)i % 255, s)).ToList(); var groups = Enumerable.Range(0, 300).Select(i => new KeyValuePair<uint, OIDDAStateSnapshot>((uint)i, s)).ToList();
            var data = codec.Encode(players, groups, 65535); bool ok = codec.TryDecode(data, Cleared(frame));
            Check("FUZZ B3 the biggest message is as long as MaxMessageBytes says, and is read back", data.Length == OIDDAStandardCodec.MaxMessageBytes && ok && frame.Players.Count == 256 && frame.Groups.Count == 255 && frame.Sequence == 65535 && frame.Players[255].ShortfallRisks.Length == 255 && SaneFrame(frame), $"{data.Length} {OIDDAStandardCodec.MaxMessageBytes} {ok}");
        }

        // ---- At random.
        {
            var r = new Random(FuzzSeed); int threw = 0, wrong = 0, taken = 0; var f = new OIDDAStateFrame();
            void Try(byte[] d)
            {
                f.Clear(); bool ok;
                try { ok = codec.TryDecode(d, f); } catch { threw++; return; }
                if (ok) { taken++; if (!SaneFrame(f)) wrong++; } else if (!Empty(f)) wrong++;
            }
            for (int i = 0; i < 100000; i++) { var d = new byte[r.Next(0, 300)]; r.NextBytes(d); if (d.Length > 0 && r.Next(4) > 0) d[0] = 0; Try(d); }
            Check($"FUZZ C1 random bytes (seed {FuzzSeed}): no exception, and no frame half filled", threw == 0 && wrong == 0, $"{threw} {wrong}");

            // A header that fits the length, so the body is really read.
            taken = 0; int full = 0;
            for (int i = 0; i < 60000; i++)
            {
                int p = r.Next(0, 6), g = r.Next(0, 5), n = r.Next(0, 4); var m = new RawMessage { Sequence = (ushort)r.Next(65536) };
                for (int k = 0; k < n; k++) { var name = new byte[r.Next(1, 6)]; for (int b = 0; b < name.Length; b++) name[b] = (byte)(r.Next(20) == 0 ? r.Next(256) : r.Next(97, 123)); m.NameList.Add(name); }
                byte[] Snap() { var s = new byte[18]; r.NextBytes(s); if (r.Next(12) > 0) s[0] = (byte)r.Next(4); if (r.Next(12) > 0) s[11] = (byte)(4 | r.Next(4)); return s; }
                for (int k = 0; k < p; k++) m.PlayerList.Add(((uint)r.Next(0, 30), (uint)r.Next(), Snap())); for (int k = 0; k < g; k++) m.GroupList.Add(((uint)r.Next(0, 30), Snap()));
                int before = taken; Try(m.Bytes()); if (taken > before && p > 0) full++;
            }
            Check($"FUZZ C2 good headers with random bodies (seed {FuzzSeed}): what is taken is always in range, what is refused leaves nothing", threw == 0 && wrong == 0 && full > 1000 && taken < 59000, $"{threw} {wrong} {taken} {full}");

            for (int i = 0; i < 100000; i++)
            {
                var d = (byte[])good.Clone(); for (int k = r.Next(1, 4); k > 0; k--) switch (r.Next(4))
                {
                    case 0: d[r.Next(d.Length)] = (byte)r.Next(256); break; case 1: d[r.Next(d.Length)] ^= (byte)(1 << r.Next(8)); break;
                    case 2: d = d[..r.Next(d.Length + 1)]; if (d.Length == 0) k = 1; break; default: int at = r.Next(d.Length); d = d[..at].Concat(new[] { (byte)r.Next(256) }).Concat(d[at..]).ToArray(); break;
                }
                Try(d);
            }
            Check($"FUZZ C3 a good message damaged, cut or stretched (seed {FuzzSeed})", threw == 0 && wrong == 0, $"{threw} {wrong}");
        }

        // ---- Memory: a message cannot make the client take much more than its own length.
        {
            var cases = new List<byte[]> { new byte[OIDDAStandardCodec.MaxMessageBytes + 1], new byte[50_000_000] };
            foreach (int length in new[] { 7, 50, 1000, 20000 }) foreach (byte fill in new byte[] { 0xFF, 1 }) { var d = Enumerable.Repeat(fill, length).ToArray(); d[0] = 0; d[1] = 0; d[2] = 1; d[5] = 255; d[6] = 255; cases.Add(d); }
            cases.Add(With(m => { m.PlayerList.Clear(); for (uint i = 0; i < 255; i++) m.PlayerList.Add((i, 0, RawMessage.Snapshot())); m.PlayerList.Add((0, 0, RawMessage.Snapshot())); })); // the last one is wrong: everything is read first
            double worst = 0; codec.TryDecode(good, Cleared(frame)); foreach (var d in cases) { var f = new OIDDAStateFrame(); long a = GC.GetAllocatedBytesForCurrentThread(); bool ok = codec.TryDecode(d, f); a = GC.GetAllocatedBytesForCurrentThread() - a; if (ok) worst = 1e9; worst = Math.Max(worst, (a - 4096.0) / Math.Min(d.Length, OIDDAStandardCodec.MaxMessageBytes)); }
            Check("FUZZ D1 a refused message costs at most 4 KB and 32 times its length", worst <= 32, $"{worst:F1}");
            var big = new byte[50_000_000]; long b0 = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 100; i++) codec.TryDecode(big, frame); Check("FUZZ D2 ... one that is too long costs nothing", GC.GetAllocatedBytesForCurrentThread() - b0 < 1024);
        }

        // ---- The client: order, copies, and who sent it.
        {
            var net = new FakeNetwork(); var cache = new OIDDAStateCache(net); Debug.Lines.Clear();
            byte[] State(int sequence, float intensity) { var s = new OIDDAStateSnapshot { State = DirectorState.Build, Intensity = intensity }; return codec.Encode(new[] { (1u, 0u, s) }, new[] { new KeyValuePair<uint, OIDDAStateSnapshot>(0, s) }, (ushort)sequence); }
            float Seen() => cache.TryGetPlayerState(1, out var s) ? MathF.Round(s.Intensity) : -1f;
            bool first = cache.Apply(State(10, 10), 0), twice = cache.Apply(State(10, 50), 0), late = cache.Apply(State(9, 60), 0), lost = cache.Apply(State(13, 13), 0), old = cache.Apply(State(11, 70), 0);
            Check("FUZZ E1 a message that is there twice, late, or from before a lost one changes nothing", first && !twice && !late && lost && !old && Seen() == 13f && cache.AppliedMessages == 2 && cache.LateMessages == 3 && cache.UnreadableMessages == 0, $"{Seen()} {cache.LateMessages}");
            Check("FUZZ E2 a message of another client is ignored", !cache.Apply(State(14, 80), 2) && Seen() == 13f && cache.AppliedMessages == 2);
            bool bad = false; for (int i = 0; i < 20; i++) bad |= cache.Apply(good[..(good.Length - 1 - i)], 0); bad |= cache.Apply(null, 0) | cache.Apply(With(m => m.PlayerList[1] = (1, 0, RawMessage.Snapshot())), 0);
            Check("FUZZ E3 messages that cannot be read change nothing, are counted, and are in the log once", !bad && Seen() == 13f && cache.TryGetGroupState(out OIDDAStateSnapshot _) && cache.UnreadableMessages == 22 && Debug.Lines.Count(l => l.StartsWith("W ")) == 1, $"{Seen()} {cache.UnreadableMessages} {Debug.Lines.Count}");
            cache.Clear(); cache.Apply(new byte[3], 0); Check("FUZZ E4 ... once for each connection", Debug.Lines.Count(l => l.StartsWith("W ")) == 2 && Seen() == -1f);

            bool all = true; for (int i = 65000; i < 65000 + 1500; i++) all &= cache.Apply(State(i & 0xFFFF, i % 100), 0) && Seen() == i % 100; Check("FUZZ E5 the numbers start again from 0 and nothing stops", all && !cache.Apply(State(65535, 99), 0));
            Check("FUZZ E6 half the range ahead is newer, and beyond it is older", OIDDANetworkCodec.IsNewer(32767, 0) && !OIDDANetworkCodec.IsNewer(32768, 0) && OIDDANetworkCodec.IsNewer(0, 65535) && !OIDDANetworkCodec.IsNewer(65535, 0) && !OIDDANetworkCodec.IsNewer(7, 7));

            // A bad network: lost, late and repeated messages, some damaged. What the client sees is always the newest good one.
            var r = new Random(FuzzSeed); cache = new OIDDAStateCache(net); int newest = 0, sent = 1; bool right = true; var air = new List<(int N, byte[] D)>();
            for (int i = 0; i < 20000; i++)
            {
                air.Add((sent, State(sent & 0xFFFF, sent % 101))); sent++; if (air.Count < 6) continue;
                int k = r.Next(air.Count); var (n, d) = air[k]; if (r.Next(5) > 0) air.RemoveAt(k); if (r.Next(10) == 0) continue;
                bool damaged = r.Next(10) == 0; if (damaged) d = d[..r.Next(d.Length)]; bool took = cache.Apply(d, 0); int had = newest; if (took) newest = Math.Max(newest, n);
                right &= took == (!damaged && n > had) && (newest == 0 || Seen() == newest % 101); while (air.Count > 6) air.RemoveAt(0);
            }
            Check($"FUZZ E7 on a bad network the client always has the newest message that arrived whole (seed {FuzzSeed})", right && cache.AppliedMessages > 5000 && cache.LateMessages > 500 && cache.UnreadableMessages > 500, $"{cache.AppliedMessages} {cache.LateMessages} {cache.UnreadableMessages}");
            net.IsConnected = false; Check("FUZZ E8 not connected: nothing is shown", Seen() == -1f);
        }
    }

    static OIDDAStateFrame Cleared(OIDDAStateFrame frame) { frame.Clear(); return frame; }
}
#endif
