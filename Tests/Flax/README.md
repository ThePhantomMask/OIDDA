# Tests in the real engine

`Tests/PEM` runs without Flax, with a stand-in of the engine. This folder is the other half: a small game for Flax that plays a server and four clients, each in a process of its own, over the real network of the engine.
Flax builds only the modules under `Source`, so none of this is part of a game that uses OIDDA.

| File | |
|---|---|
| `RealTest.cs` | A game plugin: the steps of the server and of each client, an authenticator whose tickets are good for ever (so that only OIDDA can refuse one used twice), and the script `Probe` with two RPCs of its own. |
| `Game.Build.cs` | The module of the game. It has the `Network` tag: without it the engine generates no RPC for `Probe`. |
| `make_project.py` | Makes the Flax project of the test, from this repository alone. |
| `play.py` | Starts the processes, kills one of them when the test asks for it, and sits between the clients and the server to count, lose and delay the packets, and to look for the tickets in them. |

## How to run it

It runs by itself in the cloud at each push that changes the sources (`.github/workflows/flax.yml`): cooked on Windows for Windows and for Linux, and played on both. By hand, with Flax 1.13 and Python:

1. `python make_project.py <new folder> --driver enet` makes the project from this repository: the plugin, the game, its settings and its scene. Nothing else is needed.
2. Cook it: `FlaxEditor.exe -project <folder> -headless -null -mute -std -build=Windows` (or `-build=Linux`, also from Windows, with the Linux package of Flax). The editor ends with the exit code 1 if the build fails, and can leave half a game in `Output`; the errors are in `Logs`. To cook for Linux on Windows it also looks for the .NET of Linux among the packs of the SDK: `flax.yml` shows where to put it.
3. `python play.py "<the program of the game>" <new folder> server`, then the same with `host 420 0.10 50` in place of `server`, for a host with 10% of the packets lost and 50 ms of delay each way.

In the scene a rule changes `EnemyDamage`, which is among the allowed metrics on purpose, and `aim` has `Require Verification`.

Other runs are about the [protection of the connection](../../Docs/NetworkSecurity.md#the-transport):

* **The protected driver.** Make the project with `--driver tls --competitive`, cook it, and add `--tls` (with `server`, then with `host`). The server makes its certificate when it starts, and gives the clients the fingerprint in a file of the folder: no key is written there.
  The program in the middle carries TCP: it can delay it (`server 300 0 40 --tls`: 40 ms each way), but not lose packets. On Linux the system can do that, before starting: `sudo tc qdisc add dev lo root netem delay 15ms 5ms loss 2%`.
* **The default driver, with protection required.** `python play.py "<game>.exe" <new folder> server 120 --clear`: one client, which must not get in, and the ticket, which must not leave until the scenario turns the protection off on purpose. That last part shows that the program in the middle can find it.
* **A competitive game with the default driver.** The editor must not cook it (`make_project.py ... --driver enet --competitive`). Then `python play.py "<game cooked with enet>" <new folder> server --competitive`: the game is told when it starts that it is a competitive one, and must close before its network starts, with the reason in the log.

Each process writes `result-<name>.txt` in the folder, with a line `PASS` or `FAIL` for each check. About 100 seconds, and 200 with lost packets: 30 are those the engine takes to notice a process that was killed.
The environment variable `OIDDA_RT_ROLE` chooses the part a process plays. Without it the plugin does nothing.

## What came out

2 January 2027, Flax 1.13, a cooked game (Windows, Development) at 30 frames a second, five processes on **one PC**, one run of each kind. Every check passed in both. These are real measurements, but not of a real network.

| | Dedicated server, nothing lost | Host, 10% lost, 50 ms of delay each way |
|---|---|---|
| Checks: server, and the four clients | 25, and 12 + 11 + 8 + 10 | 25, and 12 + 11 + 8 + 10 |
| RPCs and events of the engine on the game thread / elsewhere (server) | 188 / 0 | 192 / 0 |
| A reliable RPC there and back (50): median / longest | 100 / 134 ms | 1367 / 2100 ms |
| A change of group, until the client has the new one and not the old one (20): mean / longest | 129 / 205 ms | 195 / 323 ms |
| Four clients reconnect at the same time (6 times): the slowest | 1.0 s | 30.5 s |
| A client that is killed: noticed after | 30.8 s | 30.8 s |
| Packets from the clients / to the clients | 1886 / 2748 | 2477 / 7692, 1057 lost |
| The largest packet | 358 B | 1376 B |
| The credential can be read in the packets | **yes**, as UTF-16 | **yes**, as UTF-16 |

The 30.5 seconds are not a slow server: a packet that says goodbye was lost, the engine kept the old connection until its time ran out, and the player waited as `InUse` (see [One player, one connection](../../Docs/NetworkSecurity.md#one-player-one-connection)).
In other runs with the same losses the median of the reliable RPC was between 367 and 2067 ms: with lost packets this number changes much from one run to the next.

**A client that is sent away.** In one of these runs the client knew it only after about 31 seconds, and the test, which waited 30, failed. In the next one it knew after 0.4 seconds. This fits with a default driver that says goodbye once, in a packet that can be lost: then the client only notices the
silence. It was not proved by looking into that packet. The test now waits 60 seconds, and writes how long it took.

### With the protected driver

The same day and PC, the same five processes, one run of each kind with these sources. TLS over TCP on one PC: **not two computers, and no losses or delays**. Every check passed.

| | Dedicated server | Host |
|---|---|---|
| Checks: server, and the four clients | 27, and 13 + 12 + 9 + 13 | 27, and 13 + 12 + 9 + 13 |
| RPCs and events of the engine on the game thread / elsewhere (server) | 195 / 0 | 199 / 0 |
| A reliable RPC there and back (50): median / longest | 100 / 100 ms | 100 / 133 ms |
| A change of group (20): mean / longest | 125 / 214 ms | 135 / 195 ms |
| A client that is sent away: it knows after | 0.4 s | 0.4 s |
| Four clients reconnect at the same time (6 times): the slowest | 1.0 s | 1.0 s |
| A client that is killed: noticed after | 0.1 s | 0.1 s |
| Bytes from the clients / to the clients, the connections included | 45088 / 158243 | 45088 / 165845 |
| Connections, and how each one starts | 34, all `16 03 01`: a TLS handshake | 34, all `16 03 01` |
| The credential can be read in the traffic | **not found**, as ASCII or as UTF-16 | **not found** |

Also in these runs: without a certificate the server does not start; a client that expects another certificate, or that asks the system about one nobody has signed, does not connect and does not ask the game for its ticket; a client sent away leaves the server at once.
A process that is killed is noticed so soon because Windows closes its connections. A computer that disappears is noticed after 30 seconds of silence (only tried without the engine, in `Tests/PEM`).

### With the default driver and protection required

One run, a server and one client: 5 and 4 checks, all passed. The server refused the client 3 times out of 3; with the protection required only by the client, it connected and did not ask for its ticket; a client that was already in when the server began to require it got `NotProtected`, and the authenticator was not asked.
The ticket was not in the packets until the protection was turned off on purpose, and then it was (as UTF-16). The engine kept an entry for each refused attempt in `NetworkManager.Clients`, with the state `Disconnected`.

## To be tried by hand

What this does not reach. Tick it on your game:

- [ ] Two computers, and then two networks.
- [ ] The protected driver between two computers, with your real certificate, and with a bad line (lost packets hold back what follows). Or your own transport, with `OIDDATransport.RequireProtected` on both sides, and a client without it, which must be refused.
- [ ] The real login service: slow, off, a ticket used twice on two servers.
- [ ] As many clients as the game has places.
- [ ] A dedicated server on its own platform (Linux), for some hours.
- [ ] A change of level with the clients connected, in the cooked game.
