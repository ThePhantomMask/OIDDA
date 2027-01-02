#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// Credentials that are used again, guessed by the thousand, or sent in clear.
static partial class PemTests
{
    static void LoginTests()
    {
        const string Ann = "profile-ann", Bob = "profile-bob"; double clock = 0;
        // An account service whose tickets are good as often as anybody asks: only OIDDA can notice that one is used again.
        (Server, FakeAccounts) Start(Action<OIDDALoginLimits> limits, params uint[] clients)
        {
            OIDDAPlayerAuth.ResetForTests(); clock = 0; OIDDAProviderGuard.Clock = () => clock; var a = new FakeAccounts().With("token.ann.1", Ann).With("token.ann.2", Ann).With("token.ann.3", Ann).With("token.bob.1", Bob).With("token.bob.2", Bob);
            a.AskAgain = float.PositiveInfinity; OIDDAPlayerAuth.Authenticator = a; limits?.Invoke(OIDDAPlayerAuth.Limits); Debug.Lines.Clear(); var s = new Server(true, clients); s.Run(0.2f); return (s, a);
        }
        static void Tickets(FakeAccounts a, float seconds = float.PositiveInfinity) => a.Hook = r => a.Tokens.TryGetValue(r.Credential, out var t) ? OIDDAAuthResult.AcceptOnce(t.Profile, seconds) : null;
        static IdentifyResult Send(Server s, uint id, string credential) => s.Sync.HandleIdentify(id, credential);
        bool Is(Server s, uint id, string profile) => s.Sync.TryGetProfileId(id, out var p) ? p == profile : profile == null;
        void Seconds(Server s, float seconds) { for (int i = 0; i < (int)MathF.Round(seconds * 10f); i++) { clock += 0.1; s.Run(0.1f); } }

        // ---- A ticket good for one use.
        {
            var (s, a) = Start(null, 1, 2); using var _ = s; Tickets(a); var first = Send(s, 1, "token.ann.1"); int calls = a.Calls; var again = Send(s, 1, "token.ann.1"); var copy = Send(s, 2, "token.ann.1");
            Check("LOGIN A1 a copy of a ticket sent by another client is refused, and the service is not even asked", first == IdentifyResult.Identified && copy == IdentifyResult.Rejected && Is(s, 2, null) && s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.Replayed && a.Calls == calls); Check("LOGIN A2 ... the client it belongs to may send it again", again == IdentifyResult.Identified && Is(s, 1, Ann));
            s.Set(1, 42f); s.Connect(2); s.Run(0.3f); s.Connect(2, 3); s.Run(0.2f); var back = Send(s, 3, "token.ann.1"); Check("LOGIN A3 ... also after its player has left", back == IdentifyResult.Rejected && s.Get(3) == 0f); back = Send(s, 3, "token.ann.2"); Check("LOGIN A4 ... who comes back with a new one, and finds its state", back == IdentifyResult.Resumed && s.Get(3) == 42f);
            s.EndLevel(true); s.LoadManager(); s.LoadSync(); s.Run(0.3f); bool kept = Is(s, 3, Ann); copy = Send(s, 2, "token.ann.2"); Check("LOGIN A5 a new level: the player is still recognised, and its ticket still not good for others", kept && copy == IdentifyResult.Rejected);
            NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Disconnecting); NetworkManager.Set(NetworkManagerMode.Offline, NetworkConnectionState.Disconnected); NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Connected); s.Connect(1); s.Run(0.3f);
            Check("LOGIN A6 ... nor after the server has stopped and started", Send(s, 1, "token.ann.2") == IdentifyResult.Rejected && Is(s, 1, null));
            Check("LOGIN A7 it is in the log, once, without the ticket", Debug.Lines.Count(l => l.Contains("used up, replaced or withdrawn")) == 1 && !Debug.Lines.Any(l => l.Contains("token.") || l.Contains("profile-")), string.Join("|", Debug.Lines));
        }
        {
            var (s, a) = Start(null, 1, 2); using var _ = s; Tickets(a, 10f); Send(s, 1, "token.ann.1"); s.Set(1, 42f); Seconds(s, 8f); bool before = Is(s, 1, Ann); int calls = a.Calls; Seconds(s, 4f);
            Check("LOGIN A8 a ticket with a time: when it is over the identity ends, and the used ticket is not asked about again", before && Is(s, 1, null) && s.Sync.GetAuthStatus(1) == OIDDAAuthStatus.Expired && a.Calls == calls && s.Get(1) == 42f, $"{before} {a.Calls - calls}");
            bool old = Send(s, 1, "token.ann.1") == IdentifyResult.Rejected; Check("LOGIN A9 ... nor good again, not even for its own client; a new one is, and the player goes on", old && Send(s, 1, "token.ann.2") == IdentifyResult.Identified && s.Get(1) == 42f && Is(s, 1, Ann));
            s.Connect(1, 2); var waits = Send(s, 2, "token.ann.3"); bool inUse = s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.InUse; a.Hook = r => null; s.Sync.HandleIdentify(1, "token.ann.1"); calls = a.Calls; Seconds(s, 9.8f); s.Connect(2); Seconds(s, 1f);
            Check("LOGIN A10 a ticket whose time ends while its player is still connected elsewhere", waits == IdentifyResult.Pending && inUse && a.Calls == calls && Is(s, 2, null) && s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.Expired, $"{waits} {inUse} {a.Calls - calls} {s.Sync.GetAuthStatus(2)}");
        }
        {
            // The service is slow, and two clients sent the same ticket before it answered.
            var (s, a) = Start(null, 1, 2); using var _ = s; bool ready = false; a.Hook = r => ready ? OIDDAAuthResult.AcceptOnce(r.ClientId == 1 ? Ann : Bob) : OIDDAAuthResult.Pending; Send(s, 1, "token.x"); Send(s, 2, "token.x"); s.Run(0.5f); ready = true; s.Run(0.5f);
            int known = (Is(s, 1, null) ? 0 : 1) + (Is(s, 2, null) ? 0 : 1); Check("LOGIN A11 the same ticket twice while the service was thinking: one of them is the player, the other is refused", known == 1, $"{known}");
        }

        // ---- Renewed and withdrawn.
        {
            var (s, a) = Start(null, 1, 2); using var _ = s; Send(s, 1, "token.ann.1"); Send(s, 1, "token.ann.2"); s.Set(1, 42f); s.Connect(2); s.Run(0.3f); var old = Send(s, 2, "token.ann.1"); bool nothing = s.Get(2) == 0f && s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.Replayed;
            Check("LOGIN B1 rotation: the credential that was replaced is not good any more, also if the service still says so", old == IdentifyResult.Rejected && nothing); s.Connect(3); s.Run(0.2f); Check("LOGIN B2 ... the one in its place is, as many times as the service allows", Send(s, 3, "token.ann.2") == IdentifyResult.Resumed && s.Get(3) == 42f);
            s.Sync.RevokeProfile(Ann); s.Connect(3, 4); s.Run(0.2f); var back = Send(s, 4, "token.ann.2"); Check("LOGIN B3 RevokeProfile: the credential in use is refused from then on", back == IdentifyResult.Rejected && Is(s, 3, null) && Is(s, 4, null));
        }
        {
            var (s, a) = Start(null, 1, 2); using var _ = s; Send(s, 1, "token.ann.1"); s.Connect(2); Seconds(s, 130f); bool nobody = !s.Sync.RevokeProfile(Ann); s.Connect(2, 3); s.Run(0.2f); var back = Send(s, 3, "token.ann.1");
            Check("LOGIN B4 ... also that of a player who left long ago", nobody && back == IdentifyResult.Rejected); Check("LOGIN B5 ... and a new one is up to the service", Send(s, 3, "token.ann.2") == IdentifyResult.Restored || Is(s, 3, Ann));
        }
        {
            var (s, a) = Start(null, 1, 2); using var _ = s; a.AskAgain = 5f; Send(s, 1, "token.ann.1"); a.Revoked.Add("token.ann.1"); Seconds(s, 6f); bool gone = Is(s, 1, null); a.Revoked.Clear(); var again = Send(s, 1, "token.ann.1");
            Check("LOGIN B6 withdrawn by the service during the game: not good again, even if the service changes its mind", gone && again == IdentifyResult.Rejected);
            a.With("token.ann.short", Ann, Time.UnscaledGameTime + 3f); Send(s, 2, "token.ann.short"); Seconds(s, 4f); bool over = s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.Expired; a.With("token.ann.short", Ann); Check("LOGIN B7 ... the same for one that has expired", over && Send(s, 2, "token.ann.short") == IdentifyResult.Rejected);
        }
        {
            var (s, a) = Start(null, 1, 2); using var _ = s; a.AskAgain = 5f; Send(s, 1, "token.ann.1"); a.Down = true; Seconds(s, 100f); bool lapsed = Is(s, 1, null); a.Down = false;
            Check("LOGIN B8 an identity that ended because the service was down: the credential did nothing wrong, and is good again", lapsed && Send(s, 1, "token.ann.1") == IdentifyResult.Identified);
        }
        {
            var (s, a) = Start(null, 1, 2); using var _ = s; bool ready = false; a.Hook = r => r.ClientId == 2 && !ready ? OIDDAAuthResult.Pending : null; Send(s, 1, "token.ann.1"); s.Connect(2); s.Run(0.2f); Send(s, 2, "token.ann.1"); s.Sync.RevokeProfile(Ann); ready = true; s.Run(0.5f);
            Check("LOGIN B9 withdrawn while the service was answering about it", Is(s, 2, null) && s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.Replayed);
        }

        // ---- Guessing.
        int Guess(Server s, FakeAccounts a, int connections, int each, ref uint id) { int before = a.Calls; for (int i = 0; i < connections; i++) { id++; s.Connect(id); Seconds(s, 0.1f); for (int j = 0; j < each; j++) Send(s, id, $"guess.{id}.{j}"); } return a.Calls - before; }
        {
            uint id = 100; var (s, a) = Start(l => { l.ServerBurst = 50f; l.ServerPerMinute = 60f; }, 1); using var _ = s; int asked = Guess(s, a, 200, 6, ref id);
            Check("LOGIN C1 a client that connects again and again to get new attempts: the server as a whole has a limit, whatever the connection", asked is >= 50 and <= 75, $"{asked}"); s.Connect(1); s.Run(0.2f); var wait = Send(s, 1, "token.ann.1"); var status = s.Sync.GetAuthStatus(1); Seconds(s, 3f);
            Check("LOGIN C2 ... a good credential in the middle of it is not refused: it waits its turn", (wait == IdentifyResult.Pending && status == OIDDAAuthStatus.Throttled || wait == IdentifyResult.Identified) && Is(s, 1, Ann), $"{wait} {status}");
        }
        {
            uint id = 100; var (s, a) = Start(l => { l.AddressBurst = 10f; l.AddressPerMinute = 6f; }, 1); using var _ = s; OIDDAPlayerAuth.AddressOf = c => c >= 100 ? "203.0.113.9" : "198.51.100.1"; int asked = Guess(s, a, 200, 6, ref id);
            Check("LOGIN C3 with the address from the game: the limit follows the address, not the connection", asked is >= 10 and <= 13, $"{asked}"); s.Connect(1); s.Run(0.2f); Check("LOGIN C4 ... and the others do not notice", Send(s, 1, "token.ann.1") == IdentifyResult.Identified);
            int calls = a.Calls; id++; s.Connect(1, id); s.Run(0.2f); var slow = Send(s, id, "token.bob.1"); Seconds(s, 12f); Check("LOGIN C5 ... a good credential from that address waits, and gets in", slow == IdentifyResult.Pending && Is(s, id, Bob), $"{slow}");
        }
        {
            uint id = 100; var (s, a) = Start(l => { l.AccountBurst = 5f; l.AccountPerMinute = 6f; }, 1); using var _ = s; OIDDAPlayerAuth.AccountOf = c => c.Split('.')[1]; int before = a.Calls;
            for (int i = 0; i < 100; i++) { id++; s.Connect(id); Seconds(s, 0.1f); for (int j = 0; j < 3; j++) Send(s, id, $"token.ann.guess{i}.{j}"); } int asked = a.Calls - before; Check("LOGIN C6 guesses for one account add up, wherever they come from", asked is >= 5 and <= 7, $"{asked}");
            s.Connect(1); s.Run(0.2f); Check("LOGIN C7 ... and another account is not touched", Send(s, 1, "token.bob.1") == IdentifyResult.Identified);
        }
        {
            var (s, a) = Start(l => { l.AddressBurst = 3f; l.AddressPerMinute = 0.001f; l.ServerBurst = 3f; l.ServerPerMinute = 0.001f; }); using var _ = s; OIDDAPlayerAuth.AddressOf = _ => "one address"; for (int i = 0; i < 64; i++) a.With($"token.p{i}", $"profile-{i:D4}"); s.LoadManager(70); var ids = Enumerable.Range(1, 64).Select(i => (uint)i).ToArray(); s.Connect(ids); s.Run(0.2f);
            a.Slow = 0; foreach (var i in ids) Send(s, i, $"token.p{i - 1}"); Check("LOGIN C8 64 players behind one address all get in at once: good credentials do not count", ids.All(i => Is(s, i, $"profile-{i - 1:D4}")), $"{ids.Count(i => !Is(s, i, null))}");
        }
        {
            uint id = 100; var (s, a) = Start(l => { l.AddressBurst = 10f; l.AddressPerMinute = 6f; }, 1); using var _ = s; OIDDAPlayerAuth.AddressOf = c => c % 2 == 0 ? null : throw new InvalidOperationException("203.0.113.9"); int asked = Guess(s, a, 100, 5, ref id);
            Check("LOGIN C9 the game cannot tell the address, or fails: those clients share one limit, they are not without one", asked is >= 10 and <= 12 && !Debug.Lines.Any(l => l.Contains("203.0.113.9")), $"{asked}");
        }
        {
            Debug.Lines.Clear(); var g = new OIDDALoginGuard(); g.Configure(new OIDDALoginLimits { ServerBurst = float.PositiveInfinity, ServerPerMinute = float.NaN, AddressBurst = 0f, AddressPerMinute = -1f, ConnectionBurst = float.NaN, AccountPerMinute = 0f }); int n = 0; string x = "a", y = null; while (n < 5000 && g.TryBegin(ref x, ref y)) n++;
            Check("LOGIN C10 limits that make no sense become the default ones, and it is an error in the log", n == 20 && g.ConnectionBurst == 5f && Debug.Lines.Count(l => l.StartsWith("E ")) == 1, $"{n}"); g.Configure(null); Check("LOGIN C11 ... also without limits at all", g.ConnectionBurst == 5f && Debug.Lines.Count == 1);
        }
        {
            OIDDAProviderGuard.Clock = () => 5; var g = new OIDDALoginGuard(); for (int i = 0; i < 20000; i++) { string x = "address" + i, y = "account" + i; if (g.TryBegin(ref x, ref y)) continue; OIDDAProviderGuard.Clock = () => 5 + i; } int tracked = g.TrackedCount; for (int i = 0; i < 20000; i++) { g.Remember("c" + i, "p" + i); g.Spend("c" + i); }
            Check("LOGIN C12 what is remembered is bounded: addresses, accounts, credentials", tracked <= 2 * OIDDALoginGuard.MaxTracked + 2 && g.SpentCount == OIDDALoginGuard.MaxCredentials && g.IsSpent("c19999") && !g.IsSpent("c0"), $"{tracked} {g.SpentCount}");
            var sent = Enumerable.Range(0, 20000).Select(i => "c" + i).ToHashSet(); bool clear = false; foreach (var f in typeof(OIDDALoginGuard).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)) if (f.GetValue(g) is IEnumerable<string> set) clear |= set.Any(sent.Contains); clear |= ((Dictionary<string, string>)typeof(OIDDALoginGuard).GetField("_accepted", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(g)).Keys.Any(sent.Contains); Check("LOGIN C13 ... and no credential is kept as it was sent", !clear);
            string mark = (string)typeof(OIDDALoginGuard).GetMethod("MarkOf", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(g, new object[] { "c1" }), other = (string)typeof(OIDDALoginGuard).GetMethod("MarkOf", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(new OIDDALoginGuard(), new object[] { "c1" }); Check("LOGIN C14 ... nor anything that is the same in another process", mark != other && mark.Length == 44);
        }

        // ---- A service that never says yes or no.
        {
            var (s, a) = Start(null, 1, 2); using var _ = s; a.Hook = r => r.Credential == "token.stuck" ? OIDDAAuthResult.Pending : null; Send(s, 1, "token.stuck"); Seconds(s, 29f); int busy = a.Calls; bool waits = s.Sync.GetAuthStatus(1) == OIDDAAuthStatus.Pending; Debug.Lines.Clear(); Seconds(s, 60f); int later = a.Calls - busy;
            Check("LOGIN E1 Pending for 30 seconds is a service that does not answer: it is asked less and less, and the log says it", waits && busy > 100 && later is >= 3 and <= 25 && s.Sync.GetAuthStatus(1) == OIDDAAuthStatus.Unavailable && Debug.Lines.Any(l => l.StartsWith("E ")) && !Debug.Lines.Any(l => l.Contains("token.")), $"{waits} {busy} {later}");
            Check("LOGIN E2 ... others are not held back", Send(s, 2, "token.bob.1") == IdentifyResult.Identified); Seconds(s, 260f); int calls = a.Calls; Seconds(s, 120f); var c = ((Dictionary<uint, OIDDAServerSession.ClientIdentity>)typeof(OIDDAServerSession).GetField("_identities", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(SessionOf(s)))[1];
            Check("LOGIN E3 ... after 5 minutes it is given up: not asked about, and not kept", a.Calls == calls && c.Candidate == null && Is(s, 1, null), $"{a.Calls - calls}"); Check("LOGIN E4 ... and a new one is good", Send(s, 1, "token.ann.1") == IdentifyResult.Identified && Is(s, 1, Ann));
        }
        {
            var (s, a) = Start(null, 1); using var _ = s; bool ready = false; a.Hook = r => ready ? null : OIDDAAuthResult.Pending; Send(s, 1, "token.ann.1"); Seconds(s, 100f); bool before = Is(s, 1, null); ready = true; Seconds(s, 61f); Check("LOGIN E5 a service that is slow for 100 seconds, and then answers: the player gets in", before && Is(s, 1, Ann));
            a.Hook = null; a.Down = true; s.Connect(2); s.Run(0.2f); Send(s, 2, "token.bob.1"); Seconds(s, 200f); a.Down = false; Seconds(s, 61f); Check("LOGIN E6 a fault of 200 seconds: the player gets in when it is over", Is(s, 2, Bob));
        }
        {
            // A lot of clients, all waiting for a service that does not answer: the requests are at most those the limits allow.
            var (s, a) = Start(l => { l.ServerBurst = 50f; l.ServerPerMinute = 60f; }); using var _ = s; var asked = new HashSet<string>(); a.Hook = r => { asked.Add(r.Credential); return OIDDAAuthResult.Pending; }; s.LoadManager(1000); var ids = Enumerable.Range(1, 900).Select(i => (uint)i).ToArray(); s.Connect(ids); s.Run(0.2f); foreach (var i in ids) Send(s, i, "x" + i + new string('y', 4000)); Seconds(s, 10f);
            Check("LOGIN E7 900 clients at once, and a service that hangs: it gets 50 requests and then 1 a second", asked.Count is >= 55 and <= 62, $"{asked.Count}"); s.Connect(); s.Run(0.2f); var left = (System.Collections.IDictionary)typeof(OIDDAServerSession).GetField("_identities", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(SessionOf(s)); Check("LOGIN E8 ... and when they leave nothing of them is kept", left.Count == 0, $"{left.Count}");
        }

        // ---- What OIDDA remembers is of one process.
        {
            OIDDAPlayerAuth.ResetForTests(); var used = new HashSet<string>(); OIDDAAuthResult Careless(string t) => OIDDAAuthResult.AcceptOnce(Ann); OIDDAAuthResult Careful(string t) => used.Add(t) ? OIDDAAuthResult.AcceptOnce(Ann) : OIDDAAuthResult.Rejected;
            // Two servers, or one before and after a restart: each has a memory of its own. Only the service is the same.
            bool Login(OIDDALoginGuard memory, Func<string, OIDDAAuthResult> service, string ticket) { if (memory.IsSpent(ticket)) return false; var r = service(ticket); if (r.Status != OIDDAAuthStatus.Accepted) return false; memory.Spend(ticket); return true; }
            var (first, second) = (new OIDDALoginGuard(), new OIDDALoginGuard()); bool again = Login(first, Careless, "t1") && !Login(first, Careless, "t1") && Login(second, Careless, "t1");
            Check("LOGIN F1 KNOWN LIMIT: a ticket used on one server is good on another, or after a restart, if the service does not mark it", again); Check("LOGIN F2 ... a service that marks it refuses it everywhere", Login(first, Careful, "t2") && !Login(second, Careful, "t2") && !Login(new OIDDALoginGuard(), Careful, "t2"));
        }
        {
            // The same, through the whole server: the second life of the program has an empty memory.
            bool In(FakeAccounts accounts, bool marks, HashSet<string> taken) { OIDDAPlayerAuth.ResetForTests(); accounts.Hook = r => !marks || taken.Add(r.Credential) ? OIDDAAuthResult.AcceptOnce(Ann) : OIDDAAuthResult.Rejected; OIDDAPlayerAuth.Authenticator = accounts; using var s = new Server(false, 1); s.Run(0.2f); return Send(s, 1, "token.ann.1") == IdentifyResult.Identified; }
            var f = new FakeAccounts(); var taken = new HashSet<string>(); Check("LOGIN F3 KNOWN LIMIT: the program starts again, and the used ticket gets in if the service does not mark it", In(f, false, taken) && In(f, false, taken)); Check("LOGIN F4 ... and does not if it does", In(f, true, taken) && !In(f, true, taken));
        }

        // ---- Addresses and accounts that are no use as they are.
        {
            OIDDAProviderGuard.Clock = () => 5; var g = new OIDDALoginGuard(); g.Configure(new OIDDALoginLimits { AccountBurst = 2f, ServerBurst = 9999f }); int longest = 0, good = 0; for (int i = 0; i < 50; i++) { string x = null, y = new string('a', 4000) + i; if (g.TryBegin(ref x, ref y)) good++; longest = Math.Max(longest, y.Length); }
            string n = null, same = new string('a', 4000) + 1; bool second = g.TryBegin(ref n, ref same); same = new string('a', 4000) + 1; n = null; bool third = g.TryBegin(ref n, ref same); Check("LOGIN C15 an account name as long as a credential: it is not kept as it is, and it has its limit all the same", good == 50 && longest <= 64 && second && !third, $"{good} {longest} {second} {third}"); OIDDAProviderGuard.Clock = () => clock;
        }

        // ---- The transport, when the client connects: the plugin is what joins the two.
        {
            var (s, _) = Start(null, 1); using (s) { var c = new NetworkClient { ClientId = 7 }; bool free = NetworkManager.Connecting(c) == 0; OIDDATransport.RequireProtected = true; Check("LOGIN D0 protection required: the engine is told to refuse a client that is not protected", free && NetworkManager.Connecting(c) != 0); }
            bool gone = NetworkManager.Connecting(new NetworkClient { ClientId = 7 }) == 0; OIDDATransport.RequireProtected = false; Check("LOGIN D0b ... and nothing of it is left when the plugin is gone", gone);
        }

        // ---- The transport.
        {
            var (s, a) = Start(null, 1, 2); using var _ = s; bool warned = Debug.Lines.Count(l => l.StartsWith("W ") && l.Contains("in clear")) == 1; Check("LOGIN D1 an authenticator, and nothing that says the connection is protected: the log warns, and it still works", warned && Send(s, 1, "token.ann.1") == IdentifyResult.Identified, string.Join("|", Debug.Lines));
            OIDDATransport.RequireProtected = true; int calls = a.Calls; var clear = Send(s, 2, "token.bob.1"); Check("LOGIN D2 protection required and unknown: the credential is not looked at", clear == IdentifyResult.Rejected && a.Calls == calls && s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.NotProtected);
            var t = new FakeTransport { Says = id => id == 2 }; OIDDATransport.Security = t; Check("LOGIN D3 ... the game says it is protected, for that client", Send(s, 2, "token.bob.1") == IdentifyResult.Identified); t.Says = _ => throw new InvalidOperationException("hunter2"); s.Connect(1, 2, 3); s.Run(0.2f); Debug.Lines.Clear();
            Check("LOGIN D4 ... and if it cannot say, it is not", Send(s, 3, "token.ann.3") == IdentifyResult.Rejected && Debug.Lines.Count(l => l.StartsWith("E ")) == 1 && !Debug.Lines.Any(l => l.Contains("hunter2")));
        }
        {
            OIDDAPlayerAuth.ResetForTests(); OIDDATransport.RequireProtected = true; using var s = new Server(false, 1); s.Run(0.2f); Check("LOGIN D5 the same for a player key", s.Sync.HandleIdentify(1, Server.Key) == IdentifyResult.Rejected); OIDDATransport.Security = new FakeTransport { Says = _ => true }; Check("LOGIN D6 ... which is taken on a protected connection", s.Sync.HandleIdentify(1, Server.Key) == IdentifyResult.Identified);
        }
        {
            using var s = new Server(false); OIDDATransport.RequireProtected = true; bool safe = false; OIDDATransport.Security = new FakeTransport { Says = id => id == OIDDANetworkIds.Server && safe }; var sent = new List<string>(); s.Sync.IdentifySender = sent.Add; NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Connected); OIDDAPlayerCredential.Provider = () => "token.ann.1"; Debug.Lines.Clear();
            void Ticks(float seconds) { for (int i = 0; i < seconds * 10; i++) { Time.UnscaledGameTime += 0.1f; s.Sync.ClientTick(); } }
            Ticks(3f); bool nothing = sent.Count == 0 && Debug.Lines.Count(l => l.StartsWith("E ")) == 1; safe = true; Ticks(2f); Check("LOGIN D7 a client does not send its credential in clear, says so once, and sends it when the connection is protected", nothing && sent.SequenceEqual(new[] { "token.ann.1" }), $"{nothing} {sent.Count}");
        }
    }

    static OIDDAServerSession SessionOf(Server s) => (OIDDAServerSession)typeof(OIDDANetworkSync).GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(s.Sync);

    sealed class FakeTransport : IOIDDATransportSecurity { public Func<uint, bool> Says; public bool IsProtected(uint clientId) => Says(clientId); }
}
#endif
