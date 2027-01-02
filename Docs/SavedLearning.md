# Saving what OIDDA has learned

A play session is short: often too short to know the [skill](SkillEstimate.md) of the player, and nearly always too short for the
[holdouts](AdaptiveLearning.md#holdouts-skipping-a-rule-at-random) to say what a rule does. OIDDA can hand its data to the game as a text, and go on from it the next time.

**OIDDA writes no file.** The game decides where, when and if to save. If it never calls these methods, nothing changes.

## The calls

| Call | What it does |
| --- | --- |
| `string ExportLearningState()` | The state as JSON (written with `FlaxEngine.Json.JsonSerializer`). **Null** when there is nothing to export from (no manager, or the level is already unloaded): keep the old save. |
| `bool ImportLearningState(string)` | Goes on from a state. It **replaces** the skill and the holdouts of the level being played, so call it at the start. True when the state was read. |
| `ExportLearningState(secret)`, `ImportLearningState(state, secret)` | The same, encrypted. See [Encryption](#encryption). |
| `ClearLearningState()` | Forgets everything learned about the player: skill, holdouts, saved sessions, and also the adaptive learning, the play style and the experience model. The save is yours: overwrite it or delete it. |

```csharp
// In a script of every level. SaveGame stands for your own save system.
// Write your own: long, random, and never changed, or the old saves cannot be read.
static string Secret => "<your own long random text>" + SaveGame.Current.ProfileId;

public override void OnStart()
{
    ORS.Instance.ImportLearningState(SaveGame.Current.OiddaState, Secret);   // null or empty is fine: a player with no save
}

// Before unloading the level, before quitting, and at your autosaves.
public void SaveOidda()
{
    string state = ORS.Instance.ExportLearningState(Secret);
    if (state != null) SaveGame.Current.OiddaState = state;
}

// New game, or another player profile.
public void NewGame()
{
    ORS.Instance.ClearLearningState();
    SaveGame.Current.OiddaState = null;
}
```

* **Each level has its own manager**, and what it knows is lost with it. So export before each level change and import after it: levels played one after the other in the same run of
  the game count as **one session**.
* An import made before the level has a manager waits for it. While the old level is still loaded, it goes to the old manager: import from the new level.
* When the player changes, call `ClearLearningState` first, then import the save of the new one. Keep one state for each player. Never put two players together: OIDDA has no way to notice.
* A holdout still being watched when you export is not in the state.

## What is in it

* **Skill**: value, uncertainty, number of attempts, and when it was exported.
* **Holdouts**: for each session and each group (rule, direction, Director state, class of strength), the number of cases, their mean and their variance, separately for the rule *applied* and *held out*,
  with the mean strength, the probability of a holdout and how many were interrupted.
* **A version number**, the names of your rules and a fingerprint of the config. Each session has a random id, which only tells it from the others.

No single event, no name, no device. It is still data about how a person plays: treat it like the rest of the save.

**Not saved:** the strength and the trust that the adaptive learning gave to the rules, its verdicts, the controls, the decision log, the play style, and the six dimensions of the experience model. They start over with the level.

## Several players (multiplayer)

Each player has their own skill and their own holdouts, so each player has their own state. The calls above follow the **default player** (single player,
or the host of a listen server). For another player pass the player id first:

| Call | What it does |
| --- | --- |
| `string ExportLearningState(playerId)` | The state of that player. **Null** when the player is not registered or there is nothing to export. |
| `bool ImportLearningState(playerId, state)` | Goes on from a state. False when the player is not registered or the state cannot be read. |
| `ExportLearningState(playerId, secret)`, `ImportLearningState(playerId, state, secret)` | The same, encrypted. |
| `ClearLearningState(playerId)` | Forgets everything learned about that player only. |

The same members are on `OIDDAContext` (`ORS.Instance.GetPlayerContext(id)`).

* **On the server.** What OIDDA learns lives where it runs. The server exports and imports the state of each player; on a remote client these calls do nothing, with a warning.
* **When.** Import after `RegisterPlayer` (for a networked game, when the player has identified), and export before `UnregisterPlayer` and at your autosaves. A player id is not
  who the player is: key your saves by your own account or profile id. The profiles of `OIDDANetworkSync` (`SaveProfiles`) do not include this state: save it next to them.
* **Waiting for the manager.** Only the state of the default player waits for a manager that has not started yet. Another player does not exist before it, so their import returns false.
* **Leaving and coming back.** A player kept aside (`ParkPlayer`, or the reconnection of the network module) keeps their skill and holdouts in memory, and finds them again under the new id.
* **Sessions.** All the players of one run of the game share its session id. `ClearLearningState()` of the default player starts a new session; `ClearLearningState(playerId)` does not.

## Encryption

With a secret, the state is encrypted (AES-256) and signed (HMAC-SHA256): without the secret it cannot be read, and if even one bit was changed it is refused. The two methods without a
secret still write and read plain JSON, useful while you develop.

* **The secret is yours**, at least 16 characters, long and random. OIDDA has none of its own: this code is public, so it would protect nothing. Do not put it in a public repository.
* **Do not change it**: the saves made before can no longer be read, and OIDDA starts from zero.
* With the id of the player profile in the secret, the save of one profile does not work in another.
* `ImportLearningState(state, secret)` refuses a state that is **not** encrypted, or anyone could get around it by writing plain JSON. If you already have plain saves, import them once with the
  method without a secret, then export with it.
* **What it does not do.** The secret is inside your game, and who takes the game apart can find it. It stops reading and editing a save, not a determined attacker. It does not stop
  a player from putting back an older save of their own either.
* It covers only the text of OIDDA, not the rest of your save.

## When it is read again

**Skill.** Time passed makes it less certain, by the real clock (UTC), never by the time of the game: `u^2 = u^2 + days x SkillUncertaintyGrowthPerDay^2`, never over `SkillInitialUncertainty`.
A clock that went back adds nothing. If the Difficulty metrics or `SkillScale` changed, the saved skill is on another scale: it is kept as a starting point with confidence 0, and a warning says so.

**Holdouts.** A rule is found by its **name**, not by its place in the list. Its old cases are **discarded, with a warning**, when something that makes them comparable has changed: the rule itself
(values, limits, operators, conditions, exceptions, context), any metric, the two thresholds, the observation window, the cooldown, the smoothing, `HoldoutMaxFrustration`, or `DdaScoreSource`; and, when the rules
read the score of the experience model, the weights of that score, `MeasuredWeight`, `UseSkillEstimate` and the two `FlowLevel` fields. The other settings of the model are not checked.
For a rule of `Type` = `All` the Director counts too: see [below](#rules-the-director-runs-too). So:

* rules with **no name**, or with the **same name** as another, are measured but not saved (a warning says so);
* renaming a rule loses its cases. The old name stays in the state, unused, until its sessions are dropped;
* a rule that this level's config does not have is kept aside, for the level that has it;
* two levels with **different configs that share the name of a rule** throw away each other's cases. Give those rules different names.

A rule that reads a [forecast](Forecast.md), in a condition or through a metric, also loses its cases when the settings of that forecast change, those of the play segments and of their adaptive history included while `UseSegmentHistory` is on.

With [`UseFuzzyLogic`](FuzzyLogic.md) on, the `FuzzyMargin` of each clause in the condition of the rule counts too, and so does turning it on or off. Only the margins that have an effect: over 0, and on a number or a dimension of the
experience model. Those of the exceptions are not used, so they do not count. With every margin at 0 the rule behaves the same with fuzzy logic on or off, and keeps its cases.

### Rules the Director runs too

With the Director on, a rule of `Type` = `All` acts in both systems, and its cases measure both. Its old cases are also discarded when one of these changes. Rules of `Type` = `DDA` are not affected.

| Counts | Why |
| --- | --- |
| `Emotion` of the rule | Moves the score the Director gives it, so it decides when it fires there. |
| `UseDirectorSmoothing`, and with it the speed in use (`DirectorSmoothingSpeed` with `OverrideDirectorSmoothing`, otherwise `SmoothingSpeed`) | How much each value moves, and for how long. |
| `DirectorUpdateInterval` | The Director applies the rule once for each evaluation: it is how many times it acts in a window. |
| `StressRiseRate`, `StressDecayRate`, `FatigueGainRate`, `FatigueRecoveryRate` | Stress and fatigue are the thresholds of the Director's rules. |
| `IntensityDecayRate`, `IntensityFromMetrics` (and `IntensityRiseRate` with it), `PeakThreshold`, `RelaxThreshold`, `MinRelaxDuration`, `MaxPeakDuration` | They decide how long each state lasts, and with it whether the fatigue rises or falls. |
| `CombatHoldSeconds`, when it is over 0 | The intensity does not decay during a fight, so the states last longer. |
| `UseExperienceModel`; with it `MeasuredWeight`, `UseSkillEstimate`, `PeakFrustrationLimit`, `RelaxFrustrationThreshold`, `RelaxExitFrustration` | With the model the stress follows the challenge gap, and the frustration moves the states, whatever `DdaScoreSource` says. |
| The type of a [custom Director](CustomDirector.md), and its `LearningFingerprint`; `UseEmotions` and `UsePlayerProfile` | It works in its own way. The standard Director adds nothing. |

We changed most of them one at a time in a made-up world. The same rule, always in Build at the draw, acted 5 times in a window in the starting game, 22 with `MinRelaxDuration` three times as long
(effect 0.008 and 0.029), 23 with a triple `IntensityDecayRate` and 30 with `IntensityFromMetrics` off. In a second starting game it went from 28 to 1 with a double `StressRiseRate`. `PeakThreshold` made no
visible difference, `MeasuredWeight` a small one, and the frustration limits could not be tried there: they are in because they work through the same stress, fatigue and states.

| Left out | Why |
| --- | --- |
| `DirectorInfluence`, `InvertPacingBlend` | They do not touch how the Director applies a rule: they move the score of the **DDA**, for every rule. In the simulations they changed a little how often the rule acted, and not its effect beyond the noise. **They do decide when a DDA rule fires**: after a large change, [start again](#after-a-large-change-of-directorinfluence-or-invertpacingblend). |
| `FrustrationRiseRate`, `FrustrationRecoveryRate`, `FrustrationPerFailure`, `FrustrationPerSuccess`, `FrustrationPerformanceThreshold`, `DifficultySmoothingSeconds`, `PerformanceSmoothingSeconds`, `SkillScale` and the uncertainties of the skill | They tune how the player is read, not what the Director does. They reach it only through the frustration and the stress, which change from case to case anyway. Not measured. |
| `FlowBandWidth`, `FlowFrustrationLimit`, `EngagementIntensityBonus`, `EngagementResponseRate` | They make the engagement and `IsInFlowState`, which no threshold or state of the Director reads. |
| `SpawnFrustrationLimit` | Only for the encounters. |
| `Emotion` of an exception | The Director reads that of the rule. |
| `DebugMode` | Only writes in the log. |

Three things no fingerprint can see:

* **The frame rate**, when `DirectorUpdateInterval` is 0: the Director then applies its rules once per frame, so at 120 fps they can act twice as often as at 60. **This is about the game too, not only the measures**:
  with the same settings, who plays at 120 fps can get more interventions than who plays at 60. Choose the interval **before** collecting data with the holdouts: changing it later discards
  the cases of the rules of `Type` = `All`. It is in the OIDDA config; the `UpdateInterval` of `OIDDASettings` is for the DDA. Both start from 1 second, and changing one does not change the other. Fewer evaluations mean fewer
  interventions, so try the game again after setting it. **The default was 0 before**: a config saved with that 0 goes on at every frame, and one saved without the setting now takes 1.
* The calls to `AddDirectorIntensity` in the code of your game.
* Settings changed while the level runs: they are read when it starts.

### After a large change of DirectorInfluence or InvertPacingBlend

No fingerprint sees it, for any rule. Call `ClearLearningState()`, then `ExportLearningState()`, and overwrite the save of the game with the result: otherwise the next import brings the old cases back.
**This forgets the holdouts of every rule, and also the skill, the adaptive learning, the play style and the experience model**: OIDDA starts to know the player from zero.

**A save that is damaged, incomplete or of another version** is refused as a whole: a warning, and OIDDA starts from zero. It never throws.

## Putting sessions together

The cases of one session look like each other: same day, same mood, same part of the game. Ten cases of one session say less than ten cases of ten sessions, and an error that
takes them all as independent is too small. So the **session** is the unit of the error.

```
age weight        a(s)  = 0.5 ^ (days / SessionHalfLifeDays)
weight of a case  w     = a / (1 - p) if applied,  a / p if held out          p: probability of a holdout in that session
effect            E     = M_app - M_held                                      weighted means over all the sessions
pull of a session u(s)  = w_app n_app (m_app - M_app) / N_app  -  w_held n_held (m_held - M_held) / N_held
error between     B^2   = S / (S - 1) x sum of u(s)^2                         S sessions
error if independent I^2 = var_app / n'_app + var_held / n'_held              n' = (sum w)^2 / (sum w^2)
standard error          = the larger of I and B
```

* `u(s)` says how much one session moves the effect away from the common one. If the sessions agree the pulls are small; if they do not, the error grows, however many cases each has.
* With few sessions `B` is unreliable, and usually too small. That is why the error is never under `I`. With one session only `I` exists.
* The weight by `p` matters only if you change `HoldoutProbability` between versions: without it, sessions with more holdouts would count more in one group than in the other.
* Rules that acted with very different strengths are never put together: each class of strength is a group of its own.
* An effect needs `MinHoldoutCases` in each group **after the age weight**: eight cases one half-life old count as four.
* `HoldoutEffect.SessionCount` says how many sessions an effect comes from.

| Field | Default | Meaning |
| --- | --- | --- |
| `LearningSettings.SessionHalfLifeDays` | 30 | Days of real time after which the cases of a session count half. 0: never. |
| `LearningSettings.MaxSavedSessions` | 20 | Most sessions kept. The oldest are dropped. |
| `ExperienceSettings.SkillUncertaintyGrowthPerDay` | 5 | Uncertainty of the skill gained in one day away, in points. 0: a break changes nothing. |

The defaults are chosen by hand, not measured on players.

## What the simulations say

From `Tests/PEM`, `StateTests.cs`. **They are simulations, not evidence on players.**

One rule in a made-up world, 30 players, sessions of 30 minutes, probability 0.5, true effect 0.086:

| | Sufficient | Mean error | Standard error |
| --- | --- | --- | --- |
| One session | 22 of 30 | 0.0091 | 0.0130 |
| Six sessions | 30 of 30 | 0.0038 | 0.0057 |

How often the truth is within two standard errors (it should be about 95%), when the effect of a rule changes from one session to the next:

| Sessions | This method | Cases taken as independent |
| --- | --- | --- |
| 2 | **76%** | 54% |
| 3 | **81%** | 55% |
| 5 | 89% | 60% |
| 10 | 93% | 63% |
| 20 | 94% | 60% |

When the effect is the same in every session it is 96-97%, whatever their number.

The skill after six sessions of 15 attempts, one day apart: 4.0 points of mean error when it is saved, 7.1 when each session starts over.

## Limits

* **With fewer than about five sessions the error is still too small** if your rule works differently from day to day (first rows of the table). Do not trust an effect just over two standard errors there.
* With the default probability (0.1) enough holdouts take about three hours of play, over all the sessions. See [the holdouts](AdaptiveLearning.md#limits).
* The effect is about this player. It says nothing about the others.
* Any change to a metric or a threshold starts every rule from zero. Settle the config first, then collect.
* The clock is that of the device: a player who moves it forward makes the old data fade.
* Without a secret the text is plain: a player can edit it, and what can be read but was invented is believed. See [Encryption](#encryption).
