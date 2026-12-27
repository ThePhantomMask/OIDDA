# Player profiling

OIDDA can tell *how* a person plays. It gives every play style a **score** (0-1) and a **confidence** (0-1), both
computed from rules you write over the game variables you already send through the ORS. It is rule-based: no learning,
no hidden data, and it is **off by default**.

Styles are **not mutually exclusive**: a player can be Aggressive 0.8 and Strategic 0.7 at the same time.

| Style | Meaning |
| --- | --- |
| `Aggressive` | Attacks often and takes risks |
| `Defensive` | Avoids fights and protects resources |
| `Speedrunner` | Tries to finish quickly |
| `Strategic` | Plans and optimises actions |
| `Exploratory` | Explores and looks for content |
| `Struggling` | Has trouble getting through the challenges |
| `Adaptive` | Changes strategy with the situation (derived, has no rules) |

## Turning it on

In the OIDDA config asset, group **Profiling**:

| Field | Default | Meaning |
| --- | --- | --- |
| `UseProfiling` | off | Master switch. Off: nothing runs and nothing changes. |
| `ProfileRules` | empty | The evidence (see below). |
| `ProfileSettings` | see below | Timing and thresholds. |

## Rules

A `ProfileRule` reads one game variable, maps it to 0-1 and gives it a weight for one style.

| Field | Meaning |
| --- | --- |
| `Style` | The style the rule gives evidence for. `Adaptive` ignores rules. |
| `VariableName` | The variable to read: the name you pass to `QuickSender` / `SenderValue`. |
| `Mode` | `Value`: the variable as it is. `RatePerMinute`: its change per minute (for counters that only grow). `Ratio`: `VariableName / DenominatorName`. |
| `DenominatorName` | Second variable, only for `Ratio`. A denominator of 0 or less means "no data". |
| `InputMin`, `InputMax` | The reading that maps to 0 and to 1 (clamped). A range of zero or less is a step at `InputMin`. |
| `Invert` | A high reading gives a low contribution (for example seconds per level for a Speedrunner). |
| `Weight` | 0-1. A weight of 0 switches the rule off. |

Readings can be `float`, `int`, `bool` or a vector (its length). Anything else, or a variable that was never sent, means
the rule has **no data**: it is left out, not counted as 0.

`RatePerMinute` measures the counter over `RateWindowSeconds`; until the first window ends the rule has no data. If the
counter goes back (a new level, a new run) the measurement starts again from the new value.

Examples:

| Style | Variable | Mode | Range | Invert |
| --- | --- | --- | --- | --- |
| Aggressive | `Attacks` | RatePerMinute | 0 - 30 | no |
| Defensive | `Dodges` / `Attacks` | Ratio | 0 - 2 | no |
| Speedrunner | `SecondsPerLevel` | Value | 60 - 600 | yes |
| Exploratory | `AreasFound` / `AreasTotal` | Ratio | 0 - 1 | no |

## How the numbers are made

* **Score**: weighted mean of the normalised readings of the style's rules (rules without data are left out), then
  smoothed with a moving average of half-life `HalfLifeSeconds`. The first reading seeds the score; the confidence says
  how much to trust it.
* **Confidence** = `coverage x warm-up x stability`.
  * *coverage*: share of the style's rule weight that has data now;
  * *warm-up*: `min(1, time with data / MinObservationSeconds)`;
  * *stability*: `1 - 2 x` the average distance between the reading and the score (a reading that keeps jumping from 0 to
    1 gives 0).
* **Adaptive**: no rules. It counts how often the leading style changes (the style with the best score among those with
  enough confidence; a new leader must beat the old one by 0.05) inside `AdaptiveWindowSeconds`. `AdaptiveFullSwitches`
  changes give a score of 1. Its confidence grows over one window.
* **Struggling signals** (`UseDirectorSignalsForStruggling`, off): adds the difficulty score of your metrics (weight
  0.4), the Director stress (0.4) and the Director fatigue (0.2) as evidence for Struggling, next to its rules. Without
  the Director, or before any metric has a value, those parts are simply missing and lower the coverage.
  With the [Player Experience Model](ExperienceModel.md) on, Performance (`100 - P`, weight `PerformanceSignalWeight`) and
  Frustration (weight `FrustrationSignalWeight`) take the place of the difficulty score, which the estimated Performance
  already comes from; stress and fatigue stay.

## Settings (`ProfileSettings`)

| Field | Default | Meaning |
| --- | --- | --- |
| `UpdateInterval` | 1 | Seconds between profile updates (0 = every frame). |
| `HalfLifeSeconds` | 120 | Smoothing of the score (0 = none). |
| `RateWindowSeconds` | 10 | Window of the `RatePerMinute` rules. |
| `MinObservationSeconds` | 60 | Time a style needs before its confidence can reach 1. |
| `StyleThreshold` | 0.6 | Score a style needs to count as the player's. |
| `ConfidenceThreshold` | 0.5 | Confidence a style needs to count as the player's. |
| `AdaptiveWindowSeconds` | 300 | Window used to count changes of the leading style. |
| `AdaptiveFullSwitches` | 4 | Changes in the window that give Adaptive a score of 1. |
| `UseDirectorSignalsForStruggling` | off | See above. |
| `PerformanceSignalWeight` | 0.4 | With the Player Experience Model on: weight of the Performance as Struggling evidence. |
| `FrustrationSignalWeight` | 0.4 | With the Player Experience Model on: weight of the Frustration as Struggling evidence. |

## Reading it from code

On `OIDDAManager`, and the same on the `ORS` (the way game code normally talks to OIDDA; without a manager the ORS
returns 0, false and an empty list):

```csharp
float aggressive = manager.GetStyleScore(PlayerStyle.Aggressive);
float trust      = manager.GetStyleConfidence(PlayerStyle.Aggressive);
bool  isIt       = manager.IsStyle(PlayerStyle.Aggressive);      // score and confidence over their thresholds
var   styles     = manager.DominantStyles;                       // best score first; the list is reused, copy it to keep it
manager.OnStyleChanged += (style, active) => { /* a style started or stopped counting */ };
```

`ORS.OnStyleChanged` is the manager's event: subscribe once the scene with the manager has loaded (before that the
subscription is ignored, with a warning), and again if a scene change replaces the manager.

## Using styles in rules

A condition (the `RuleCondition` of a rule or of a rule exception, DDA or Director alike) has a
list **`StyleClauses`** next to its normal `Clauses`. Both lists follow the same `RequireAll` (AND / OR), so a rule can ask
for "Aggressive **and** health below 30", or for "Struggling **or** health below 10".

| Field | Meaning |
| --- | --- |
| `Style` | The style to ask about. |
| `Mode` | `IsStyle`: the style counts as the player's (score and confidence over the thresholds of `ProfileSettings`). `IsNotStyle`: the style is known **not** to count. `ScoreAtLeast` / `ScoreAtMost`: compare the score with `Value`. |
| `Value` | 0-1, for `ScoreAtLeast` and `ScoreAtMost`. |
| `MinConfidence` | Default 0.5. Whatever the mode, the clause is **false** while the confidence of the style is under this. |

What is not known never matches. A clause is false while the style's confidence is under `MinConfidence` (even
`IsNotStyle`: a rule meant "for players who are not Struggling" does not fire in the first seconds, when nobody knows
yet), while profiling is off and when a style has no data. A condition with no clauses at all (neither list) is true, as
before.

Rule exceptions work the same way: an exception whose condition is "Struggling" can swap a rule's values for softer
ones.

The same conditions also have `ExperienceClauses`, on the dimensions of the [Player Experience Model](ExperienceModel.md#experience-conditions-in-rules).

With `UseProfiling` off, style clauses are never met. If the config has any, OIDDA logs one warning when it loads.

`ConditionBase.IsMet(metrics)` (no context) only knows the variable clauses, so style clauses are false there; the rules
use `IsMet(metrics, ctx)`, where the context carries the profile.

**A loop to know about:** with `UseDirectorSignalsForStruggling` on, Struggling depends on the Director stress and
fatigue. A Director rule that depends on Struggling therefore closes a loop (the rule changes the stress, the stress
changes Struggling). It works, but the effect can feed itself, so keep such rules gentle.

Profiling only **reads**: it does not change the difficulty by itself, only the rules you write with style conditions do. With `UseProfiling` off every score is 0 and
`DominantStyles` is empty. Changing the config at runtime restarts what was learned; scores are not saved between
sessions, nor are they in the [saved learning state](SavedLearning.md).
