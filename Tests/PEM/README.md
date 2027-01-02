# PEM tests

Tests of the Player Experience Model (PEM-1, PEM-2 and PEM-3). A plain .NET console program with no test framework:
`FlaxStub.cs` stands in for the parts of the FlaxEngine API that OIDDA uses, so the runtime sources compile and run
without the engine. It is not the engine: what needs Flax (editor fields, saving, a real game) is listed below.
Flax builds only the modules under `Source`, so this folder is not part of the game build.

Requirements: .NET 10 SDK.

    cd Tests/PEM
    dotnet build
    dotnet bin/Debug/net10.0/OIDDA.PemTests.dll        # every test; exit code 0 when all pass
    dotnet bin/Debug/net10.0/OIDDA.PemTests.dll --parallel 4          # the same, each group in its own process, 4 at a time
    dotnet bin/Debug/net10.0/OIDDA.PemTests.dll --only Auth,Profile   # some groups; a wrong name prints the list

The groups are in `Runner.cs`. With `--parallel` the group Stress runs last and alone, because it measures times. The tests with random damage use a fixed seed, so a failure can be repeated;
set `OIDDA_FUZZ_SEED` to another number to try other cases.

Run the dll directly (`dotnet run -- args` did not pass the arguments in earlier kits).

## What is tested

- PEM off: a scripted 240 s game (DDA, Director with IntensityFromMetrics, profiler with Struggling signals, adaptive
  learning) gives exactly the trace of master 92849e1 (`golden-master-92849e1.txt`), and so does the same game with every
  Overall metric null for 20 s (`golden-master-92849e1-null.txt`).
- Overall score and tagged metrics, `HasOverallData` / `OverallCoverage` with missing and null values.
- Model: confidence of measurements and estimates, blend, smoothing and frustration independent of the frame rate,
  failure and success reports (several in one frame), reset.
- Director: stress load `clamp(G/50, -1, 1)` and its exact legacy equivalence with nothing measured, engagement from the
  flow, `IsInFlowState` with PEM on and off, Build -> Peak -> Fade -> Relax -> Build, frustration rules, timed exit and
  safety lock of Relax, encounters, an oscillating gap that must not flip the pacing.
- Safety lock of Relax (no time limit, approved design): the four conditions that keep the Director in Relax for 30
  minutes of game (measured performance under 35.5, ReportFailure more often than every 17.8 s, an external Frustration
  metric that stays high, FrustrationRecoveryRate 0), and the recovery once the cause stops (frustration falling every
  second, one Relax -> Build exit, the normal cycle afterwards, no Build/Relax flips).
- PEM-3: the adjustment need N of the DDA (each term, the clamp, the pull back toward the overall score with uncertain data,
  N equal to the score with nothing measured), `DdaScoreSource`, experience clauses (modes, confidence, model off, AND/OR,
  a DDA rule in the game and the one-time warning), the learning records (N and the snapshot, also through episodes),
  and the Struggling evidence of the profiler (Performance and Frustration instead of the overall score).

- Skill estimate (`SkillTests.cs`): players simulated from the Rasch model with a known skill (convergence, a difficulty that changes while the skill does not,
  a player who improves), uncertainty and confidence, attempts ended twice, cancelled or never started, the gap in every place it is used, and the game identical to
  today with the option off or with no attempts.

- Holdouts (`HoldoutTests.cs`): the real manager in a made-up world where the true effect of each rule is known (useless, useful and harmful rules on a peak that comes back
  by itself, two rules that always fire together, episodes), seeds, the block and the cooldowns of a held-out rule (also in the Director, for rules of both systems), safety with the frustration, holdouts interrupted by it and what that does to the comparison, missing data, and the game identical with
  the option off or with probability 0.

- Saved learning (`StateTests.cs`): export and import give the same state, levels of one run are one session, real time and the uncertainty, changed rules, metrics, thresholds and window
  that do not inherit old cases, damaged saves, encryption, clearing, half-life and number of sessions, the error when the cases of a session look like each other, short sessions put together,
  and the game identical when it is not used. The stub writes JSON with System.Text.Json; the engine uses Newtonsoft, so the format has to be checked there too.

- Level in the flow (`FlowLevelTests.cs`): the values for some levels, its shape, nothing changed while the skill or the difficulty is not known, how much the adjustment need moves,
  a game with and without it, and the settings of the model in the fingerprint of the saved holdouts.

- Scenes and connections (`SceneTests.cs`): levels one after the other and on top of each other, with the events in the order of the engine, values sent before the first update of the manager,
  a level with no variables, agents disconnected twice or never connected.

- Values and smoothing (`ValueTests.cs`): variables that the engine keeps as Float or Double vectors, types OIDDA does not know, how much of a small change gets done, speeds out of range,
  several rules on one variable, the DDA and the Director on the same one, matrices that turn without shrinking.
- When a rule counts as fired (`RuleTests.cs`): rules with nothing to do (at their limit, wrong type, missing variable), operators that never act, a game that acts inside `OnDecisionEvaluated`,
  configs that are not filled in yet.
- Custom Directors (`CustomDirectorTests.cs`): each function of `DDEE` replaced alone, the emotions and the play styles replaced or left out, the Director of the manager replaced before and during the game, the fingerprint of the saved learning.
  The Director group of the config: the interval, which starts from that of the settings, `UseDirector` off, and the conditions of the fields shown (not how the editor shows them).
  In multiplayer: a Director of the same type and settings for each player and each group, the parts a group replaces, emotions off, profiles, the interval of a group.

- Several players (`MultiplayerTests.cs`): the skill, the open challenges, the saved learning (export, import, clear, a player parked and resumed) and the holdouts of each player kept apart,
  the rules of one player that never touch the values of another, and a manager with no variables yet.
- Network messages (`CodecTests.cs`): the Standard format there and back, its size, messages that are cut or damaged, names and risks out of range, and the risk of a forecast from the server to the ORS of a client.
- The server (`ServerTests.cs`): what each client is sent, reconnection, metrics of the clients, and the clients of a server that changes level, stops, or turns its manager off.
  `FlaxNetworkStub.cs` stands in for the networking of the engine: nothing is sent, so the RPCs and a real connection are not tested. This goes for all the groups below.
- Profiles as untrusted data (`ProfileTests.cs`, group Profile): every type there and back, every kind of wrong value, blocks that are cut or damaged at random, and the player left exactly as it was when a profile is refused or a write fails.
- What a client can still do once its reports pass the checks (`IntegrityTests.cs`, group Integrity): a minute of lies with `OnlyVerifiedMetrics` leaves the same game, to the last bit, as a client that never reports; the risk of a forecast,
  a check that is not inherited by another state, invalid reports that are remembered when the player connects again or the level changes, whose names are in the bytes of each message (random groups and permissions), names and keys of 10 MB.
- Who a client is (`AuthTests.cs`, group Auth): impersonation, the same credential twice, expired, withdrawn and renewed credentials, tickets for one use, a service that is slow, down or throws, levels, the client side, and no secrets in the log.
- Profiles that cannot be written (`RestoreTests.cs`, group Restore): the stores of OIDDA and two of a game, with and without removal, a failure at each write, before and after the value is in, and while the old values are put back.
- Logins (`LoginTests.cs`, group Login): tickets used again from another connection, level or run, credentials replaced or withdrawn, guessing by connecting again and again, and a transport that is not protected.
- The protected driver (`TlsTests.cs`, group Tls): real TLS over real sockets of this PC, with a program in the middle that looks for the ticket and changes the bytes; another certificate, an expired one, no TLS at all, messages that are too long or cut, floods, clients that are slow or silent, start and stop.
  The certificates are made at each run. The calls of the engine come from the stand-in: for the engine itself see [`Tests/Flax`](../Flax/README.md).
- Protection that cannot be forgotten (`CompetitiveTests.cs`, group Competitive): the drivers refused and accepted, the start of the game, a driver changed later, and what `Competitive` turns on by itself. That the editor refuses to build is tried in [`Tests/Flax`](../Flax/README.md).
- Where the values of a profile come from (`OriginTests.cs`, group Origin): marked values there and back, profiles of version 1, the three choices of `UnverifiedProfiles`, and a metric taken off the list.
- Limits (`GateTests.cs`, group Gate): every setting of a client metric that makes no sense, extreme numbers, a clock that goes back, and the limits under load.
- Client metrics (`MetricTests.cs`, group Metric): what a client may report, its limits, the validator, and the origin of a value.
- Who decides a value (`TrustTests.cs`, group Trust): variables that a rule changes, the four origins, and what is a proof.
- Group visibility (`VisibilityTests.cs`, group Visibility): what each client is sent in every mode, also after a change of group.
- Providers that fail (`ProviderTests.cs`, group Provider): what is used instead, the pauses, the log, and no good profile lost.
- Damaged messages (`FuzzTests.cs`, group Fuzz): the codec and the cache of a client with malformed, damaged and out of order messages.
- Threads (`ThreadTests.cs`, group Thread): calls from other threads, and players removed while they are updated.
- The queue (`QueueTests.cs`, group Queue): full, closed, used by what it runs, filled by 8 threads, and the script turned off by the code of the game that it calls.
- Many players (`StressTests.cs`, group Stress): a simulated server with many clients, groups, disconnections, lost and late messages. The clients are simulated in the same process and nothing crosses a network, so the times are those of OIDDA
  alone, with the stand-in of the engine.

Measured on 2 January 2027, three runs one after the other with no other test running, .NET 10.0.16, Release, 12 processors, seed 20270102, **with the stand-in of the engine, not Flax**: nothing crosses a network.
60 simulated seconds, 10 state updates a second, each client sees its own group, 10% of the unreliable messages lost. The lowest and the highest of the three runs; times in milliseconds unless it says so.

| Players | Session update, mean | Session update, longest | Allocated per update | Message, mean / longest | Messages sent / lost | Reconnections | Age of the state a client has, mean / longest (simulated) |
|---|---|---|---|---|---|---|---|
| 16 | 0.05 - 0.06 | 1.0 - 1.3 | 12 KB | 79 / 445 B | 8421 / 781 | 37 | 101 / 400 |
| 32 | 0.10 - 0.11 | 2.9 - 3.4 | 25 KB | 121 / 861 B | 17008 / 1617 | 76 | 100 / 500 |
| 64 | 0.21 - 0.24 | 7.7 - 11 | 50 KB | 206 / 1693 B | 32460 / 3090 | 160 | 100 / 600 |
| 128 | 0.33 - 0.37 | 9.0 - 16 | 98 KB | 379 / 3357 B | 64398 / 5886 | 310 | 100 / 600 |
| 256 | 0.34 - 0.39 | 24 - 34 | 204 KB | 725 / 6685 B | 127664 / 10617 | 661 | 101 / 600 |

One message with every player in it, written and read by the Standard codec:

| Players | Size | Write | Writes per second | Allocated | Read | Reads per second | Allocated |
|---|---|---|---|---|---|---|---|
| 16 | 720 B | 3.7 - 4.7 us | 214000 - 273000 | 0.8 KB | 1.1 - 1.4 us | 722000 - 884000 | 2.9 KB |
| 32 | 1200 B | 6.0 - 7.9 us | 126000 - 166000 | 1.3 KB | 1.8 - 2.0 us | 503000 - 561000 | 4.7 KB |
| 64 | 2160 B | 6.4 - 6.5 us | 153000 - 156000 | 2.3 KB | 3.2 - 3.6 us | 277000 - 315000 | 8.3 KB |
| 128 | 4080 B | 12 us | 81000 - 84000 | 4.2 KB | 5.9 - 6.3 us | 159000 - 168000 | 15 KB |
| 256 | 7920 B | 23 - 27 us | 37000 - 43000 | 8.0 KB | 11 - 14 us | 70000 - 89000 | 30 KB |

Everybody leaves in one update, and then comes back in one update, with the profiles in memory or in the encrypted files:

| Players | Leave, memory | Leave, files | Come back, memory | Come back, files |
|---|---|---|---|---|
| 16 | 0.6 - 0.7 | 13 - 14 | 1.6 - 1.8 | 5.4 - 6.9 |
| 32 | 1.4 - 2.0 | 25 - 29 | 3.1 - 3.6 | 11 - 13 |
| 64 | 2.4 - 2.9 | 50 - 54 | 7.6 - 8.0 | 22 - 29 |
| 128 | 7.8 - 8.9 | 125 - 138 | 12 - 22 | 63 - 73 |
| 256 | 9.6 - 10 | 200 - 204 | 37 - 47 | 90 |

What was measured in the real engine, with four clients, is in [`Tests/Flax`](../Flax/README.md).

The group prints these numbers again, with more of them, in the lines `STRESS`. No check depends on a time.


- Combat hold and forecast (`ForecastTests.cs`): the decay with and without reports, with long intervals, the states during a fight; the forecast against what happens with random losses, gaps in the values,
  settings out of range, a rule that reads the risk, wrong variables, both off, the fingerprint. The play segments: what is kept and for how long, the start from the history, a player who changes, attempts cancelled,
  left without a start or one inside another, no allocations, the option off, and a simulation without the history, with it and with the adaptive one (the lines `SIM`, two random seeds), also where they make the
  forecast worse. The adaptive history: seconds without losses, a single blow, a lucky start, the calm after the fight, past losses all equal.
  In multiplayer: each player apart, what the group takes from them, a player parked and resumed, a restored profile, a remote client (a stand-in, without the network module).
  The play segments of each player: kept apart, parked and resumed, dropped with a restored profile, closed when they are left open, and the adaptive history of each one.
- Fuzzy logic, the degree of a condition (`FuzzyDegreeTests.cs`): off by default, the ramps of the clauses, AND and OR, what stays sharp.
- Fuzzy logic in the rules (`FuzzyRuleTests.cs`): how far each type of value moves, whole numbers, limits, what does not count as a firing, the learned strength kept apart from the degree, holdouts, exceptions, the Director part of a
  rule of both systems, the fingerprint of the saved holdouts, and the game identical with the option off or with every margin at 0.
  In multiplayer: the degree, the log and the holdouts of each player, a player parked and resumed, saves with other margins, the rules of a group, which stay sharp, and a margin on a variable of the group.

## Two computers

The same program can play the server, a client, or the bad line between them, with the real protected driver (`NetTool.cs`). Nothing of Flax is needed, and the computers need no .NET if it is published like this (or taken from the artifact `two-computers-win-x64` of the workflow `tests`):

    dotnet publish Tests/PEM -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o two-computers

On the server, with TCP port 7777 open in its firewall (and sent on by its router, if the client is in another network):

    OIDDA.PemTests.exe --net-server 7777 --seconds 600

It writes the fingerprint of the certificate it has just made. On the client, with that fingerprint:

    OIDDA.PemTests.exe --net-client <address of the server> 7777 <fingerprint> --seconds 300 --reconnect-every 30 --cuts 2

`--cuts 2` tells the client that the line will be cut, at least twice: pull the cable, or turn off the Wi-Fi, for 5 seconds and then for 40. Each side writes `PASS` or `FAIL` for each check, and ends with the exit code 0 if all passed.
To make a line worse without a bad network, put the relay in the middle, on either computer: it delays, stalls and cuts, and looks for the ticket in what goes through.

    OIDDA.PemTests.exe --net-relay 7778 <address of the server> 7777 --delay 60 --stall 20:4 --cut 40,70

[`Tests/Net/two_networks.sh`](../Net/two_networks.sh) does all this on one Linux computer (as root), with a server and a client in two networks, a router with NAT between them, 40 ms of delay, 2% of the packets lost, and a line that is dead for 4 and for 40 seconds.

## What runs by itself

`.github/workflows/tests.yml` runs at each push: the whole suite on Windows and on Linux, the two networks on Linux, and the client and the server through the relay on Windows. `.github/workflows/flax.yml` cooks the game of `Tests/Flax` and plays it on Windows and on Linux.

## Traces of master

The traces were written from master 92849e1 with this program built without PEM:

    dotnet build -p:SrcRoot=/path/to/master/ -p:DefineConstants= -o out-master
    dotnet out-master/OIDDA.PemTests.dll --golden golden-master-92849e1.txt
    dotnet out-master/OIDDA.PemTests.dll --golden-null golden-master-92849e1-null.txt

## Not covered (needs Flax)

A real connection: the RPCs, the thread they are called on, delays (for these see [`Tests/Flax`](../Flax/README.md)), two machines. The new fields in the editor (Experience group of the config, Dimension and
CountInOverallScore on metrics, `UseFuzzyLogic` in the DDA group, `FuzzyMargin` on the clauses, shown for a variable only when its value is a Float or an Int) and their saving, loading older configs, and a real game session.
The stub repeats the steps of the engine for matrices and rotations: how a partial change of a `Matrix`, a `Quaternion` or a `Transform` looks has to be checked there too.
