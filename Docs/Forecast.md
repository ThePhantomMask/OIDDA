# Combat hold and forecast

Two options that come from published work on other systems. Both are **off by default**: with them off nothing runs and nothing changes.
They were tested on simulations, not on players. The sources are in [REFERENCES.md](../REFERENCES.md).

## Combat hold: no decay during a fight

The intensity of the Director goes down with time, also in the middle of a fight. In Left 4 Dead it does not, while the enemies are engaging the player.

1. In the `OIDDAManager`, in **Director**, set `CombatHoldSeconds` over 0 (for example 3).
2. Call `ReportCombat` while the fight goes on: at each hit given or taken, or at every frame in which an enemy has a target.

```csharp
ORS.Instance.ReportCombat();
```

There is no end to report: the hold ends by itself `CombatHoldSeconds` after the last call, so a fight that stops in an unexpected way cannot block the pacing.

* The hold stops only the decay. `AddDirectorIntensity` and `IntensityFromMetrics` work as before, so in a long fight the intensity tends to rise: you may need smaller amounts, or a higher `PeakThreshold`.
* `Peak` still ends after `MaxPeakDuration`. `Fade` waits for the intensity to go down, so **it lasts until the fight is over**: the rest does not start while the player is still fighting.
* A [custom Director](CustomDirector.md) can read `InCombat` and override `ReportCombat`.

## Forecast: will it run out soon?

A metric on the health says how much is left now. A forecast says how likely it is to **run out within the next seconds**, if the player goes on losing it as now: 40 health is
plenty in a quiet moment, and very little under fire.

In the OIDDA config, group **Forecast**, turn `UseForecast` on and add an entry to `Forecasts` for each resource:

| Setting | Default | |
| --- | --- | --- |
| `VariableName` | | The resource: health, ammo, anything that goes down when it is lost or spent. |
| `EmptyLevel` | 0 | It has run out at this level. |
| `HorizonSeconds` | 10 | How far ahead to look. |
| `HalfLifeSeconds` | 20 | After this time a past loss counts half. Shorter follows the action sooner, and is less steady. |
| `MinObservedSeconds` | 10 | Time to watch before giving a forecast. |
| `OutputVariable` | | Optional: a **Float** variable of the `GameplayGlobals` where OIDDA writes the risk. |

The risk goes from 0 to 1. Read it from the code:

```csharp
if (ORS.Instance.TryGetShortfallRisk("Health", out float risk) && risk > 0.7f)
    DropMedkit();       // false while the risk is not known
```

### In the rules

Give the forecast an `OutputVariable` (for example `HealthRisk`) and use that name in the **condition** of a rule, DDA or Director: `HealthRisk` `Greater` `0.6`.
To act **before** the score says that the game is too difficult, turn on `IgnoreScoreFilter` in that rule.

Prefer a condition to a metric. While the risk is not known the variable is 0, and a metric would read it, like any low risk, as "the game is easy".

### How it works

OIDDA adds up what is lost in each second and keeps its mean `m` and variance `v`, which fade with the half-life. Over `n` seconds the losses are taken as a normal distribution with mean `n m` and
variance `n v`; the risk is the probability that they reach what is left.

* What the player **finds** raises the level, but is not forecast.
* A resource that is empty and was never used has a risk of 0: nobody is asking for it.
* **Any** decrease is a loss: also a rule that lowers the variable, a sale, or a change of weapon if the variable is the ammo of the weapon in hand. Use the total ammo there.
* It takes the seconds as independent and the near future as like the recent past. A single hit that takes nearly all the health cannot be foreseen. In a simulation with random hits the mean forecast was within 0.08 of
  how often the resource really ran out.
* Each level starts from zero.

## Play segments: start from the past fights

When a fight starts, the forecast still remembers the quiet minute before it, and for several seconds the risk is too low. With `UseSegmentHistory` (group **Forecast**, **off** by default) OIDDA keeps a
summary of the past fights of the level, and each new one starts from it.

A **play segment** is a fight or an attempt. It is not an *episode* of `UseEpisodes`, which groups the decisions of the [adaptive learning](AdaptiveLearning.md).

| Setting | Default | |
| --- | --- | --- |
| `UseSegmentHistory` | off | It needs `UseForecast`. |
| `SegmentHistorySize` | 10 | How many past segments to keep (1-100), for each resource. |
| `SegmentPriorSeconds` | 10 | How many seconds watched the history is worth at the start of a segment (at least 1). |
| `SegmentMaxSeconds` | 600 | A segment still open after this time is closed and not kept. Set it over your longest fight. 0: never. |

Mark the segments with the same calls as the [skill estimate](SkillEstimate.md), which can stay off:

```csharp
ORS.Instance.BeginAttempt("warehouse_fight");
ORS.Instance.EndAttempt("warehouse_fight", playerWon);
```

* There is one segment at a time, from the first attempt opened to the last one closed. Attempts inside another are **one** segment: if an attempt lasts as long as the level, the fights in it have no history.
* **Always close an attempt**, with `EndAttempt` or `CancelAttempt`. While one is left open no other fight starts from the history.
  After `SegmentMaxSeconds` OIDDA closes the segment by itself and does not keep it, since most of it was not a fight; the next `BeginAttempt` starts from the history again. With `DebugMode` a warning names
  the attempts that were open. Only the forecast does this: the skill estimate still waits for their `EndAttempt`, because nobody knows how they ended.
* `CancelAttempt` drops the segment when it closes it. So does starting again the only attempt that is open.
* `ReportCombat` is not used: it has no end, and the seconds of the hold would count as seconds without losses. Nor is `ReportAttempt`, which has no start.
* The history is the same for every `challengeId`: a boss and a small fight are mixed.
* It is not saved. The first segment of a level has no history, and its forecast is the same as with the option off.

### How it works

For each segment and resource OIDDA keeps the seconds watched, and the mean and the variance of what was lost in each second, the seconds without losses too. The seconds in which the resource has no value do not count.

* The summary is a weighted mean. A segment counts half as much as the one three segments later, and one shorter than `MinObservedSeconds` counts less, in proportion. Its variance has also the difference between the segments.
* At the start of a segment the summary takes the place of the mean and the variance of the forecast. After `n` seconds it still counts `K / (K + n)`, with `K` = `SegmentPriorSeconds` (never more than the seconds in the
  history); later it fades with the half-life. `TryGetShortfallRisk` knows the risk at once, if the resource has a value.
* While the whole history is shorter than `MinObservedSeconds` it is not used.

### When it helps, and when it does not

A simulation: fights of 30 s with hits at random, 30 s of rest between them, 1500 games of 12 fights. The table has the mean distance between the forecast and the real risk, **without > with** the history. Lower is better.

| Player | At the start | After 5 s | After 10 s | After 20 s |
| --- | --- | --- | --- | --- |
| The same player | 0.17 > 0.04 | 0.15 > 0.06 | 0.13 > 0.06 | 0.10 > 0.06 |
| Gets better slowly | 0.16 > 0.08 | 0.14 > 0.07 | 0.12 > 0.07 | 0.09 > 0.06 |
| Suddenly much better, the next 3 fights | 0.05 > 0.27 | 0.04 > 0.18 | 0.04 > 0.13 | 0.04 > 0.09 |
| Suddenly much worse, the next 3 fights | 0.31 > 0.28 | 0.28 > 0.19 | 0.24 > 0.15 | 0.18 > 0.10 |
| Easy and hard fights in turn | 0.22 > 0.22 | 0.20 > 0.15 | 0.17 > 0.12 | 0.13 > 0.08 |
| ... the easy ones (the last) | 0.06 > 0.20 | 0.06 > 0.13 | 0.05 > 0.09 | 0.04 > 0.06 |
| ... the hard ones (the last) | 0.35 > 0.22 | 0.32 > 0.15 | 0.28 > 0.12 | 0.21 > 0.09 |
| Rare, heavy hits | 0.13 > 0.10 | 0.12 > 0.13 | 0.12 > 0.14 | 0.12 > 0.13 |
| The same player, no rest between the fights | 0.07 > 0.04 | 0.09 > 0.06 | 0.08 > 0.06 | 0.07 > 0.06 |

**It makes the forecast worse** when the past fights were not like this one: a player who suddenly gets much better, or an easy fight after hard ones, is believed in danger for the first seconds.
With rare and heavy hits it helps only at the start. If your fights are very different from each other, or the player gets new equipment often, use a lower `SegmentPriorSeconds` or leave it off.

The Brier score, against what then happened, gives the same picture with one exception: with easy and hard fights in turn it is a little better with the history also at the start.
The tests print both (`SegmentSimulation` in `Tests/PEM/ForecastTests.cs`).

## Several players

See [Multiplayer.md](Multiplayer.md). Each player has their own fights and their own forecasts, with the same settings:

```csharp
ORS.Instance.ReportCombat(playerId);
bool known = ORS.Instance.TryGetShortfallRisk(playerId, "Health", out float risk);

ORS.Instance.BeginAttempt(playerId, "warehouse_fight");          // play segments, with UseSegmentHistory
ORS.Instance.EndAttempt(playerId, "warehouse_fight", playerWon);
```

* The `OutputVariable` is written among the values of each player, so a rule of the config reads the risk of its own player.
* **Group, combat**: the intensity of the group follows the players, so it is held with theirs. The extra intensity of the group itself (`AddGroupIntensity`) is held too, while any of its players is in combat,
  if `CombatHoldSeconds` is over 0 also in the `GroupDirector`. That time is added after the hold of the player: a small value is enough, for example 0.5.
* **Group, forecast**: with `UseForecast` on, the group publishes `Group.Risk.` followed by the name of the resource (for example `Group.Risk.Health`): the **highest** risk of its players, 0 while it is not known for any of them.
  The group rules and those of the players can use it in their conditions: when one player is about to die, the whole group can get some help. From the code: `OIDDAGroup.TryGetShortfallRisk`.
* Players in the warm-up or left out of the group do not count in either.
* **Play segments**: each player has their own history and their own open attempts, so the same id can be open for several players. In a fight of the whole team call `BeginAttempt` and `EndAttempt` **for each player
  in it**: one who joins later has their own start, and one who dies can end before the others. The group has no history of its own: when a player starts from theirs, `Group.Risk.` follows at its next evaluation.
* **Network**: both run on the server. The known risks are sent to the clients with the rest of the state, so on a client `TryGetShortfallRisk` gives the last one received: for its own player, for the others it receives
  (`ReplicateStateToAll`), and for a group with `TryGetGroupState(out var state)` and `state.TryGetShortfallRisk("Health", out var risk)`. `ReportCombat`, `BeginAttempt` and `EndAttempt` are ignored on a client, with a warning: call them on the server.
* A player who disconnects and comes back finds the forecast as it was, with the past segments; the time away does not count. An attempt that was open is still open, and while the player is away it cannot be closed:
  close it when they come back, or `SegmentMaxSeconds` does. When a saved profile is restored the forecast starts again, without past segments, because the values that change then are not losses.

## Saved learning

`CombatHoldSeconds`, when it is on, counts like the other settings of the Director. The settings of a forecast count for the rules that read its `OutputVariable`, in a condition or through a metric.
`SegmentHistorySize`, `SegmentPriorSeconds` and `SegmentMaxSeconds` count with them while `UseSegmentHistory` is on, and so does turning it on or off.
Changing them discards the saved holdouts of those rules. See [SavedLearning.md](SavedLearning.md).
