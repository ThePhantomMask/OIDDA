# Player Experience Model

Without it, everything in OIDDA starts from **one number**: the overall score of the metrics (0 = too easy, 1 = too
difficult). That number mixes two different things: how hard the game pushes and how well the player copes. A player who
keeps dying in an easy level and a player who masters a hard one can give the same score.

The Player Experience Model (PEM) keeps **six separate dimensions**, each 0-100 with a **confidence** 0-1 (how much it
is measured rather than guessed), so the Director and the DDA no longer depend on one aggregate score. It is **off by
default**: with it off nothing runs and nothing changes.

| Dimension | Meaning |
| --- | --- |
| `Difficulty` | How hard the game pushes, whatever the player does (enemies, damage, spawn rate). |
| `Performance` | How well the player does (accuracy, health kept, time). 100 = very well. |
| `Stress` | Short-term tension. |
| `Engagement` | Involvement: high in flow, low when bored. |
| `Fatigue` | Accumulated tiredness. |
| `Frustration` | Negative feeling that builds up with failure: rises slowly and falls slowly. |

One more value is derived: the **challenge gap** `G = Difficulty - Performance` (-100..100). Over 0 the game asks more
than the player gives. It is the heart of the model: what matters is the distance between challenge and skill, not
either one alone.

`Performance` depends on the difficulty too, so it is not the skill of the player. [`UseSkillEstimate`](SkillEstimate.md) (off by default) estimates the skill
from won and lost challenges, and moves the gap toward `Difficulty - Skill` as much as the estimate can be trusted.

## Turning it on

In the OIDDA config asset, group **Experience**:

| Field | Default | Meaning |
| --- | --- | --- |
| `UseExperienceModel` | off | Master switch. Off: nothing runs and nothing changes. |
| `ExperienceSettings` | see [Settings](#settings-experiencesettings) | Rates, thresholds and weights. |

The model works without the Director too: Difficulty, Performance and Frustration do not need it. Stress, Fatigue and
Engagement are then only what your metrics measure (confidence 0 without metrics). Everything the model changes in the
Director needs the Director on.

## Telling OIDDA what a metric measures

Every metric has two new fields:

| Field | Default | Meaning |
| --- | --- | --- |
| `Dimension` | `Overall` | `Overall`: the metric feeds the overall score, as always. Any other value: the metric measures that dimension of the model. |
| `CountInOverallScore` | off | Shown for model metrics only: also count the metric in the overall score. |

Older configs have every metric `Overall`, so their overall score does not change. A metric of a dimension stays out of
the overall score unless `CountInOverallScore` is on.

The metric is normalised as usual (`ThresholdMin`, `ThresholdMax`, `InverseLogic`) and read as 0-1, then as 0-100. For
**Performance, 1 must mean the player does very well**: use `InverseLogic` where a high value is bad (deaths, damage
taken).

Examples:

| Variable | Dimension | Range | InverseLogic |
| --- | --- | --- | --- |
| `EnemiesAlive` | Difficulty | 0 - 10 | no |
| `EnemyDamageMultiplier` | Difficulty | 0.5 - 3 | no |
| `HealthPercent` | Performance | 0 - 100 | no |
| `DeathsPerMinute` | Performance | 0 - 2 | yes |
| `ActionsPerMinute` | Engagement | 0 - 120 | no |
| `RetriesOnThisCheckpoint` | Frustration | 0 - 5 | no |

## How each dimension is made

A dimension can be **measured** (metrics with that `Dimension`), **estimated**, or both.

| Dimension | Measured | Estimated (when there is no metric, or together with it) |
| --- | --- | --- |
| Difficulty | its metrics, smoothed | never: 50 with confidence 0 |
| Performance | its metrics, smoothed | `100 x (1 - overall score)` |
| Stress | its metrics | the Director stress |
| Engagement | its metrics | the Director engagement |
| Fatigue | its metrics | the Director fatigue |
| Frustration | its metrics | its own integrator (below) |

**Measured value**: weighted mean of the metrics of the dimension that have a value. A missing variable or a `null`
value is **no data**, not 0.

**Confidence** follows one criterion:

* a measurement is worth the share of its metric weight that has a value (two metrics of weight 1 and 3, only the first
  with a value: 0.25);
* an estimate is a model, not a measurement: it is worth **at most 0.5**, times the confidence of the data it comes
  from. Performance from the score: `0.5 x` the share of the overall-score weight that has a value. The Director's
  Stress, Fatigue and Engagement: 0.5. Frustration: `0.5 x` the Performance confidence, or 0.5 once the game reported
  failures or successes (they are facts);
* measured and estimated together: each side counts `MeasuredWeight` (or `1 - MeasuredWeight`) **times its
  confidence**, and the confidence of the result is the mean of the two confidences with the same weights (never above
  the better one);
* nothing available: neutral value (50 for Difficulty and Performance, 0 for the others), confidence 0.

**Smoothing**: Difficulty and Performance measurements go through an exponential moving average,
`alpha = 1 - e^(-dt / seconds)` (`DifficultySmoothingSeconds` 2, `PerformanceSmoothingSeconds` 5). After a gap
without data the average starts again from the new reading.

**Frustration** integrates, per second:

```
dFr/dt = FrustrationRiseRate x max(0, (T - P) / T) - FrustrationRecoveryRate x R
         T = FrustrationPerformanceThreshold (40), P = Performance
         R = 1 while P > T, 0.3 otherwise (also while P is unknown)
```

then adds `FrustrationPerFailure` (8) for each `ReportFailure` and removes `FrustrationPerSuccess` (5) for each
`ReportSuccess` since the last update. With the defaults, frustration rises while P is under 35.5 and falls otherwise.

Every rate and smoothing uses the real elapsed time, so the results do not depend on the frame rate or on
`UpdateInterval` (default 0.1 s: the game variables are read once per update, since they can be a copy).

## Reporting failures and successes

Some failures are events, not variables: a death, a retry, a lost fight. Tell the model:

```csharp
ORS.Instance.ReportFailure("player died");     // +8 frustration at the next update
ORS.Instance.ReportSuccess("checkpoint");      // -5 frustration at the next update
```

Every call counts, also several in the same frame. With the model off (or without a manager) the calls do nothing.

## Reading it from code

On `OIDDAManager`, and the same on the `ORS` (without a manager the ORS returns the default snapshot and 0):

```csharp
PlayerExperience e = ORS.Instance.Experience;   // e.IsActive is false with the model off
float frustration  = e.Frustration;             // 0-100
float trust        = e.FrustrationConfidence;   // 0-1
float gap          = e.ChallengeGap;            // Difficulty - Performance, -100..100

float performance  = ORS.Instance.GetExperience(ExperienceDimension.Performance);
float measured     = ORS.Instance.GetExperienceConfidence(ExperienceDimension.Performance);
```

`DirectorStatistics` also carries `FrustrationLevel` and `ChallengeGap`, and with `DebugMode` the Director line of the
log ends with `| Frustration: … | Gap: …` (only with the model on).

## What it changes in the Director

Only with the model on and after its first update (before that the Director runs as without it).

**Stress.** The stress no longer rises with the overall score but with the gap:

```
load = clamp(G / 50, -1, 1)
```

With neither Difficulty nor Performance measured, `G = 50 - 100 x (1 - score)`, so the load is exactly the old one,
`(score - 0.5) x 2`: the stress is the same, bit for bit. `StressRiseRate` and `StressDecayRate` are unchanged.

**Engagement** follows the flow:

```
flow   = clamp(1 - |G| / FlowBandWidth, 0, 1)
target = 100 x flow x (1 - 0.5 x Frustration / 100), + EngagementIntensityBonus while the intensity is over 70, clamped to 0-100
```

and moves toward the target with `1 - e^(-dt x EngagementResponseRate)`.

**The level of the game (optional, off by default).** The flow above reads only the difference: a beginner in a very easy level (10 against 10) is as much in flow as an
expert in a very hard one (90 against 90). `FlowLevelWeight` over 0 lowers it when challenge and skill are **both low**:

```
L    = (Difficulty + skill) / 2                                  the same skill the gap was made with
low  = max(0, 1 - L / FlowLevelReference)
flow = flow x (1 - FlowLevelWeight x SkillConfidence x low)
```

* It needs `UseSkillEstimate`, reported attempts and a measured Difficulty. Without them nothing changes: a low performance is not a low skill.
* With weight 0.5, no frustration and a skill known for certain, the engagement goes to 88 at 38/38, 70 at 20/20 (no longer in flow) and 60 at 10/10, instead of 100. **A real estimate is never
  certain**: with the confidence of 0.77 reached in the tests, 20/20 goes to 77 and is still in flow. Raise the weight for a stronger effect.
* The DDA hardly notices: in the tests the adjustment need moved by 0.005 at most, only when the game was both low and too easy. It never pushes the challenge over the skill.
* **A beginner is then seldom fully in flow**, even when enjoying the game. "Low" also depends on how you set the Difficulty metrics. That is why it is off.
* The idea has some support in studies ([sources](../REFERENCES.md)); the formula and its numbers are chosen by hand, and were tried only on simulations.

**Transitions.** Safety comes before pacing preferences:

| State | With the model |
| --- | --- |
| Build | Frustration over `RelaxFrustrationThreshold` (70) -> Relax, before anything else. Peak only while Frustration is under `PeakFrustrationLimit` (60). Then fatigue, as before. |
| Relax | Normal exit (as before: `MinRelaxDuration`, fatigue and stress under 30) also needs Frustration under `RelaxExitFrustration` (40). The exit after `2 x MinRelaxDuration` needs Frustration under `PeakFrustrationLimit` (60). |
| Peak, Fade | Unchanged. |

**Safety lock of Relax.** Relax has **no time limit** with the model: it lasts while the frustration stays at or over 60,
so a frustrated player is never sent back to Build only to come straight back. Without new failure the frustration
recovers by itself (at least 0.45 per second; 1.5 once the performance is over 40), and Relax ends. Relax **can last
indefinitely** while failure keeps coming faster than that recovery. With the default settings:

* measured performance under 35.5;
* `ReportFailure` more often than every 17.8 s with the performance unknown;
* a measured Frustration metric that stays high;
* `FrustrationRecoveryRate = 0`, which makes it **permanent**: without recovery the frustration only falls through
  `ReportSuccess` (or a Frustration metric).

**Encounters.** `ShouldSpawnEncounter` is also false while Frustration is over `SpawnFrustrationLimit` (85).

**Flow.** `IsInFlowState` (and `DirectorStatistics.IsInFlowState`) uses the PEM definition: engagement over 70,
Frustration under `FlowFrustrationLimit` (50) and `|G|` under `FlowBandWidth`. Stress and fatigue no longer count here.
With the model off it is the old definition: engagement over 70, stress under 70, fatigue under 60.

`UpdateIntensityFromScore` (`IntensityFromMetrics`) still uses the overall score: the intensity is how much the game
pushes, not how the player copes. With neither Difficulty nor Performance measured its load and the stress load are the same number.

## What it changes in the DDA

With `DdaScoreSource = Model` (default) the DDA rules read the **adjustment need N** instead of the overall score, with the
same convention: 0 = make it harder, 1 = make it easier. The Director influence and the dynamic cooldown work on N as
they worked on the score.

```
N_model  = 0.5 + 0.5 x clamp( GapWeight x clamp(G / 50, -1, 1)
                            + FrustrationWeight x Frustration / 100
                            + StressWeight x max(0, Stress - 70) / 30
                            - BoredomWeight x Boredom, -1, 1)
Boredom  = max(0, -G / 100) x (1 - Engagement / 100)
N        = lerp(overall score, N_model, C)
```

`C` is the confidence of the terms, averaged with their weights: the gap has the Performance confidence (the lower of
Difficulty and Performance once Difficulty is measured), Frustration and Stress their own, Boredom the lower of the gap and
Engagement. **Uncertain data pull N back toward the overall score**; with all weights 0, N is the score.

With nothing measured, no frustration, stress under 70 and a score of at least 0.5, N is the overall score. Under 0.5 the
boredom term pulls N a little lower (harder sooner) when the player seems bored.

Examples. The overall score is what two metrics of the same weight (enemies alive, health lost) give when both are
`Overall`; N is what the model gives with every dimension measured (C = 1), stress under 70 and the default weights:

| Situation | D | P | Fr | E | Overall score | N |
| --- | :-: | :-: | :-: | :-: | :-: | :-: |
| Easy level, the player keeps dying | 20 | 20 | 90 | 40 | 0.50: nothing | 0.725: easier, and the Director goes to Relax |
| Hard level, the player copes | 90 | 85 | 10 | 75 | 0.525: nothing | 0.575: nothing, the player is in flow |
| Easy level, the player dominates, bored | 20 | 90 | 0 | 30 | 0.15: harder | 0.00: harder |

`DdaScoreSource = Overall` keeps the overall score for the DDA while the model still drives the Director.

## Experience conditions in rules

A condition (`RuleCondition` of a rule or a rule exception, DDA or Director alike) has a list **`ExperienceClauses`** next
to `Clauses` and `StyleClauses`, combined by the same `RequireAll` (AND / OR).

| Field | Default | Meaning |
| --- | --- | --- |
| `Dimension` | Frustration | The dimension to ask about. |
| `Mode` | AtLeast | `AtLeast` / `AtMost`: compare the dimension with `Value`. |
| `Value` | 50 | 0-100. |
| `MinConfidence` | 0.5 | The clause is false while the confidence of the dimension is under this. An estimate is worth at most 0.5. |
| `FuzzyMargin` | 0 | Only with [`UseFuzzyLogic`](FuzzyLogic.md), and only for the DDA: points on each side of `Value` over which the clause goes from not met to met. `MinConfidence` stays a sharp limit. |

What is not known never matches: a clause is false while the model is off or has no snapshot yet, for `Overall`, while
the dimension has no data (confidence 0) and while its confidence is under `MinConfidence`. A condition with no clauses
at all is still true. With `UseExperienceModel` off, OIDDA logs one warning if the config has experience clauses.

Example: "Frustration at least 70 **and** Performance at most 30" on a rule that lowers `EnemyDamage`.

## Learning and profiling

**Learning.** Every `DecisionRecord` also stores `HasModelScore` (the DDA read N), `ModelScore` (N before the Director
influence; equal to `BaseScore` otherwise) and `Experience` (the snapshot at the decision). Verdicts are still judged on
the overall score, and the situations of the learner (rule, direction, Director state) are unchanged.

**Profiling.** With `UseDirectorSignalsForStruggling` and the model on, Struggling reads Performance (`100 - P`, weight
`PerformanceSignalWeight` 0.4) and Frustration (weight `FrustrationSignalWeight` 0.4) **instead of** the overall score
(the estimated Performance already comes from it), plus the Director stress and fatigue as before.

## Settings (`ExperienceSettings`)

| Field | Default | Meaning |
| --- | --- | --- |
| `UpdateInterval` | 0.1 | Seconds between model updates (0 = every frame). Results do not depend on it. |
| `MeasuredWeight` | 0.7 | Share of a measurement against its estimate when both exist (times their confidence). |
| `DifficultySmoothingSeconds` | 2 | Smoothing of the measured Difficulty (0 = none). |
| `PerformanceSmoothingSeconds` | 5 | Smoothing of the measured Performance (0 = none). |
| `FrustrationPerformanceThreshold` | 40 | Performance under which frustration builds up. |
| `FrustrationRiseRate` | 4 | Frustration per second at performance 0. |
| `FrustrationRecoveryRate` | 1.5 | Recovery per second over the threshold (30% of it otherwise). 0 can make the Relax lock permanent. |
| `FrustrationPerFailure` | 8 | Added by each `ReportFailure`. |
| `FrustrationPerSuccess` | 5 | Removed by each `ReportSuccess`. |
| `FlowBandWidth` | 40 | Gap at which the flow (and the engagement target) drops to 0; `IsInFlowState` needs the gap within it. |
| `FlowLevelWeight` | 0 | How much the flow drops when challenge and skill are both low. 0: only the gap counts. |
| `FlowLevelReference` | 50 | Mean of challenge and skill under which it starts to drop. |
| `FlowFrustrationLimit` | 50 | `IsInFlowState` needs the frustration under this. |
| `EngagementIntensityBonus` | 15 | Added to the engagement target while the intensity is over 70. |
| `EngagementResponseRate` | 1 | Speed of the engagement toward its target, per second. |
| `PeakFrustrationLimit` | 60 | Build goes to Peak only under this; also the limit of the timed exit from Relax. |
| `RelaxFrustrationThreshold` | 70 | Over this, Build goes to Relax first. |
| `RelaxExitFrustration` | 40 | The normal exit from Relax needs the frustration under this. |
| `SpawnFrustrationLimit` | 85 | No new encounters over this. |
| `DdaScoreSource` | Model | `Model`: the DDA reads N. `Overall`: the overall score. |
| `GapWeight` | 1 | Weight of the gap in N. |
| `FrustrationWeight` | 0.5 | Weight of the frustration in N. |
| `StressWeight` | 0.25 | Weight of the stress over 70 in N. |
| `BoredomWeight` | 0.5 | Weight of the boredom in N. |

## Several players (multiplayer)

Every player has **its own model**, kept in the player's context next to its Director, profiler and learning. The config is
shared, the state is not: one player's failures, frustration and Relax do not touch the others.

* **Clock.** The model of a player runs on that player's own time. A parked player (`ParkPlayer`) keeps its model as it was,
  without recovering, and goes on from there when it is resumed.
* **ORS.** The members without a player act on the local (default) player. The same members take the player id first:

```csharp
ORS.Instance.ReportFailure(playerId, "player died");
ORS.Instance.ReportSuccess(playerId, "checkpoint");
float frustration = ORS.Instance.GetExperience(playerId, ExperienceDimension.Frustration);
float trust       = ORS.Instance.GetExperienceConfidence(playerId, ExperienceDimension.Frustration);
if (ORS.Instance.TryGetExperience(playerId, out PlayerExperience e)) { /* e.ChallengeGap ... */ }
```

  With a player that is not registered, `TryGetExperience` is false, the reads give 0 and the reports are ignored.
  `OIDDAContext` has the same members (`Experience`, `GetExperience`, `ReportFailure`...).
* **Remote client.** The model runs where OIDDA runs, on the server. On a remote client the reads give the defaults and
  `ReportFailure` / `ReportSuccess` are ignored, with one warning: report failures and successes on the server, where the
  game decides them. Every state message carries `HasExperience`, `Frustration` and `ChallengeGap` of each snapshot
  (`OIDDAStateSnapshot`): a client reads them with `ORS.TryGetPlayerState` and `ORS.TryGetGroupState` (see "State format" in
  [Multiplayer.md](Multiplayer.md)).
* **Group.** The group Director has no model: it paces as before, from the aggregated state of the players (whose stress and
  engagement already come from their own model). With `UseGroupFrustration` on in the group config it also follows the
  **highest** frustration of its players (Relax, Peak and encounters, with the thresholds of these settings), published as
  `Group.Frustration`: see "Group frustration" in [Multiplayer.md](Multiplayer.md). Experience clauses in the `GroupRules`
  are never met; OIDDA logs one warning.
* **Reset and profiles.** A reset or a new config starts every player's model again. The model is not saved in a player's profile.

## Compatibility

* With `UseExperienceModel` off the game is exactly as before: the tests compare a scripted game, metric by metric and
  log line by log line, with the version before the model.
* No public API was removed. `DecisionRecord`, `ProfileSignals` and `DifficultyContext` keep their constructors.
* `MetricsAggregator.HasOverallData` treats a `null` value as no data; the learning and the profiler keep their old check
  with the model off. The overall score still counts a `null` value as "difficult", as before.
* Changing the config at runtime starts the model again. The six dimensions are not saved between sessions; the estimated skill can be, if the game does it: see
  [Saving what OIDDA has learned](SavedLearning.md).

## Tests

The model is tested without the engine, against a stand-in for the FlaxEngine API: the single-player tests are in `Tests/PEM`
on the single-player branches; on this branch they run in the multiplayer verification kit, together with the tests of the
model per player (ORS overloads, remote client, park and resume, group). They do not replace a check in the editor: the new
fields in the inspector, their saving and a real game session.
