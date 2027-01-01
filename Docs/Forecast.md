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

## Several players

See [Multiplayer.md](Multiplayer.md). Each player has their own fights and their own forecasts, with the same settings:

```csharp
ORS.Instance.ReportCombat(playerId);
bool known = ORS.Instance.TryGetShortfallRisk(playerId, "Health", out float risk);
```

* The `OutputVariable` is written among the values of each player, so a rule of the config reads the risk of its own player.
* **Group, combat**: the intensity of the group follows the players, so it is held with theirs. The extra intensity of the group itself (`AddGroupIntensity`) is held too, while any of its players is in combat,
  if `CombatHoldSeconds` is over 0 also in the `GroupDirector`. That time is added after the hold of the player: a small value is enough, for example 0.5.
* **Group, forecast**: with `UseForecast` on, the group publishes `Group.Risk.` followed by the name of the resource (for example `Group.Risk.Health`): the **highest** risk of its players, 0 while it is not known for any of them.
  The group rules and those of the players can use it in their conditions: when one player is about to die, the whole group can get some help. From the code: `OIDDAGroup.TryGetShortfallRisk`.
* Players in the warm-up or left out of the group do not count in either.
* **Network**: both run on the server. The known risks are sent to the clients with the rest of the state, so on a client `TryGetShortfallRisk` gives the last one received: for its own player, for the others it receives
  (`ReplicateStateToAll`), and for a group with `TryGetGroupState(out var state)` and `state.TryGetShortfallRisk("Health", out var risk)`. `ReportCombat` is ignored on a client, with a warning: call it on the server.
* A player who disconnects and comes back finds the forecast as it was. When a saved profile is restored it starts again, because the values that change then are not losses.

## Saved learning

`CombatHoldSeconds`, when it is on, counts like the other settings of the Director. The settings of a forecast count for the rules that read its `OutputVariable`, in a condition or through a metric.
Changing them discards the saved holdouts of those rules. See [SavedLearning.md](SavedLearning.md).
