#if PEM
using FlaxEngine;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;
using System;
using System.Collections.Generic;
using System.Linq;

static partial class PemTests
{
    sealed class FakeNetwork : INetworkEnvironment
    {
        public OIDDANetworkMode Mode => OIDDANetworkMode.Client;
        public bool IsConnected { get; set; } = true;
        public uint LocalClientId { get; set; } = 1;
    }

    // The Standard message format, and the risks of the forecast from the server to the ORS of a client.
    static void CodecTests()
    {
        static List<(uint, uint, OIDDAStateSnapshot)> Players(params (uint, uint, OIDDAStateSnapshot)[] p) => new(p);
        static List<KeyValuePair<uint, OIDDAStateSnapshot>> Groups(params (uint id, OIDDAStateSnapshot s)[] g) => g.Select(x => new KeyValuePair<uint, OIDDAStateSnapshot>(x.id, x.s)).ToList();
        static OIDDAStateSnapshot Snap(params ResourceRisk[] risks) => new()
        {
            State = DirectorState.Peak, Intensity = 42f, Stress = 10f, Fatigue = 100f, Score = 0.3f, DifficultyMultiplier = 1.5f, ShouldSpawnEncounter = true, PlayerCount = 3,
            HasExperience = true, Frustration = 77f, ChallengeGap = -33f, ShortfallRisks = risks
        };
        static bool Same(OIDDAStateSnapshot a, OIDDAStateSnapshot b) => a.State == b.State && Near(a.Intensity, b.Intensity, 0.001f) && Near(a.Stress, b.Stress, 0.001f) && a.Fatigue == b.Fatigue && Near(a.Score, b.Score, 0.001f) &&
            Near(a.DifficultyMultiplier, b.DifficultyMultiplier, 0.001f) && a.ShouldSpawnEncounter == b.ShouldSpawnEncounter && a.IsInFlowState == b.IsInFlowState && a.PlayerCount == b.PlayerCount && a.HasExperience == b.HasExperience &&
            Near(a.Frustration, b.Frustration, 0.001f) && Near(a.ChallengeGap, b.ChallengeGap, 0.002f);
        static float Risk(OIDDAStateSnapshot s, string name) => s.TryGetShortfallRisk(name, out var r) ? r : -1f;
        var frame = new OIDDAStateFrame();

        {
            var data = OIDDANetworkCodec.Encode(Players((1, 0, Snap(null))), Groups((0, Snap(null))), 7);
            bool ok = OIDDANetworkCodec.TryDecode(data, frame);
            Check("CODEC 1 no risks: a player and a group in 55 bytes, and everything comes back", data.Length == 55 && ok && frame.Sequence == 7 && Same(frame.Players[1], Snap(null)) && Same(frame.Groups[0], Snap(null)) &&
                frame.Players[1].ShortfallRisks == null && frame.Groups[0].ShortfallRisks == null, $"{data.Length}");
            Check("CODEC 2 no players and no groups", OIDDANetworkCodec.TryDecode(OIDDANetworkCodec.Encode(Players(), Groups()), frame) && frame.Players.Count == 0);
        }
        var full = OIDDANetworkCodec.Encode(Players((1, 5, Snap(new ResourceRisk("health", 0.25f), new ResourceRisk("munizioni à", 1f))), (2, 5, Snap(null)), (3, 0, Snap(new ResourceRisk("mana", 0f)))),
            Groups((0, Snap(new ResourceRisk("mana", 0f))), (5, Snap(new ResourceRisk("health", 0.9f)))), 9);
        {
            bool ok = OIDDANetworkCodec.TryDecode(full, frame); var p = frame.Players; var g = frame.Groups;
            Check("CODEC 3 each player and group gets back its own risks, and the unknown ones stay unknown", ok && Near(Risk(p[1], "health"), 0.25f, 0.002f) && Risk(p[1], "munizioni à") == 1f && Risk(p[1], "mana") == -1f && p[2].ShortfallRisks == null &&
                Risk(p[3], "mana") == 0f && Risk(p[3], "health") == -1f && Risk(g[0], "mana") == 0f && Near(Risk(g[5], "health"), 0.9f, 0.002f) && frame.PlayerGroups[1] == 5 && p.Values.All(x => Same(x, Snap(null))));
            int text = 1 + 6 + 1 + 12 + 1 + 4;
            Check("CODEC 4 each name is there once, and a risk is one byte", full.Length == 7 + text + 3 * 29 + 2 * 25, $"{full.Length}");
        }
        {
            bool wrong = false, threw = false;
            for (int i = 0; i < full.Length; i++) try { wrong |= OIDDAStandardCodec.Instance.TryDecode(full[..i], new OIDDAStateFrame()); } catch { threw = true; }
            Check("CODEC 5 a message cut anywhere, or too long, is rejected without exceptions", !wrong && !threw && !OIDDANetworkCodec.TryDecode(full.Append((byte)0).ToArray(), frame) && frame.Players.Count == 0);

            var r = new Random(4); threw = false; var fuzz = new OIDDAStateFrame();
            for (int i = 0; i < 100000; i++) { var d = (byte[])full.Clone(); for (int k = r.Next(1, 5); k > 0; k--) d[r.Next(r.Next(2) == 0 ? 40 : d.Length)] = (byte)r.Next(256); try { fuzz.Clear(); OIDDAStandardCodec.Instance.TryDecode(d, fuzz); } catch { threw = true; } }
            Check("CODEC 6 damaged messages never throw", !threw);

            byte[] With(Action<byte[]> change) { var d = OIDDANetworkCodec.Encode(Players((1, 0, Snap(new ResourceRisk("aa", 1f), new ResourceRisk("bb", 1f)))), Groups()); change(d); return d; }
            bool Reads(Action<byte[]> change) => OIDDANetworkCodec.TryDecode(With(change), frame);
            Check("CODEC 7 a name that is there twice, or is not valid text, is rejected", Reads(_ => { }) && !Reads(d => { d[11] = d[12] = (byte)'a'; }) && !Reads(d => d[8] = 0xff));
        }
        {
            var odd = Snap(new ResourceRisk(null, 1f), new ResourceRisk("", 1f), new ResourceRisk(new string('x', 256), 1f), new ResourceRisk("nan", float.NaN), new ResourceRisk("high", 7f), new ResourceRisk("low", -7f), new ResourceRisk("low", 1f));
            bool ok = OIDDANetworkCodec.TryDecode(OIDDANetworkCodec.Encode(Players((1, 0, odd)), Groups()), frame); var s = frame.Players[1];
            Check("CODEC 8 names and values out of range", ok && s.ShortfallRisks.Length == 2 && Risk(s, "high") == 1f && Risk(s, "low") == 0f && Risk(s, "nan") == -1f);
            var many = Snap(Enumerable.Range(0, 400).Select(i => new ResourceRisk("r" + i, 0.5f)).ToArray());
            Check("CODEC 9 more than 255 resources: the first 255", OIDDANetworkCodec.TryDecode(OIDDANetworkCodec.Encode(Players((1, 0, many)), Groups()), frame) && frame.Players[1].ShortfallRisks.Length == 255 && Risk(frame.Players[1], "r254") == 0.5f);
        }

        // ---- From the forecast of the server to the ORS of a client.
        {
            var w = new World(5, 0f, 0f) { Peak = 0f }; w.Config.UseDirector = true; w.Globals.Values["health"] = 100f;
            w.Config.UseForecast = true; w.Config.Forecasts.Add(new ResourceForecast { VariableName = "health" });
            w.Start(30f, m => m.GroupConfig = new JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { JoinWarmupSeconds = 0f } });
            var m = w.Manager; var p1 = m.RegisterPlayer(1); var p2 = m.RegisterPlayer(2);
            byte[] Message(ushort n)
            {
                m.TryGetPlayerState(1, out var a); m.TryGetPlayerState(2, out var b); m.TryGetGroupState(out var g);
                return OIDDANetworkCodec.Encode(Players((1, 0, a), (2, 0, b)), Groups((0, g)), n);
            }
            w.Run(5f); var early = Message(1);
            w.Run(18f, () => p1.SetGlobal("health", p1.QuickReceiver<float>("health") - 1f)); var late = Message(2);
            p1.TryGetShortfallRisk("health", out var real);

            var net = new FakeNetwork(); var cache = new OIDDAStateCache(net); var ors = ORS.Instance;
            try
            {
                ORS.StateProvider = cache;
                bool none = !ors.TryGetShortfallRisk("health", out _), first = cache.Apply(early, 0) && !ors.TryGetShortfallRisk("health", out _), second = cache.Apply(late, 0);
                bool own = ors.TryGetShortfallRisk("health", out var mine), other = ors.TryGetShortfallRisk(2, "health", out var mate), group = ors.TryGetGroupState(out var g) & g.TryGetShortfallRisk("health", out var all);
                Check("CODEC 10 a client reads its own risk, that of a teammate and that of the group", none && first && second && own && real > 0.6f && Near(mine, real, 0.003f) && other && mate == 0f && group && Near(all, real, 0.02f), $"{real} {mine} {mate} {all}");
                Check("CODEC 11 ... and not one that the server did not send", !ors.TryGetShortfallRisk(3, "health", out _) && !ors.TryGetShortfallRisk("mana", out _));
                net.IsConnected = false;
                Check("CODEC 12 not known any more after a disconnection", !ors.TryGetShortfallRisk("health", out _));
            }
            finally { ORS.StateProvider = null; }
        }
    }
}
#endif
