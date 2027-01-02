#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using OIDDA;
using OIDDA.Network;

// Which groups a client is told about: read from the very bytes each client is sent.
static partial class PemTests
{
    /// <summary> A server with groups that keeps the last message of each client, as bytes and decoded. Players: 1 and 2 in group A, 3 in group B, 4 and the host in group 0. </summary>
    sealed class GroupServer : IDisposable
    {
        public const uint A = 0xA1B2C3D4, B = 0xB7C8D9EA; public static readonly uint[] All = { 0, A, B };
        public readonly Server S; public readonly Dictionary<uint, byte[]> Bytes = new(); public int Messages; public bool Twice, Broken;
        public GroupServer(OIDDAGroupVisibility mode, bool toAll, bool onlyOwn, bool unreliable = false)
        {
            S = new Server(false); S.EndLevel(true); S.LoadManager(groups: true); S.LoadSync(); S.Connect(1, 2, 3, 4); Set(mode, toAll, onlyOwn); S.Sync.StateChannel = unreliable ? OIDDAStateChannel.Unreliable : OIDDAStateChannel.Reliable;
            S.Run(0.1f); S.Sync.StateSender = (payload, targets, _) => { Messages++; foreach (var t in targets) { Twice |= !Bytes.TryAdd(t, payload); } };
            S.Manager.SetPlayerGroup(1, A); S.Manager.SetPlayerGroup(2, A); S.Manager.SetPlayerGroup(3, B);
        }
        public void Set(OIDDAGroupVisibility mode, bool toAll, bool onlyOwn) { S.Sync.GroupVisibility = mode; S.Sync.ReplicateStateToAll = toAll; S.Sync.OnlyOwnGroup = onlyOwn; }
        public void Tick() { Bytes.Clear(); Messages = 0; S.Run(0.1f); }
        public uint GroupOf(uint id) => S.Manager.GetContext(id).GroupId;
        public OIDDAStateFrame Frame(uint id) { var f = new OIDDAStateFrame(); Broken |= !Bytes.TryGetValue(id, out var b) || !OIDDANetworkCodec.TryDecode(b, f); return f; }
        public string Seen(uint id) { var f = Frame(id); return $"p{string.Join(",", f.Players.Keys.Order())} g{string.Join(",", f.Groups.Keys.Order().Select(Name))}"; }
        public static string Name(uint g) => g == A ? "A" : g == B ? "B" : g.ToString();
        /// <summary> True if the four bytes of the id are anywhere in the message. </summary>
        public bool Holds(uint client, uint group) => Bytes[client].AsSpan().IndexOf(BitConverter.GetBytes(group)) >= 0;
        public void Dispose() => S.Dispose();
    }

    static void VisibilityTests()
    {
        const uint A = GroupServer.A, B = GroupServer.B; var clients = new uint[] { 1, 2, 3, 4 };
        // Client 1 sees its group, client 2 also another one, client 3 not even its own, client 4 its own and another.
        static bool Table(uint client, uint group) => client switch { 1 => group == A, 2 => group is A or B, 4 => group is 0 or B, _ => false };
        static string Names(IEnumerable<uint> ids, IEnumerable<uint> groups) => $"p{string.Join(",", ids.Order())} g{string.Join(",", groups.Order().Select(GroupServer.Name))}";

        // ---- Every mode with every setting, against the rule written out plainly.
        foreach (var mode in Enum.GetValues<OIDDAGroupVisibility>())
            foreach (var toAll in new[] { false, true })
                foreach (var onlyOwn in new[] { false, true })
                {
                    using var g = new GroupServer(mode, toAll, onlyOwn); OIDDAGroupAccess.Authorizer = Table; g.Tick(); string wrong = "", raw = ""; bool own = true, counts = true, groupIds = true;
                    foreach (var c in clients)
                    {
                        bool May(uint group) => mode switch { OIDDAGroupVisibility.AllGroups => true, OIDDAGroupVisibility.OwnGroup => group == g.GroupOf(c), _ => Table(c, group) };
                        var players = new uint[] { 0, 1, 2, 3, 4 }.Where(p => p == c || (toAll && (!onlyOwn || g.GroupOf(p) == g.GroupOf(c)) && May(g.GroupOf(p))));
                        string expected = Names(players, GroupServer.All.Where(May)), got = g.Seen(c); if (got != expected) wrong += $"[{c}: {got}, not {expected}]";
                        var f = g.Frame(c); var b = g.Bytes[c]; own &= f.Players.ContainsKey(c); counts &= f.Players.Count == (b[1] | b[2] << 8) && f.Groups.Count == b[5] && f.PlayerGroups.Count == f.Players.Count; groupIds &= f.PlayerGroups.All(x => x.Value == g.GroupOf(x.Key));
                        // The id of its own group is there with its own player: that one it knows.
                        foreach (var group in new[] { A, B }) if (!May(group) && group != g.GroupOf(c) && g.Holds(c, group)) raw += $"[{c} {GroupServer.Name(group)}]";
                    }
                    string name = $"{mode}, to all {(toAll ? "on" : "off")}, only own group {(onlyOwn ? "on" : "off")}";
                    Check($"VIEW A1 {name}: each client is sent the groups and the players it may see, and no other", wrong == "" && !g.Broken, wrong); Check($"VIEW A2 {name}: its own player is always there, the counts and the group ids are right, and nobody gets two messages", own && counts && groupIds && !g.Twice && g.Bytes.Count == 4);
                    Check($"VIEW A3 {name}: the id of a group a client may not see is nowhere in its bytes", raw == "", raw);
                }
        {
            using var g = new GroupServer(OIDDAGroupVisibility.AllGroups, true, false); g.Tick(); Check("VIEW A4 (the search in the bytes does find an id that is there)", g.Holds(1, A) && g.Holds(1, B) && g.Seen(1) == "p0,1,2,3,4 g0,A,B");
            g.S.Sync.GroupVisibility = (OIDDAGroupVisibility)77; OIDDAGroupAccess.Authorizer = (_, _) => true; g.Tick(); Check("VIEW A5 a mode that does not exist shows no group, only one's own player", clients.All(c => g.Seen(c) == $"p{c} g"), g.Seen(1));
        }

        // ---- The default: the same bytes as before there was a choice.
        foreach (var (toAll, onlyOwn) in new[] { (false, true), (true, false), (true, true) })
        {
            using var g = new GroupServer(new OIDDANetworkSync().GroupVisibility, toAll, onlyOwn); g.Tick(); var m = g.S.Manager; bool same = true;
            var groups = new List<OIDDAGroup>(); m.GetGroups(groups); var states = groups.Select(x => new KeyValuePair<uint, OIDDAStateSnapshot>(x.Id, OIDDAStateSnapshot.From(x))).ToList();
            foreach (var c in clients)
            {
                var players = new List<(uint, uint, OIDDAStateSnapshot)>();
                foreach (var p in toAll ? new uint[] { 1, 2, 3, 4, 0 } : new[] { c }) if (!toAll || !onlyOwn || g.GroupOf(p) == g.GroupOf(c)) { m.TryGetPlayerState(p, out var state); players.Add((p, g.GroupOf(p), state)); }
                same &= g.Bytes[c].AsSpan().SequenceEqual(OIDDANetworkCodec.Encode(players, states, BitConverter.ToUInt16(g.Bytes[c], 3)));
            }
            int messages = !toAll ? 4 : onlyOwn ? 3 : 1;
            Check($"VIEW B1 by default (to all {(toAll ? "on" : "off")}, only own group {(onlyOwn ? "on" : "off")}): every group, in the bytes and the number of messages of before", same && g.Messages == messages && states.Count == 3, $"{same} {g.Messages}");
        }

        // ---- A player changes group.
        foreach (var toAll in new[] { false, true })
        {
            using var g = new GroupServer(OIDDAGroupVisibility.OwnGroup, toAll, true); g.Tick(); string before = g.Seen(2); g.S.Manager.SetPlayerGroup(2, B); g.Tick(); string rest = toAll ? "p2,3" : "p2";
            Check($"VIEW C1 a player that changes group sees the new one and no longer the old one, from the next message (to all {(toAll ? "on" : "off")})", before == (toAll ? "p1,2 gA" : "p2 gA") && g.Seen(2) == $"{rest} gB" && !g.Holds(2, A) && g.Seen(1) == "p1 gA" && g.Seen(3) == (toAll ? "p2,3 gB" : "p3 gB"), $"{before} {g.Seen(2)} {g.Seen(1)}");
            g.S.Connect(1, 2, 3, 4, 5); g.Tick(); g.Tick(); Check($"VIEW C2 ... and one that has just arrived is in group 0 (to all {(toAll ? "on" : "off")})", g.Seen(5) == (toAll ? "p0,4,5 g0" : "p5 g0"), g.Seen(5));
        }
        {
            using var g = new GroupServer(OIDDAGroupVisibility.AllGroups, true, false, unreliable: true); var cache = new OIDDAStateCache(new ServerClient { LocalClientId = 1 }); bool taken = true, hidden = true; OIDDAGroupAccess.Authorizer = Table;
            for (int i = 0; i < 60; i++)
            {
                g.Set((OIDDAGroupVisibility)(i % 3), i % 2 == 0, i % 4 < 2); g.S.Manager.SetPlayerGroup(1, i % 5 == 0 ? B : A); g.Tick(); taken &= cache.Apply(g.Bytes[1], 0) && !cache.Apply(g.Bytes[1], 0) && cache.TryGetPlayerState(1, out _);
                if (i % 3 == 1) hidden &= !cache.TryGetGroupState(i % 5 == 0 ? A : B, out _) && cache.TryGetGroupState(out _);
            }
            Check("VIEW C3 the client takes every message, whatever changes on the server, and none twice", taken); Check("VIEW C4 ... and forgets a group as soon as it may not see it", hidden);
        }

        // ---- The authorizer.
        {
            using var g = new GroupServer(OIDDAGroupVisibility.AuthorizedGroups, true, false); g.Tick(); g.Tick(); g.Tick();
            Check("VIEW D1 no authorizer: nobody sees any group, and it is said once", clients.All(c => g.Seen(c) == $"p{c} g") && Debug.Lines.Count(l => l.StartsWith("W ") && l.Contains("Authorizer")) == 1, g.Seen(1));
            OIDDAGroupAccess.Authorizer = (_, _) => true; g.Tick(); bool all = clients.All(c => g.Seen(c) == "p0,1,2,3,4 g0,A,B"); OIDDAGroupAccess.Authorizer = (c, x) => c != 1 || x != B; g.Tick();
            Check("VIEW D2 it can change its mind: from the next message", all && g.Seen(1) == "p0,1,2,4 g0,A" && !g.Holds(1, B) && g.Seen(2) == "p0,1,2,3,4 g0,A,B", $"{all} {g.Seen(1)}");
        }
        {
            using var g = new GroupServer(OIDDAGroupVisibility.AuthorizedGroups, true, false); Debug.Lines.Clear(); int asked = 0; bool broken = true, threw = false, leaked = false;
            OIDDAGroupAccess.Authorizer = (c, _) => { if (c != 1) return true; asked++; return broken ? throw new InvalidOperationException("token=hunter2") : true; };
            try { for (int i = 0; i < 30; i++) { g.Tick(); leaked |= g.Seen(1) != "p1 g"; } } catch { threw = true; }
            Check("VIEW D3 it throws for one client: that one sees no group, the others are not touched", !threw && !leaked && new uint[] { 2, 3, 4 }.All(c => g.Seen(c) == "p0,1,2,3,4 g0,A,B"), g.Seen(1));
            Check("VIEW D4 ... it is not asked at every update, and the log has the type of the exception and not its text", asked == 1 && Debug.Lines.Count(l => l.StartsWith("E ") && l.Contains("InvalidOperationException")) == 1 && !Debug.Lines.Any(l => l.Contains("hunter2")), $"{asked}");
            broken = false; for (int i = 0; i < 40; i++) g.Tick(); Check("VIEW D5 ... and asked again later", g.Seen(1) == "p0,1,2,3,4 g0,A,B", g.Seen(1));
        }
        foreach (var toAll in new[] { false, true })
        {
            using var g = new GroupServer(OIDDAGroupVisibility.AuthorizedGroups, toAll, false); g.S.Sync.HandleIdentify(1, Server.Key); bool done = false, threw = false; OIDDAGroupAccess.Authorizer = (c, _) => { if (c == 1 && !done) done = g.S.Sync.RevokeProfile(Server.Key); return true; };
            try { g.Tick(); g.Tick(); } catch { threw = true; }
            Check($"VIEW D6 it can withdraw a profile while it is asked (to all {(toAll ? "on" : "off")})", done && !threw && clients.All(c => g.Frame(c).Players.ContainsKey(c)) && !g.Broken);
        }

        // ---- Clients that leave and come back.
        {
            using var g = new GroupServer(OIDDAGroupVisibility.OwnGroup, true, false); g.S.Sync.HandleIdentify(1, Server.Key); g.S.Manager.SetPlayerGroup(1, B); g.Tick(); bool before = g.Seen(1) == "p1,3 gB"; g.S.Connect(2, 3, 4); g.Tick(); g.S.Connect(2, 3, 4, 5); g.Tick(); string fresh = g.Seen(5); bool hidden = !g.Holds(5, A) && !g.Holds(5, B);
            g.S.Sync.HandleIdentify(5, Server.Key); g.Tick(); Check("VIEW F1 a player that comes back: a stranger of group 0 until it is recognised, and then its group again and no other", before && fresh == "p0,4,5 g0" && hidden && g.Seen(5) == "p3,5 gB" && !g.Holds(5, A), $"{fresh} {g.Seen(5)}");
            g.S.Connect(1, 2, 3, 4); g.Tick(); Check("VIEW F2 ... and another client with the old id sees nothing of it", g.Seen(1) == "p0,1,4 g0" && !g.Holds(1, B), g.Seen(1));
        }
        {
            using var g = new GroupServer(OIDDAGroupVisibility.AuthorizedGroups, true, false); var cache = new OIDDAStateCache(new ServerClient { LocalClientId = 1 }); bool may = true; OIDDAGroupAccess.Authorizer = (c, x) => x == A || (c == 1 && x == B && may); g.Tick(); cache.Apply(g.Bytes[1], 0); bool had = cache.TryGetGroupState(B, out _) && cache.TryGetPlayerState(3, out _);
            may = false; g.Tick(); bool sent = g.Holds(1, B); cache.Apply(g.Bytes[1], 0); Check("VIEW F3 a permission that is withdrawn: not in the next message, and not in what the client keeps", had && !sent && !cache.TryGetGroupState(B, out _) && !cache.TryGetPlayerState(3, out _) && cache.TryGetGroupState(A, out _));
            cache.Clear(); Check("VIEW F4 ... and after a disconnection nothing is left, in any field", cache.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).All(f => f.GetValue(cache) is not OIDDAStateFrame x || x.Players.Count + x.Groups.Count + x.PlayerGroups.Count == 0));
        }

        // ---- The messages are shared.
        {
            using var g = new GroupServer(OIDDAGroupVisibility.OwnGroup, true, false); g.Tick(); Check("VIEW E1 the clients that see the same get one message", g.Messages == 3 && ReferenceEquals(g.Bytes[1], g.Bytes[2]) && !ReferenceEquals(g.Bytes[1], g.Bytes[3]), $"{g.Messages}");
            g.Set(OIDDAGroupVisibility.AuthorizedGroups, true, false); OIDDAGroupAccess.Authorizer = (c, x) => c == 4 ? x == 0 : x != 0; g.Tick(); int two = g.Messages; g.S.Sync.OnlyOwnGroup = true; g.Tick(); Check("VIEW E2 ... by the groups they may see, and by their own when they only get that one", two == 2 && g.Messages == 3, $"{two} {g.Messages}");
            OIDDAGroupAccess.Authorizer = (_, _) => false; g.S.Sync.OnlyOwnGroup = false; g.Tick(); Check("VIEW E3 ... but never a message with the player of another client who may not be seen", g.Messages == 4 && clients.All(c => g.Seen(c) == $"p{c} g"), $"{g.Messages}");
        }
        {
            using var g = new GroupServer(OIDDAGroupVisibility.OwnGroup, true, true); g.Tick(); g.S.Connect(2, 3, 4); g.Tick(); bool gone = !g.Bytes.ContainsKey(1) && g.Seen(2) == "p2 gA"; g.S.Connect(); g.Tick(); g.Tick(); Check("VIEW E4 a client that left gets nothing, and nobody gets its state", gone && g.Messages == 0);
        }
        {
            // A dedicated server, without groups.
            var m = new World(3, 0f, 0f).Start().Manager; var se = new OIDDAServerSession(new ManagerPlayerHost(m)) { GroupVisibility = OIDDAGroupVisibility.OwnGroup }; se.Reconcile(new List<uint> { 1, 2 }, false, 0f); var f = new OIDDAStateFrame(); var sent = se.BuildMessages(true, false);
            Check("VIEW E5 without groups everybody is in group 0, and the player of a dedicated server is not sent", sent.Count == 1 && OIDDANetworkCodec.TryDecode(sent[0].Payload, f) && f.Players.Keys.Order().SequenceEqual(new uint[] { 1, 2 }) && f.Groups.Count == 0);
            Check("VIEW E6 the default of the session is every group too", new OIDDAServerSession(new ManagerPlayerHost(m)).GroupVisibility == OIDDAGroupVisibility.AllGroups);
        }
    }
}
#endif
