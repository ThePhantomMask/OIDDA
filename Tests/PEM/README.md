# PEM tests

Tests of the Player Experience Model (PEM-1, PEM-2 and PEM-3). A plain .NET console program with no test framework:
`FlaxStub.cs` stands in for the parts of the FlaxEngine API that OIDDA uses, so the runtime sources compile and run
without the engine. It is not the engine: what needs Flax (editor fields, saving, a real game) is listed below.
Flax builds only the modules under `Source`, so this folder is not part of the game build.

Requirements: .NET 10 SDK.

    cd Tests/PEM
    dotnet build
    dotnet bin/Debug/net10.0/OIDDA.PemTests.dll        # every test; exit code 0 when all pass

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
  `FlaxNetworkStub.cs` stands in for the networking of the engine: nothing is sent, so the RPCs and a real connection are not tested.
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

## Traces of master

The traces were written from master 92849e1 with this program built without PEM:

    dotnet build -p:SrcRoot=/path/to/master/ -p:DefineConstants= -o out-master
    dotnet out-master/OIDDA.PemTests.dll --golden golden-master-92849e1.txt
    dotnet out-master/OIDDA.PemTests.dll --golden-null golden-master-92849e1-null.txt

## Not covered (needs Flax)

Compiling with the real engine, the new fields in the editor (Experience group of the config, Dimension and
CountInOverallScore on metrics, `UseFuzzyLogic` in the DDA group, `FuzzyMargin` on the clauses, shown for a variable only when its value is a Float or an Int) and their saving, loading older configs, and a real game session.
The stub repeats the steps of the engine for matrices and rotations: how a partial change of a `Matrix`, a `Quaternion` or a `Transform` looks has to be checked there too.
