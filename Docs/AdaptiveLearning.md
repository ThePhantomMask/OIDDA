# Adaptive learning

OIDDA is going to learn from what its own decisions cause: if making the game easier does not improve things, it
will change its strategy. This is built in small steps. **Step 1 (this page)** only keeps a log of the decisions.
It changes nothing in the game, and it is **off by default**.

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

## What comes next

Not in this step: judging the outcome of each decision, and changing the strength and cooldown of the rules from it.
