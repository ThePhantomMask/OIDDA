# OIDDA for the Flax Engine
**OIDDA (Organic Intelligent Dynamic Difficulty Adjustment)** is an intelligent difficulty adaptation system designed to create personalised and seamless gaming experiences. Unlike traditional static difficulty systems, OIDDA constantly monitors player behaviour and adapts the game in real time, without requiring manual intervention or difficulty selection menus.

## **The system uses statistical analysis and behavioural assessment algorithms to understand**:
* **The player's playing style**
* **Strengths and weaknesses**
* **Performance in different situations**
* **Progression patterns**

> [!NOTE]
> # Status: Beta (v0.9.2550)
> OIDDA is currently in its Beta phase. While the core architecture is stable and features advanced Dynamic Cooldown and Value Smoothing logic—fully optimized for native integration with Flax Engine's Gameplay Globals—the project is still evolving.
> Although the system is production-ready for real-world gameplay implementation, this phase is dedicated to fine-tuning balancing algorithms and ensuring high-scale performance optimization. Developers should be aware of the following:
> * API Stability: Minor breaking changes to the API may occur as we refine the framework toward the 1.0 "Stable" release.
> * Pacing & Calibration: This phase focuses on gathering data to perfect the "feel" of the Pacing Director.
> * Feedback regarding player flow and balancing thresholds is highly encouraged.

# Installation
To add this plugin project to your game, follow the instructions in the [Flax Engine documentation](https://docs.flaxengine.com/manual/scripting/plugins/plugin-project.html#automated-git-cloning) for adding a plugin project automatically using git or manually.

# Setup
1. Install the plugin into the Flax Engine game project.
2. Create GameplayGlobals and assign the variables that are indispensable.
3. Create a OIDDAConfig JsonAsset and assign the metrics and rules/exceptions. Every rule lives in the single `Rules` list:
   its `Type` (`DDA`, `Director`, or `All` for both) says which system runs it.
4. Assign the relevant GameplayGlobals and OIDDAConfig JsonAsset within OIDDA Settings.
5. Assign any static agents you feel you are using with a name and then script, agent type.
6. Add in the scene on an actor the OIDDA Manager script.

# ORS
ORS (OIDDA Receiver Senders) are agents that can easily assign/receive variables.

They can be divided into three groups:
* **Static:** Those that are used permanently during the game. 
* **Dynamic:** These are the ones that can be used in anything the developer needs.
* **Quick:** These used without wanting to send data quickly without needing to connect it and are of the ReceiverSender type.

There are three types of agents:
* **ReceiverSender** -> Can send and receive data
* **Receiver** -> Can only receive data
* **Sender** -> Can only send data 

It can also Adds the specified amount of pacing intensity to the pacing director using the following command:
* **AddDirectorIntensity**

`ORS` - a static class used to interact with the ORS class.

## Example of the use of ORS

```csharp
// Static Connection:
ORS.Instance.ConnectORSAgent("Difficulty Level");
// Dynamic Connection:
ORS.Instance.ConnectORSAgent(ORSUtils.ORSType.ReceiverSender);

// Receive difficulty data as a float (Dynamic)
var difficulty = ORS.Instance.ReceiverValue<float>("Difficulty");
// Receive difficulty data as a float (Static)
var difficulty = ORS.Instance.ReceiverValue<float>();
// Receive Enemy position data as a Vector3 (Quick)
var EnemyPos = ORS.Instance.QuickReceiver<Vector3>("Enemy Pos");

// Send the aggression level data to the OIDDA Manager (Dynamic)
int aggressiveLevel = 10;
ORS.Instance.SenderValue("Aggressive Level", aggressiveLevel);
// Send the difficulty data changed to the OIDDA Manager (Static)
float difficultyChanged = difficulty * 0.2f;
ORS.Instance.SenderValue("Difficulty Level", aggressiveLevel);
// Send the Enemy position data  data to the OIDDA Manager (Quick)
EnemyPos *= Vector3.One;
ORS.Instance.QuickSender("Enemy Pos", EnemyPos);

// Static Disconnection:
ORS.Instance.DisconnectORSAgent();
// Dynamic Disconnection:
ORS.Instance.DisconnectORSAgent(ORSType.ReceiverSender);
```

# Multiplayer
OIDDA supports multiplayer games with a **per-player** difficulty and an optional **group Director** that paces the whole session. It works for local multiplayer with no networking, and for networked games through the optional `OIDDANetwork` module (server-authoritative, with reconnection). The ORS stays the only API on the server, the host and the clients.

See [Docs/Multiplayer.md](Docs/Multiplayer.md) for the guide, and [Docs/NetworkSecurity.md](Docs/NetworkSecurity.md) before you make a competitive game with it: who the players are, what clients may report and see, and what is up to the game.

## Scenes
Each level has one `OIDDAManager`, with the variables and the config of its scene.

* A scene **without** an `OIDDAManager` loaded on top of a level (a piece of it, the UI) changes nothing: the level goes on.
* A scene **with** its own `OIDDAManager` loaded on top takes its place: the ORS talks to the new one, and the level below waits. It goes on when the scene on top is unloaded.
* When a level is unloaded, its variables go back to their default values. With `GlobalType` = `Single` every scene shares the same variables, so this also resets those of a scene that is still loaded.

## Variables and smoothing
* A vector can be read and sent as `Vector`, `Float` or `Double` (`Vector3`, `Float3`, `Double3`): the variable keeps the type it has in the `GameplayGlobals`.
* A rule on a variable of any other unknown type leaves it as it is, with a warning.
* With the smoothing on, a rule reaches its value a little at a time: `SmoothingSpeed` (0 to 1) is the share of the change done in one second. Rules that act together on one variable add up.
  `UseDDASmoothing` turns it on for the DDA, `UseDirectorSmoothing` for the Director. To give the Director its own speed, turn on `OverrideDirectorSmoothing` and set `DirectorSmoothingSpeed`. All of them are in the OIDDA config; those of the Director count only with `UseDirector` on.
  A rule that acts again before the end starts from the value of that moment: what was left of the earlier change is not done.
* A variable is moved by one system at a time. If the DDA and the Director both act on it, the last one that acted wins.
* A DDA rule that has nothing to change (its variable is already at `MinValue` or `MaxValue`, is of another type, or does not exist) has not fired: no decision, no cooldown, no holdout, and nothing to learn from.
  A Director rule keeps holding its variable at the limit.
* `Divide`, `Toggle` and `Append` act only with `IgnoreScoreFilter` on, or in the values of an exception: otherwise OIDDA says so in the log.
* A metric, a condition or a rule value with no name is left out, with a warning.

# Fuzzy logic
Optional, off by default (`UseFuzzyLogic` in the OIDDA config, group DDA). Near its threshold a condition is met in part, over the `FuzzyMargin` of its clauses, and the DDA rule acts in proportion instead of all at once.
The Director and the exceptions of the rules keep sharp thresholds. See [Docs/FuzzyLogic.md](Docs/FuzzyLogic.md).

# Custom Director
The Director is built on `DDEE` (Dynamic Director Emotion Engine), where each of its functions (stress, fatigue, engagement, pacing cycle, encounters...) can be replaced alone.
A Director can also leave out the emotions (`UseEmotions`) or the play styles of the Player Profiler (`UsePlayerProfile`).
Derive a class from `DDEE`, override what must change, and choose it in the `OIDDAManager` (clear **Director**, then **+**). In multiplayer every player gets a Director of that type, and the group has its own (**Group Director**). See [Docs/CustomDirector.md](Docs/CustomDirector.md).

# Player Experience Model
Optional, off by default (`UseExperienceModel` in the OIDDA config). Instead of one aggregate score, OIDDA keeps six separate
dimensions, each 0-100 with a confidence: objective **Difficulty**, **Performance**, **Stress**, **Engagement**, **Fatigue**
and **Frustration**. A metric says which one it measures with its `Dimension` field. With the model on, the Director paces
on the challenge gap and the frustration, the DDA reads an adjustment need built from all of them, and rules can have
conditions on each dimension. See [Docs/ExperienceModel.md](Docs/ExperienceModel.md).

```csharp
ORS.Instance.ReportFailure("player died");          // events the model counts as frustration
ORS.Instance.ReportSuccess("checkpoint");
var experience = ORS.Instance.Experience;           // six dimensions, the challenge gap and their confidence
float frustration = ORS.Instance.GetExperience(ExperienceDimension.Frustration);
```

In multiplayer every player has their own model: the same members take the player id first
(`ORS.Instance.ReportFailure(playerId, "player died")`), and the group Director paces without it.

# Measuring instead of guessing
Three more options, all off by default:

* **Skill estimate** (`UseSkillEstimate`): how good the player is, apart from how hard the game is now. The game reports the challenges won and lost. See [Docs/SkillEstimate.md](Docs/SkillEstimate.md).
  With it, `FlowLevelWeight` lets the flow read how high challenge and skill are, not only their difference. See [Docs/ExperienceModel.md](Docs/ExperienceModel.md).
* **Holdouts** (`UseHoldouts`): now and then a rule is skipped at random, to measure what it really does. See [Docs/AdaptiveLearning.md](Docs/AdaptiveLearning.md#holdouts-skipping-a-rule-at-random).
* **Saved learning**: the skill and the holdouts can go on from one session to the next. OIDDA gives the game a text, encrypted if you want, and writes no file. See [Docs/SavedLearning.md](Docs/SavedLearning.md).

```csharp
ORS.Instance.BeginAttempt("boss");                               // a challenge starts ...
ORS.Instance.EndAttempt("boss", playerWon);                      // ... and is won or lost
string state = ORS.Instance.ExportLearningState(secret);         // before unloading the level; null: nothing to save
ORS.Instance.ImportLearningState(state, secret);                 // at the start of the next one
ORS.Instance.ClearLearningState();                               // new game, or another player
```

Two more, also off by default, described in [Docs/Forecast.md](Docs/Forecast.md):

* **Combat hold** (`CombatHoldSeconds` of the Director): the intensity does not decay during a fight.
* **Forecast** (`UseForecast`): how likely a resource, such as health or ammo, is to run out in the next seconds. The rules can use it in their conditions.

```csharp
ORS.Instance.ReportCombat();                                     // while the fight goes on
bool known = ORS.Instance.TryGetShortfallRisk("Health", out float risk);
```

They were tested on simulations, not on players. The sources of the formulas, and which ones are only heuristics, are in [REFERENCES.md](REFERENCES.md).

In multiplayer each player has their own skill estimate, holdouts and saved learning: the same calls take the player id first (`ORS.Instance.EndAttempt(playerId, "boss", won)`, `ExportLearningState(playerId, secret)`).

Other documents: [Player profiling](Docs/PlayerProfiling.md), [Adaptive learning](Docs/AdaptiveLearning.md).

# Future Roadmap: 
Current development is laying the groundwork for the 2.0 release, which will introduce neural network-based learning capabilities.

# Licensing
This project is dual-licensed:

- **Flax Engine use**: [USE IT IN FLAX License](LICENSE)  
  Applies to use of the software within Flax Engine.

- **Ports for other engines**: [OIDDA Porting & Attribution License](LICENSE-SECONDARY)  
  Allows ports, adaptations, and forks for engines other than Flax Engine (e.g., Godot, Unity, Unreal Engine), provided that attribution to the original author and project is preserved.

> Community ports are **not official OIDDA versions** unless explicitly stated by the original author.

# Support
You are free to contribute to the plugin to improve it.