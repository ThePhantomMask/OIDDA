# OIDDA network security

What protects a networked game that uses `OIDDANetwork`, what does not, and what the game has to add. For how the network module works see
[Multiplayer.md](Multiplayer.md).

**In short.** The server runs OIDDA and a client can only send two things: who it is, and the metrics the server allows. With nothing configured, a client is
recognised by a secret key that is *both* its name and its only proof: good for a game among friends, **not enough for a competitive game**. For
that, set an [authenticator](#authentication), keep the metrics that decide the game [on the server](#client-metrics), limit what each client
[sees](#group-visibility), and see [Recommended configuration](#recommended-configuration-for-a-competitive-game).

## Security model

| Who or what | Trusted? | Why |
|---|---|---|
| The server process, its `OIDDAManager` and its game code | Yes | It is the authority: the analysis, the rules and the Directors run only there. |
| The code of the game that OIDDA calls (authenticator, providers, validator, authorizer, codec) | Yes for its answers, not for working | An exception never reaches the game loop (see [When a provider fails](#when-a-provider-fails)). |
| The client id of a message | Yes, as far as the engine is | It comes from the network layer, never from the message. It says which connection sent it, not which person. |
| The connection itself (ENet) | No | It is not encrypted and proves nothing about who is at the other end (see [The transport](#the-transport)). |
| A player key or a credential | No | It is checked for length and characters, then compared (key) or handed to the authenticator (credential). |
| A metric reported by a client | No | See [Client metrics](#client-metrics). |
| A saved profile | No | It is read and checked as a whole before anything is applied, even though only the server writes it. |
| A state message, on the client | Only from the server | The client checks the sender, and a message that is not valid in every part changes nothing. |
| The connection | No | The default driver of the engine (ENet) does not encrypt. See [What OIDDA does not do](#what-oidda-does-not-do). |

### Offline, server and client

| | Offline / local players | Server-authoritative | Client-reported |
|---|---|---|---|
| Who computes the value | The one process there is | The server (or the host) | The client |
| Who can falsify it | Whoever has the machine | Whoever has the server. In a listen server that is one of the players: the host | Whoever has the client, within the limits the server sets |
| Identity | Player ids chosen by the game | Authenticator, or player key | The connection the report came from |
| Use it for | Single player, split screen | Everything that decides a game | What only the client knows and nobody gains from faking |

None of what follows runs offline: with no network the module does nothing, and OIDDA behaves as in single player.

## Authentication

The server asks an **authenticator**, written by the game, which player a client is. The client sends a **credential** (a session token, a matchmaking
ticket); the authenticator answers with a **profile id**. The two are kept apart on purpose:

* the **credential** is the proof. It is a secret, it can expire, be renewed and be withdrawn;
* the **profile id** is the name: what the kept state and the saved profile belong to. It stays the same when the credential changes, and knowing it gives nothing.

Four things are easily taken for one another, and only the first three are OIDDA's business:

| What | Lives | What it says |
|---|---|---|
| Profile id (persistent identity) | As long as the account | Which player it is. Given by the authenticator, never by the client. |
| Client id (connection) | One connection. The engine gives a new one at each, and starts again when the server does | Which connection a message came from. Never a name: nothing is saved under it. |
| Credential (temporary) | Until it is used, expires, is replaced or is withdrawn | That this connection may be that player. |
| Authentication and encryption of the transport | | That nobody reads or changes the traffic, and that the server is the real one. **Not with the default driver** (see [The transport](#the-transport)), and a good credential does not replace it. |

OIDDA has no cryptography of its own for this: whether a credential is good is decided by the service of the game.

```csharp
OIDDAPlayerAuth.Authenticator = new MyAccounts(...);              // server, before the network starts
OIDDAPlayerCredential.Provider = () => mySession.Ticket;          // client; null while the player has not logged in
```

The authenticator is read when a level starts, so a change takes effect at the next one. On the client `SendPlayerKey` must be on (the default): it also turns
the sending of the credential on and off. A credential is 1 to 4096 printable ASCII characters without spaces; a profile id is 8 to 64 letters, digits, `-` or `_`.

### The contract

`IOIDDAPlayerAuthenticator.Authenticate` is called on the game thread, so **it must not wait**. Start the request, answer `Pending`, and give the result when
it is asked again, at the next state update. It can be asked about the same credential more than once.

| Answer | What OIDDA does |
|---|---|
| `Accept(profileId, validForSeconds)` | The client is that player: it gets back its kept state, or its saved profile. After `validForSeconds` the credential is checked again; without it, never. |
| `AcceptOnce(profileId, validForSeconds)` | The same, for a **ticket good for one use**: no other connection can use it again, and the service is not asked about it twice. After `validForSeconds` (none by default) the identity ends, until the client sends a new ticket. |
| `Pending` | Asks again at the next state update. After 30 seconds of it the service counts as one that does not answer (`Unavailable`). |
| `Rejected` | The client is not recognised. |
| `Expired`, `Revoked` | The same for a new client. For one already recognised see below. |
| `Unavailable`, or an exception | Nobody is recognised on trust. It is asked again after 5 seconds, then 10, 20... up to every 60. After 5 minutes without a yes or a no the credential of a new client is given up. |

A credential that was given up is not kept and not asked about any more, its attempt stays spent, and the status stays `Unavailable`: call `ResendCredential()` on the client to try again. So a service that hangs costs neither requests nor memory without an end.

An answer that was never filled in (`default`) is a refusal. An accepted profile id that is not valid is a fault of the game: it is logged once and counts as `Unavailable`.

**A client that is not recognised is still connected and still has a player**, only without an identity: nothing is restored, kept or saved for it. If it must not
play at all, refuse it before it connects (see [Refusing a connection](#refusing-a-connection)) or act on `OIDDANetworkSync.GetAuthStatus(clientId)`.

```csharp
OIDDAAuthStatus status = sync.GetAuthStatus(clientId);     // None, Pending, Accepted, Rejected, Expired, Revoked, Unavailable, InUse, Replayed, Throttled, NotProtected
if (sync.TryGetProfileId(clientId, out var profileId)) { /* recognised */ }
sync.RevokeProfile(profileId);                             // now, without waiting for the next check
```

### During the game

* **Checked again.** When `validForSeconds` has passed, the same credential is given to the authenticator again, with `CurrentProfileId` set. A short time (30 seconds,
  say) is how a withdrawn credential is noticed.
* **Expired.** The player is saved (with `SaveProfiles`) and **goes on playing from where it is, without an identity**: from then on it is not saved, and not kept if it leaves.
  When it sends a new credential of the same player it goes on from there. With the credential of *another* player it starts over, so that one does not inherit the state.
* **Withdrawn** (`Revoked`, `Rejected`, or a different profile id, for a credential that was good). The identity is taken away, what the player did since the last save is not saved,
  and the player starts over without an identity, in the group it was in. `RevokeProfile` does the same at once, also drops the state kept for a return, and the credentials accepted for that
  profile are not good any more. It does not touch the saved profile, and does not stop a login with a **new** credential: the authenticator must refuse that.
* **The service does not answer.** Who is already recognised stays so for 60 seconds, then is treated as expired: a short fault does not throw everybody out, and a long one does not keep a withdrawn player in.
* **Renewed (rotation).** Call `OIDDANetworkSync.ResendCredential()` on the client when it has a new credential, before the old one expires. If the profile is the
  same the new credential takes the place of the old one, **which is not good any more from that moment**, even if the service would still take it. A connected client cannot become another player: to change account it connects again.

### One player, one connection

A profile can be in use by one client at a time. A second client with a good credential for it gets the status `InUse` and waits, with nothing of that player;
when the first one leaves, the second takes its place without sending anything again. This is also what happens when somebody reconnects before the server has noticed
that the old connection was lost.

While it waits the accepted answer is kept, and it is asked again only if `validForSeconds` passes meanwhile. An identity is also carried to the next level without asking, so a ticket good for one use works there too.

A connection that is lost without a goodbye is noticed late: with the default driver the server took about 30 seconds in our test. Until then the returning player waits as `InUse`, and then gets in by itself. It also happens to one who leaves properly, when the packet that says goodbye is lost.

### A credential used again

These credentials are refused with the status `Replayed`, without asking the authenticator, whichever client sends them:

* a ticket accepted with `AcceptOnce`, from any connection but the one that used it (which may send it again, and nothing happens);
* one that was replaced by a renewal;
* one that expired or was withdrawn while it was in use, or whose profile was given to `RevokeProfile`.

The log says it, at most once a minute, without the credential. An identity that ended only because **the service did not answer** does not spoil its credential.

What is remembered is a keyed hash (HMAC-SHA256 of the .NET library, with a random key made at each start of the process), never the credential, for the last 8192. It lasts as long as the **process**: also through a change of
level and a stop of the network, **not through a restart of the program, and not on another server**. So the service must mark a ticket as used too: OIDDA is the second line, not the first. We tried it: a ticket used on one server is good on a second one, and after a restart, if the service says so again; with a service that marks it, it is not.

A credential accepted with `Accept` (a session token) may be used again on purpose, to reconnect. Whoever copies it can do the same until it is renewed, expires or is withdrawn.

### Attempts

Every new credential that a client sends costs an attempt, at four levels. A good one gives its attempt back (but for the connection), so a full server does not lock itself out.

| `OIDDAPlayerAuth.Limits` | At once | Then per minute | Needs |
|---|---|---|---|
| `ConnectionBurst`, `ConnectionPerMinute` | 5 | 6 | |
| `AddressBurst`, `AddressPerMinute` | 20 | 20 | `OIDDAPlayerAuth.AddressOf`, or [the protected driver](#the-protected-driver) |
| `AccountBurst`, `AccountPerMinute` | 10 | 10 | `OIDDAPlayerAuth.AccountOf` |
| `ServerBurst`, `ServerPerMinute` | 600 | 3000 | |

Over the limit of its connection a credential is refused. Over the others it **waits** with the status `Throttled` and is tried again at each state update: a real player in the middle of an attack is late, not thrown out. Sending the same credential again costs nothing and asks nothing.

**The client id is not enough against guessing**: whoever connects again has a new one. The default driver does not give the address of a client to the game, so with that one OIDDA cannot know it alone:

```csharp
OIDDAPlayerAuth.AddressOf = clientId => myGame.AddressOf(clientId);          // from your transport, relay or matchmaking. null: not known
OIDDAPlayerAuth.AccountOf = credential => MyTickets.ClaimedAccount(credential); // the account the credential *says* it is for. Never an identity: it only counts attempts
```

Clients whose address is not known, or for which this throws, share one limit when `AddressOf` is set. Without the two, on the default driver, only the connection and the whole server are limited: then the limit by address and account must be in the service. A limit that
is not a number above 0 is an error in the log, and its default is used, never "no limit". Addresses and accounts are never logged, and one longer than 64 characters is kept as a hash. OIDDA counts at most a fixed number of them: when an attack fills it, the new ones share one limit until there is room, so a real player may have to wait.

The limits are read when a level starts, and like the spent credentials they live in the process.

### Example: a service asked over HTTP

The request runs in a `Task`; the game thread only looks at whether it is done. At most 64 requests are open, and nothing that could hold a secret is logged.

```csharp
public sealed class MyAccounts : IOIDDAPlayerAuthenticator
{
    const int MaxOpen = 64;

    sealed class Check
    {
        public string Credential;
        public Task<OIDDAAuthResult> Answer;
    }

    readonly Dictionary<uint, Check> _checks = new();      // only touched on the game thread
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    readonly string _url;                                  // https

    public MyAccounts(string url) => _url = url;

    public OIDDAAuthResult Authenticate(in OIDDAAuthRequest request)
    {
        if (_checks.TryGetValue(request.ClientId, out var check))
        {
            if (!check.Answer.IsCompleted) return OIDDAAuthResult.Pending;

            _checks.Remove(request.ClientId);
            if (check.Credential == request.Credential) return check.Answer.Result;    // done, and VerifyAsync never throws
        }

        // Answers nobody came for: their clients have left.
        if (_checks.Count >= MaxOpen)
            foreach (var old in _checks.Where(c => c.Value.Answer.IsCompleted).ToList()) _checks.Remove(old.Key);
        if (_checks.Count >= MaxOpen) return OIDDAAuthResult.Pending;                  // full: asked again at the next update

        var credential = request.Credential;
        _checks[request.ClientId] = new Check { Credential = credential, Answer = Task.Run(() => VerifyAsync(credential)) };
        return OIDDAAuthResult.Pending;
    }

    // The service answers 200 with "<profile id> <seconds left>", or says why not.
    async Task<OIDDAAuthResult> VerifyAsync(string credential)
    {
        try
        {
            using var response = await _http.PostAsync(_url, new StringContent(credential)).ConfigureAwait(false);
            switch ((int)response.StatusCode)
            {
                case 200: break;
                case 401: return OIDDAAuthResult.Rejected;
                case 403: return OIDDAAuthResult.Revoked;
                case 410: return OIDDAAuthResult.Expired;
                default: return OIDDAAuthResult.Unavailable;
            }

            var parts = (await response.Content.ReadAsStringAsync().ConfigureAwait(false)).Split(' ');
            float left = float.Parse(parts[1], CultureInfo.InvariantCulture);
            return OIDDAAuthResult.Accept(parts[0], MathF.Min(left, 30f));             // asked again every 30 s: a withdrawn token is noticed. For a ticket: AcceptOnce(parts[0])
        }
        catch (Exception)
        {
            // Not logged here: the message of an exception can have the address or the token in it. OIDDA logs that the authenticator could not answer.
            return OIDDAAuthResult.Unavailable;
        }
    }
}
```

The module of the game may need a reference for `HttpClient` in its `.Build.cs` (`options.ScriptingAPI.SystemReferences`). This example has not been run in the engine.

On the client:

```csharp
OIDDAPlayerCredential.Provider = () => session.Token;      // null until the login is done: asked again every second

async void OnTokenNearlyExpired()                          // your own timer, before the old token expires
{
    await session.RenewAsync();
    sync.ResendCredential();                               // on the game thread
}
```

With a credential provider set, the player key is never sent, not even while there is no credential.

## The player key is not authentication

Without an authenticator a client is recognised by its **player key**: a random 128-bit value, made on first use and kept in a file on the client. Whoever knows the
key *is* that player: the key is name and proof in one, it never expires, and it travels in clear. What it does give: it cannot be guessed, a key in use by a
connected player is refused, and it is never logged nor given to the game (`TryGetProfileId` is false without an authenticator).

**Never return an account id, a name or a platform id from `OIDDAPlayerKey.Provider`.** Other players can read or guess those, and would get that player's state and profile.
If the key must follow the player across machines, keep a random value in a cloud save. If the game has accounts, use an authenticator.

Two limits of this mode that the authenticator does not have: a key cannot be renewed, and a client that comes back before the server has noticed that its old connection was lost is refused and
does not send its key again.

## Client metrics

Off by default (`AllowClientMetrics`): then a client cannot send any. When on, a report passes these checks in order, and the first that fails ends it:

1. The sender has a player. It comes from the network layer, so a client can only report for itself; a client that was removed is ignored.
2. `MaxReportsPerSecond` (10), for all the metrics of a client together. Every report counts, good or not.
3. The name is in `AllowedClientMetrics`, at most 64 characters long, and not in `ServerOnlyMetrics`, which wins over the list.
4. The value is a finite number.
5. `MaxPerSecond` of that metric.
6. The value is brought inside `Min` and `Max`.
7. The server does not decide that variable itself: one that a rule (or an exception of a rule) of the player or of its group changes, the `OutputVariable` of a forecast of the player (while `UseForecast` is on), or a `Group.` variable, cannot be reported even if it is on the list. The log says it once: the list is wrong, not the client.
8. The [validator](#checking-a-report), if there is one.
9. The variable takes its own type: an `int` is rounded, a `bool` is true from 0.5. A variable that is neither these nor a `float` cannot be reported.

Nothing is written before all of them have passed. The limits do not depend on what a report says: a flood of reports that are not valid is stopped like one of good ones.

Reports that fail 3 or 4, or that the validator refuses, are **invalid**: more than `MaxMetricViolations` (10) within `MetricViolationWindowSeconds` (60) remove the client from OIDDA. Too many reports are
only dropped.

The count is by player, not by connection: with a key or an authenticator, a player that connects again within the window goes on from where it was, and one that was removed is removed again at its next invalid report. A removed client that stays connected is not
registered in the next level either. A client that never said who it is, or that makes up a new key, starts clean: only an authenticator prevents it. The limits of reports per second start again at each connection. Nothing of this survives a restart of the server.

| Option of an `AllowedClientMetric` | Default | Meaning |
|---|---|---|
| `Min`, `Max` | 0, 1 | The range the value is brought into. Both finite, `Min` not above `Max`. |
| `MaxPerSecond` | 100 | Reports per second of this metric from each client, and how many at once. Finite and above 0. The common limit holds too. |
| `RequireVerification` | off | Used only if the validator says `Verified`. Without a validator the metric is then never taken from a client, and it is an error in the log. If a name is on the list twice, it must be verified if either entry says so. |

**A metric that is not set up well is closed.** With a `Min`, `Max` or `MaxPerSecond` outside the rules of the table (NaN, infinite, `Min` above `Max`, 0 or negative), or a name that is too long, nobody can report it. It is an error in the log when the level
starts, and its name is in `OIDDAMetricGate.Misconfigured`. Nothing is put right silently, and no value means "no limit": ask for a high number instead. Above 10000 per second a limit counts as 10000.

**An allowed metric can be faked within its range.** The checks limit the damage, they do not make it true. Put what decides the game (kills, damage, score, time) in
`ServerOnlyMetrics` and compute it on the server.

### Checking a report

`OIDDAClientMetrics.Validator` compares a report with what the server knows. It is called on the game thread at every report, so it must answer at once. It is read when a level starts.

```csharp
public sealed class MyValidator : IOIDDAMetricValidator
{
    public OIDDAMetricCheck Validate(in OIDDAMetricReport report)
    {
        if (report.Name != "accuracy") return OIDDAMetricCheck.Unverified;

        var shots = myServer.ShotsOf(report.ClientId);                       // counted by the server
        if (shots.Fired == 0) return OIDDAMetricCheck.Refused;               // it cannot be true
        return MathF.Abs(report.Value - shots.Hit / (float)shots.Fired) < 0.05f ? OIDDAMetricCheck.Verified : OIDDAMetricCheck.Refused;
    }
}
```

The report has the value that would be used (`Value`), the one that was sent (`SentValue`), and the last one accepted with the seconds since then (`HasPrevious`, `PreviousValue`, `SecondsSincePrevious`).

| Answer | Effect |
|---|---|
| `Verified` | Used. |
| `Unverified` | Used, unless the metric has `RequireVerification` or [`OnlyVerifiedMetrics`](#only-verified-metrics) is on. Not held against the client. |
| `Refused` | Dropped, and counted as an invalid report. |
| An exception | Dropped, logged, and not held against the client. |

### Only verified metrics

**In a competitive game turn on `OnlyVerifiedMetrics`, or leave `AllowClientMetrics` off.** By default a report that nobody verified is used like any other value: it goes into the score, the rules, the Director and the forecast of that player, and through its score into the difficulty of its **whole group**.

With `OnlyVerifiedMetrics` on, every metric of the list counts as if it had `RequireVerification`: a report is written only if the validator answers `Verified`. `Unverified`, an exception, or no validator at all means that it is not used.
It is off by default, so that a game that works today does not change, and it is read when the script starts.

The log helps to find a list that is too open, when a level starts:

| Message | Meaning |
|---|---|
| Error: "must be verified, and OIDDAClientMetrics.Validator is not set" | No report of those metrics is ever used. |
| Warning: "The rule '...' depends on '...', and clients may report it without any check" | A modified client decides when that rule acts. |
| Warning: "'...' measures the performance of the player, and clients may report it without any check" | A modified client can choose its own difficulty. |

The warnings look at the rules and the Performance metrics of the config of the players. Having none does not prove that a list is safe: a metric of another dimension also counts in the analysis.

### Profiles saved before

A profile saved while unverified reports were accepted can hold them. From the format version 2 a profile says so: each value a client reported, and nobody verified, is marked, and so is the profile. `OIDDANetworkSync.UnverifiedProfiles` decides what to do with one of these when it comes back. It is used only with `OnlyVerifiedMetrics` or `Competitive` on:

| `UnverifiedProfiles` | What the player gets |
|---|---|
| `Clean` (default) | The profile without what an unverified report can have touched: the marked values, the variables that a rule or a forecast writes, and the Director. These start from the beginning; the rest comes back. |
| `StartOver` | Nothing of it: the player starts from scratch. |
| `Keep` | Everything, as before. With `Competitive` on it counts as `Clean`. |

`OIDDANetworkSync.GetProfileOrigin(clientId)` tells the game what the player is playing with:

| Origin | Meaning |
|---|---|
| `Clean` | No unverified report ever reached it. |
| `Cleaned` | It had some, and they were left out. |
| `Unverified` | It holds them. |
| `Unknown` | It was saved in the format version 1, which does not say. Nobody can tell afterwards, so it is treated as unverified, and every metric that a client may report is left out too. |

What this does **not** do:

* A number that the code of your game computed from an unverified report, and wrote in a variable of its own, looks like any other: OIDDA sees who wrote it, not what it was computed from. If your game does this, use `StartOver`.
* For a profile of version 1 OIDDA goes by the list of **today**: a metric that was taken off the list before the update is not recognised. Here too, `StartOver` is the sure way.
* The first save writes the profile in the version 2. An older server does not read it, does not change it, and lets the player start from scratch without saving: update all the servers that share the profiles together.

### Where a value comes from

`OIDDANetworkSync.GetMetricOrigin(clientId, name)` tells how far a value can be trusted:

| Origin | Meaning |
|---|---|
| `ServerAuthoritative` | Clients may not report this metric: only the server writes it. |
| `Verified` | The variable still holds a report that the validator verified. |
| `ClientReported` | A metric clients may report, and nothing proves its value. Also after something else has changed the variable, and when it came back with a profile. |
| `Untrusted` | A report that did not pass the checks (never used), or a client that has no player. |

For a ranking, a reward or the skill of a player, use `TryGetTrustedMetric(clientId, name, out value)`: it gives the number only if it is `ServerAuthoritative` or `Verified`.

The origin says **who writes the variable, not what the value was computed from**: a variable that a rule changes is `ServerAuthoritative` also when that rule looked at a `ClientReported` metric. A value that a client had reported stays `ClientReported` when it comes back with a profile, also after the metric was taken off the list.

`GetMetricOrigin` and `TryGetTrustedMetric` are for the code of the game. The analysis does not look at the origin: to keep unverified values out of it, use [`OnlyVerifiedMetrics`](#only-verified-metrics).

The refused reports are counted in `OIDDAServerSession.Stats` (`ReportsInvalid`, `ReportsLimited`, `ReportsUnverified`, `ReportsServerOwned`), and with `DebugMode` in the log.

## Group visibility

`GroupVisibility` of `OIDDANetworkSync` says which groups each client is told about. The server applies it: what a client may not see is **not written** in its messages.

| Mode | The client gets |
|---|---|
| `AllGroups` (default) | The state of every group, other teams included. |
| `OwnGroup` | Only the group its player is in. |
| `AuthorizedGroups` | Only the groups that `OIDDAGroupAccess.Authorizer` allows. Its own group is asked too. |

```csharp
// Server: a player sees its team, a referee sees everybody.
OIDDAGroupAccess.Authorizer = (clientId, groupId) => myGame.IsReferee(clientId) || myGame.TeamOf(clientId) == groupId;
```

* It comes before `ReplicateStateToAll` and `OnlyOwnGroup`, which can only take more away: the players of a hidden group are hidden too.
* **A client always gets its own player, with the id of the group it is in**, even when it may not see the state of that group.
* The authorizer is asked for every client and group at every state update, so a change takes effect with the next message, and it must answer at once.
* In doubt the answer is no: with no authorizer set nobody sees any group (the log warns once), and after an exception that client sees none for 5 seconds.

A player that changes group, leaves or comes back is looked up again at every state update: nothing of what it could see before is kept, on the server or in the client, which replaces its whole picture with each message.

Clients that see the same groups share one message, so the modes cost little with `ReplicateStateToAll`. Sequence numbers and codecs work as before.

The names of the resources of a group follow the same rule as its state: a message only has the names used by the groups and the players that client may see. A client that the authenticator has not recognised is still a player, in the group the game gives it, and counts in the state of that group:
to keep it out, give it a group of its own.

## Reconnection

A player who leaves is kept for `ReconnectGraceSeconds` (120), frozen, under its profile id (or player key), and gets everything back when it is recognised again, whatever its new client id. The server
keeps as many as `MaxPlayers` of the manager, and never fewer than 64; beyond that the oldest goes first.

* A client that was not recognised, or that was removed for invalid reports, is not kept.
* A player whose credential had expired is not kept: it was saved when it expired.
* When the server stops, everybody is let go at once as if they had left, and no identity passes to the next run, which gives out the same client ids again.

## Saved profiles

With `SaveProfiles` the server keeps the profile of every recognised player. A client never sends one.

**Nothing is applied unless all of it is good.** The block is read and checked whole (version, date, sizes, names, types, every number); then it is decided what fits the player, and textures are loaded; only then is anything written.
If a write fails, everything is put back as it was, in reverse: the values that were there (null ones too), and the variables the profile added are taken away. Then the values are compared with those of before. The Director and the age go back too. Refused: numbers that are not finite, a name that is empty, too long or there twice, text that is not valid, unknown types, a sphere with a negative radius, a box whose
minimum is above its maximum, a rotation that is almost zero, and a block that is cut, too long, or over the limits (256 values, names of 64 characters, strings of 4096, 64 KB). A rotation that is not normalized is normalized; one that is all zeros becomes no
rotation. Values like these are also left out when a profile is saved, so one bad variable does not spoil the others.

`OIDDAProfile.TryRestore(context, data, out ProfileRestoreResult result)` tells what happened:

| Result | The player | Log |
|---|---|---|
| `Restored` | Has the profile. | |
| `Invalid`, `NoPlayer` | Was not touched. | |
| `NotSupported` | Was not touched: the profile adds variables, and the store of the player could not take them away again. | Error |
| `RolledBack` | Is as it was: something failed, before or during the writes. | Error |
| `RollbackFailed` | **Has some values of the profile**: the store failed also while they were put back. Do not save it. The server does not, and tries the load again. | Error |

A store takes a variable away through `IRemovableValueStore.Remove`. It is apart from `IValueStore`, so a store written before it goes on working, and takes every profile that adds nothing. Writing null is **not** removing. Both stores of OIDDA have it.
The store over the `GameplayGlobals` of the engine (only the first local player) cannot *add* one: the engine ignores a name that is not in the asset, so a variable the game no longer has is left out of a restore.

### Your own provider

`IOIDDAProfileProvider` gets the profile id as the key (the player key without an authenticator: a secret, so do not log it).

* **`TryLoad` must throw when it cannot tell.** `false` means *there is none*: the player starts from scratch and that is saved. If the database does not answer, throw: the
  player plays on without a profile, **nothing is saved over the one that may be there**, and it is asked again about every 5 seconds. When it answers, the saved
  profile replaces what the player did meanwhile.
* A profile written by a **newer version** of OIDDA is not used, and nothing is saved over it. One that is damaged is replaced, and the log warns.
* **`TrySave`** returning `false` or throwing sends the profile to the encrypted file. The more recent of the two is used at the next load, and a later successful save deletes the file.
* The calls are made on the game thread and must answer quickly: keep the profiles in memory and write them to the database from a thread of your own.

### The encrypted file

AES-256-GCM, with a key derived (HKDF-SHA256, random salt in each file) from `OIDDAProfileStore.EncryptionKey`, and bound to its player. **Set your own key**: 32 random bytes from a setting of the
server, not from the files of the game. Without one a random key is kept next to the profiles, which only stops casual reading.

**A file that cannot be opened is not thrown away.** With the wrong key, or a damaged file, the player starts from scratch, and the file is put aside as `<name>.oidp.unreadable` before a new one is written (the log warns).
If the right key comes back it is used again. Only one is kept for each player: while one that cannot be opened is there, the next file that cannot be opened is replaced.

The files are written at once, on the game thread. In the tests (without the engine, one computer) a file took about 1 ms, so 256 players who left in the same update held the server for 0.2 seconds. For a big server set a
`Provider` that keeps the profiles in memory and writes them from a thread of its own.

`OIDDAProfileStore.Delete(key)` deletes the profile from the provider and the files, the one put aside included, and logs what could not be deleted.

## When a provider fails

An exception of the code of the game never stops the game loop. The log has the **type** of the exception and never its message, which could hold a key, a token or a connection string. Except where noted, a failure is an error in the log, at most once a minute for each provider.

| Provider | What OIDDA does without it | Repeated failures |
|---|---|---|
| `OIDDAPlayerKey.Provider` (client) | Sends the generated key. | Paused |
| `OIDDAPlayerCredential.Provider` (client) | Sends nothing, and asks again. `null` is not a failure. | Paused |
| `OIDDAPlayerAuth.Authenticator` | Recognises nobody new; who is in stays for 60 s. | Each client is asked again after 5 s, then up to 60 |
| `OIDDAProfileStore.Provider`, loading | The player goes on without the profile, and is not saved over it. | Paused |
| `OIDDAProfileStore.Provider`, saving | Writes the encrypted file. | Paused |
| `OIDDAProfileStore.Provider`, deleting | The profile may still be there. | Always called |
| `OIDDAClientMetrics.Validator` | Drops the report. | Always called |
| `OIDDAGroupAccess.Authorizer` | That client sees no group. | That client is asked about again after 5 s |
| `OIDDANetworkCodec.Current`, writing | The message is not sent. | Paused |
| `OIDDANetworkCodec.Current`, reading (client) | The message is ignored, and the last state stays. | One warning per connection |

**Paused:** after 3 failures in a row it is not called for 5 seconds, then 10, 20... up to 60, until it works once; the log says so, and when it works again. Those that work on what a client sends are not
paused for everybody, because then one client could turn them off for all.

## Threads

Everything in OIDDA belongs to the **game thread**: players, groups, sessions, profiles. There are no locks on that state.

* **Network.** An RPC or a network event that arrives on another thread is put in a queue and handled at the next update of `OIDDANetworkSync`, in order, each once. On the game thread, the normal case, nothing is queued: in our test in the engine every one of them came there.
* **When the queue is full** the new one is refused and what was waiting stays. It holds 1024. States and metric reports have half of it, at most 64 for each client and 4 MB in all, and are dropped with a warning. A key or a credential takes the place of the one of the same
  client that is still waiting, so one client cannot fill it. The changes of the network have 64 places of their own. If one of these two is lost it is an **error** in the log, with the number.
* **When a script is turned off**, or a network run ends, what belongs to it is dropped and nothing more is done: not on a player of the next run, nor after the plugin is gone. The code of the game may turn the script off from inside a callback.
* **The code of the game.** Authenticator, providers, validator, authorizer and codec are called on the game thread, so they must not wait for a disk or a network. Work on a thread of your own and hand over the result, as in the example above.
* **Calls from the game.** Call OIDDA (`ORS`, `OIDDAManager`, `OIDDANetworkSync`) only from the game thread. The queue covers what comes from the network, not these.

## What OIDDA does not do

These are up to the game:

* **Encrypt the default driver.** With [another driver](#the-protected-driver) the connection is encrypted; choosing it, and its certificate, are up to the game.
* **Refuse or drop a connection.** See below. A client removed for invalid reports stays connected to the network. If the same player connects again it is registered again, and within `MetricViolationWindowSeconds` one more invalid report removes it: to keep it out, remember its account and refuse it in the authenticator or when it connects.
* **Know the address of a client**, or limit the connections, on the default driver. `MaxClients`, `MaxMessagesPerUpdate` and `MaxMessagesPerUpdatePerClient` of the Network Settings of the engine limit what reaches OIDDA; a flood of packets is for the firewall or the host.
* **Remember used tickets after a restart**, or across servers: that is for the service that gives them out.
* **Protect the server.** In a listen server the host is a player who can change everything: use a dedicated server for a competitive game.
* **Detect a modified client.** It can read everything it is sent, and report anything within the range of an allowed metric.

Known limits:

* At most **256 players in one message**. With more, and `ReplicateStateToAll`, each client gets its own state and only a part of the others (the log warns once): use `OnlyOwnGroup`, or leave `ReplicateStateToAll` off.
* The engine does not promise that the RPCs are always called on the game thread. In our test they were; the queue is there in case they are not.
* **The engine throws away what a client sends over `MaxMessagesPerUpdatePerClient` (64) in one update of the server, also on a reliable channel**, and writes a warning for each message. In our test (Development build) a client that sent 300 at once held the server for more than a
  second, and the messages it sent meanwhile were lost too. OIDDA sends a key or a credential only once, so a client that talks a lot can lose its own: keep the messages of your game well under the limit even when the server is late, and call `ResendCredential()` again if the login does not go through.
* `SaveProfiles` with the encrypted files writes on the game thread (see [The encrypted file](#the-encrypted-file)).
* The metrics a client may report feed the analysis also when nobody verified them, unless `OnlyVerifiedMetrics` is on.
* A profile of the format version 1 does not say which of its values came from a client (see [Profiles saved before](#profiles-saved-before)).
* The Standard codec checks the length of a message before it reads the lists in it, so the memory it takes follows the size of what arrived, not the numbers written in it. It refuses a message that is cut or has bytes left over, the same player or group twice, a name that is not valid UTF-8, and a number
  that is not finite, and a message it refuses changes nothing. A codec of your own has to do the same: of what it reads OIDDA checks only the size of the message and the numbers.

### The transport

**The default driver of the engine (ENet) does not encrypt, does not prove who the server is, and does not protect a message from being changed.** We put a program between a client and a server of the same PC: it read the tickets in the datagrams, as plain text.
Flax 1.13 has no setting for encryption. A modified or listening router, a shared Wi-Fi or a false server can therefore:

* **read** a key, a credential, a metric and the state;
* **use a ticket first**, if it stops the original from arriving. A ticket for one use makes a copy worthless *after* the player has used it, not before;
* **take over the connection** once the login is done, without any credential.

There are two ways out: [the protected driver](#the-protected-driver) that comes with OIDDA, or [one of your own](#another-protected-transport) (the relay of a platform, DTLS, QUIC). In both, turn this on, on **both** sides and before the network starts:

```csharp
OIDDATransport.RequireProtected = true;
```

Then nothing goes on in clear:

| Where | On a connection that is not protected |
|---|---|
| Client | It does not ask the game for the credential, and sends neither that nor the key (an error in the log). |
| Server, when a client connects | It is refused, and never becomes a player (a warning, at most once a minute). |
| Server, a client that was already in | Its credential is refused with the status `NotProtected`, and the authenticator is not asked. |

It is **off by default**, because the default driver could never pass: with that driver and this setting nobody can play. With an authenticator and a transport that is not protected the log warns once.
`OIDDATransport` asks the connection itself, not a setting: for the driver of OIDDA the answer is what the TLS stream of that client says at that moment. If nobody can answer, or the answer is an exception, it is no.

**The setting `Competitive`** (OIDDA settings, **Network Config**, off by default) makes this an obligation that the code of the game cannot forget or turn off. With it on:

| When | With the default driver, or with no driver in the Network Settings |
|---|---|
| The game is cooked | It is not: the error "The game is not built", and no files. The editor ends with the exit code 0, as for any build that fails, so a build server must look for the game or for the error. |
| A built game starts | It writes the error "The game ends here" and closes before the network can start. The exit code is 0 (Flax 1.13 does not pass on the one it is given): a program that looks after the server must read the log, or see that it closed. |
| Play mode of the editor | An error, and the network is stopped as soon as it starts. |
| The code changes the driver later | The driver is looked at again each time the network starts, and the network is stopped. |

It also counts as `RequireProtected` and `OnlyVerifiedMetrics`, which cannot be turned off, and no profile with unverified values is used as it is ([Profiles saved before](#profiles-saved-before)). It does not need `EnableNetwork`.
A driver of your own passes only with your `OIDDATransport.Security`, and for ENet that answer is not listened to: a tunnel that encrypts ENet from outside cannot be used with `Competitive`. OIDDA takes the word of your `Security` for your driver; it cannot check it.
It protects from a **mistake**, not from whoever changes the files of the game: a modified client can take it out of its own copy. The server is the one that refuses it.

**Without a protected transport:** tickets for one use, that live a few seconds to a minute, asked over HTTPS from the service just before connecting, and bound by the service to this server. Never send a password or a token that lasts.

### The protected driver

`OIDDATlsDriver` is a network driver for the engine that carries everything over **TLS 1.2 or 1.3**, with the `SslStream` of .NET: no cryptography of OIDDA, and no other library. The server proves who it is with a certificate; who the *player* is stays the business of the authenticator.

1. **Choose it** in the Network Settings, for the server and the clients: `Network Driver` = `OIDDA.Network.OIDDATlsDriver`.
2. **Make a certificate** for the server, and keep the key where only the server can read it: never in the files of the game, nor in the repository.
3. **Set it up**, before the network starts:

```csharp
// Server. Use the file and the password of the settings of the server, not of the game.
OIDDATls.ServerCertificate = X509CertificateLoader.LoadPkcs12FromFile(settings.CertificateFile, settings.CertificatePassword);
OIDDATransport.RequireProtected = true;

// Client, one of the two:
OIDDATls.ServerName = "play.example.com";                 // a certificate signed by an authority the system knows, with this name in it
OIDDATls.ServerFingerprints = new[] { "9F:86:D0:..." };   // or the SHA-256 of the certificate itself: for one that you signed yourself
OIDDATransport.RequireProtected = true;
```

| `OIDDATls` | Side | |
|---|---|---|
| `ServerCertificate` | Server | With its private key. On Windows it has to come from a PFX or from the store of the system: the system does not serve with a key that exists only in memory. |
| `ServerCertificateChain` | Server | The certificates between yours and the root, if there are any. |
| `ListenAddress` | Server | The local address to listen on. `null`: all. |
| `MaxConnectionsPerAddress` | Server | 16. The connections not yet protected count too. Players behind one router, **or one proxy**, count together. |
| `ServerName` | Client | The name that must be in the certificate. `null`: the address of the Network Settings. |
| `ServerFingerprints` | Client | In place of the name and the authority. The dates of the certificate count all the same. |

To make one that you sign yourself, and to read its fingerprint:

```
openssl req -x509 -newkey rsa:3072 -sha256 -days 365 -nodes -keyout server.key -out server.crt -subj "/CN=play.example.com" -addext "subjectAltName=DNS:play.example.com"
openssl pkcs12 -export -inkey server.key -in server.crt -out server.pfx
openssl x509 -in server.crt -noout -fingerprint -sha256
```

**What is refused.** There is no setting to accept any certificate, and no way back to a clear connection. A server without a certificate, with one that has expired or has no key, or a client whose list of fingerprints is empty or has a mistake, **does not start**, and the log says why.
A client that finds another certificate does not connect, and does not even ask the game for the credential.

**A new certificate.** With fingerprints, give the clients the old and the new one *before* the change, and take the old one away after. The certificate is read when the network starts: to change it stop the network and start it again. It is not renewed by itself, and a server that runs past its date goes on with who is in, while nobody new gets in.
If the key is stolen, whoever has it can pretend to be the server until the clients stop trusting that certificate. **OIDDA does not ask the authority whether a certificate was withdrawn** (.NET does not either, by default): change the fingerprint or the name, with an update of the game.

**What is limited**, so that whoever can reach the port cannot use up the server:

| What | Limit |
|---|---|
| Connections not yet protected | 64 at once, 10 seconds each |
| Connections from one address (the /64 network, with IPv6) | `MaxConnectionsPerAddress` |
| Protected connections | `MaxClients` of the Network Settings |
| A protected connection that never says anything; one that goes silent | 30 seconds each. The driver sends a sign of life every 5 |
| One message | `Message Size` of the Network Settings. A longer one ends the connection |
| Messages of a client that wait to be read | 256, or 128 KB: then it is not read any more, and TCP makes it wait |
| Messages of a client read in one turn | 60: the engine throws away what is over 64 |
| What waits to be sent to a client | 128 KB, then what was sent on an unreliable channel is left out; 1 MB, then the connection ends |

These are limits, not a defence against a flood: whoever has a few hundred addresses can take the 64 places again and again, and keep new players out. That is for a firewall, or for the host.

**What it costs.** It is TCP. A packet that is lost holds back everything that comes after it, also on the unreliable channels, where the default driver goes on with newer data: with a bad line the movements of a fast game are less smooth. If that is too much
for your game, use a transport over UDP that encrypts, and say so to OIDDA as below. The tunnel of a VPN (WireGuard) also protects ENet, but then OIDDA cannot know it alone.

Some things are *different* from the default driver: a client sent away with `NetworkManager.Peer.Disconnect` leaves the server at once (see [Refusing a connection](#refusing-a-connection)), and still gets what was already on its way to it (its socket stays open for that, 2 seconds and a little more at most), a process that is killed is noticed at once by the other side if its computer is still there, and the port is TCP, not UDP: open that one in the firewall.

**The address of a client.** With this driver OIDDA knows where a client comes from, so the limit of the attempts for each address works without `OIDDAPlayerAuth.AddressOf`. Set that if the players arrive through a proxy or a relay: here they would all have its address.

### Another protected transport

Write or take a driver (`INetworkDriver`), or use the relay of a platform (Steam, Epic), and tell OIDDA how to ask it:

```csharp
OIDDATransport.Security = new MyTransportSecurity();    // IOIDDATransportSecurity.IsProtected(clientId). On a client, the id is that of the server (0)
OIDDATransport.RequireProtected = true;
```

* Answer **from the connection** of that client: encrypted, protected from changes, and with the server proved to the client. Not from a setting, nor from what the client says.
* The server asks already in `NetworkManager.ClientConnecting`, before the client is connected for the engine: by then the driver must know.
* It is worth what the answer is worth: OIDDA cannot check it. `Security` comes before the driver of OIDDA, if both are there.

### Refusing a connection

`NetworkManager.ClientConnecting` is an event of the engine: it is called on the client to fill `PayloadData`, and on the server to check it. A `Result` other than 0 refuses the connection.

```csharp
NetworkManager.ClientConnecting += (ref NetworkClientConnectionData data) =>
{
    if (NetworkManager.Mode == NetworkManagerMode.Client) data.PayloadData = myBuildAndTicket;
    else if (!myGame.MayConnect(data.PayloadData)) data.Result = 1;
};
```

The answer is needed at once, so check there only what the server can check alone (the build, a list of tickets the matchmaking sent beforehand). Tried in the engine: the client that is refused goes offline and never becomes a player.
With the default driver the engine keeps an entry for each one it refused in `NetworkManager.Clients`, with the state `Disconnected`, until the network stops (three refusals, three entries, in our test). So count the clients by their `State`, and keep who tries without an end away with a firewall.

What a client puts in `PayloadData` leaves **before** OIDDA can look at the connection. On the default driver it is in clear, also with `RequireProtected`: put a ticket there only with a protected driver.

**Sending away a client that is already in** has no clean way in Flax 1.13 with the default driver (with [that of OIDDA](#the-protected-driver) the line below is enough: the server forgets the client too, and its place and its profile are free). `NetworkManager.Peer.Disconnect(client.Connection)` cuts it off, and the client knows at once, but the server keeps it in `NetworkManager.Clients`, as connected, until the network stops: its place stays taken, and its profile in use. If
you do it, call `RevokeProfile` too; the player then needs a new ticket. That is why OIDDA does not do it when it removes a client.

## Recommended configuration for a competitive game

| Setting | Value | Why |
|---|---|---|
| **`Competitive`** (OIDDA settings) | **On, in the project of the server and of the client** | The game cannot be built, started or played over the network with the default driver, and the settings below marked with * cannot be forgotten. |
| Server | Dedicated | The host of a listen server is a player. |
| `OIDDAPlayerAuth.Authenticator` | Set | The player key is not authentication. |
| The transport | `OIDDATlsDriver`, or another that encrypts with `OIDDATransport.Security`; `RequireProtected`* on, **on both sides** | The default driver sends everything in clear. |
| `OIDDATls.ServerCertificate` | From a file only the server can read | Whoever has the key can pretend to be the server. |
| `OIDDATls.ServerName` or `ServerFingerprints` (client) | Set | This is how the client knows that the server is the real one. |
| The credential | A ticket good for one use (`AcceptOnce`), or a token of a few minutes | On the default driver it can be copied. |
| `validForSeconds` | About 30 with a token; none with a ticket for one use | How soon a withdrawn token is noticed. For a ticket use `RevokeProfile`. |
| `OIDDAPlayerAuth.AddressOf`, `AccountOf` | Set, if the game can know them (`AddressOf` is not needed with `OIDDATlsDriver` and no proxy) | Otherwise guessing is limited only for each connection and for the whole server. |
| `MaxPerSecond` of each metric | What the game really sends, a little more | The default, 100, is only a ceiling. |
| `GroupVisibility` | `OwnGroup`, or `AuthorizedGroups` with spectators | The default shows the state of the other teams. |
| `ReplicateStateToAll` | Off, or with `OnlyOwnGroup` on | No client needs the state of its opponents. |
| `AllowClientMetrics` | Off if you can | A client can make up what it reports. |
| `ServerOnlyMetrics` | Everything that decides the game | It wins over a mistake in the allowed list. |
| `OnlyVerifiedMetrics`* | On, if `AllowClientMetrics` is on | **Mandatory for a competitive game**, with a validator: otherwise what a client says moves its difficulty and that of its group. |
| `UnverifiedProfiles`* | `Clean`, or `StartOver` if your game computes its own variables from what clients report | What an old profile brings back. |
| `MaxMetricViolations` | 10 or less, never 0 | 0 never removes anyone. |
| `OIDDAProfileStore.EncryptionKey` | Your own, from a setting of the server | The default one is kept next to the files. |
| `OIDDAProfileStore.Provider` | Your database, throwing when it does not answer | So a fault never costs a player its profile. |
| `OIDDAManager.MaxPlayers` | The places of the game | Clients beyond it get no player. |
| `DebugMode` | Off | It logs client ids and counters (never keys or credentials). |

```csharp
// Server, at start-up, before the network starts.
OIDDATls.ServerCertificate = X509CertificateLoader.LoadPkcs12FromFile(settings.CertificateFile, settings.CertificatePassword);
OIDDATransport.RequireProtected = true;
OIDDAPlayerAuth.Authenticator = new MyAccounts(settings.AuthUrl);
OIDDAClientMetrics.Validator = new MyValidator();
OIDDAProfileStore.Provider = new MyProfiles(settings.Database);
OIDDAProfileStore.EncryptionKey = settings.ProfileKey;       // 32 bytes, not in the files of the game

// Client, at start-up.
OIDDATls.ServerFingerprints = MyGame.ServerFingerprints;     // or ServerName
OIDDATransport.RequireProtected = true;
OIDDAPlayerCredential.Provider = () => session.Ticket;
```

The settings of `OIDDANetworkSync` are in the scene: `GroupVisibility`, `AllowClientMetrics`, `AllowedClientMetrics`, `ServerOnlyMetrics`, `OnlyVerifiedMetrics`, `UnverifiedProfiles`, `SaveProfiles`.

### What the game must do

Which driver is used, and where its certificate and key are; who may connect; whether a credential is good, and that a ticket is used once across all servers; who is banned; the address of a client; what decides the game, computed on the server; the keys and the database. OIDDA trusts the answers it gets on these.

The **service** that gives out the tickets has duties that OIDDA cannot take over, because it remembers only what happened in its own process:

* mark a ticket as used, in one step, the first time a server asks about it, and refuse it to every other server and after a restart;
* give it a short life, and bind it to one player and one server;
* know who was banned or signed out, and refuse the new tickets too (`RevokeProfile` stops only the old ones);
* limit the attempts for each account across all the servers;
* answer, or say that it cannot, within a few seconds.

### Putting a server on line

1. Choose the driver in the Network Settings, turn on `Competitive`, and cook the game for the server and the clients with the same settings.
2. Make the certificate, put the PFX on the server with the permission to read it only for the account of the server, and its password in the settings of the server.
3. Put the name or the fingerprint in the client, and a second fingerprint for the next certificate.
4. Open the TCP port in the firewall, and nothing else.
5. Start the server, and read the log: no error and no warning of `[OIDDA Network]`, and `driver = OIDDA TLS` where the engine starts the network.
6. Try what must **fail**: a client with another fingerprint, a client with the default driver, a ticket used twice, a ticket used on two servers, the service turned off.
7. Write down when the certificate ends, and change it before.

### Before going live

- [ ] The server is dedicated, and its computer and settings are out of the players' reach.
- [ ] `OIDDAPlayerAuth.Authenticator` is set, answers `Pending` without waiting, and answers `Unavailable` (not `Rejected`) when the service is down.
- [ ] The tickets are for one use, live less than a minute, are marked as used by the service, and are asked over HTTPS.
- [ ] `Competitive` is on, in the server **and** in the client, and a build with the default driver was tried and refused.
- [ ] The transport is encrypted and `RequireProtected` is on, in the server **and** in the client; a client with another certificate or another driver was tried, and did not get in; or the risk of [The transport](#the-transport) has been accepted in writing.
- [ ] The key of the certificate is not in the game nor in its repository, and somebody knows the day it ends.
- [ ] `AddressOf` (not needed with `OIDDATlsDriver`, unless there is a proxy) and `AccountOf` are set, or the service limits the logins by address and account.
- [ ] `ClientConnecting` refuses other builds; `MaxClients` and the limits of messages in the Network Settings fit the game.
- [ ] `GroupVisibility` is not `AllGroups`, and the message of one client, decoded, has nothing of the other teams.
- [ ] No metric that decides the game is in `AllowedClientMetrics`; the others have a real range and a real `MaxPerSecond`; rewards and rankings use `TryGetTrustedMetric`.
- [ ] `AllowClientMetrics` is off; or `OnlyVerifiedMetrics` is on, `OIDDAClientMetrics.Validator` is set and answers `Verified` only after comparing with what the server knows; and `UnverifiedProfiles` was chosen knowing [what it does not do](#profiles-saved-before).
- [ ] `EncryptionKey` is your own and has a copy in a safe place; `OIDDAProfileStore.Provider` throws when it cannot tell, and does not wait on the game thread.
- [ ] The log of a start of the server has no error and no warning of `[OIDDA Network]` that you cannot explain, and someone reads the errors afterwards.
- [ ] `DebugMode` is off.
- [ ] Tried with the real number of players, on two networks, with lost packets, a server that stops, and the login service turned off.

## What changed

With nothing new configured a game works as before: same RPCs, same message format, same defaults. The profiles are saved in a new format (version 2), and those of version 1 are read. These behaviours are different:

| Before | Now |
|---|---|
| A profile with a number that is not finite, or with geometry that makes no sense, was applied. | It is **refused whole**, also when an older version saved it: the player starts from scratch, and the log says so. |
| A vector variable of the engine was left out of the profile without a word. | It is saved, and restored. |
| A load that failed counted as "no profile", and the next save replaced the good one. | Nothing is saved until the provider answers. **A provider must throw when it cannot tell**, and return `false` only when there is no profile. |
| A profile file written with another key was replaced. | It is kept as `.unreadable`. |
| A metric from a client turned an `int` or a `bool` variable into a `float`, and could replace a vector or a string. | The variable keeps its type; a variable that is not a number cannot be reported. |
| A metric with `NaN` or an infinite number in its range had no limit, and one with `Min` above `Max` was put right. | It cannot be reported, and it is an error in the log. |
| A rate that was infinite, negative or very high turned a limit off. | It closes the metric, or counts as 10000 per second. |
| A client could report a variable that a rule changes, if it was on the list. | It is refused. |
| The variable a forecast writes could be reported by a client, if it was on the list, and stayed until the risk changed. | It is refused, as for a variable that a rule changes. |
| A player that connected again had its invalid reports forgotten. | They count until the window ends; one that was removed is removed again at the next. |
| A client removed for invalid reports was registered again at the next level. | It stays out until it disconnects. |
| `Verified` could stay on a value that came back with a kept state or a profile, if the number was the same. | It is `ClientReported`. |
| A metric on the list twice followed the last entry, also when only the first had `RequireVerification`. | It must be verified if either says so. |
| A metric that must be verified with no validator, and a rule that depends on a metric nobody checks, were not reported. | An error and a warning in the log when the level starts. |
| After a profile that could not be applied, a store that was not of OIDDA kept the variables it had added, with no value. | See `IRemovableValueStore` above. |
| A credential that was replaced, withdrawn or expired, or a ticket used by another client, was good again if the service said so. | It is refused (`Replayed`). |
| Whoever connected again had 5 new attempts, without an end. | There are limits for the address, the account and the whole server. |
| A service that answered `Pending` for ever was asked at each update, and the credential was kept as long as the client. | After 30 seconds it is asked less and less, after 5 minutes the credential is given up. |
| With `RequireProtected` a client without protection was connected, and only its credential was refused. | It is refused when it connects. An `IOIDDATransportSecurity` must be able to answer at that moment. |
| Keys and changes of the network that did not fit in the queue were lost without a word; a callback that came back into the queue made it repeat its actions. | They are reported, and each is done once. |
| A message of a custom codec could be of any size, and have numbers that are not finite. | 1 MB at most, and it is refused. |
| A message with the same player or group twice was accepted by the Standard codec. | It is rejected. |
| An exception of `OIDDAPlayerKey.Provider`, or of the codec while writing, reached the game loop. | It is logged, and the fallback is used. |
| At most 64 disconnected players were kept. | As many as `MaxPlayers`, never fewer than 64. |
| A profile did not say where its values came from. | The format version 2 does. **An older server does not read it**: update all the servers that share the profiles together. |
| With `OnlyVerifiedMetrics` on, an old profile brought back what clients had said. | It comes back without that (`UnverifiedProfiles`, `Clean`): the Director and what rules and forecasts write start from the beginning, for **every** profile of version 1. |
| A metric taken off the list was `ServerAuthoritative`, with the value of the client still in it. | It stays `ClientReported`. |
| Code that implements `IOIDDAPlayerHost` | Goes on working: the new members (`TryReadMetric`, `ResetPlayer`, `WriteMetric` with `verified`, `IsUnverified`, `GetProfileOrigin`, `RestoreCleaned`) have a default. |
