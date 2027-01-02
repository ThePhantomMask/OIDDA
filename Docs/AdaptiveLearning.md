# Adaptive learning

OIDDA is going to learn from what its own decisions cause: if making the game easier does not improve things, it
will change its strategy. This is built in small steps. **Step 1** keeps a log of the decisions, **step 2** judges what each one caused,
**step 3** changes how the rules act from those verdicts and the **attribution** makes the judging more careful about what a decision really caused. Steps 1 and 2 change nothing in the game, step 3 only
when `ApplyLearning` is on, and the whole thing is **off by default**.

## What is a decision

Every time the DDA fires a rule (one entry for each rule that fired in a cycle), OIDDA stores:

| Field | Meaning |
| --- | --- |
| `Time` | Game time of the decision |
| `RuleIndex`, `RuleName` | Which rule in `OIDDAConfig.Rules` (only rules whose `Type` includes `DDA` make decisions) |
| `Direction` | `Easier` (score over the difficult threshold), `Harder` (under the easy threshold) or `Neutral` (balanced band, only for rules that ignore the score filter) |
| `BaseScore` | Overall score of the metrics before the Director influence |
| `AdjustedScore` | Score after the Director influence: the one the rules saw, and the one `Direction` is judged on (with the Player Experience Model, the Director influence applied to N) |
| `HasDirector`, `DirectorState`, `Stress`, `Fatigue`, `Engagement`, `IsInFlowState` | Director situation (valid when `HasDirector` is true) |
| `HasStyle`, `LeadingStyle` | Best play style, when profiling is on and a style counts as the player's |
| `Changes` | The values the rule changed: target variable, operator and value |
| `HasModelScore`, `ModelScore` | True when the DDA read the adjustment need N of the [Player Experience Model](ExperienceModel.md#what-it-changes-in-the-dda); N before the Director influence (equal to `BaseScore` otherwise) |
| `Experience` | Snapshot of the Player Experience Model at the decision (`IsActive` false with the model off) |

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

The log lives in the session: it is cleared when the manager is disabled, and is never saved.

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
ORS.Instance.OnDecisionEvaluated += e => { /* e.Outcome, e.Decision.RuleName, and e.Effect only if e.IsMeasured (else NaN) */ };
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
| `Ineffective` | Once there are `MinSamples` verdicts, and a second independent one confirms it (step S3), the rule acts stronger (`EscalationFactor`, up to `MaxStrength`). If it already acts at the maximum and still fails, trust goes **low**. |
| `Counterproductive` | The rule acts weaker (`RetreatFactor`, down to `MinStrength`) without waiting for `MinSamples`, but it needs to be confirmed (step S3): by a second independent verdict, or alone when it is strong. If it already acts at the minimum, trust goes **low**. |

- **Strength** is a multiple of what the rule says: 1 is as written, 0.5 moves the value half as far, 2 moves it twice as far,
  past the value the rule computes. Over 1 this works for float, int, vectors and color; for the other types the rule acts as written.
  Under 1 it works for every type, except bool and string, which cannot be blended and take the rule's value. `Min`/`Max` limits
  of the rule still apply to the result.
- **Strength is not the degree** of the [fuzzy logic](FuzzyLogic.md#learning-and-holdouts). With `UseFuzzyLogic` on, a rule whose condition is met in part moves by strength x degree, but the decisions, the verdicts and the holdouts
  know the strength only. A rule that often acts at a low degree can look `Ineffective`.
- **Low trust** means the rule keeps failing: it fires less often (its cooldown is longer, up to `MaxCooldownFactor` times the normal one)
  so it is only tried now and then, and one effective verdict brings it back. After failing at the maximum it is tried at its normal strength;
  after being harmful at the minimum it is tried at the minimum.
- A verdict whose window was cut short (`IsPartial`) can keep or lower the strength, but never makes a rule act stronger or lose trust.
- What was learned fades: after `HalfLifeSeconds` it counts half, so the strategy follows a player who changes.
- The learning only changes the strength and the cooldown of the rules in `Rules` when the DDA runs them (`Type` with `DDA`). Thresholds, the Director and what the Director does with a rule (`Type` with `Director`) are not touched.
- It lives in the session: it is cleared when the manager is disabled. Strength and trust are not in the [saved state](SavedLearning.md).

| Field | Default | Meaning |
| --- | --- | --- |
| `ApplyLearning` | off | Lets the verdicts change how the rules act. |
| `MinSamples` | 3 | Weight of verdicts a situation needs before a rule can act stronger (a partial verdict counts half). |
| `MinStrength` / `MaxStrength` | 0.25 / 2 | Weakest and strongest a rule can act. |
| `EscalationFactor` / `RetreatFactor` | 1.5 / 0.5 | Change of strength after an ineffective / counterproductive verdict. |
| `MaxCooldownFactor` | 4 | Longest cooldown of a rule with low trust (1: never fires less often). |
| `HalfLifeSeconds` | 600 | Seconds after which what was learned counts half (0: never fades). |
| `CounterproductivePolicy` | `Standard` | When one counterproductive verdict may change a strategy alone (step S3, see below). |
| `ExceptionConfidence` | 0.9 | Confidence `HighConfidenceException` asks for (0.5 to 1). Only that mode reads it. |

```csharp
var trust = new List<RuleTrust>();
ORS.Instance.GetRuleTrust(trust);  // read only; one entry for each situation of a rule that has verdicts
// trust[i].Strength, .CooldownFactor, .Trust (0-1), .IsLowTrust, .EffectiveCount ...
```

Each `DecisionRecord` stores the `Strength` the rule acted with, and with `DebugMode` on every change of strategy is written to the log.

## Attribution: what did the decision really cause?

Without it, a decision is judged by the score at the moment it fired against the score after it. That credits the rule with things it did not do:
a rule fires when the score is at a peak, and peaks come down by themselves. With `UseAttribution` on (the default, when adaptive learning is on)
the verdict compares what was **observed** with what was **expected without the decision**.

- **The moment before.** The score is sampled once a second all the time (the log needs only the decisions, the attribution needs the history).
  Before a decision, the last `PreWindowSeconds` (5 by default) are described by a line: the score *at the decision* (not the average of a window that
  may have been rising), its slope and its noise.
- **Observed.** The mean of the second half of the observation window, as before.
- **Expected.** By default the score before the decision: nothing else is assumed. Two optional bets can move it (both off by default, see below).
- **Effect.** How far the score ended from where it was expected, in the direction the decision pushed it: lower than expected for a decision that made the game
  easier, higher for one that made it harder (`AttributedEffect`, in score units; `ObservedChange` and `ExpectedChange` are in the verdict too). It is not the distance
  from the band: that stops at zero as soon as the score is back in it, and would hide how much a rule moved it. For a decision made inside the band there is no
  direction and the distance from the band is used.
- **Significance.** The effect counts only beyond `NoiseSigma` (1.5) times its uncertainty, and never under `OutcomeMinChange`. Uncertainty comes from the noise of the
  score before, of the mean after, and of the trend if it is used. A short window before the decision is noisy, so it asks for more evidence.
- **`Confidence`** (0 to 1) says how well the effect could be measured: enough samples before the decision, and noise small against the change that matters.
  It is 1 when attribution is off (not assessed) and 0.3 when there was no baseline (the old judgement is used).
- **Worse than expected is not harm by itself.** A verdict is `Counterproductive` only if the score really got worse (or an outcome variable did),
  or crossed over the band, not just because it did less well than a bet predicted.

`BaselineSource` in the verdict says what the expectation came from: `None` (no baseline), `PreWindowOnly`, `TrendOnly`, `TrendAndLevel`, `Controls` or `Holdout`.

### The two bets, and why they are off

| Field | Default | What it does |
| --- | --- | --- |
| `TrendHorizonSeconds` | 0 | The trend the score had before the decision is allowed to continue for about this long (damped). |
| `ReversionSeconds` | 0 | The score goes back towards the typical level of the Director state, with this time constant. |

With one window of data a natural recovery and an effect of the rule **look the same**: a score that comes down from a peak may have been brought down by the
rule or have come down by itself. Both bets answer that question with a guess, and every value is a trade: short reversion times stop crediting rules for recoveries
that would have happened anyway, but also stop crediting rules that work. We ran synthetic scenarios with a known truth (an inert rule on a peak that fades, a working
rule on a persistent problem, a harmful rule, a score that keeps rising...) and no setting of the two bets beat the others in all of them, while
using the score before the decision (the default) was never worse than the old judgement and caught harmful rules better. So they stay off until
there is data to set them from (periods without a decision to learn the natural recovery from).

### Reading it

```csharp
ORS.Instance.OnDecisionEvaluated += e =>
{
    if (!e.IsMeasured) return;   // not a measurement: the numbers below are NaN (see "Stabilising episodes")
    // e.AttributedEffect, e.ObservedChange, e.ExpectedChange, e.Confidence, e.BaselineSource
};
```

| Field | Default | Meaning |
| --- | --- | --- |
| `UseAttribution` | on | Judge against the score before the decision (and the optional bets). Off: the score at the decision against the score after. |
| `PreWindowSeconds` | 5 | Seconds before a decision that describe the moment before it. More seconds, less noise (and a slower trend). |
| `NoiseSigma` | 1.5 | An effect counts only beyond this many standard deviations of its uncertainty. |
| `LevelHalfLifeSeconds` | 600 | Half-life of the typical level of a Director state (only used with `ReversionSeconds`). |

The learning takes the verdicts as they come, with the weights described below. Not in these steps: periods without a decision as controls.

## Telling decisions apart (step A2)

A verdict says what a decision caused only if nothing else was going on. With attribution on, each verdict also says what else was.

- **Rules of the same cycle.** Rules that fire together cannot be told apart. Each verdict has `SimultaneousCount` and the flag `SimultaneousRules`,
  and each rule learns with its share (1/n) of the credit.
- **Earlier decisions still working.** A decision keeps working for about one window (the time its effect takes to build up). `Cleanliness` (0 to 1) is
  the share of the moment before the decision (`ContaminatedBaseline`) and of the judged half of the window (`OverlappingDecision`) in which no earlier
  decision was still working, the two multiplied. A later decision still cuts an earlier one short, which is then judged on its clean part, as before.
- **`Inconclusive`.** Under `MinCleanliness` (0.5) the verdict is `Inconclusive`: it is logged and the event is raised, but nothing is learned from it.
- **Things that changed on their own.** If the Director changed state, or the style the profiling found changed, during the judged half of the window,
  the verdict says so (`DirectorStateChanged`, `StyleChanged`). Confidence loses up to 50% for a state change and 30% for a style change, in proportion to the
  time they lasted. The sign of the verdict does not change.
- **What the learning does with it.** A verdict counts as its weight (1, or 0.5 if partial) times `Confidence` divided by `SimultaneousCount`. That weight is what
  `MinSamples` counts and what `Evidence` reports. `Inconclusive` verdicts are ignored. Retreating after a counterproductive verdict is still immediate.
- With attribution off none of this applies: no cleanliness, no sharing, no confounds, and the learning counts verdicts as before.

`Confounds` in the verdict is a set of flags: `DirectorStateChanged`, `StyleChanged`, `OverlappingDecision`, `ContaminatedBaseline`, `SimultaneousRules`.

### Rules that fire often cannot be judged one by one

If decisions come more often than the window is long, each one starts while the previous one is still working, and almost no decision is clean. Measured
with a 30 s window and a 5 s moment before (decisions every N seconds, share of verdicts that end `Inconclusive`):

| Decisions every | 10 s | 20 s | 30 s | 35 s | 45 s | 60 s |
| --- | --- | --- | --- | --- | --- | --- |
| `Inconclusive` | 99% | 98% | 97% | 0% | 0% | 0% |

`AdjustmentCooldown` is 10 s by default, so a game whose rules fire whenever the cooldown allows will learn almost nothing from verdicts: the strategy stays as it is.
That is the safe way to fail, not a bug, but it means the learning needs decisions at least `OutcomeWindowSeconds + PreWindowSeconds` apart, or `MinCleanliness` at 0
(everything is judged, and a decision that is fully overlapped still counts as nothing: its confidence is 0).

## What the score does by itself: controls (step A3)

The two bets above are guesses because one window of data cannot say how much of a recovery is natural. **Controls** measure it. A control is a stretch of time, as long
as the observation window of a decision, that:

- started with the score outside the balanced band (the kind of moment a decision is made in),
- had no decision working in it or in the window before it,
- kept the same Director state and the same style all the way.

OIDDA keeps, for each control, how the score changed from where it started (the line through the moment before, as for a decision) to the second half of the stretch.
Controls are grouped by the situation they started in: **Director state**, **which side of the band** (over the difficult threshold or under the easy one) and
**whether the score was rising, flat or falling** (±0.005 per second). Within a situation, controls started at a similar distance from the band are preferred.

When a decision is judged and its situation has at least `MinControls` controls (5), the expected change is the (aged) mean change of those controls, in place of the
bets, and the spread between controls becomes part of the noise. The verdict says `BaselineSource.Controls` and `ControlCount`. With fewer controls the baselines
of step A1 apply. At most one control is collected for each window, so that the ones kept do not overlap.

In the synthetic runs (a score that rises to a peak and falls back by itself with a recovery time of 15 to 120 s, half of the peaks with a decision) the results were:

| | Rule that does nothing, judged `Effective` | Rule that works, judged `Effective` |
| --- | --- | --- |
| Score at the decision against the score after (no attribution) | 0–100% (depends on how fast the score recovers) | 100% |
| Score before the decision only (step A1) | 0–100% (depends on how fast the score recovers) | 100% |
| Bets: trend 10 s, reversion 60 s | 21–90% | 100% |
| **Controls** | **0–1%** | **100%** |

The controls need stretches of time with no decision for **two windows** (60 s with the defaults) in which the score is outside the band. A game whose rules fire whenever the
cooldown allows has none, and then the baselines of step A1 are used. The controls come from moments where rules were blocked: cooldowns that grow with low trust,
rules whose conditions were not met, periods when the score was outside the band and nothing matched.

| Field | Default | Meaning |
| --- | --- | --- |
| `MinControls` | 5 | Controls a situation needs before they replace the other baselines. 0: controls are not collected. |
| `LevelHalfLifeSeconds` | 600 | Also the half-life of the controls: older ones count less. |

A verdict with `Confidence` 0 or less is not learned from.

## Episodes: rules that fire often (step E1)

When decisions come closer than a window, no decision can be judged alone (step A2). With `UseEpisodes` on (it is **off** by default) decisions of the same direction that come
close together are judged as **one intervention**, an episode.

- **What an episode is.** Consecutive decisions in the same direction (all easier, or all harder) with at most `EpisodeGapSeconds` (0: one window) between one and the next. A change
  of direction closes the episode: it is judged on the time it had (partial) and a new episode starts. Needs `UseAttribution`.
- **When it is judged.** One window after its last decision, as a decision on its own is. An episode of one decision is judged exactly as before.
- **Before and after.** Before: the line through the moment before the *first* decision. After: the second half of the window after the *last* one. The same attribution as for a decision
  (baseline, noise, confidence) and the same cleanliness (A2), applied between distinct episodes. Changes of the Director state or of the style are looked for over the whole episode; the
  state and the style at the start are the reference.
- **One verdict for each rule.** The episode counts as **one observation**, however many rules fired. Each rule gets a share of it, in proportion to how many times it fired
  (`ActivationCount`, `CreditShare`; the shares add up to 1, and the weight of the verdict is the share). The rule is described by all its activations: its strength is the mean of the
  strengths it fired with, not the last one. The learner's policy is the same: it only receives the verdicts already divided. Inside an episode there are no verdicts for single decisions.
- **Several rules in the same cycle** are an episode of length 0: equal shares, as before.
- **Maximum length.** `MaxEpisodeSeconds` (0: three windows). An episode that reaches it is judged (on the last half window) and a decision that goes on from it starts a **continuation**: it keeps
  `ContinuationOf`, the id of the episode it goes on from, and it is **only described** (outcome `Inconclusive`, flag `ContinuedEpisode`): the earlier part has already worked on the score, so its
  baseline is not clean and no independent causal verdict is given for it.
- **`HorizonMismatch`.** A control is one window long. An episode that lasted more than half a window, or was cut at its maximum, is longer than anything the score can be compared with, so what the score would
  have done by itself over that time is not known. Such a verdict does not use controls, has half the confidence, carries the flag `HorizonMismatch`, and **cannot be `Effective`**: an improvement that
  might be a natural recovery is reported (`ObservedChange`, `AttributedEffect`) but not credited to the rules. It can still be `Ineffective` or `Counterproductive`: a recovery by itself could only have made
  the rules look better.

| Field | Default | Meaning |
| --- | --- | --- |
| `UseEpisodes` | off | Judge decisions that come close together as episodes. |
| `EpisodeGapSeconds` | 0 | Seconds between two decisions of an episode at most (0: one window). |
| `MaxEpisodeSeconds` | 0 | Longest episode before it is judged and a continuation starts (0: three windows). |

### What it does and does not do (synthetic closed loop)

14 scenarios, 40 peaks each, 6 runs each: rules of different strength, rules that fire together, a slow-acting rule, a harmful rule, an overshoot with a change of direction,
a problem that does not go away (cap and continuations), Director state and style changes, episodes close together, low and high noise, a score that gets worse by itself, a score that improves by itself, and isolated decisions. The
learner was in the loop (rules were strengthened, weakened or put on low trust as it learned). Percentages are weighted by observations.

| | No attribution | Step A3 | **Episodes** |
| --- | --- | --- | --- |
| Rules that do nothing or harm, judged `Effective` | 15.2% | 2.0% | 11.9% |
| Rules that work or do nothing, judged `Counterproductive` | 7.5% | 5.6% | 9.7% |
| Harmful rule caught as `Counterproductive` | 49.5% | 49.4% | **0%** |
| Rule that works, judged `Effective` | 27.6% | 15.0% | 41.5% |
| `Inconclusive` share of the verdicts | 0% | 79.4% | 61.8% |
| Conclusive observations | 7974 | 1570 | **1288** |
| Rule that works is kept (not weakened or dropped) | 90.5% | 92.9% | 97.6% |
| Strategy changes per rule in the second half (stability) | 5.4 | 4.6 | 1.8 |
| Inert or weak rule noticed by the learner | 0% | 0% | 0% |

What the numbers say:

- Episodes **do not give the learner more conclusive observations** than step A3: they give one per episode instead of many that were overlapped, and the rules `HorizonMismatch` and continuation turn the rest into `Inconclusive`.
  They make what is learned **steadier** (fewer changes of strategy, a rule that works is wrongly dropped 2.4% of the time instead of 7.1%).
- **Credit shared by activations cannot tell rules apart.** When a rule that works and one that does nothing fire in the same episodes, the one that does nothing gets the same verdict
  (in the scenarios with rules in rotation or firing together, 84–100% of the verdicts of the inert rule were `Effective`). A harmful rule that fires together with a good one is hidden by it (0% caught). This is not a defect
  of the code: with these data the effects of rules that always fire together cannot be separated. What would separate them is a rule firing without the others, which is what [holdouts](#holdouts-skipping-a-rule-at-random) create.
- The block on `Effective` for a long episode is what keeps false credit low: without it (tried only in the simulation) 50.3% of the verdicts on rules that do nothing or harm would have been `Effective`, against 11.9%.
- Results depend on how the simulated world works (effects that last about 90 s after a rule fires, rules in rotation every 10 s, natural recoveries of 15 to 120 s). Treat them as a comparison between methods, not as a forecast.

## Stabilising episodes (step S1)

Fixes found in the review of step E1. They do not change what the learner does with a verdict: they make sure a verdict is only made from data that is really there, and that
the identity of an episode can be followed.

- **Enough data.** A verdict needs, in the time it judges (the second half of the window, or the last half window for an episode cut at its maximum length), **at least three samples
  and at least half of those expected there** (one every second). Three samples taken over a long time do not count: the time judged is the interval, however long it is.
  Without them the verdict is `Inconclusive` with the flag `InsufficientData`, confidence 0, and **not a measurement** (see below). This applies when attribution is on; without it a window with
  no samples is dropped, as it always was. (In the review an episode left open while updates stopped for 500 s was judged on samples taken 500 s later, as `Effective` with confidence 1.)
- **A verdict that is not a measurement.** `DecisionEvaluation.Measurement` says whether the numbers describing what the score did can be trusted: `Valid`; `Insufficient` (some samples were seen, too few or too sparse,
  or a cut verdict that watched too little); `None` (no sample in the window, or the observation was interrupted). When it is not `Valid`, `Effect`, `ObservedChange`, `ExpectedChange`, `AttributedEffect`, `BaseScoreAfter` and
  `DistanceAfter` are **NaN**, not a number that looks like one, and `VariablesUsed` is 0. `IsMeasured` is the shortcut. What the few samples said is kept for diagnosis only, in `DiagnosticScoreAfter`,
  `DiagnosticObservedChange`, `DiagnosticEffect` and `DiagnosticAttributedEffect` (NaN unless `Measurement` is `Insufficient`). `JudgedSamples` and `ExpectedSamples` say how many samples there were and how many there should
  have been. `DistanceBefore` (the situation the decision was made in) is still reported. The learner already ignores an `Inconclusive` verdict; a consumer that reads the numbers must check `IsMeasured` first.
  What a consumer can rely on: a verdict that is not measured is always `Inconclusive` with confidence 0 and a flag that says why (`InsufficientData` or `Interrupted`), so a filter on the outcome or on the
  confidence is enough; `Confidence`, `Weight`, `Cleanliness`, `DistanceBefore` and `EvaluatedAt` are never NaN. An average, a sum or a chart of `Effect` that does not skip them becomes NaN with the first one.
  The learner checks `IsMeasured` itself and learns nothing from such a verdict.
- **Cut verdicts need time.** A verdict cut short by a newer decision (a change of direction, or another decision) must have watched at least 10 s after the last decision
  (`MinPartialObservationSeconds`), else it is `Inconclusive` with `InsufficientData`. 10 s is a floor against verdicts made from one or two samples. Raising it does not help the learning: a cut that comes
  20 to 30 s after the last decision is usually a real overshoot (the rules pushed the score through the band and the opposite rule had to fire), and that is evidence worth keeping.
- **Interrupted episodes.** If the configuration is applied again or the learning is reset while an episode (or a decision) is being watched, it is no longer dropped in silence. It comes out as a
  verdict, one for each rule, `Inconclusive` with the flag `Interrupted` and confidence 0, through the same event (`OnDecisionEvaluated`) and the log, and `InterruptedCount` counts it. The learner ignores it.
- **Identity of an episode.** `EpisodeId` never repeats over the life of the evaluator (it is not reset by a new configuration or a reset). `EpisodeRootId` is the first episode of the chain and `SegmentIndex`
  the position in it (0 for the original, 1 for the first continuation...); `ContinuationOf` still names the segment before. A chain is not continued across an interruption: the next decision starts a new chain.
- **Several rules.** An episode with two or more different rules has the flag `SimultaneousRules` and `DistinctRuleCount`. `SimultaneousCount` stays 1: the credit is already shared by activations, and
  dividing it again would count it twice. `DistinctRuleCount` tells how many rules share the observation, not how many observations there are (always one).
- **Thin baseline.** With fewer than three samples before the first decision the verdict has the flag `ThinBaseline` and `BaselineSamples` says how many there were. (From the next step on, such a verdict
  cannot change a strategy.)
- **Memory.** An episode keeps, for each rule, how many times it fired, the sum of its strengths and its first decision, not all its decisions. The verdicts are the same as before, whatever the length of the episode
  (checked on 300 random sequences, 2263 verdicts, identical in counts, shares, strengths, outcomes, weights, confidence and observed and expected change).

In the synthetic runs, an intervention during which updates stop for 90 s and then resume (`Effective` for 91 to 99% of the verdicts, also for the rule that does nothing, because they were made from stale samples) now gives
`Inconclusive` for all of them. Rapid changes of direction were already `Inconclusive` through the contamination between episodes.

## Actionable verdicts (step S2)

A verdict says what happened. Whether a strategy may rest on it is a separate question, answered by `IsActionable`. A verdict that is not actionable is **not deleted and not turned into another outcome**:
it stays in the log and in the event with its outcome, its confounds and its numbers, and `NotActionable` says why. The learner ignores it: it cannot change a strength, the trust, a cooldown or the low-trust state.
(Attribution off: every verdict is actionable, judged as it always was.)

A verdict is actionable only if **all** of these hold. Each one that fails is a flag of `NotActionableReason`, and a verdict can have several:

| Condition | Flag when it fails |
| --- | --- |
| It is a measurement (`Measurement` is `Valid`; this includes enough of the time judged was seen) | `NotMeasured` |
| The outcome is not `Inconclusive` | `Inconclusive` |
| The episode is not too long to be compared with what the score does by itself | `HorizonMismatch` |
| It is not the continuation of an episode that reached its maximum length | `Continuation` |
| No earlier decision was still working in the moment before it | `ContaminatedBaseline` |
| Cleanliness reaches `MinCleanliness` | `LowCleanliness` |
| At least 3 samples before the decision (`MinBaselineSamples`) | `ThinBaseline` |
| Confidence is at least 0.5 (`MinActionableConfidence`) | `LowConfidence` |
| The rule's share of the episode's credit is at least 0.25 (`MinActionableShare`) | `LowShare` |
| All the rule's activations in the episode were in the Director state of its first one | `MixedState` |
| An `Effective` verdict has its expectation from controls or holdouts | `NoControls` |

- **Diagnostic outcome.** `DiagnosticOutcome` is what the judgement concluded before the verdict was made `Inconclusive` for a reason other than missing data: a long episode that looked `Effective`, a continuation, too little
  cleanliness. In every other case it is the same as `Outcome` (a thin baseline, low confidence, a small share or mixed Director states change nothing). When nothing was measured (`Measurement` is not `Valid`, or the observation was
  interrupted) it is `Inconclusive`: what the few samples said stays in the `Diagnostic*` numbers and never becomes an outcome. S2 itself changes no outcome: a long episode whose rules made things worse is still `Counterproductive`, only not actionable.
- **Effective without controls.** The expectation was guessed (trend, level), not observed. The verdict is still reported, but its confidence is at most 0.6 (`EffectiveWithoutControlsMaxConfidence`) and it is not actionable: it cannot, for example,
  take a rule out of low trust. `ConfidenceBeforeCap` keeps the confidence before the limit, so what the confounds took off (Director state, style, cleanliness) is still visible; the limit never creates or removes a low-confidence verdict
  (0.6 is over the 0.5 threshold) and only touches verdicts that cannot act anyway. A harmful or useless verdict does not need controls to be believed, and can be actionable.
- **Director state of a rule.** In an episode the reference state of a rule is the one of **its own first activation** (not the episode's first decision), and it is what the verdict's `Decision.DirectorState` says. `ActivationsInReferenceState`
  says how many of its activations were there, and `ActivationsByDirectorState` keeps the whole distribution (index `(int)state + 1`, index 0 is Director off; null when episodes are off).
- With `DebugMode` the log of each verdict says whether it is actionable and why not.

Consequence to know: controls are collected only from stretches of time with no decision and a score outside the band, so while rules keep firing there may be none (`MinControls`, default 5). Then no `Effective` verdict is actionable:
the learner can still retreat (`Counterproductive`) or escalate (`Ineffective`), but trust cannot rise from `Effective` until controls exist. In the synthetic runs of the step, controls existed for 2 verdicts out of about 18,600, so none was actionable;
the path with controls is only covered by unit tests, not by those runs.

## Changing a strategy only with evidence (step S3)

Principle: a system that adapts a difficulty must not change its own strategy because it saw something change. It must have enough evidence that the change comes from its own decision.
Step S2 decided which verdicts may be used; step S3 decides when the learner may *act* on them. Nothing in S2 changed (thresholds, reasons, the default of `UseEpisodes`).
The rules below apply to every verdict that changes strength, cooldown or trust. The numbers are constants of `AdaptiveLearner`; they are not settings.

| Rule | What it does |
| --- | --- |
| Only actionable verdicts | As in S2: a verdict that is not actionable is not counted at all. |
| No late verdicts | A verdict counts only if the strength its decision was made with is within 10% of the strength the situation had when the decision was made, with the fading worked out to that moment. If the strategy was changed after the decision, the verdict judges a strength that is no longer in force: it is ignored (not counted, no change). |
| Two verdicts | A change of strength, a longer cooldown in low trust, or entering low trust needs a second verdict of the **same kind** (Ineffective with Ineffective, Counterproductive with Counterproductive) from an **independent observation**: its decision was made after the window of the first had been judged, so the two do not share the same data. An `Effective` verdict between them clears the first. A waiting verdict older than `HalfLifeSeconds` is forgotten. A verdict that overlaps the one that waits does not replace it. |
| Strong harm alone | A Counterproductive verdict with confidence of at least 0.8, cleanliness 1 and at least half of the credit (`CreditShare` 0.5) is enough alone, even if partial. Ineffective has no such exception. This is the `Standard` policy; see `CounterproductivePolicy` below. |
| 60 seconds | At least 60 s from the last change in the same situation, also for the strong verdict. A verdict inside the interval still counts as evidence, it only does not change anything. |
| Low trust expires | Low trust ends when what was learned has faded below 5% (about 2,600 s with the default half-life). With no fading (`HalfLifeSeconds` 0) it never ends. |

`MinSamples` still applies to Ineffective verdicts. `Effective` verdicts and recovery from low trust are not delayed.

Effects to know:
- The first Counterproductive verdict of a weak confidence no longer weakens a rule at once. With attribution off every verdict has confidence 1, cleanliness 1 and the whole credit, so a Counterproductive verdict is always strong and still acts alone; what changes there is the 60 s, the late verdicts, and that Ineffective needs two verdicts.
- With attribution on, the strong exception is the usual path of a Counterproductive verdict in `A3` (episodes off); with episodes (`E1`) strong verdicts are rare and the rule needs two.
- Effective verdicts still need controls to be actionable (S2). S3 does not change that.

### Counterproductive policy (`CounterproductivePolicy`)

The exception for a strong Counterproductive verdict is a choice of the learning, not of the evaluation: it never changes the verdict, its `DiagnosticOutcome` or whether it is actionable.
It only applies to a verdict that is measured (`Measurement` is `Valid`), actionable and has no reason in `NotActionable`; this is checked again in the learner on those fields, so an evaluation
put together by hand with fields that disagree is never taken as strong. Every mode keeps the 60 seconds, the late verdicts and the rest of S3.

| Mode | Alone when | Reacts |
| --- | --- | --- |
| `Standard` (default, value 0) | confidence >= 0.8, cleanliness 1, credit share >= 0.5. Exactly step S3 as delivered. `ExceptionConfidence` is not used | as before |
| `Conservative` | never: a Counterproductive verdict needs a second independent one, like every other | later, with fewer false retreats |
| `ControlsRequired` | as `Standard`, and the baseline of the verdict comes from controls or holdouts (`BaselineSource.Controls` or `Holdout`, with `ControlCount` above 0) | like `Conservative` where there are no controls: attribution off, `MinControls` 0, rules that keep firing |
| `HighConfidenceException` | as `Standard`, with confidence >= `ExceptionConfidence` (0.9 by default, kept between 0.5 and 1) | with 0.8 it is `Standard`; below 0.8 it accepts less evidence than `Standard` |

- `Conservative`, `ControlsRequired` and `HighConfidenceException` with 0.8 or more are never more permissive than `Standard`.
- **`Conservative` is more prudent but is a change of behaviour**: where `Standard` retreats a rule with one strong verdict, `Conservative` waits for a second one. In the synthetic runs a harmful rule was weakened after a median of about 10 s with `Standard` and about 486 s with `Conservative`.
- Controls: `BaselineSource.Controls` means that at least `MinControls` controls of the same situation (Director state, side of the band, score rising, flat or falling) exist, each as long as the observation window.
  Their age only weighs them (they fade with the half-life); they are not dropped. When fewer than `MinControls` come from the same distance from the band, those of the whole situation are used.
- With attribution off, confidence, cleanliness and credit share are always 1: `Standard` and `HighConfidenceException` act on every Counterproductive verdict, `Conservative` and `ControlsRequired` do not.
- `AdaptiveLearner.ExceptionChanges` counts the changes of strategy made by the exception, only when it really changed a strength, a cooldown or the trust of a rule (not when a strong verdict was only recognised, or came in the 60 seconds).
  `Clear()` resets it. `LastChangeWasException` tells about the last `Learn`. With `DebugMode` each logged change says `alone` or `confirmed`.

## Holdouts: skipping a rule at random

A rule fires when the score is at a peak, and peaks come down by themselves. Controls measure that only when the rules happen to be silent, and rules that always
fire together share one verdict. **Holdouts** solve both by chance: now and then a rule that is about to fire is skipped, and what the score does then is compared with what
it does when the rule is applied. Since only chance decides, the two groups differ in nothing else, on average ([sources](../REFERENCES.md)).

Off by default (`UseHoldouts`). It needs `UseAdaptiveLearning`; it does not need `ApplyLearning`.
**With the Director on, first check that `DirectorUpdateInterval`, in the OIDDA config, is over 0** (1 by default): at 0 its rules act once per frame, so the game and the data depend on the frame rate
(see [Rules the Director runs too](SavedLearning.md#rules-the-director-runs-too)).

### How it works

- **When.** A DDA rule has its conditions met (also in part, with [fuzzy logic](FuzzyLogic.md)) and its cooldowns over. OIDDA checks that it would fire, without changing any value, and draws.
- **One draw for each window of each rule.** *Applied*: the rule acts as usual, and may fire again in the window with no new draw. *Held out*: the rule is blocked for the whole
  window (`OutcomeWindowSeconds`), whatever its conditions and direction. So the effect measured is that of **leaving the rule free for one window against switching it off for one window**,
  not that of a single firing.
- **A rule the Director runs too** (`Type` = `All`) is blocked there as well, so the effect is that of the whole rule. The draw is still made when the DDA is about to fire it, after the Director
  has run in that frame. A smoothing already under way when the holdout starts is finished: it was decided before. Rules of the Director alone are never held out, and have no effect measured.
- **Each rule has its own draw**, so rules that fire together are told apart.
- **A holdout counts as a firing for the cooldowns**, or the other rules would act sooner after a skipped rule than after an applied one.
- **Safety.** A rule that makes the game easier is never held out while the frustration is over `HoldoutMaxFrustration`, nor while it is not known (`UseExperienceModel` off: then only the rules
  that make the game harder are measured, and a warning says so). The same goes for rules that fire inside the band, whose direction is not known,
  and for every rule the Director runs too: it has its own thresholds, and may be easing the game with a rule the DDA uses to make it harder. Those cases are left out of the applied group too.
- **Interruption.** If the frustration goes over `HoldoutMaxFrustration` during a holdout (or is no longer known), the rule is free again at once, and gets back the firing it was denied without waiting
  for the cooldown, if it would make the game easier. Only holdouts of rules that are always safe to skip go on: those that the DDA alone runs, to make the game harder.
  **The case still counts as held out**, and is measured to the end. Dropping it would keep only the holdouts that went well: in the simulations a useless rule then looked useful in every game.
  The price is that the effect looked **smaller than it is** in the simulations, with the right sign on average: `HoldoutEffect.InterruptedCount` says how many there were.
- **The measure** is the same for both: how far the score moved, in the direction of the rule, from the draw to the mean of the second half of the window.
- **Nothing that happens later takes a case out** (another decision, a change of the Director state). Only missing samples and a reset do, for both groups alike.

```
effect         = mean(applied) - mean(held out)                          over 0: the rule helps
standard error = sqrt(var(applied) / n(applied) + var(held out) / n(held out))
```

There is one effect for each rule, direction, Director state and class of strength (a rule that acts at half or one and a half times its strength is another intervention).
With fewer than `MinHoldoutCases` in either group the effect is **not sufficient**: `IsSufficient` is false and the numbers are NaN.

```csharp
var effects = new List<HoldoutEffect>();
ORS.Instance.GetHoldoutEffects(effects);
foreach (var e in effects)
{
    if (!e.IsSufficient) continue;
    // Within about two standard errors an effect cannot be told from none.
    bool helps = e.Effect > 2f * e.StandardError, harms = e.Effect < -2f * e.StandardError;
}

var cases = new List<HoldoutCase>();   // every draw: applied or not, probability, strength, Director state, the other rules of the cycle
ORS.Instance.GetHoldoutCases(cases);   // the latest DecisionLogSize
```

### Holdouts as a baseline

When a rule has `MinHoldoutCases` holdouts in a situation, its verdicts use them as the expected change (`BaselineSource.Holdout`), before the controls. A verdict of this kind can be actionable, like one with
controls. Every other rule of steps S2 and S3 stays: cleanliness, confidence, share, two verdicts, 60 seconds. An episode with several rules is then judged once for each rule, against its own holdouts;
one longer than half a window still uses none (`HorizonMismatch`).

| Field | Default | Meaning |
| --- | --- | --- |
| `UseHoldouts` | off | Turns the holdouts on. |
| `HoldoutProbability` | 0.1 | Probability of a holdout at each draw (0 to 0.5). |
| `HoldoutSeed` | 0 | The same seed and the same game give the same holdouts. 0: different every time. |
| `HoldoutMaxFrustration` | 50 | Over this frustration a rule that makes the game easier is never held out, and a holdout already started is interrupted. |
| `MinHoldoutCases` | 8 | Cases each group needs before an effect is stated (those of old saved sessions count less). |
| `SessionHalfLifeDays`, `MaxSavedSessions` | 30, 20 | Only for [saved sessions](SavedLearning.md). |

### What the simulations say

A made-up world where the score jumps to a peak every 90 s and comes back by itself, and the true effect of each rule is known (`Tests/PEM`, `HoldoutTests.cs`). One hour, probability 0.5, 100 games:

| Rule | True effect | Mean effect | Told from zero |
| --- | --- | --- | --- |
| Useless | 0 | 0.000 | 2% of the games (false alarms) |
| Useful | 0.086 | 0.086 | 100% |
| Harmful | -0.086 | -0.085 | 100% |
| Useful, always with a useless one | 0.086 | 0.084 | 100% |
| Useless, always with a useful one | 0 | 0.000 | 6% (false alarms) |

The world is simple and its noise is small: on real players the effects will be noisier and need more cases.

### Limits

- **It is slow.** With probability 0.1 and a case every 90 s, one hour gave enough holdouts in 2 games out of 30, three hours in 29. Each direction and each Director state needs its own cases.
- **The learning is still careful, and so partly blind.** A harmful rule that fires with a good one was found by its *effect* in 40 games out of 40, but its *verdicts* were almost all `Neutral`: one by one, a
  small harm hidden by a larger good is within the noise. Holdouts stop such a rule from being called `Effective` (99% of its verdicts before), but the learner does not weaken it. Read `GetHoldoutEffects` and decide.
- In a verdict on a rule that fired with another, the other had fired for sure; in the holdouts it had fired with probability `1 - HoldoutProbability`. So with holdouts as a baseline a rule still gets up to that small share
  (0.1 by default) of the other's credit. The effects do not have this problem.
- In one session the standard error takes the cases as independent. Cases close in time are not quite, so it can be a little too small. With several saved sessions the session is the unit.
- **Many interruptions hide an effect.** In a world where the worst peaks frustrate the player, with about half of the holdouts interrupted a useful rule measured 0.040 instead of 0.087 and was told from zero in
  63% of the games instead of all; a harmful one, with 68% interrupted, -0.020 instead of -0.084 and 43%. The useless one stayed at 0.000 (5% false alarms). Before calling a rule useless, look at `InterruptedCount`.
  The verdicts that use holdouts as a baseline become more careful for the same reason.
- Interactions are not measured: the effect of a rule is an average over what the others were doing.
- A holdout is a moment in which the player goes without a rule you wrote. Keep the probability low in a released game.
- The cases are cleared when the manager is disabled. To add up those of several sessions, export and import them: [Saving what OIDDA has learned](SavedLearning.md).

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
  leaving (`ReconnectGraceSeconds`) does not age, and comes back with the log and what was learned. The log and the learner are not saved across sessions
  (a restored profile does not include them); the skill and the holdouts are, for each player: see [Saving what OIDDA has learned](SavedLearning.md#several-players-multiplayer).
- **Attribution, controls and episodes** are per player too: each player has their own baseline, controls and episodes, built from their own score,
  Director state and play style. With attribution on (`UseAttribution`, on by default) every player's score is sampled once a second even when no
  decision is being watched, because the baseline and the controls need it; with the learning off nothing is sampled.
- **Leaving and coming back:** a player kept aside keeps their open episodes, controls and baseline, and they go on when the player comes back (the age
  did not run in between). Applying the configuration again, or a reset, ends what was being watched with an `Interrupted` verdict, as in single player.
- **Group:** the rules of a group and the group Director are not part of the learning. Only the rules of the config (`Rules`) of each player that run in
  the DDA (`Type` `DDA` or `All`) are.
- **Holdouts** are per player too: each player has their own draws, cases and effects, on their own clock. `ORS.Instance.GetHoldoutEffects(list)` and
  `GetHoldoutCases(list)` follow the default player; `GetHoldoutEffects(playerId, list)` and `GetHoldoutCases(playerId, list)` (or the same members of `OIDDAContext`) any other.
  The safety limit (`HoldoutMaxFrustration`) reads the frustration of that player. With the same `HoldoutSeed` every player draws the same sequence of holdouts.
