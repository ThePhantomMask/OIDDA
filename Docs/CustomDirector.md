# Custom Director (DDEE)

`DDEE` (Dynamic Director Emotion Engine) is the base of every Director. It holds the state of the pacing, runs the evaluation and applies the Director rules.
Each function of the Director is separate, so a game can replace one and keep the others. `DirectorManager` is the standard Director: `DDEE` with nothing changed.

## Making one

1. Write a class that derives from `DDEE`, with a constructor without parameters. Override only what must change.
2. In the `OIDDAManager`, clear **Director** with the button in its header, then press **+** and choose the class. Its public fields appear below, next to the standard ones, and are saved with the scene.
   This is the picker Flax has for abstract types ([Flax Facts #35](https://flaxengine.com/blog/flax-facts-35/)). Left empty, the game uses the standard Director. Clearing it loses the settings it had.

```csharp
using OIDDA;
using OIDDA.Data;

/// Goes back to action sooner, and never sends an encounter to a stressed player.
public class HorrorDirector : DDEE
{
    public float CalmSeconds = 5f;
    public float MaxStressForEncounter = 60f;

    protected override DirectorState NextState()
    {
        if (CurrentState == DirectorState.Relax && StateTimer >= CalmSeconds && StressLevel < 30f)
            return DirectorState.Build;
        return base.NextState();
    }

    protected override bool CanSpawnEncounter() => StressLevel < MaxStressForEncounter && base.CanSpawnEncounter();

    protected override string LearningFingerprint => System.FormattableString.Invariant($"{CalmSeconds};{MaxStressForEncounter}");
}
```

It can be chosen from code too: `manager.Director = new HorrorDirector { CalmSeconds = 8f };`. `null` puts the standard one back. A Director set while playing starts from its own state
(Build, no emotions), and the smoothing of the old one stops where it is.

## What can be replaced

In the order they run. The levels go from 0 to 100: an override that sets one must keep it in that range.

| Function | What it does |
| --- | --- |
| `OnDirectorUpdate` | Called every frame, also between two evaluations. An override **must call the base method**: the timers, the smoothing, the `DirectorUpdateInterval` of the OIDDA config and the evaluation are there. |
| `Evaluate` | One evaluation: the three steps below. Override it to add a step or change the order. |
| `UpdatePsychologicalMetrics` | Step 1: the score, the Director rules and the emotions. It calls the next two. |
| `UpdateIntensityFromScore` | The intensity that comes from the metrics (only with `IntensityFromMetrics`). |
| `UpdateEmotions` | The three emotions, only with `UseEmotions`. It calls the next five. |
| `StressLoad`, `UpdateStress` | How hard the game weighs on the player (-1 to 1), and how the stress follows. |
| `UpdateFatigue`, `CalculateFatigueScore` | The fatigue gained or lost. |
| `UpdateEngagement` | The engagement. |
| `NextState` | Step 2, the pacing cycle: returns the state that comes now, or `CurrentState` to stay. |
| `OnStateChanged` | Called after a change of state. The standard one only writes to the log, with `DebugMode`. |
| `ApplyIntensityDecay` | Step 3: the intensity that goes away with time. |
| `AddIntensity` | The intensity the game adds with `AddDirectorIntensity`. |
| `ReportCombat` | The game says that a fight is going on: see the [combat hold](Forecast.md). `Evaluate` leaves that time out of the decay. |
| `GetRuleThresholds`, `CalculateScoreByEmotion` | When a Director rule finds the game too easy or too difficult. |
| `CanSpawnEncounter`, `EncounterProbability`, `ShouldSpawnEncounter` | Whether to send an encounter: the limits, the probability, or the whole answer. |
| `DifficultyMultiplier` | How the pacing moves the score of the DDA (1 = not at all). |
| `IsInFlowState`, `DebugInfo` | What the ORS and the log say. |
| `LearningFingerprint` | See below. |

An override can read `CurrentState`, `StateTimer`, `TimeSinceLastPeak`, `InCombat`, the levels, `AverageIntensity()` and `currentConfig`. It can read `Experience` (the Player Experience Model) only
when `UsesExperience` is true, and `Profile` (the play styles) only when it is not null. `ChangeState` goes to a state at once, `AddIntensity` moves the intensity.

## Emotions and play styles

A Director uses these two parts or not. Both are on by default and can be changed in the editor, or in the constructor of the Director:

| Part | Turn it off | Without it |
| --- | --- | --- |
| Emotions (stress, fatigue, engagement), in `DDEE` | `UseEmotions` | The levels stay at 0, the rules use the default thresholds (0.3 and 0.7), `IsInFlowState` is false. The Player Experience Model and the Struggling signals take nothing from the Director. |
| Play styles, in `PlayerProfiler` | `UsePlayerProfile` | `Profile` is null and the style clauses of the Director rules are never met. The DDA goes on reading the styles. |

The play styles also need `UseProfiling` in the config: the `OIDDAManager` keeps them, because the DDA and the learning read them too.
The emotions can read them:

```csharp
// A player in trouble gets stressed twice as fast. Profile is null when the styles are off.
protected override void UpdateStress(float load, float deltaTime) =>
    base.UpdateStress(Profile != null && Profile.IsStyle(PlayerStyle.Struggling) ? load * 2f : load, deltaTime);
```

## What cannot

* **The four states** (`Build`, `Peak`, `Fade`, `Relax`). The cooldown of the DDA and everything it learns are kept by state. A Director can skip some, or give them another meaning.
* **How the rules are run**: the holdouts, and the smoothing shared with the DDA, depend on it.
* **The timers, the interval and the history**: the `DirectorUpdateInterval` of the OIDDA config works for every Director, as long as an override of `OnDirectorUpdate` calls the base method.

## Saved learning

The holdouts of a rule of `Type` = `All` also measure what the Director does with it. So another type of Director discards the saved cases of those rules, like a change in the settings of
`DDEE` does. OIDDA cannot know the settings a game adds: return them in `LearningFingerprint`, or old cases will be mixed with new ones. See [SavedLearning.md](SavedLearning.md#rules-the-director-runs-too).
Do not replace the Director in the middle of a level that measures holdouts: the cases of that level would come from two Directors.
