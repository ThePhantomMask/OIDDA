# OIDDANetwork

Optional network support for OIDDA. The base `OIDDA` module does not depend on it. The module is **off by default**: it does
nothing until **Network Config > Enable Network** is turned on in the OIDDA settings (`OIDDASettings.EnableNetwork`). A game that
will never use networking can also leave it out (remove `Modules.Add("OIDDANetwork")` from the targets and delete the folder).

The full guide is in [`Docs/Multiplayer.md`](../../Docs/Multiplayer.md). What is trusted, authentication and the configuration for a competitive game are in
[`Docs/NetworkSecurity.md`](../../Docs/NetworkSecurity.md).

## In short

- **The server is the authority.** OIDDA runs on the server (or host). A client never runs it: its `OIDDAManager` stays idle.
- **The ORS is the only API, on every peer.** `ORS.CurrentState`, `CurrentIntensity`, `CurrentStress`, `CurrentFatigue`,
  `IsShouldSpawnEncounter`, the `Group*` members, `LocalPlayerId` and `TryGetPlayerState` work the same in single player, on
  the host and on a client.
- **State format.** Written by a codec. The built-in one is the Standard format: each player's group, the state of every group, the frustration and challenge gap of the Player Experience Model, and the risks of the forecast. A game can implement `IOIDDANetworkCodec` and install it with `OIDDANetworkCodec.Current`. Client and server must use the same codec (see `Docs/Multiplayer.md`).
- **State channel.** `OIDDANetworkSync.StateChannel` is `Reliable` by default. `Unreliable` sends the periodic state without resends: each message is a full picture with a sequence number, and a late one is dropped (see `Docs/Multiplayer.md`).
- **Identity.** By default a client is recognised by a secret key: enough among friends, not authentication. With `OIDDAPlayerAuth.Authenticator` the service of the game says who each client is.
- **The connection is not encrypted by default.** The driver of the engine sends everything in clear. `OIDDATlsDriver`, to choose in the Network Settings, carries it over TLS (see [The protected driver](../../Docs/NetworkSecurity.md#the-protected-driver)). With **Competitive** on in the OIDDA settings a game with the default driver is neither built nor started.
- **Threads.** Everything runs on the game thread. What the network hands over on another one waits for the next update.
- **Player id = client id.** The host plays as player 0; remote clients get the id the engine assigns them (1, 2, 3...).

## Setup

1. Add the `OIDDANetwork` module to your target (done in this repository's targets) and turn on **Enable Network** in the OIDDA settings.
2. Put one `OIDDANetworkSync` script in the scene, on every peer.
3. Start the network (`NetworkManager.StartServer / StartHost / StartClient`), or use `Samples/OIDDANetworkDemo`.

## Contents

| File | Role |
|---|---|
| `OIDDANetworkSync.cs` | The scene script: server tick, RPCs, client identification, settings. |
| `OIDDANetworkPlugin.cs` | Installs the state provider into the ORS (only when `EnableNetwork` is on). |
| `OIDDAStateCache.cs` | The provider: what a client received from the server. |
| `Enum.cs` | The enums of the module. |
| `OIDDANetworkTypes.cs` | Small shared types, `AllowedClientMetric` among them. |
| `OIDDAServerSession.cs` | Server logic: players per client, what to send, reconnection, profiles, removal of a client. |
| `OIDDAServerSession.Identity.cs` | Who the clients are, with an authenticator: checks, expiry, withdrawal, renewal, a player already connected. |
| `OIDDAServerSession.Metrics.cs` | The metrics clients report, and where a value comes from. |
| `OIDDAServerSession.Views.cs` | What each client may see, when it is not every group. |
| `OIDDANetworkCodec.cs` | `IOIDDANetworkCodec`, the interface of a message format, and `OIDDANetworkCodec.Current`, the codec in use. |
| `OIDDAStandardCodec.cs` | The built-in message format (the Standard format), strictly validated. |
| `OIDDAStateFrame.cs` | A decoded message. |
| `OIDDAMetricGate.cs` | Allow-list, server-only metrics, clamping and rate limits for client metrics; tells an invalid report from one that is only too many. |
| `OIDDAClientMetrics.cs` | `IOIDDAMetricValidator`, to compare a report with what the server knows. |
| `OIDDAGroupAccess.cs` | The authorizer: which groups a client may see. |
| `OIDDAPlayerAuth.cs` | `IOIDDAPlayerAuthenticator` and its answers (server), `OIDDAPlayerCredential` (client). |
| `OIDDALoginLimits.cs` | How many logins are tried, and the credentials that are not good any more. |
| `OIDDATokenBuckets.cs` | The limits per second or minute of the logins and of the metrics. |
| `OIDDATransport.cs` | Whether the connection of a client is protected, and whether it must be. |
| `OIDDACompetitive.cs` | What the setting `Competitive` does in a game that runs: no start and no network with a driver that does not protect. |
| `OIDDATls.cs` | The settings of the protected driver: certificate, name or fingerprints of the server, limits. |
| `OIDDATlsDriver.cs`, `OIDDATlsTransport.cs` | The network driver of the engine that encrypts, and the TLS connections behind it. |
| `OIDDAPlayerKey.cs` | The secret key a client uses to be recognised when it reconnects, without an authenticator. |
| `OIDDAProfileStore.cs` | Saves a player's profile between sessions: a provider set by the game, or an AES-256-GCM encrypted file (off unless `SaveProfiles` is on). The profile itself is `OIDDAProfile` in the base module. |
| `OIDDAProviderGuard.cs` | Exceptions, log and pauses for the code of the game that OIDDA calls. |
| `OIDDAGameThreadQueue.cs` | Hands to the game thread what arrives on another one: bounded, and what is lost is in the log. |
| `ManagerPlayerHost.cs`, `FlaxNetworkEnvironment.cs` | The thin layer over the manager and the engine. |
| `Samples/OIDDANetworkDemo.cs` | A script to try everything from the editor. Delete the folder if unwanted. |

## Debugging

With `DebugMode` on in the `OIDDAManager`, the module logs the mode, `LocalClientId`, the id of every client that connects or
disconnects, and the counters of reconnections, profiles and identities. Keys and credentials are never logged.
