# OIDDA multiplayer

OIDDA adapts difficulty **per player** and, optionally, paces the whole session with a **group Director**. It works for local
multiplayer (split screen, hot seat) with no networking at all, and for networked games through the optional `OIDDANetwork`
module. Single player is unchanged: with no extra player and no group, OIDDA behaves exactly as before.

For a game where players compete, or have something to lose, read [NetworkSecurity.md](NetworkSecurity.md) too: the defaults are made for playing among friends.

## The three layers

| Layer | What it gives you | Needs the network? |
|---|---|---|
| **Player contexts** | Each player has their own values, personal Director (stress, fatigue, intensity, pacing state), smoothing and delay state. | No |
| **Group** | A Director that paces the session from every player's state, group-level variables and rules. | No |
| **Network** (`OIDDANetwork`) | The server runs OIDDA and sends each client the state it may see; reconnection; optional client metrics. | Yes |

## Quick start

### Local multiplayer

```csharp
var manager = /* your OIDDAManager */;
manager.RegisterPlayer(1);            // player 0 always exists: it is the default player
manager.RegisterPlayer(2);

var ors = new ORS();
ors.QuickSender(1, "deaths", 3f);                  // write player 1's variable (player id comes first)
ors.AddDirectorIntensity(1, 60f, "boss fight");    // personal intensity event for player 1
float intensity = ors.QuickReceiver<float>(2, "stamina");
```

* Player 0 (`OIDDAManager.DefaultPlayerId`) keeps using the scene's `GameplayGlobals`, so existing code keeps working.
* Every other player has a private dictionary of values, starting from the variables as they were when the manager initialized
  (or the values you pass to `RegisterPlayer`).
* `OIDDAManager.MaxPlayers` (default 8) is yours to set. It counts the players, the default one included while it is a person. On a
  dedicated server player 0 is the server, not a person, so it is left out: 8 means 8 clients. A player beyond the limit is refused with a warning.
* The configuration (`OIDDAConfig`) and the manager's thresholds are shared by every player.

### Networked game

1. The `OIDDANetwork` module is part of this repository's targets (`Modules.Add("OIDDANetwork")`; in your own game add the same
   line to your targets). Turn it on in the OIDDA settings: **Network Config > Enable Network**. It is **off by default**.
2. Put one `OIDDANetworkSync` script in the scene, on every peer. It must be a scene object, so that it exists with the same id
   everywhere.
3. Start the network as usual (`NetworkManager.StartServer / StartHost / StartClient`). `Samples/OIDDANetworkDemo` does it for you.
   It can start before or after the scene is loaded, and stop and start again: `OIDDANetworkSync` registers itself with the
   engine's replication each time the network starts (the engine ignores registrations while it is offline and forgets them when it stops).

### Turning the network on or off

For a game where players compete there is also **Network Config > Competitive** (`OIDDASettings.Competitive`, off by default): the game cannot be built, started or played over the network with the default driver of the
engine, which encrypts nothing (see [The transport](NetworkSecurity.md#the-transport)).

`Enable Network` (`OIDDASettings.EnableNetwork`) is the only switch of the module. It is read once, when the game (or play mode) starts, so
changing it needs a restart.

| | Off (default) | On |
|---|---|---|
| `OIDDANetworkPlugin` | Installs nothing: no state provider in the ORS, no network events. | Installs the state provider. |
| `OIDDANetworkSync` | Does nothing: it does not register with the replicator and sends and receives nothing. It warns once that the network is off. | Works as described below. |
| ORS and game code | As in single player. | Same API on the server, the host and the clients. |

Because the module stays in the targets, you can turn networking on later (or off again) from the settings, with no code change
and no files to restore. A game that will never use networking can still leave the module out: remove `Modules.Add("OIDDANetwork")`
from both targets and delete the `OIDDANetwork` folder; the base `OIDDA` module does not depend on it. To bring it back, copy the folder
and the two lines back from this repository, then turn the setting on.

If the settings asset is missing the network stays off.

Game code does not change: the **ORS is the only API**, on the server, the host and the clients.

## Player ids

| Where | Id |
|---|---|
| Offline / single player | 0 |
| Host | 0 (`NetworkManager.ServerClientId`, the same as the default player) |
| Remote client | the `ClientId` the engine assigns (1, 2, 3...), valid for one connection |
| Dedicated server | 0 exists but is not a person: it is left out of the group |

The engine gives a client a **new id every time it connects**; see Reconnection below.

## The group

Assign an `OIDDAGroupConfig` JSON asset to `OIDDAManager.GroupConfig` to turn the group on. Without it nothing changes.

| Setting | Default | Meaning |
|---|---|---|
| `Aggregation` | Average | How players' values are combined: `Average`, `Max` (the group follows its most affected player), `Weighted` (by `OIDDAContext.GroupWeight`), `Percentile`. |
| `Percentile` | 0.75 | Used by `Percentile`. |
| `JoinWarmupSeconds` | 10 | A new player counts as neutral for the group (score 0.5, no intensity, stress or fatigue) for this long. Their own rules start at once. |
| `IncludeDefaultPlayer` | on | Turn off where the default player is not a person. The network module does this on a dedicated server. |
| `UseGroupFrustration` | off | The group Director also follows the players' frustration (see "Group frustration" below). Needs `UseExperienceModel` in the OIDDA config. |
| `UpdateInterval` | 0.25 s | How often the group is evaluated. It belongs to the group alone: the `DirectorUpdateInterval` of the `OIDDAConfig` is for the personal Directors of all the players. |
| `UseSmoothing`, `SmoothingSpeed` | on, 0.1 | Smoothing of what group rules change. They belong to the group alone: the smoothing settings of the `OIDDAConfig` (`UseDirectorSmoothing`, `DirectorSmoothingSpeed`) are for the personal Directors of all the players. |
| `GroupRules` | empty | Rules of the group Director. They act on group-level variables. A group has no DDA, so every group rule runs in the group Director whatever its `Type` (`DDA`, `Director` or `All`); `None` turns it off. Group configs saved before the rules were unified keep their rules. |

Thresholds and rates of the group Director are set on `OIDDAManager.GroupDirector`.

**Custom Directors.** `OIDDAManager.Director` and `GroupDirector` can be any class derived from `DDEE`, chosen separately. Every player gets a Director of the same type and
with the same settings as `Director`, and every group one like `GroupDirector`. See [CustomDirector.md](CustomDirector.md#multiplayer).

**Group variables.** Metrics and rule conditions of every player can read these read-only variables (constants in
`OIDDAGroupVariables`): `Group.Score`, `Group.Intensity`, `Group.Stress`, `Group.Fatigue`, `Group.State` (0 Build, 1 Peak,
2 Fade, 3 Relax), `Group.Multiplier`, `Group.PlayerCount`, and `Group.Frustration` with `UseGroupFrustration`. For example, a
personal rule can fire only while `Group.Intensity` is above 50. They are never written into a player's own values.

**Group frustration.** With `UseGroupFrustration` on (and the Player Experience Model on in the OIDDA config: see
[ExperienceModel.md](ExperienceModel.md)) the group frustration is the **highest** frustration of the players that count, whatever
`Aggregation` says: one struggling player is enough to give everyone a rest. A player counts when they are in the group, not excluded,
past `JoinWarmupSeconds` and with an active model. The group Director then follows the same safety rules as a player's Director, with the
thresholds of the players' `ExperienceSettings`: from Build it goes to Relax over `RelaxFrustrationThreshold` (70), it goes to Peak only
under `PeakFrustrationLimit` (60), it leaves Relax normally only under `RelaxExitFrustration` (40) and after `2 x MinRelaxDuration` only
under 60, and it starts no encounters over `SpawnFrustrationLimit` (85). Its stress, engagement, intensity and `IsInFlowState` do not
change. While no player counts, the group frustration is unknown (0) and the group paces as without it. Read it with
`Group.Frustration`, `OIDDAGroup.Frustration`, `ORS.GroupFrustration` (group of the local player), `ORS.GetGroupFrustration(groupId)`
and `DirectorStatistics.FrustrationLevel` of the group Director; on a remote client the two ORS members give 0. With
`UseExperienceModel` off the group frustration stays off and the log warns once. Experience clauses in `GroupRules` are never met:
use a normal clause on `Group.Frustration` instead.

**Combat hold and forecast.** Each player has their own, the past fights of `UseSegmentHistory` and the comparison of `UseAdaptiveSegmentHistory` included. With `UseForecast` on, the group also publishes `Group.Risk.<resource>`, the highest
risk of its players that the resource runs out soon. See [Forecast.md](Forecast.md#several-players).

**Fuzzy logic.** With `UseFuzzyLogic` on, each player has their own degree. The rules of the group stay sharp. See [FuzzyLogic.md](FuzzyLogic.md#several-players-multiplayer).

**Leaving a player out of the group.** `ORS.SetGroupExcluded(playerId, true)` (or `OIDDAContext.ExcludedFromGroup`) takes a player
out of every aggregation and out of `Group.PlayerCount`, for example while they are dead or spectating; `false` brings them back.
An excluded player keeps their own difficulty and still reads the `Group.*` variables and the group's state. Nothing else changes:
the flag is not replicated to clients (the game that set it knows it), it survives a reconnection, and a player who comes back counts
at once with their real values (`JoinWarmupSeconds` only covers the first seconds after joining, whether or not they were excluded
meanwhile). If every player is excluded the group uses its neutral values (score 0.5, no intensity, stress or fatigue, 0 players).
`GroupWeight` is separate: it only matters to `Weighted`, and it does not exclude anyone from the other modes.

**Several groups.** Everyone starts in group 0. `ORS.SetPlayerGroup(playerId, groupId)` moves a player to another group (any `uint`
chosen by the game, for example a team number), creating the group the first time someone joins it. Each group has its own Director,
its own variables and its own `Group.*` values, and counts only its members; a player's metrics and rules read the `Group.*` values
of the group the player is in. All groups share the same `GroupConfig` (aggregation, warm-up, rules) and the thresholds in
`GroupDirector`. Moving a player does not start a new warm-up, and an excluded player stays excluded in the new group.

| Setting (`OIDDAManager`) | Default | Meaning |
|---|---|---|
| `MaxGroups` | 8 | Groups besides group 0, which always exists and does not count. A group that is empty and waiting to be removed does not count either. Beyond the limit `SetPlayerGroup` returns false, the player stays where it was, and the log warns once. 0 means only group 0. |
| `GroupGraceSeconds` | 120 | How long an empty group (never group 0) is kept, with its values and Director state, before it is removed. A player who comes back in time finds it as it was. 0 removes it as soon as it is empty. |

The members of the ORS without a group id (`Group`, `GroupState`, `GroupIntensity`, `AddGroupIntensity(amount)`, `GroupQuickSender(name, value)`...)
act on the group of the local player, that is the default player (player 0): group 0, unless you moved it. To act on another group use
the members that take the group id first: `AddGroupIntensity(groupId, amount)`, `GroupQuickSender(groupId, name, value)`,
`GroupQuickReceiver<T>(groupId, name)`, and `ORS.GetGroup(groupId)` for the group object (null if it does not exist). A group
that does not exist is ignored by the senders and makes `GroupQuickReceiver<T>` throw. `OIDDAContext.GroupId` tells which group a player is in.

Reconnection keeps the group: a player who comes back (see Reconnection below) returns to its group, which is created again if it has
been removed meanwhile; if `MaxGroups` is reached by then, the player goes to group 0 and the log warns. Without a group config
`SetPlayerGroup` only stores the id, which takes effect when a group config is assigned. The group id is not part of a saved profile:
set it again when a player joins. On a remote client `SetPlayerGroup` does nothing and warns once.

**Clients.** By default a client receives the state of every group (see `GroupVisibility` below to limit it) and knows which group each player it receives is in (see "State format");
the group members of its ORS follow its own group, and `ORS.TryGetGroupState(groupId, out state)` reads the others. On the server,
`ORS.GetGroup` gives the group object itself.

**Group API (ORS):** `AddGroupIntensity`, `SetGroupExcluded`, `SetPlayerGroup`, `GetGroup`, `TryGetGroupState`, `GroupState`, `GroupIntensity`, `GroupStress`,
`GroupFatigue`, `GroupFrustration`, `GetGroupFrustration`, `IsShouldSpawnGroupEncounter`, `GroupQuickReceiver<T>`, `GroupQuickSender`.

## The network module

* **The server is the authority.** Analysis, rules and the Directors only run on the server or host. On a client the
  `OIDDAManager` stays idle.
* **What a client receives.** By default only its own player's state and that of every group. With `ReplicateStateToAll` every client
  also receives the state of other players (for example to show teammates): the players of its own group, or every player
  with `OnlyOwnGroup` off (see "State format"). `GroupVisibility` limits the groups a client is told about, and their players with them
  (see [Group visibility](NetworkSecurity.md#group-visibility)).
* **What a client can do.** Read state through the ORS (`CurrentState`, `CurrentIntensity`, `CurrentStress`, `CurrentFatigue`,
  `IsShouldSpawnEncounter`, `IsInFlowState`, `IsInGroupFlowState`, `Group*`, `LocalPlayerId`, `TryGetPlayerState`, `TryGetGroupState`).
  The snapshots of `TryGetPlayerState` and `TryGetGroupState` also carry `HasExperience`, `Frustration` and `ChallengeGap` of the
  Player Experience Model, and the known risks of the [forecast](Forecast.md#several-players) (see "State format"). `TryGetShortfallRisk` works on a client too; `ORS.Experience`, `GetExperience`, `GroupFrustration` and `GetGroupFrustration` stay
  at their defaults on a client. Reading a game variable
  throws, and intensity or group changes are ignored with a single warning, because those live on the server.
* **Client metrics.** Off by default. If you turn on `AllowClientMetrics`, a client can report metrics that only exist on the
  client (a reaction time, say) with `ORS.QuickSender` (or `SenderValue` of a connected agent). The server accepts only the metrics listed in
  `AllowedClientMetrics`, clamps each value to the range given there, and limits each client to `MaxReportsPerSecond`. The
  sender is taken from the network layer, never from the message, so a client can only report for itself. A modified client can still make up
  any value within the range: put what decides the game in `ServerOnlyMetrics`, or check the reports with a validator
  (see [Client metrics](NetworkSecurity.md#client-metrics)).
  **Invalid reports** (a name that is not allowed or is too long, a value that is not a finite number, or a report the validator refused) are logged once per
  client and counted: more than `MaxMetricViolations` of them within `MetricViolationWindowSeconds` of the first removes the client
  from OIDDA. The engine has no clean way to send a single client away (see [Refusing a connection](NetworkSecurity.md#refusing-a-connection)), so it stays connected to the network, but it gets no state, its
  reports are ignored, it is not registered again, its state is not kept for a return and its profile is not saved; the place it
  held goes to a client that was refused for lack of room. Reports that only exceed `MaxReportsPerSecond` are dropped and do not
  count, so a client that reports too often is slowed down, not removed. A removed client that stays connected is not registered in the
  next level either. A player that connects again with the same key or account is registered, but its invalid reports still count until the window ends; a client that never said who it is starts clean.

### `OIDDANetworkSync` settings

| Setting | Default | Meaning |
|---|---|---|
| `ReplicateStateToAll` | off | See above. |
| `OnlyOwnGroup` | on | With `ReplicateStateToAll`: each client only receives the players of its own group. Off: every player, whatever the group. |
| `GroupVisibility` | AllGroups | The groups each client is told about: `AllGroups`, `OwnGroup`, or `AuthorizedGroups` (those that `OIDDAGroupAccess.Authorizer` allows). It comes before the two settings above. |
| `StateChannel` | Reliable | Channel of the state messages: `Reliable` or `Unreliable` (see below). |
| `StateSendInterval` | 0.1 s | Seconds between state messages. |
| `ReconnectGraceSeconds` | 120 | How long the server keeps a disconnected player's state. 0 turns reconnection off. |
| `SendPlayerKey` | on | Client side: send the player key (or the credential, when `OIDDAPlayerCredential.Provider` is set) so a reconnection is recognised. |
| `SaveProfiles` | off | Server side: keep each player's profile between sessions (see Saving profiles). |
| `ProfileAutosaveSeconds` | 60 | Seconds between saves of the connected players' profiles. 0: only when they leave and when the server stops. |
| `AllowClientMetrics` | off | See above. |
| `MaxReportsPerSecond` | 10 | Reports per second accepted from each client. |
| `MaxMetricViolations` | 10 | A client that sends more invalid reports than this within the window is removed from OIDDA. 0 never removes anyone. |
| `MetricViolationWindowSeconds` | 60 | Seconds, from a client's first invalid report, in which its invalid reports add up. |
| `AllowedClientMetrics` | empty | The only metrics a client may report. Each has a range (`Min`, `Max`), its own limit of reports per second (`MaxPerSecond`, 100) and `RequireVerification`, to use it only when the validator of the server agrees. One with a range or a limit that makes no sense is closed, with an error in the log. |
| `ServerOnlyMetrics` | empty | Metrics no client may ever report, even if they are in the list above. |
| `OnlyVerifiedMetrics` | off | On: a report is used only if `OIDDAClientMetrics.Validator` verified it, whatever the metric's own `RequireVerification` says. Turn it on in a competitive game (see [Only verified metrics](NetworkSecurity.md#only-verified-metrics)). |
| `UnverifiedProfiles` | Clean | With `OnlyVerifiedMetrics`: what to do with a saved profile that has, or may have, values nobody verified (see [Profiles saved before](NetworkSecurity.md#profiles-saved-before)). |

Only one `OIDDANetworkSync` may be active: a second one warns and does nothing.

### State channel

State messages travel on a reliable channel by default: every message arrives, in order. With `StateChannel = Unreliable` they
go on an unreliable channel instead, so a lost message is never resent and nothing waits for it. This is safe because every
message is a complete picture of what that client may see and replaces the previous one: the next message (by default 0.1 s
later) makes up for a lost one.

Every message carries a sequence number. A client applies a message only if it is newer than the last one it applied, so a
message that arrives late (or twice) is dropped and the state never goes back in time. The numbers wrap around, and a new
connection starts over.

Some messages stay on the reliable channel even when `Unreliable` is set:

* the **first message** to a client, whether it is new or has just been recognised as a returning player, so it always has a state to read;
* any message **bigger than 1000 bytes** (about 35 players with `ReplicateStateToAll`). The engine splits a message bigger than a packet into parts, and losing
  one part loses the whole message, so the reliable channel is the better choice there.

`Identify` and the client metric reports always use the reliable channel.

### State format

The state is written by a **codec**. The built-in one is the **Standard** format (`OIDDAStandardCodec`).
**Client and server must use the same codec.** A message the client's codec cannot read is rejected as a whole, without changing
what it has. To keep builds with different codecs apart, use the engine's check: raise **Protocol Version** in the Network Settings
(`NetworkSettings.ProtocolVersion`) whenever you change the codec; the server then refuses a client with another value when it connects.

A game can use its own format: implement `IOIDDANetworkCodec` (`Encode` and `TryDecode`) and install it with
`OIDDANetworkCodec.Current = new MyCodec();` on both server and client, before the network starts (for example in a game plugin's
`Initialize`). Setting it to null restores the Standard codec. A custom codec must:

* validate the bytes in `TryDecode` and return false (or throw) for anything it cannot read: the frame it filled is then discarded,
  so a failed message never applies partly;
* set `frame.Sequence` to the sequence number given to `Encode`, which the client uses to drop late messages;
* never return null from `Encode`.

```csharp
public sealed class MyCodec : IOIDDANetworkCodec
{
    public byte[] Encode(IReadOnlyList<(uint Id, uint GroupId, OIDDAStateSnapshot State)> players,
                         IReadOnlyList<KeyValuePair<uint, OIDDAStateSnapshot>> groups, ushort sequence) { /* ... */ }

    public bool TryDecode(byte[] data, OIDDAStateFrame frame) { /* ... */ }
}
```

Each player's message part tells which group the player is in, and the message carries the state of **every** group (none without
a group config), so a client can show the state of all teams. With another `GroupVisibility` it only carries the groups that client may see. On a client the group members of the ORS (`GroupState`,
`GroupIntensity`, ...) follow the local player's group, and `ORS.TryGetGroupState(groupId, out state)` reads any group that was sent.
The numbers are sent as 16-bit values (see "Message format"). Every snapshot also carries the Player Experience Model:
`HasExperience`, `Frustration` (0-100) and `ChallengeGap` (-100..100). For a player they are its model's values (`HasExperience` is
false while the model is off or has no snapshot yet); for a group, `Frustration` is the group frustration (`UseGroupFrustration`,
see "Group frustration"), `ChallengeGap` is always 0 and `HasExperience` is true only while the group frustration is known. A client
reads them with `ORS.TryGetPlayerState` and `ORS.TryGetGroupState`.

With `UseForecast` on, a snapshot also carries the risks that are known (`ShortfallRisks`, `TryGetShortfallRisk`). The message has the names
of the resources, so the client does not need the same forecasts in its config. A codec of your own can leave them out: on the client they are then not known.

**Only the players of your group.** With `ReplicateStateToAll`, `OnlyOwnGroup` (on by default) makes the server send one message per
group that has clients, each with that group's players and the state of every group, instead of one message with every
player for everybody. A game with several teams then shows each client its teammates only, and each message stays small. When
everyone is in group 0, which is always the case without
`SetPlayerGroup`, the message is the same as with the option off. Turn it off to let every client see every player.

A message that carries more than 255 groups is cut at 255 (the manager allows 64 besides group 0). Messages bigger than 1000
bytes use the reliable channel (see above): in an owner-only message that happens from 44 groups.

### Reconnection

Because the id changes on every connection, a returning player is recognised by a **player key**: a random 128-bit secret that
the client creates on first use and keeps in a small file (`player.key` in OIDDA's folder in the user's local application data:
company, product and the folder name set in the OIDDA settings). It is not
related to the user. The client sends it once per connection. If the server was keeping that player's state (they identified
themselves before leaving and came back within `ReconnectGraceSeconds`), it is restored: values, Director state and age
(so no new warm-up). The state is frozen while the player is away.

The key is a secret, and it is all that is needed to be that player. A game can supply its own (`OIDDAPlayerKey.Provider`, 8 to 64 letters, digits, `-` or `_`),
for example a random value kept in a cloud save, but **never an account id, a name or anything others can know or guess**. A game with accounts, or a competitive one, uses an
**authenticator** instead: the client sends a credential, and the service of the game says which player it is.

```csharp
OIDDAPlayerAuth.Authenticator = new MyAccounts();          // server: an IOIDDAPlayerAuthenticator
OIDDAPlayerCredential.Provider = () => mySession.Ticket;   // client
```

See [Authentication](NetworkSecurity.md#authentication), with a complete example.

A key already used by a connected player cannot be claimed again. The disconnected players kept at once are as many as `OIDDAManager.MaxPlayers`, and never fewer than 64 (the
oldest is dropped first). The server registers new clients at its next state update, so a key often arrives before the client has
a player: it is kept and applied as soon as the player exists (logged as `Pending`, then counted as resumed or restored), and dropped
if the client leaves first.

When the server stops (`NetworkManager.Stop`), every player is let go at once: as when they leave, identified players are saved (with
`SaveProfiles`) and kept for `ReconnectGraceSeconds`, so they get their state back if the server starts again in the same scene.
The clients can take about 30 seconds to notice (see [Troubleshooting](#troubleshooting)).

With the engine's default network driver (ENet), which does not encrypt, the key travels in clear. Someone who can read the traffic can copy a
key and take that player's kept state or profile. A game that needs more uses an authenticator with tickets that are short-lived and good for one use, an
encrypted transport (OIDDA has one: see [The protected driver](NetworkSecurity.md#the-protected-driver)), or both.

**Changing level.** The clients stay connected while the server loads another level, and it keeps their keys (or who the authenticator said they are): with the new `OIDDAManager`
they are recognised without sending them again. Their state starts from that of the new level, unless `SaveProfiles` is on: then it goes on from
their profile. The players kept for a return are dropped with the old level, and come back from their profile too.

### Saving profiles

Reconnection keeps a player's state in memory for `ReconnectGraceSeconds`. To keep it **between sessions** (a later day, or after
the server restarts), turn on `SaveProfiles` on the `OIDDANetworkSync` of the server. Everything happens on the server: a client never
sends state, so it cannot change its own profile. Only identified players (the ones that sent a key, or that the authenticator recognised) have a profile; the default
player (id 0: the host in a listen server, or single player) has none, because its values live in the game's `GameplayGlobals`.

- **What is saved:** the player's values (by name and type), the pacing state of their personal Director (state, intensity, stress,
  fatigue, engagement, time in the state) and their age. Not saved: the group weight, the exclusion flag, the group's state,
  smoothing, ORS delays and timers. Texture and cube texture values are saved as the asset id and loaded again on restore; a texture
  made at run time, or one that no longer exists, is left out. Numbers are stored as floats (a position keeps float precision even
  with large worlds). At most 256 values, names up to 64 characters, strings up to 4096 characters, 64 KB in all.
  The skill estimate and the holdouts are not in the profile: save them with `ORS.Instance.ExportLearningState(playerId)` and load them
  with `ImportLearningState(playerId, state)` (see [Saving what OIDDA has learned](SavedLearning.md#several-players-multiplayer)).
- **When it is saved:** when the player leaves, every `ProfileAutosaveSeconds` (a few players at a time, with each state update, so many players
  never stall a frame), and when the `OIDDANetworkSync` or the `OIDDAManager` stops (the server stops or the scene ends),
  whichever is first. While the manager is off nothing is saved; when it is turned on again the connected players get their profiles back.
- **When it is loaded:** when a player identifies and the server has nothing waiting for them in memory (see Reconnection). The
  result is logged as `Restored`. A value is applied only if the player has no value of that name yet, or one of the same type, so an
  old profile cannot break a game that changed. A profile that is not valid (another version, damaged, a number that is not finite, geometry that makes no sense) is ignored as a
  whole, and nothing of it is applied. The time they were away does not count: the profile is restored as it was saved.
- **When it is deleted:** never by itself. A profile stays until it is overwritten by the next save. A profile file is deleted only
  when the provider later saves that player successfully (so an old file cannot come back), or by `OIDDAProfileStore.Delete(key)`
  (for example when an account is deleted). There is no expiry in this version.

**Where it is kept.** A game can set a provider (its own database or cloud save). It is separate from the authenticator and from `OIDDAPlayerKey.Provider`,
which only say *who* the player is. The key it gets is the profile id of the authenticator, or the player key without one (a secret: do not log it):

```csharp
public sealed class MyProfiles : IOIDDAProfileProvider
{
    public bool TrySave(string key, byte[] data) { /* store it, return true on success */ }
    public bool TryLoad(string key, out byte[] data) { /* return false if there is none; throw if the database does not answer */ }
    public bool TryDelete(string key) { /* ... */ }
}

OIDDAProfileStore.Provider = new MyProfiles();
```

The calls are synchronous and run on the server's game thread, so they must answer quickly. If there is no provider, or saving returns
`false` or throws, the profile is written to an **encrypted file** instead (the log says so). When loading, both places are
looked at and the more recent profile wins. When `TryLoad` throws and there is no file, the player plays on without a profile, nothing is saved over the one that may be there, and the provider
is asked again about every 5 seconds. A provider that fails 3 times in a row is left alone for 5 seconds, then for longer (see [When a provider fails](NetworkSecurity.md#when-a-provider-fails)).

**The encrypted file.** AES-256-GCM, with a fresh random nonce at every save. The key is derived with HKDF-SHA256 from a secret and a
random salt stored in each file. The file is bound to its player: a file copied under another player's name is refused, and a changed
byte makes the whole file unreadable. It is named after the SHA-256 of the player key (`<OIDDA folder>/profiles/<hash>.oidp`) and
written through a temporary file, so an interruption never leaves a broken profile. Where AES-GCM is not supported no file is written
(one warning).

The secret is what makes the encryption worth anything. Set your own:

```csharp
OIDDAProfileStore.EncryptionKey = mySecret32Bytes;                       // 32 random bytes kept out of the game's files
// or, from a passphrase (slow on purpose: call it once at start-up)
OIDDAProfileStore.EncryptionKey = OIDDAProfileStore.KeyFromPassphrase(passphrase, salt);
```

A key that is not 32 bytes long means no file is written or read. **If you set none, a random key is made and kept in
`profiles/profile.secret`, next to the profiles.** That only stops casual reading and editing: anyone who can read the folder can
read the key too. A file written with one key cannot be read with another: the player starts from scratch, and the old file is kept as `.unreadable` next to the new one,
to be used again if the right key comes back.

### Performance

With 8 players the server loop allocates about 616 bytes per state tick (owner-only) or 280 bytes (replicate to all), which
is essentially the messages themselves. A message with one player and the group is 55 bytes; each further group adds 22 bytes (and one for each risk) to
every message, so every client also gets the state of all the groups. The engine splits larger RPC messages by itself (see `NetworkSettings.MaxSyncParts`).

### Client metrics and value types

A client reports a metric as a single number (a float). `ORS.QuickSender` on a client converts the value with
`OIDDAValue.TryToFloat`, the same conversion the server uses to score a metric, so a value gives the same number on both
paths. A type without a number is not sent.

| Type | Number |
|---|---|
| `float`, `int` | the value (a `double` is also accepted when sent from a client) |
| `bool` | 1 or 0 |
| `Vector2`, `Vector3`, `Vector4` | the length |
| `Quaternion` | the length (about 1 for any unit quaternion, so it carries little information) |
| `Color` | the sum of the channels |
| `Transform`, `Matrix` | the length of the translation |

The server clamps the number to the range given in `AllowedClientMetrics`, and writes it in the type the variable has on the server: an `int` is rounded, a `bool` is true from 0.5,
and a variable of any other type but `float` cannot be reported. Send a float yourself if you need a different
conversion.

## Troubleshooting

| Symptom | Likely cause |
|---|---|
| A client reads `Build` / 0 for everything | No state received yet, or no `OIDDANetworkSync` on the server, or the client is not connected, or **Enable Network** is off in the OIDDA settings (the log warns once). |
| Nothing happens on the server | **Enable Network** is off in the OIDDA settings, or there is no `OIDDAManager` in the scene, or `OIDDANetworkSync` is missing or is a duplicate (check the log). |
| `SetPlayerGroup` returns false | The player is not registered, or `MaxGroups` is reached (the log warns once). |
| A client is not recognised with an authenticator | See `OIDDANetworkSync.GetAuthStatus(clientId)`: `None`, it sent nothing (`SendPlayerKey` off, or the credential provider gives null); `InUse`, the player is still connected from another client; `Unavailable`, the service does not answer (see the log); `Replayed`, the credential was already used, replaced or withdrawn: send a new one; `Throttled`, too many attempts, it is tried again shortly; `NotProtected`, `OIDDATransport.RequireProtected` is on and the connection is not protected. |
| Nobody can connect with `OIDDATlsDriver` | The log of the server or of the client says why: no certificate, one that has expired or has no key, a list of fingerprints with a mistake, another certificate than the expected one, a port that is taken, too many connections from one address. It uses **TCP**: open that port. |
| Every client is refused, or its status is `NotProtected` | `OIDDATransport.RequireProtected` is on with a driver that does not encrypt, or with an `IOIDDATransportSecurity` that says no. |
| A client sees no group | `GroupVisibility` is `AuthorizedGroups` and `OIDDAGroupAccess.Authorizer` is not set, says no, or throws (see the log). |
| "N client(s) have no player" warning | `OIDDAManager.MaxPlayers` is smaller than the number of connected clients. |
| `QuickReceiver` throws on a client | By design: game variables live on the server. Read the replicated state instead. |
| Profiles are not saved or restored | `SaveProfiles` is off, the player never sent a key (`SendPlayerKey` off on the client, or the key is not valid), or the file could not be written (see the warnings: no AES-GCM, an `EncryptionKey` that is not 32 bytes, a folder that cannot be written). |
| A returning player starts fresh | `ReconnectGraceSeconds` is 0 or expired, `SendPlayerKey` is off on the client, or the key is not valid. Turn on `DebugMode` on the manager to see "identified / resumed" lines. |
| State seems to lag or skip with `StateChannel = Unreliable` | Expected under packet loss: a lost message is not resent, the next one arrives within `StateSendInterval`. Use `Reliable` if every message matters. |
| A client ignores every state message (the log warns that a message cannot be read) | Server and client use a different codec (for example a custom `OIDDANetworkCodec.Current` set on one side only: install the same codec on both sides, and raise the Protocol Version in the Network Settings when the codec changes), or the client is not connected. |
| Client metrics are ignored | `AllowClientMetrics` is off, the metric is not in `AllowedClientMetrics` or is in `ServerOnlyMetrics`, its range or `MaxPerSecond` is wrong (an error in the log when the level starts), a rule or a forecast of OIDDA changes that variable, it has `RequireVerification`, or `OnlyVerifiedMetrics` is on, and no validator verified it (an error in the log if there is no validator), the variable is not a number, the client is over `MaxReportsPerSecond`, or it was removed for invalid reports (the log says so). |
| The server stopped, but a client still reads its last state | The client has not noticed yet: in a test on one PC it stayed `Connected` for about 30 seconds after `NetworkManager.Stop` on the host. If that matters, tell the clients with a message of your own before you stop the server. |
| A client gets no state and its reports are ignored | It was removed from OIDDA for more than `MaxMetricViolations` invalid reports (see the warning in the log). It stays connected to the network, also through a change of level; it is registered again after it reconnects, and one more invalid report within the window removes it again. |

With `DebugMode` on in the `OIDDAManager`, the network module logs the mode, `LocalClientId`, the ids of connecting
clients and the reconnection counters.

## Message format

The Standard format (`OIDDAStandardCodec`), the built-in codec. Little-endian.

**Header** (7 bytes): flags (1 byte, must be 0), player count (2 bytes), sequence number (2 bytes),
group count (1 byte), resource count (1 byte). Then the name of each resource whose risk is known for somebody: length in bytes (1) and UTF-8 text.
Then each player: id (4 bytes), group id (4 bytes) and a snapshot; then each group: id (4 bytes) and a
snapshot. At most 256 players and 255 groups. A player is 26 bytes and a group 22, so a message with one player and one group is
55 bytes; a message with no groups is valid (7 bytes plus the players). Each resource adds its name once (length + 1) and one byte to every player
and group: with `Health`, the 55 bytes become 64.

**Snapshot** (18 bytes): state (1), intensity, stress, fatigue, score, difficulty multiplier (5 x 16 bits), flags (1: bit 0 = should
spawn encounter, bit 1 = flow state, bit 2 = HasExperience), player count (2), frustration (16 bits), challenge gap (signed 16 bits).
The numbers are 16-bit values scaled to the range each one can have (0-100 for intensity, stress, fatigue and frustration, 0-1 for the
score, 0-10 for the multiplier, -100..100 for the gap). The step is 0.0015 for a percentage and 0.003 for the gap, so a value comes
back within half a step of what the server had; the ends of each range (and a gap of 0), the state, the flags and the player count are
exact. Without HasExperience the frustration and the gap are written as 0.

**Risks**: after each snapshot, one byte for each resource of the message, in the order of the names: 0-254 for a risk of 0-1 (steps of 0.004), 255 when it
is not known. At most 255 resources; a name longer than 255 bytes is left out.

A message is rejected as a whole (nothing of it is applied, and the last state and sequence number stay as they were) if its header flags,
length, flags, state byte or player count are wrong, if a resource name is empty, repeated or not valid text, if a player or a group is there twice, if it is longer than the longest message there can be (207858 bytes), if HasExperience is off while the frustration or the gap is not 0, or if its
sequence number is not newer than the last applied; non-finite numbers become 0 and values are clamped to their legitimate range.

## Verification

The logic is tested without the engine, against a simulated copy of the engine's networking API whose signatures were read
from the engine source, with golden-master traces of scripted scenarios for single player, local multiplayer and the group.

It was also run in the real engine (Flax 1.13, January 2027): two editors on one PC, a host and then a dedicated server, each with one client. The state
the client received was compared with the server's (all of it but `ShouldSpawnEncounter`, which is drawn at random at each read). Also tried: client metrics
and their limits, the removal of a client, reconnection, a restart of the network on the host, profiles read back from disk, a change of group and of level,
and the `Unreliable` channel.

A cooked game (Windows, Development) was tried as the client of an editor, which was first the host and then a dedicated server: client metrics, the degree of
each player, reconnection, and the return of the player after the server had started again.

Then a cooked game (Windows, Development) was run as a dedicated server, and as a host, with **four clients** at the same time, each in its own process on the same PC, also with 10% of the packets lost and 50 ms of delay each way (made by a program in the
middle). Tried: the login by RPC, a copied ticket, tickets used again after a reconnection and after a restart of the server, a build refused in `ClientConnecting`, `OwnGroup` with changes of group, reported metrics that are good, wrong, or too many, `RevokeProfile`, everybody
reconnecting at once, a client killed, the server stopped and started. The test is in [`Tests/Flax`](../Tests/Flax/README.md), with how to repeat it.

The same test was run with the [protected driver](NetworkSecurity.md#the-protected-driver), as a dedicated server and as a host: with a certificate made for the run, a client that expects another one, and the program in the middle, which could not find the tickets. A short run with the default driver and
`RequireProtected` on checked that nobody gets in and no ticket leaves.

**Not** tried in the engine: two machines or a real network, more than four clients, a server on Linux, the protected driver with lost packets or with a certificate signed by a public authority, a real login service, and a change of level in the cooked game.
