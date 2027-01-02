# Tests in the real engine

`Tests/PEM` runs without Flax, with a stand-in of the engine. This folder is the other half: a small game for Flax that plays a server and four clients, each in a process of its own, over the real network of the engine.
Flax builds only the modules under `Source`, so none of this is part of a game that uses OIDDA.

| File | |
|---|---|
| `RealTest.cs` | A game plugin: the steps of the server and of each client, an authenticator whose tickets are good for ever (so that only OIDDA can refuse one used twice), and the script `Probe` with two RPCs of its own. |
| `Game.Build.cs` | The module of the game. It has the `Network` tag: without it the engine generates no RPC for `Probe`. |
| `play.py` | Starts the processes, kills one of them when the test asks for it, and sits between the clients and the server to count, lose and delay the packets. |

## How to run it

In a **new, empty project** of Flax 1.13, not in the one of your game:

1. Put a copy of this repository in `Plugins/OIDDA`, and refer to it in the `.flaxproj`.
2. Copy `RealTest.cs` and `Game.Build.cs` into `Source/Game`.
3. Make a `GameplayGlobals` with `Health` (100) and `EnemyDamage` (a number), both Float, and an `OIDDAConfig` with one metric, `Health`, and one DDA rule that changes `EnemyDamage`. Set both in the OIDDA settings, with **Enable Network** on.
4. Make a scene with a camera and these scripts, and make it the first scene of the game:
   * `OIDDAManager`: `Max Players` 16, a group config with its default values;
   * `OIDDANetworkSync`: `Replicate State To All` on, `Only Own Group` off, `Group Visibility` Own Group, `State Channel` Unreliable, `Save Profiles` on, `Reconnect Grace Seconds` 60, `Allow Client Metrics` on, `Max Metric Violations` 0, and three
     allowed metrics: `Health` 0-100, `EnemyDamage` 0-100 (wrong on purpose: a rule changes it), `aim` 0-1 with `Require Verification`;
   * `Probe`.
5. Network settings: address 127.0.0.1, port 7777. Windows settings: `Run In Background` on.
6. Cook it for Windows, Development. From a command line: `FlaxEditor.exe -project <folder> -headless -null -mute -std -build=Development`, with the name of the preset only.
7. `python play.py "<game>.exe" <new folder> server`, then the same with `host 280 0.10 50` in place of `server`, for a host with 10% of the packets lost and 50 ms of delay each way.

Each process writes `result-<name>.txt` in the folder, with a line `PASS` or `FAIL` for each check. About 100 seconds: 30 are those the engine takes to notice a process that was killed.
The environment variable `OIDDA_RT_ROLE` chooses the part a process plays. Without it the plugin does nothing.

## To be tried by hand

What this does not reach. Tick it on your game:

- [ ] Two computers, and then two networks.
- [ ] A driver or a tunnel that encrypts, with `OIDDATransport.RequireProtected` on both sides, and a client without it, which must be refused.
- [ ] The real login service: slow, off, a ticket used twice on two servers.
- [ ] As many clients as the game has places.
- [ ] A dedicated server on its own platform (Linux), for some hours.
- [ ] A change of level with the clients connected, in the cooked game.
