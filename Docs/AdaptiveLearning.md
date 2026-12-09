# Adaptive learning

OIDDA is going to learn from what its own decisions cause: if making the game easier does not improve things, it
will change its strategy. This is built in small steps. **Step 1** keeps a log of the decisions, **step 2** judges what each one caused and
**step 3** changes how the rules act from those verdicts. Steps 1 and 2 change nothing in the game, step 3 only
when `ApplyLearning` is on, and the whole thing is **off by default**.

## What is a decision

Every time the DDA fires a rule (one entry for each rule that fired in a cycle), OIDDA stores:

| Field | Meaning |
| --- | --- |
| `Time` | Game time of the decision |
| `RuleIndex`, `RuleName` | Which rule in `OIDDAConfig.Rules` |
| `Direction` | `Easier` (score over the difficult threshold), `Harder` (under the easy threshold) or `Neutral` (balanced band, only for rules that ignore the score filter) |
| `BaseScore` | Overall score of the metrics before the Director influence |
| `AdjustedScore` | Score after the Director influence: the one the rules saw, and the one `Direction` is judged on |
| `HasDirector`, `DirectorState`, `Stress`, `Fatigue`, `Engagement`, `IsInFlowState` | Director situation (valid when `HasDirector` is true) |
| `HasStyle`, `LeadingStyle` | Best play style, when profiling is on and a style counts as the player's |
| `Changes` | The values the rule changed: target variable, operator and value |

## Turning it on

In the OIDDA config asset, group **Learning**:

| Field | Default | Meaning |
| --- | --- | --- |
| `UseAdaptiveLearning` | off | Master switch. Off: nothing is recorded and nothing changes. |
| `LearningSettings.DecisionLogSize` | 100 | How many decisions are kept. The oldest are dropped. |

## Reading the log

```csharp
var history = new List<DecisionRecord>();
ORS.Instance.GetDecisionHistory(history); // oldest first; the list is cleared first
int count = ORS.Instance.DecisionCount;
```

Both return nothing (0 / empty list) without a manager or with `UseAdaptiveLearning` off. Reuse the list to avoid
allocations. With `DebugMode` on, each decision is also written to the log.

The log lives in the session: it is cleared when the manager is disabled.

## Judging the outcome (step 2)

After a decision, OIDDA watches the game for a window of time (30 s by default) and then judges the decision. It still
changes nothing in the game: it only gives a verdict.

How it is judged:

- **Score.** The base score (before the Director influence) is compared with the balanced band, between the easy and
  the difficult threshold. The distance from the band before the decision is compared with the distance after it. Only
  the second half of the window counts, because the first half is the effect still building up (smoothing).
- **Outcome variables (optional).** Game variables that tell if the decision helped, listed in `LearningSettings.OutcomeVariables`
  (name, `HigherIsBetter` or `LowerIsBetter`, weight). Each one is compared before and after as a relative change
  between -1 and 1, so the unit does not matter. The score counts 1 and each variable counts its weight. Numbers, bool and vectors only.
  A variable that is missing before or after is left out.
- **Windows cut short.** When a newer decision comes (a later cycle: rules that fire in the same cycle do not cut each other),
  the older ones are judged at once on the time they had, and the verdict is `IsPartial` with `Weight` 0.5.
- **No data.** A decision with no sample in its window (no metric had a value) is not judged.

| Verdict | When |
| --- | --- |
| `Effective` | The situation improved. |
| `Neutral` | Nothing changed and the score is in the band: nothing needed fixing. |
| `Ineffective` | Nothing changed and the score is still outside the band. |
| `Counterproductive` | It got worse, or the score crossed over to the opposite side of the band (for example, an easing that made the game too easy). |

`Effect` (-1 to +1) is the combined result. A change of the base score smaller than `OutcomeMinChange` counts as no
change, and `OutcomeFullChange` is the change that counts as a complete success.

| Field | Default | Meaning |
| --- | --- | --- |
| `OutcomeWindowSeconds` | 30 | Seconds a decision is watched (5 to 300). |
| `OutcomeMinChange` | 0.05 | Base score change under which nothing changed. |
| `OutcomeFullChange` | 0.25 | Base score change that counts as a complete success. |
| `OutcomeVariables` | empty | Optional game variables, as above. |

```csharp
var verdicts = new List<DecisionEvaluation>();
ORS.Instance.GetEvaluationHistory(verdicts);   // oldest first
int count = ORS.Instance.EvaluationCount;
ORS.Instance.OnDecisionEvaluated += e => { /* e.Outcome, e.Decision.RuleName, e.Effect... */ };
```

The verdicts share the size of the decision log (`DecisionLogSize`). With `DebugMode` on, each verdict is written to the log.
The score is sampled once a second, and only while a decision is being watched.

## Changing the strategy (step 3)

With `ApplyLearning` on (and `UseAdaptiveLearning`), each verdict changes how the rule that made the decision acts the next
time. What is learned is kept for each *situation* of a rule: the rule, the direction of the decision (easier or harder)
and the Director state. A rule can work in one situation and not in another.

| Verdict | What happens |
| --- | --- |
| `Effective` | The strength that worked is kept. If the rule had low trust, it is back to normal. |
| `Neutral` | Nothing: there was nothing to fix, so nothing is learned. |
| `Ineffective` | Once there are `MinSamples` verdicts, the rule acts stronger (`EscalationFactor`, up to `MaxStrength`). If it already acts at the maximum and still fails, trust goes **low**. |
| `Counterproductive` | The rule acts weaker at once (`RetreatFactor`, down to `MinStrength`), without waiting for evidence. If it already acts at the minimum, trust goes **low**. |

- **Strength** is a multiple of what the rule says: 1 is as written, 0.5 moves the value half as far, 2 moves it twice as far,
  past the value the rule computes. Over 1 this works for float, int, vectors and color; for the other types the rule acts as written.
  Under 1 it works for every type, except bool and string, which cannot be blended and take the rule's value. `Min`/`Max` limits
  of the rule still apply to the result.
- **Low trust** means the rule keeps failing: it fires less often (its cooldown is longer, up to `MaxCooldownFactor` times the normal one)
  so it is only tried now and then, and one effective verdict brings it back. After failing at the maximum it is tried at its normal strength;
  after being harmful at the minimum it is tried at the minimum.
- A verdict whose window was cut short (`IsPartial`) can keep or lower the strength, but never makes a rule act stronger or lose trust.
- What was learned fades: after `HalfLifeSeconds` it counts half, so the strategy follows a player who changes.
- The learning only changes the strength and the cooldown of the rules in `Rules`. Thresholds, the Director and the rules of the Director are not touched.
- It lives in the session: it is cleared when the manager is disabled.

| Field | Default | Meaning |
| --- | --- | --- |
| `ApplyLearning` | off | Lets the verdicts change how the rules act. |
| `MinSamples` | 3 | Weight of verdicts a situation needs before a rule can act stronger (a partial verdict counts half). |
| `MinStrength` / `MaxStrength` | 0.25 / 2 | Weakest and strongest a rule can act. |
| `EscalationFactor` / `RetreatFactor` | 1.5 / 0.5 | Change of strength after an ineffective / counterproductive verdict. |
| `MaxCooldownFactor` | 4 | Longest cooldown of a rule with low trust (1: never fires less often). |
| `HalfLifeSeconds` | 600 | Seconds after which what was learned counts half (0: never fades). |

```csharp
var trust = new List<RuleTrust>();
ORS.Instance.GetRuleTrust(trust);  // read only; one entry for each situation of a rule that has verdicts
// trust[i].Strength, .CooldownFactor, .Trust (0-1), .IsLowTrust, .EffectiveCount ...
```

Each `DecisionRecord` stores the `Strength` the rule acted with, and with `DebugMode` on every change of strategy is written to the log.

## Several players (multiplayer)

Each player has their own log, their own judge and their own learner: what is learned about one player never touches another.
It all runs where the manager runs (single player, host or server) and uses the same settings of the OIDDA config for every player.

- `ORS.Instance.GetDecisionHistory(list)`, `GetEvaluationHistory(list)`, `GetRuleTrust(list)`, `DecisionCount`, `EvaluationCount` and
  `OnDecisionEvaluated` follow the **default player**, like the style API.
- For another player pass the player id first: `ORS.Instance.GetRuleTrust(playerId, list)` (same for the two histories). They return `false`
  and an empty list if the player is not registered. The same members are on `OIDDAContext` (`ORS.Instance.GetPlayerContext(id)`),
  which also has the `OnDecisionEvaluated` event of that player.
- **Remote client:** nothing runs on a client (the state is replicated from the server), so the lists are empty and `OnDecisionEvaluated` never fires.
  The learning is not replicated.
- **Clock:** the time of the learning is the age of the player, which only runs while the player is in the game. A player kept aside after
  leaving (`ReconnectGraceSeconds`) does not age, and comes back with the log and what was learned. It is not saved across sessions
  (a restored profile does not include it).
- **Group:** the rules of a group and the group Director are not part of the learning. Only the rules of the config (`Rules`) of each player are.
