# Skill estimate

The [Player Experience Model](ExperienceModel.md) reads the challenge gap as `Difficulty - Performance`. But the performance already depends on the
difficulty: the same player does well in an easy level and badly in a hard one. It says how things are going, not how good the player is.

With `UseSkillEstimate` on, OIDDA estimates the **skill** from the challenges the player wins and loses, taking into account how hard each one was, and the
gap becomes `Difficulty - Skill`. It is **off by default**: with it off nothing runs and nothing changes.

## Turning it on

In the OIDDA config asset, group **Experience**:

1. `UseExperienceModel` on.
2. At least one metric with `Dimension` = `Difficulty`. Without a measured difficulty the gap keeps using the performance.
3. `ExperienceSettings.UseSkillEstimate` on.
4. Report the attempts from the game (below). If none arrives in the first 120 seconds, OIDDA writes one warning in the log.

## What is an attempt

An attempt is **one try at a challenge that the player can win or lose**, with a clear start and a clear end:

| A challenge | Won | Lost |
| --- | --- | --- |
| A fight | the enemies are defeated | the player dies in it |
| A boss | the boss is defeated | the player dies |
| The section between two checkpoints | the next checkpoint is reached | the player goes back to the last one |

These are **not** attempts:

* a hit, a missed shot, a single enemy in a group: they are parts of one challenge;
* walking, menus, dialogues, picking up an object: they cannot be lost;
* a fight the player ran away from, a level change, a quit: nobody won or lost. Use `CancelAttempt`.

**Report both the wins and the losses.** The estimate comes from how often the player wins at a given difficulty. With only one of the two it is wrong: in the
tests, a player of skill 50 whose losses are never reported is estimated at 100.

`ReportFailure` and `ReportSuccess` are **not** attempts, and do not move the skill: a death and a checkpoint are not two outcomes of the same challenge. They keep
driving the frustration. When a lost fight should do both, call both.

## Complete example

```csharp
using FlaxEngine;
using OIDDA;

/// <summary> A fight: it starts when the player enters the area and ends when the enemies, or the player, are defeated. </summary>
public class Encounter : Script
{
    public string ChallengeId = "warehouse_fight";
    public int Enemies = 5;

    private int _alive;
    private bool _running;

    // Call it when the player enters the area.
    public void StartFight()
    {
        _alive = Enemies;
        _running = true;
        ORS.Instance.BeginAttempt(ChallengeId);          // remembers how hard the game is now
    }

    // Call it for each enemy defeated.
    public void OnEnemyDefeated()
    {
        if (!_running || --_alive > 0) return;

        _running = false;
        ORS.Instance.EndAttempt(ChallengeId, true);      // fight won
        ORS.Instance.ReportSuccess("fight won");         // optional: lowers the frustration
    }

    // Call it when the player dies during the fight.
    public void OnPlayerDied()
    {
        if (!_running) return;

        _running = false;
        ORS.Instance.EndAttempt(ChallengeId, false);     // fight lost
        ORS.Instance.ReportFailure("player died");       // optional: raises the frustration
    }

    // Call it when the player leaves without fighting to the end.
    public void OnPlayerFled()
    {
        if (!_running) return;

        _running = false;
        ORS.Instance.CancelAttempt(ChallengeId);         // neither won nor lost
    }
}
```

A retry is a new attempt: call `BeginAttempt` again with the same id.

## The calls

| Call | What it does |
| --- | --- |
| `BeginAttempt(id)` | Starts a challenge and remembers the measured Difficulty of now. Several can be open, each with its own id. Starting again one that is open abandons the first. |
| `EndAttempt(id, success)` | Ends it: the skill learns once, with the difficulty **at the start**. Ignored if it is not open (called twice, never started, cancelled); with `DebugMode` a warning says so. |
| `CancelAttempt(id)` | Gives it up: it does not count. |
| `ReportAttempt(success, difficulty)` | A challenge that has just ended, in one call. `difficulty` (0-100) is optional: without it the measured Difficulty of now is used. With neither, nothing is learned and OIDDA says it once. |

An explicit `difficulty` must be on the **same scale** as the measured Difficulty, since the two are compared.

Attempts still open when the level changes or the manager is disabled are dropped, not counted as lost. The estimate is lost too, unless the game exports it before and imports it after:
see [Saving what OIDDA has learned](SavedLearning.md).

```csharp
PlayerExperience e = ORS.Instance.Experience;
float skill = e.Skill;            // 0-100: the difficulty at which the player wins half of the attempts
float trust = e.SkillConfidence;  // 0-1
float gap   = e.ChallengeGap;     // now moved toward Difficulty - Skill
```

### Several players (multiplayer)

Each player has their own estimate, with the Difficulty measured on their own values, and their own open challenges: the same id can be open for two players at once, and
ending it for one leaves it open for the other. The calls above follow the default player; for another one pass the player id first:

```csharp
ORS.Instance.BeginAttempt(playerId, "boss");
ORS.Instance.EndAttempt(playerId, "boss", playerWon);
ORS.Instance.ReportAttempt(playerId, playerWon, difficulty: 60f);
ORS.Instance.TryGetExperience(playerId, out var e);   // e.Skill, e.SkillConfidence
```

The same members are on `OIDDAContext`. They do nothing for a player that is not registered, and on a remote client (with a warning): report the attempts on the server.
The group Director has no skill estimate.

## How it works

An Elo / Rasch model ([sources](../REFERENCES.md)). Skill and difficulty are both 0-100, and `SkillScale` (`s`) is how many points make one logit:

```
P(success) = 1 / (1 + e^(-(skill - difficulty) / s))
skill     += s x K x (outcome - P)                       outcome = 1 or 0
```

The skill has an **uncertainty** `u` (a standard deviation, in points). `K` comes from it, so the first attempts move the skill a lot and later ones less:

```
each attempt:  1 / u^2 = 1 / u^2 + P (1 - P) / s^2       then K = u^2 / s^2
each minute:   u^2 = u^2 + SkillUncertaintyGrowth^2      never over SkillInitialUncertainty
confidence   = 1 - u / SkillInitialUncertainty           0 before any attempt
```

An attempt whose outcome was already certain (`P` near 0 or 1) teaches almost nothing.

**The gap** moves from the old one to the new one with the confidence `c` of the skill, everywhere it is used (`ChallengeGap`, the Director stress, the engagement,
`IsInFlowState` and the adjustment need of the DDA):

```
G = Difficulty - lerp(Performance, Skill, c)
```

`FlowLevelWeight` can also make the flow read how high skill and difficulty are, not only their gap: see [the experience model](ExperienceModel.md).

With no attempts, or no measured difficulty, it is exactly the old gap. `Performance` does not change and still drives the frustration.

| Field | Default | Meaning |
| --- | --- | --- |
| `UseSkillEstimate` | off | Turns the estimate on. |
| `SkillScale` | 15 | Points of difficulty for one logit. With 15, a challenge 15 points under the skill is won 73% of the times. Smaller: the outcome depends more sharply on the difficulty. |
| `SkillInitialUncertainty` | 25 | Uncertainty before any attempt, in points. |
| `SkillUncertaintyGrowth` | 3 | Uncertainty gained in one minute of game, in points. Larger: it follows a player who changes sooner, and is noisier. |
| `SkillUncertaintyGrowthPerDay` | 5 | Uncertainty gained in one real day between two sessions, when a saved skill is imported. |

## Limits

* The defaults are chosen by hand, not measured on players. `SkillScale` depends on your game: if a small change of difficulty decides the outcome, lower it.
* **A gap of 0 means that the player wins half of the attempts.** That is what the DDA steers toward with this option on, and may be harder than you want.
  Shift the thresholds of your Difficulty metrics, or pass a higher difficulty, to change what 0 means.
* The skill is only as good as the difficulty: if the Difficulty metrics miss what really makes a challenge hard, the error goes into the skill.
* One number for the whole game: a player good at shooting and bad at platforming gets something in between.
* The estimate lags behind a player who improves. In the tests (an attempt every 30 s, skill from 30 to 70 in one hour) it was about 5 points behind.
* The tests use simulated players that follow this same model. They show that the estimate works when the model is right, not that real players follow it.
