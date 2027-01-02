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
| `Pending` | Asks again at the next state update. |
| `Rejected` | The client is not recognised. |
| `Expired`, `Revoked` | The same for a new client. For one already recognised see below. |
| `Unavailable`, or an exception | Nobody is recognised on trust. It is asked again after 5 seconds, then 10, 20... up to every 60. |

An answer that was never filled in (`default`) is a refusal. An accepted profile id that is not valid is a fault of the game: it is logged once and counts as `Unavailable`.

**A client that is not recognised is still connected and still has a player**, only without an identity: nothing is restored, kept or saved for it. If it must not
play at all, refuse it before it connects (see [Refusing a connection](#refusing-a-connection)) or act on `OIDDANetworkSync.GetAuthStatus(clientId)`.

```csharp
OIDDAAuthStatus status = sync.GetAuthStatus(clientId);     // None, Pending, Accepted, Rejected, Expired, Revoked, Unavailable, InUse
if (sync.TryGetProfileId(clientId, out var profileId)) { /* recognised */ }
sync.RevokeProfile(profileId);                             // now, without waiting for the next check
```

### During the game

* **Checked again.** When `validForSeconds` has passed, the same credential is given to the authenticator again, with `CurrentProfileId` set. A short time (30 seconds,
  say) is how a withdrawn credential is noticed.
* **Expired.** The player is saved (with `SaveProfiles`) and **goes on playing from where it is, without an identity**: from then on it is not saved, and not kept if it leaves.
  When it sends a new credential of the same player it goes on from there. With the credential of *another* player it starts over, so that one does not inherit the state.
* **Withdrawn** (`Revoked`, `Rejected`, or a different profile id, for a credential that was good). The identity is taken away, what the player did since the last save is not saved,
  and the player starts over without an identity, in the group it was in. `RevokeProfile` does the same at once, and also drops the state kept for a return. It does
  not touch the saved profile, and does not stop a later login: the authenticator must refuse it.
* **The service does not answer.** Who is already recognised stays so for 60 seconds, then is treated as expired: a short fault does not throw everybody out, and a long one does not keep a withdrawn player in.
* **Renewed (rotation).** Call `OIDDANetworkSync.ResendCredential()` on the client when it has a new credential, before the old one expires. If the profile is the
  same the new credential takes the place of the old one, which can then be withdrawn. A connected client cannot become another player: to change account it connects again.

### One player, one connection

A profile can be in use by one client at a time. A second client with a good credential for it gets the status `InUse` and waits, with nothing of that player;
when the first one leaves, the second takes its place without sending anything again. This is also what happens when somebody reconnects before the server has noticed
that the old connection was lost.

While it waits the accepted answer is kept, and it is asked again only if `validForSeconds` passes meanwhile. An identity is also carried to the next level without asking. So
**a ticket good for one use works**: accept it without a time. With a time, the check that follows would find the ticket already used, and the player would lose its identity.

### Attempts

Each connection has 5 attempts with a different credential, then one more every 10 seconds; the others are refused without calling the authenticator. Sending the same credential again costs
nothing and asks nothing. A new connection starts again with 5, so a limit on logins per account or address is still up to the service.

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
            return OIDDAAuthResult.Accept(parts[0], MathF.Min(left, 30f));             // asked again every 30 s: a withdrawn token is noticed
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
5. `MaxPerSecond` of that metric, if it is not 0.
6. The value is brought inside `Min` and `Max`. A metric with a limit that is not a number cannot be reported, and the log says so.
7. The [validator](#checking-a-report), if there is one.
8. The variable takes its own type: an `int` is rounded, a `bool` is true from 0.5. A variable that is neither these nor a `float` cannot be reported.

Reports that fail 3 or 4, or that the validator refuses, are **invalid**: more than `MaxMetricViolations` (10) within `MetricViolationWindowSeconds` (60) remove the client from OIDDA. Too many reports are
only dropped.

| Option of an `AllowedClientMetric` | Default | Meaning |
|---|---|---|
| `Min`, `Max` | 0, 1 | The range the value is brought into. |
| `MaxPerSecond` | 0 | Reports per second of this metric from each client. 0: only the common limit. |
| `RequireVerification` | off | Used only if the validator says `Verified`. Without a validator the metric is then never taken from a client. |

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
| `Unverified` | Used, unless the metric has `RequireVerification`. Not held against the client. |
| `Refused` | Dropped, and counted as an invalid report. |
| An exception | Dropped, logged, and not held against the client. |

### Where a value comes from

`OIDDANetworkSync.GetMetricOrigin(clientId, name)` tells how far a value can be trusted:

| Origin | Meaning |
|---|---|
| `ServerComputed` | Clients may not report this metric: only the server writes it. |
| `ServerVerified` | The variable still holds a report that the validator verified. |
| `ClientReported` | A metric clients may report, and nothing proves its value. Also after something else has changed the variable, and when it came back with a profile. |
| `Untrusted` | A report that did not pass the checks. Never used. Given only by `OIDDAServerSession.HandleReport`. |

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

Clients that see the same groups share one message, so the modes cost little with `ReplicateStateToAll`. Sequence numbers and codecs work as before.

## Reconnection

A player who leaves is kept for `ReconnectGraceSeconds` (120), frozen, under its profile id (or player key), and gets everything back when it is recognised again, whatever its new client id. The server
keeps as many as `MaxPlayers` of the manager, and never fewer than 64; beyond that the oldest goes first.

* A client that was not recognised, or that was removed for invalid reports, is not kept.
* A player whose credential had expired is not kept: it was saved when it expired.
* When the server stops, everybody is let go at once as if they had left, and no identity passes to the next run, which gives out the same client ids again.

## Saved profiles

With `SaveProfiles` the server keeps the profile of every recognised player. A client never sends one.

**Nothing is applied unless all of it is good.** The block is read and checked whole (version, date, sizes, names, types, every number); then it is decided what fits the player, and textures are loaded; only then is anything written.
If a write fails, those before it are put back. Refused: numbers that are not finite, a name that is empty, too long or there twice, text that is not valid, unknown types, a sphere with a negative radius, a box whose
minimum is above its maximum, a rotation that is almost zero, and a block that is cut, too long, or over the limits (256 values, names of 64 characters, strings of 4096, 64 KB). A rotation that is not normalized is normalized; one that is all zeros becomes no
rotation. Values like these are also left out when a profile is saved, so one bad variable does not spoil the others.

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

* **Network.** An RPC or a network event that arrives on another thread is put in a queue and handled at the next update of `OIDDANetworkSync`, in order. The queue holds 1024; states and metric reports
  are dropped from 512 on, so that there is room for the rest. On the game thread, the normal case, nothing is queued.
* **The code of the game.** Authenticator, providers, validator, authorizer and codec are called on the game thread, so they must not wait for a disk or a network. Work on a thread of your own and hand over the result, as in the example above.
* **Calls from the game.** Call OIDDA (`ORS`, `OIDDAManager`, `OIDDANetworkSync`) only from the game thread. The queue covers what comes from the network, not these.

## What OIDDA does not do

These are up to the game:

* **Encrypt the connection.** The default driver (ENet) sends everything in clear: who can read the traffic can copy a credential or a key. Use a **ticket that is short-lived and good for one use** (a copy
  is then worth nothing), an encrypted transport, or both. Never send a password or a long-lived token as the credential.
* **Refuse or drop a connection.** See below. A client removed for invalid reports stays connected to the network, and **if it connects again it starts clean**: to keep it out, remember its account and refuse it in the authenticator or when it connects.
* **Limit connections and logins** by address or account.
* **Protect the server.** In a listen server the host is a player who can change everything: use a dedicated server for a competitive game.
* **Detect a modified client.** It can read everything it is sent, and report anything within the range of an allowed metric.

Known limits:

* At most **256 players in one message**. With more, and `ReplicateStateToAll`, each client gets its own state and only a part of the others (the log warns once): use `OnlyOwnGroup`, or leave `ReplicateStateToAll` off.
* The installed engine has only headers, so that the RPCs are always called on the game thread **could not be proved** from it. That is why the queue is there.

### Refusing a connection

`NetworkManager.ClientConnecting` is an event of the engine: it is called on the client to fill `PayloadData`, and on the server to check it. A `Result` other than 0 refuses the connection.

```csharp
NetworkManager.ClientConnecting += (ref NetworkClientConnectionData data) =>
{
    if (NetworkManager.Mode == NetworkManagerMode.Client) data.PayloadData = myBuildAndTicket;
    else if (!myGame.MayConnect(data.PayloadData)) data.Result = 1;
};
```

The answer is needed at once, so check there only what the server can check alone (the build, a list of tickets the matchmaking sent beforehand). This has not been tried with OIDDA in the engine.

## Recommended configuration for a competitive game

| Setting | Value | Why |
|---|---|---|
| Server | Dedicated | The host of a listen server is a player. |
| `OIDDAPlayerAuth.Authenticator` | Set | The player key is not authentication. |
| The credential | A ticket good for one use, or a token of a few minutes | It travels in clear. |
| `validForSeconds` | About 30 with a token; none with a ticket for one use | How soon a withdrawn token is noticed. For a ticket use `RevokeProfile`. |
| `GroupVisibility` | `OwnGroup`, or `AuthorizedGroups` with spectators | The default shows the state of the other teams. |
| `ReplicateStateToAll` | Off, or with `OnlyOwnGroup` on | No client needs the state of its opponents. |
| `AllowClientMetrics` | Off if you can | A client can make up what it reports. |
| `ServerOnlyMetrics` | Everything that decides the game | It wins over a mistake in the allowed list. |
| `RequireVerification` | On for what matters | With a validator. |
| `MaxMetricViolations` | 10 or less, never 0 | 0 never removes anyone. |
| `OIDDAProfileStore.EncryptionKey` | Your own, from a setting of the server | The default one is kept next to the files. |
| `OIDDAProfileStore.Provider` | Your database, throwing when it does not answer | So a fault never costs a player its profile. |
| `OIDDAManager.MaxPlayers` | The places of the game | Clients beyond it get no player. |
| `DebugMode` | Off | It logs client ids and counters (never keys or credentials). |

```csharp
// Server, at start-up, before the network starts.
OIDDAPlayerAuth.Authenticator = new MyAccounts(settings.AuthUrl);
OIDDAClientMetrics.Validator = new MyValidator();
OIDDAProfileStore.Provider = new MyProfiles(settings.Database);
OIDDAProfileStore.EncryptionKey = settings.ProfileKey;       // 32 bytes, not in the files of the game

// Client, at start-up.
OIDDAPlayerCredential.Provider = () => session.Ticket;
```

The settings of `OIDDANetworkSync` are in the scene: `GroupVisibility`, `AllowClientMetrics`, `AllowedClientMetrics`, `ServerOnlyMetrics`, `SaveProfiles`.

## What changed

With nothing new configured a game works as before: same RPCs, same message format, same profile format (version 1), same defaults. These behaviours are different:

| Before | Now |
|---|---|
| A profile with a number that is not finite, or with geometry that makes no sense, was applied. | It is **refused whole**, also when an older version saved it: the player starts from scratch, and the log says so. |
| A vector variable of the engine was left out of the profile without a word. | It is saved, and restored. |
| A load that failed counted as "no profile", and the next save replaced the good one. | Nothing is saved until the provider answers. **A provider must throw when it cannot tell**, and return `false` only when there is no profile. |
| A profile file written with another key was replaced. | It is kept as `.unreadable`. |
| A metric from a client turned an `int` or a `bool` variable into a `float`, and could replace a vector or a string. | The variable keeps its type; a variable that is not a number cannot be reported. |
| A metric with `NaN` in its range had no limit. | It cannot be reported. |
| A message with the same player or group twice was accepted by the Standard codec. | It is rejected. |
| An exception of `OIDDAPlayerKey.Provider`, or of the codec while writing, reached the game loop. | It is logged, and the fallback is used. |
| At most 64 disconnected players were kept. | As many as `MaxPlayers`, never fewer than 64. |
| Code that implements `IOIDDAPlayerHost` | Goes on working: the new members (`TryReadMetric`, `ResetPlayer`) have a default. |
