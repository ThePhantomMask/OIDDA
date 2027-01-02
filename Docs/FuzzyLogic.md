# Fuzzy logic

A condition is normally met or not met: with `Health` `Less` `40`, a rule does nothing at 40.1 and all it can at 39.9. With fuzzy logic, near its threshold a condition is met **in part**, and the DDA rule acts
in proportion. With a margin of 10: nothing at 50, a quarter at 45, half at 40, in full at 30.

It is **off by default**, and it is only for the rules of the **DDA**. Only the code was tested, not its effect on players: nobody has measured that a game is better with it. The sources are in
[REFERENCES.md](../REFERENCES.md).

## Turning it on

1. In the OIDDA config, group **DDA**, turn `UseFuzzyLogic` on.
2. In the clauses of the conditions, set a `FuzzyMargin` over 0.

| Field | Default | |
| --- | --- | --- |
| `UseFuzzyLogic` | off | Off: no margin is read, and nothing changes. |
| `FuzzyMargin` of a variable clause | 0 | Distance from `CompareValue`, on **each side**, over which the clause goes from not met to met, in the unit of the variable. Only for numbers (`Float`, `Int`). |
| `FuzzyMargin` of an [experience clause](ExperienceModel.md#experience-conditions-in-rules) | 0 | The same around `Value`, in points (0-100). |

With a margin of 0 the threshold is sharp, as always. With every margin at 0 the game is the same with `UseFuzzyLogic` on or off.

## The degree

Each clause has a **degree**, from 0 (not met) to 1 (met). With a threshold `c` and a margin `m`:

| Operator | 0 | 0.5 | 1 |
| --- | --- | --- | --- |
| `Greater`, `GreaterOrEqual`, `AtLeast` | at `c - m` and under | at `c` | at `c + m` and over |
| `Less`, `LessOrEqual`, `AtMost` | at `c + m` and over | at `c` | at `c - m` and under |
| `Equal` | at `m` or more from `c` | half way | at `c` |
| `NotEqual` | at `c` | half way | at `m` or more from `c` |

Between these points it is a straight line. **At the threshold the degree is 0.5, not 1**: half of the ramp is before it.

What has no ramp is 0 or 1 as before: clauses on other types (bool, string, vectors, colors...), play styles, and the confidence of an experience clause. A dimension whose confidence is under
`MinConfidence` is not known, so its clause has degree 0.

The clauses are put together by `RequireAll`:

* **on (AND)**: the condition has the **lowest** degree of its clauses;
* **off (OR)**: the **highest**.

A condition with no clauses, or no condition, has degree 1.

## What the rule does with it

With degree 0 the rule does not fire. Over 0 it fires, and each of its values goes that part of the way from where the variable is to where the rule would take it.

### An example

`EnemyDamage` is 20. A rule says `Subtract` `10`, when

* `Health` `Less` `40`, with a margin of 10, **and**
* `Ammo` (an `Int`) `LessOrEqual` `10`, with a margin of 5.

The player has 38 health and 12 rounds.

| | Degree | |
| --- | --- | --- |
| `Health` | 0.6 | 2 points past the threshold: `0.5 + 2 / 20` |
| `Ammo` | 0.3 | 2 rounds short of it: `0.5 - 2 / 10` |
| AND: the lowest | 0.3 | `EnemyDamage` goes down by 3, to **17** |
| OR: the highest | 0.6 | it would go down by 6, to 14 |

Without fuzzy logic the rule would do nothing: 12 rounds are more than 10.

### Each type of value

| Type | With a degree of `d` |
| --- | --- |
| Float, vectors, color, quaternion, transform, matrix | Moves by `d` times the change. The position, the rotation and the scale of a matrix move apart, so an object that turns keeps its size; a matrix that is not made of those three (a projection, a skew, a mirror) moves element by element. |
| Int | Moves by `d` times the change, **rounded to the nearest** (halves away from zero). A change of 1 happens from 0.5 up. |
| Bool, string, bounding box, bounding sphere, rectangle, textures | Cannot be done in part: all of the change from 0.5 up, nothing under it. |

The operator does not matter: `Toggle` and `Append` also act from 0.5 up. At the threshold the degree is 0.5 for a strict comparison too: with a margin over 0, `Lives` `Less` `1` sets a bool also when `Lives` is exactly 1.
For a strict threshold leave the margin at 0.
If nothing moves, because the change of an int is rounded to 0 or a bool is under 0.5, the rule **has not fired**: no decision, no cooldown, no holdout.
In a rule with several values each one goes its own way.

`MinValue` and `MaxValue` are applied last, to the result. So near a limit a rule met in part can do as much as in full, and a variable that is already out of its limits goes back to them as soon as the rule fires.

## What is not affected

* **The Director.** Its rules keep sharp conditions, and so does its part of a rule of `Type` = `All`: there the DDA acts in part and the Director, from the threshold on, in full.
  With the smoothing on, while the Director is already taking a variable to the value the rule would reach in full, as with a `Set`, the DDA leaves it to it.
* **The exceptions of a rule.** An exception replaces the rule from its threshold on, whatever its `FuzzyMargin`, and acts in full. Under its threshold the rule acts, at its own degree.
* **Play styles**, `Context` and the score filter: they say yes or no. The score moves the DDA as before.
* **The cooldowns and the smoothing** work as before.

## Learning and holdouts

The strength that the [adaptive learning](AdaptiveLearning.md) gives to a rule and the degree are kept apart. The rule moves by strength x degree: with strength 1.5 and degree 0.3, `Subtract` `10` takes 4.5. An int moved by a learned
strength still moves by 1 at least, and the degree is applied after that. But the decision log (`DecisionRecord.Strength`), the verdicts and the [holdouts](AdaptiveLearning.md#holdouts-skipping-a-rule-at-random) know the learned
strength **only**. With `DebugMode` the log line of each decision also says the degree.

**A verdict does not know the degree.** A rule that nearly always acts at 0.2 moves the game by little, so it can look `Ineffective`, and the learning can make it stronger for that reason alone. In the same way the effect measured by
the holdouts is a mean over the degrees the rule acted at. Before calling a rule useless, look at its degree in the log.

In a [saved state](SavedLearning.md#when-it-is-read-again) the old cases of a rule are discarded when its margins change, or when `UseFuzzyLogic` is turned on or off with margins over 0 in its condition.

## Several players (multiplayer)

The config is shared, the degree is not: each player has their own values, so the same rule can act in full for one player, in part for another and not at all for a third.

* **Each player** has their own degree, cooldowns, learned strength and holdouts.
* **The group stays sharp.** A group has a Director and no DDA: the `FuzzyMargin` in the conditions of its `GroupRules` is not read.
* **The variables of the group** (`Group.Score`, `Group.Intensity`, `Group.PlayerCount`...) can have a margin like any other number, in the rules of the players.
* **In a networked game** the rules run on the server alone, and the degree is not sent to the clients.

## Limits

* **A firing at a low degree counts like a full one.** It starts the same cooldown, for the other rules too: a rule that does little can keep them waiting.
* **Rules start earlier.** The ramp is on both sides of the threshold, so a rule also fires where it did not before. To leave its start where it was, move the threshold by the margin: `Greater` `50` becomes `Greater` `60` with a margin of 10,
  which starts over 50 and acts in full from 60.
* **A `Set` arrives a step at a time.** At degree 0.5 each firing goes half of what is left. A float gets closer and closer, and its last firings, which move it by almost nothing, still count as firings. An int stops short of its value
  while the degree is under 0.5.
* **It does not remove every jump.** Bool, string and the other types of the last row still change at once, and so does the Director.
* **Each rule acts on its own.** Two rules on one variable add up, as before: they are not averaged.
* The margins are yours to choose: OIDDA has no value to suggest. Too wide, and the rule is nearly always on; too narrow, and it is a sharp threshold again.
