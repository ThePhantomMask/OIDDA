# Adaptive learning

OIDDA is going to learn from what its own decisions cause: if making the game easier does not improve things, it
will change its strategy. This is built in small steps. **Step 1** keeps a log of the decisions and **step 2** judges what each one caused.
Neither changes anything in the game, and the whole thing is **off by default**.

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

## What comes next

Not in these steps: changing the strength and the cooldown of the rules from the verdicts.
