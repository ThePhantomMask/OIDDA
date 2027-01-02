#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using FlaxEngine;
using FlaxEngine.Networking;
using OIDDA;
using OIDDA.Data;
using OIDDA.Network;

// Who a client is, with an authenticator of the game: a credential proves it, a profile id does not.
static partial class PemTests
{
    /// <summary> The account service of a game: tokens for accounts, which can expire, be withdrawn, be good once, or get no answer. </summary>
    sealed class FakeAccounts : IOIDDAPlayerAuthenticator
    {
        public readonly Dictionary<string, (string Profile, float ExpiresAt)> Tokens = new(); public readonly HashSet<string> Revoked = new(), Once = new(); readonly HashSet<string> _used = new();
        public bool Down, Throws; public int Slow, Calls; public Func<OIDDAAuthRequest, OIDDAAuthResult?> Hook; public float AskAgain = 10f;
        public OIDDAAuthResult Authenticate(in OIDDAAuthRequest r)
        {
            Calls++;
            if (Hook?.Invoke(r) is { } special) return special;
            if (Throws) throw new InvalidOperationException("db password=hunter2 token=" + r.Credential);
            if (Down) return OIDDAAuthResult.Unavailable;
            if (Slow > 0) { Slow--; return OIDDAAuthResult.Pending; }
            if (Revoked.Contains(r.Credential)) return OIDDAAuthResult.Revoked;
            if (!Tokens.TryGetValue(r.Credential, out var t)) return OIDDAAuthResult.Rejected;
            if (Once.Contains(r.Credential)) return _used.Add(r.Credential) ? OIDDAAuthResult.Accept(t.Profile) : OIDDAAuthResult.Rejected;
            float left = t.ExpiresAt - Time.UnscaledGameTime;
            return left <= 0f ? OIDDAAuthResult.Expired : OIDDAAuthResult.Accept(t.Profile, MathF.Min(left, AskAgain));
        }
        public FakeAccounts With(string token, string profile, float expiresAt = float.PositiveInfinity) { Tokens[token] = (profile, expiresAt); return this; }
    }

    static void AuthTests()
    {
        const string Ann = "profile-ann", Bob = "profile-bob", TokenA = "token.ann.1", TokenA2 = "token.ann.2", TokenB = "token.bob.1";
        (Server, FakeAccounts) Start(bool profiles, params uint[] clients)
        {
            var accounts = new FakeAccounts().With(TokenA, Ann).With(TokenA2, Ann).With(TokenB, Bob);
            OIDDAPlayerAuth.Authenticator = accounts; Debug.Lines.Clear(); var s = new Server(profiles, clients); s.Run(0.2f); return (s, accounts);
        }
        void Silent(string name) => Check(name, !Debug.Lines.Any(l => l.Contains("token.") || l.Contains("hunter2") || l.Contains("profile-")), string.Join("\n", Debug.Lines));

        // ---- Impersonation.
        {
            var (s, a) = Start(false, 1, 2); using var _ = s;
            var ok = s.Sync.HandleIdentify(1, TokenA); bool has = s.Sync.TryGetProfileId(1, out var id);
            Check("AUTH A1 a good credential gives the profile of the account, which is not the credential", ok == IdentifyResult.Identified && has && id == Ann && s.Sync.GetAuthStatus(1) == OIDDAAuthStatus.Accepted);
            s.Set(1, 42f); s.Connect(2); s.Run(1f); var thief = s.Sync.HandleIdentify(2, Ann); s.Run(1f);
            Check("AUTH A2 knowing the profile id of a player does not make one that player", thief == IdentifyResult.Rejected && !s.Sync.TryGetProfileId(2, out string _) && s.Get(2) == 0f && s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.Rejected, $"{thief} {s.Get(2)}");
            thief = s.Sync.HandleIdentify(2, "token.made.up"); Check("AUTH A3 ... nor does a made up token", thief == IdentifyResult.Rejected && s.Get(2) == 0f);
            s.Connect(2, 3); s.Run(0.2f); var back = s.Sync.HandleIdentify(3, TokenA);
            Check("AUTH A4 the real player comes back and finds its state", back == IdentifyResult.Resumed && s.Get(3) == 42f, $"{back} {s.Get(3)}");
            Silent("AUTH A5 no credential and no profile id in the log");
            bool invalid = new[] { null, "", "with space", "new\nline", "à", new string('x', 4097) }.All(c => s.Sync.HandleIdentify(2, c) == IdentifyResult.Rejected); int calls = a.Calls;
            s.Sync.HandleIdentify(2, new string('x', 5000)); Check("AUTH A6 what cannot be a credential does not reach the service", invalid && a.Calls == calls && OIDDAPlayerCredential.IsValid(new string('x', 4096)));
        }

        // ---- The same credential, or the same player, twice.
        {
            var (s, a) = Start(true, 1, 2); using var _ = s;
            s.Sync.HandleIdentify(1, TokenA); s.Set(1, 42f); var second = s.Sync.HandleIdentify(2, TokenA); s.Run(5f);
            Check("AUTH B1 the same credential from a second client: it waits, and gets nothing of the player", second == IdentifyResult.Pending && s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.InUse && !s.Sync.TryGetProfileId(2, out string _) && s.Get(2) == 0f && s.Get(1) == 42f);
            int calls = a.Calls; s.Connect(2); s.Run(0.3f);
            Check("AUTH B2 when the first one leaves the second becomes the player (a reconnection from another client, before the old connection was lost)", s.Sync.TryGetProfileId(2, out var id) && id == Ann && s.Get(2) == 42f && a.Calls - calls <= 1, $"{s.Get(2)} {a.Calls - calls}");
            s.Connect(2, 3); s.Run(0.2f); var other = s.Sync.HandleIdentify(3, TokenA2); Check("AUTH B3 another credential of the same account is the same player: also refused while it is connected", other == IdentifyResult.Pending && s.Sync.GetAuthStatus(3) == OIDDAAuthStatus.InUse);
            s.Connect(2); s.Run(0.3f); s.Connect(); s.Run(0.3f); s.Connect(4); s.Run(0.3f); Check("AUTH B4 a client that left while it waited is forgotten", !s.Sync.TryGetProfileId(4, out string _) && s.Sync.HandleIdentify(4, TokenA2) == IdentifyResult.Resumed && s.Get(4) == 42f);
        }
        {
            var (s, a) = Start(false, 1, 2); using var _ = s; a.With("ticket.ann.1", Ann); a.Once.Add("ticket.ann.1"); a.With("ticket.ann.2", Ann); a.Once.Add("ticket.ann.2");
            s.Sync.HandleIdentify(1, "ticket.ann.1"); s.Set(1, 9f); s.Sync.HandleIdentify(2, "ticket.ann.2"); s.Run(3f); s.Connect(2); s.Run(0.3f);
            Check("AUTH B5 a ticket good for one use is not asked twice while it waits", s.Sync.TryGetProfileId(2, out var id) && id == Ann && s.Get(2) == 9f && a.Calls == 2, $"{a.Calls}");
            s.Connect(2, 3); s.Run(0.2f); Check("AUTH B6 ... and stolen after its use it is worth nothing", s.Sync.HandleIdentify(3, "ticket.ann.1") == IdentifyResult.Rejected);
        }

        // ---- Expired, revoked, renewed.
        {
            var (s, a) = Start(true, 1, 2); using var _ = s; a.With("token.ann.old", Ann, -1f).With("token.ann.30", Ann, 30f);
            Check("AUTH C1 an expired credential is refused", s.Sync.HandleIdentify(1, "token.ann.old") == IdentifyResult.Rejected && s.Sync.GetAuthStatus(1) == OIDDAAuthStatus.Expired);
            s.Sync.HandleIdentify(1, "token.ann.30"); s.Run(20f); s.Set(1, 42f); bool before = s.Sync.TryGetProfileId(1, out string _); s.Run(15f); bool after = s.Sync.TryGetProfileId(1, out string _);
            Check("AUTH C2 a credential that expires during the game: the player is saved, and plays on without an identity", before && !after && s.Get(1) == 42f && s.Sync.GetAuthStatus(1) == OIDDAAuthStatus.Expired && OIDDAProfileStore.TryLoad(Ann, out byte[] _));
            s.Set(1, 50f); var renewed = s.Sync.HandleIdentify(1, TokenA);
            Check("AUTH C3 ... a new one of the same account and it goes on from where it is, not from the save", renewed == IdentifyResult.Identified && s.Get(1) == 50f && s.Sync.TryGetProfileId(1, out var id) && id == Ann, $"{renewed} {s.Get(1)}");
        }
        {
            var (s, a) = Start(true, 1, 2); using var _ = s; a.With("token.ann.30", Ann, 30f);
            s.Sync.HandleIdentify(1, "token.ann.30"); s.Set(1, 42f); s.Run(31f); var other = s.Sync.HandleIdentify(1, TokenB);
            Check("AUTH C4 after it expires, another account does not inherit the state of the first", other == IdentifyResult.Identified && s.Get(1) == 0f && s.Sync.TryGetProfileId(1, out var id) && id == Bob, $"{other} {s.Get(1)}");
        }
        {
            var (s, a) = Start(true, 1, 2); using var _ = s; a.With("token.ann.30", Ann, 30f);
            s.Sync.HandleIdentify(1, "token.ann.30"); s.Set(1, 42f); s.Run(31f); s.Sync.HandleIdentify(2, TokenA); s.Set(2, 60f); s.Connect(1); s.Run(0.3f); var again = s.Sync.HandleIdentify(1, TokenA2);
            Check("AUTH C5 after it expires and the player goes on from another client, the old state is not used again", again == IdentifyResult.Resumed && s.Get(1) == 60f, $"{again} {s.Get(1)}");
        }
        {
            var (s, a) = Start(true, 1, 2); using var _ = s; s.Sync.HandleIdentify(1, TokenA); s.Run(2f);
            var renewed = s.Sync.HandleIdentify(1, TokenA2); a.Revoked.Add(TokenA); s.Set(1, 42f); s.Run(25f);
            Check("AUTH C6 rotation: with the new credential the old one can be withdrawn and nothing happens", renewed == IdentifyResult.Identified && s.Sync.TryGetProfileId(1, out string _) && s.Get(1) == 42f);
            var swap = s.Sync.HandleIdentify(1, TokenB); Check("AUTH C7 a connected client cannot become another player", swap == IdentifyResult.Rejected && s.Sync.TryGetProfileId(1, out var id) && id == Ann);
            s.Run(1.5f); a.Revoked.Add(TokenA2); s.Set(1, 99f); s.Run(0.1f); s.Manager.SetPlayerGroup(1, 3); float saved = s.Get(1); a.Calls = 0; s.Run(12f);
            Check("AUTH C8 withdrawn during the game: noticed at the next check, and the player starts over without an identity", saved == 99f && !s.Sync.TryGetProfileId(1, out string _) && s.Get(1) == 0f && s.Sync.GetAuthStatus(1) == OIDDAAuthStatus.Revoked && s.Manager.HasPlayer(1), $"{s.Get(1)}");
            Check("AUTH C9 ... in the group it was in", s.Manager.GetContext(1).GroupId == 3);
            s.Connect(2); s.Run(0.3f); s.Connect(2, 3); s.Run(0.2f); Check("AUTH C10 ... and the withdrawn credential is refused when it comes back", s.Sync.HandleIdentify(3, TokenA2) == IdentifyResult.Rejected && s.Get(3) == 0f);
            Silent("AUTH C11 nothing of this in the log");
        }
        {
            var (s, a) = Start(true, 1, 2); using var _ = s; s.Sync.HandleIdentify(1, TokenA); s.Set(1, 42f); s.Sync.HandleIdentify(2, TokenA2);
            bool done = s.Sync.RevokeProfile(Ann); bool none = !s.Sync.TryGetProfileId(1, out string _) && s.Get(1) == 0f; s.Run(1f);
            Check("AUTH C12 RevokeProfile acts at once, also on who was waiting for that player", done && none && !s.Sync.TryGetProfileId(2, out string _) && s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.Revoked && !s.Sync.RevokeProfile(Ann) && !s.Sync.RevokeProfile(null));
            s.Sync.HandleIdentify(2, TokenB); s.Set(2, 7f); s.Connect(1); s.Run(0.3f); s.Connect(1, 3); s.Run(0.2f); bool parked = s.Sync.RevokeProfile(Bob); OIDDAProfileStore.Delete(Bob); a.With("token.bob.2", Bob);
            Check("AUTH C13 ... and on the state kept for a return: the old credential is refused, and a new one starts over", parked && s.Sync.HandleIdentify(3, TokenB) == IdentifyResult.Rejected && s.Sync.GetAuthStatus(3) == OIDDAAuthStatus.Replayed && s.Sync.HandleIdentify(3, "token.bob.2") == IdentifyResult.Identified && s.Get(3) == 0f);
        }

        // ---- The service is slow, down, or broken.
        {
            var (s, a) = Start(true, 1, 2); using var _ = s; a.Slow = 5; var first = s.Sync.HandleIdentify(1, TokenA); var wait = s.Sync.GetAuthStatus(1); s.Run(1f);
            Check("AUTH D1 a slow answer: the client waits, and is recognised when it comes", first == IdentifyResult.Pending && wait == OIDDAAuthStatus.Pending && s.Sync.TryGetProfileId(1, out string _) && a.Calls == 6, $"{first} {wait} {a.Calls}");
            a.Down = true; a.Calls = 0; var down = s.Sync.HandleIdentify(2, TokenB); s.Run(4f); int calls = a.Calls;
            Check("AUTH D2 service down: nobody gets in on trust, and it is not asked at every update", down == IdentifyResult.Pending && s.Sync.GetAuthStatus(2) == OIDDAAuthStatus.Unavailable && !s.Sync.TryGetProfileId(2, out string _) && calls <= 2, $"{calls}");
            s.Run(30f); Check("AUTH D3 ... who is already in stays", s.Sync.TryGetProfileId(1, out string _)); a.Down = false; s.Run(40f);
            Check("AUTH D4 ... and when it is back everybody is recognised, without sending anything again", s.Sync.TryGetProfileId(1, out string _) && s.Sync.TryGetProfileId(2, out string _));
            s.Set(1, 42f); a.Down = true; s.Run(140f); Check("AUTH D5 down for longer than a minute: the identity is no longer taken for good", !s.Sync.TryGetProfileId(1, out string _) && s.Get(1) == 42f);
        }
        {
            var (s, a) = Start(true, 1, 2); using var _ = s; a.Throws = true; bool threw = false; var result = IdentifyResult.Identified; try { result = s.Sync.HandleIdentify(1, TokenA); s.Run(20f); } catch { threw = true; }
            Check("AUTH D6 a service that throws: the game goes on, and the client is not recognised", !threw && result == IdentifyResult.Pending && !s.Sync.TryGetProfileId(1, out string _) && s.Received > 100 && a.Calls < 8, $"{threw} {result} {a.Calls}");
            Check("AUTH D7 ... with an error in the log", Debug.Lines.Count(l => l.StartsWith("E ") && l.Contains("InvalidOperationException")) >= 1); Silent("AUTH D8 ... that has no secret in it");
            a.Hook = r => r.ClientId == 2 ? OIDDAAuthResult.Accept(TokenB) : null; a.Throws = false; s.Sync.HandleIdentify(2, TokenB); s.Run(60f);
            Check("AUTH D9 a profile id that is not valid is a fault of the game: not recognised, and said once", !s.Sync.TryGetProfileId(2, out string _) && s.Sync.TryGetProfileId(1, out string _) && Debug.Lines.Count(l => l.Contains("profile id that is not valid")) == 1); Silent("AUTH D10 ... without writing it");
            Check("AUTH D11 an answer that was never filled in is a refusal", default(OIDDAAuthResult).Status == OIDDAAuthStatus.None && OIDDAAuthResult.Accept(Ann, float.NaN).Status == OIDDAAuthStatus.Expired && OIDDAAuthResult.Accept(Ann, 0f).Status == OIDDAAuthStatus.Expired);
            a.Hook = _ => default(OIDDAAuthResult); s.Connect(1, 2, 3); s.Run(0.2f); Check("AUTH D12 ... also for the server", s.Sync.HandleIdentify(3, "token.any") == IdentifyResult.Rejected);
            Check("AUTH D13 a request does not show its credential", !new OIDDAAuthRequest(1, TokenA).ToString().Contains(TokenA));
        }
        {
            var (s, a) = Start(false, 1, 2); using var _ = s; for (int i = 0; i < 200; i++) s.Sync.HandleIdentify(1, $"guess.{i}"); int burst = a.Calls; s.Run(30f); for (int i = 0; i < 200; i++) s.Sync.HandleIdentify(1, $"more.{i}");
            Check("AUTH D14 a client cannot try credentials by the hundred", burst == 5 && a.Calls <= 8, $"{burst} {a.Calls}"); Check("AUTH D15 ... and the others are not slowed down", s.Sync.HandleIdentify(2, TokenB) == IdentifyResult.Identified);
            a.Hook = r => { s.Sync.RevokeProfile(Bob); return null; }; bool threw = false; s.Connect(1, 2, 3); s.Run(0.2f); try { s.Sync.HandleIdentify(3, TokenA); s.Run(15f); } catch { threw = true; }
            Check("AUTH D16 the authenticator can withdraw a profile while it is asked", !threw && !s.Sync.TryGetProfileId(2, out string _) && s.Sync.TryGetProfileId(3, out string _));
        }

        // ---- Levels, and credentials that arrive early.
        {
            var (s, a) = Start(true, 1); using var _ = s; a.With("ticket.1", Ann); a.Once.Add("ticket.1"); s.Sync.HandleIdentify(1, "ticket.1"); s.Set(1, 42f); s.EndLevel(true); s.LoadManager(); s.LoadSync(); s.Run(0.3f);
            Check("AUTH E1 a new level: the client is still that player, and a ticket for one use is not asked again", s.Sync.TryGetProfileId(1, out var id) && id == Ann && s.Get(1) == 42f && a.Calls == 1, $"{a.Calls} {s.Get(1)}");
            s.EndLevel(false); s.Connect(1, 2); s.LoadManager(); var early = s.Sync.HandleIdentify(2, TokenB); s.LoadSync(); early = s.Sync.HandleIdentify(2, TokenB); s.Run(0.3f);
            Check("AUTH E2 a credential sent before the first update is not lost", early == IdentifyResult.Pending && s.Sync.TryGetProfileId(2, out id) && id == Bob);
            s.EndLevel(true); NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Disconnecting); NetworkManager.Set(NetworkManagerMode.Offline, NetworkConnectionState.Disconnected); NetworkManager.Set(NetworkManagerMode.Host, NetworkConnectionState.Connected); s.LoadManager(); s.LoadSync(); s.Run(0.3f);
            Check("AUTH E3 after the server stopped, the new client 1 is nobody until it says who it is", !s.Sync.TryGetProfileId(1, out string _) && s.Get(1) == 0f);
        }

        // ---- Without an authenticator: as before.
        {
            using var s = new Server(false, 1); s.Run(0.2f); var r = s.Sync.HandleIdentify(1, Server.Key);
            Check("AUTH F1 without one the key works as before, and is never given out as an identity", r == IdentifyResult.Identified && !s.Sync.TryGetProfileId(1, out string _) && s.Sync.GetAuthStatus(1) == OIDDAAuthStatus.None && s.Sync.HandleIdentify(1, TokenA) == IdentifyResult.Rejected);
            s.Set(1, 5f); Check("AUTH F2 a key can be withdrawn too", s.Sync.RevokeProfile(Server.Key) && s.Get(1) == 0f);
        }

        // ---- The client side.
        {
            using var s = new Server(false); var sent = new List<string>(); s.Sync.IdentifySender = sent.Add; NetworkManager.Set(NetworkManagerMode.Client, NetworkConnectionState.Connected); string token = null; int asked = 0; bool throws = false;
            void Ticks(float seconds) { for (int i = 0; i < seconds * 10; i++) { Time.UnscaledGameTime += 0.1f; s.Sync.ClientTick(); } }
            double clock = 0; OIDDAProviderGuard.Clock = () => clock; Debug.Lines.Clear();
            OIDDAPlayerCredential.Provider = () => { asked++; if (throws) throw new Exception("hunter2"); return token; };
            Ticks(3f); Check("AUTH G1 not logged in yet: nothing is sent (not the player key either), and it is asked again every second", sent.Count == 0 && asked is >= 2 and <= 4, $"{asked}");
            token = TokenA; Ticks(3f); Check("AUTH G2 logged in: the credential is sent once", sent.SequenceEqual(new[] { TokenA }));
            token = TokenA2; s.Sync.ResendCredential(); Ticks(1f); Check("AUTH G3 renewed: the new one is sent", sent.SequenceEqual(new[] { TokenA, TokenA2 }));
            throws = true; s.Sync.ResendCredential(); asked = 0; bool threw = false; try { Ticks(20f); } catch { threw = true; }
            Check("AUTH G4 a provider that throws does not stop the game, and is left alone after three times", !threw && asked == 3 && sent.Count == 2 && !Debug.Lines.Any(l => l.Contains("hunter2")), $"{threw} {asked}");
            throws = false; clock = 6; Ticks(2f); Check("AUTH G5 ... and asked again later", sent.Count == 3);
            token = "not valid"; s.Sync.ResendCredential(); Ticks(3f); Check("AUTH G6 a credential that is not valid is not sent", sent.Count == 3 && !Debug.Lines.Any(l => l.Contains("not valid")));
        }
    }
}
#endif
