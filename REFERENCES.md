# References

Where the formulas of the **skill estimate**, the **level in the flow**, the **holdouts**, the **saved sessions**, the **forecast**, the **combat hold** and the **fuzzy logic** come from. "Heuristic" means that we chose it by hand, with no study behind it.
The formulas that were in OIDDA before (metrics, Director, experience model, profiling, attribution, adaptive learning) are not covered here.

A source here says where the *method* comes from. It does not say that the method makes a game better: nobody has tested OIDDA on players.

## How far each source was checked

* **Read**: the passage with the formula was read in the text of the paper.
* **Record only**: the title, authors, journal and pages were confirmed in a catalogue or an abstract. The full text was not read.
* **Abstract only**: known from extracts of the abstract. We tried to open the paper and could not.
* **Second hand**: known only from other works that describe it.

## Skill estimate (`SkillEstimator.cs`)

| Formula | Source |
| --- | --- |
| `P = 1 / (1 + e^(-(skill - difficulty) / s))` | Rasch model, in the form used with Elo ratings [1]. The scale `s` in points is ours. |
| `skill += s K (outcome - P)` | Elo rating [1]. The original book by Elo was not consulted. |
| `1/u^2 = 1/u^2 + P(1-P)/s^2`, `K = u^2/s^2` | Glicko [2], simplified: the difficulty is taken as known, so the factor `g(RD)` is 1; and each attempt is a rating period of its own. |
| `u^2 = u^2 + growth^2 x time`, never over the initial one | Glicko [2], step 1. Using it for minutes of game and for days away is ours. |
| `confidence = 1 - u / u0` | Heuristic. |
| Gap `= Difficulty - lerp(Performance, Skill, confidence)` | Heuristic. |
| Scale 15, initial uncertainty 25, growth 3 a minute and 5 a day | Heuristic. |

## Level in the flow (`PlayerExperienceModel.FlowLevelFactor`)

| Formula | Source |
| --- | --- |
| The idea: with the same balance, more flow when challenge and skill are both high | Board gamers [13]. Another study [14] uses challenge, skill and their absolute difference as separate predictors of the experience. Both are about challenge and skill as the person *perceives* them, not as a game measures them. |
| `flow x (1 - weight x confidence x max(0, 1 - L / reference))` | Heuristic. Neither study gives this formula. |
| Reference 50, suggested weight 0.5 | Heuristic. |

## Holdouts (`HoldoutExperiment.cs`)

| Formula | Source |
| --- | --- |
| Drawing at random, at each decision, whether to act | Micro-randomized trials [3]. Theirs are health interventions, not games. The block for the whole window, the exemption for frustration and the cooldown of a holdout are ours. |
| An interrupted holdout stays among the held out and is measured to the end | Intention to treat, or "treatment policy" [15]. It comes from clinical trials: there the interruption is a rescue medicine. Giving back the denied firing is ours. |
| Standard error of a difference between groups with different variances | Welch [4]. We use the error only, not his degrees of freedom: "two standard errors" is a rule of thumb. |
| Running mean and variance | Welford [5]. |
| Random numbers | SplitMix64 [6]. |
| Classes of strength (steps of a factor 1.4), 0.1 probability, 8 cases, frustration limit 50, second half of the window | Heuristic. |

## Saved sessions (`SessionPool.cs`, `SampleStats.cs`, `ConfigFingerprint.cs`)

| Formula | Source |
| --- | --- |
| Error from the sums of each session, with `S / (S - 1)` | Cluster-robust variance [7], for a difference of two weighted means. The paper gives `G / (G - 1)` as a simple correction that lessens the bias without removing it, and warns that with few clusters intervals are too narrow. |
| Never under the error with independent cases | Heuristic, for that last reason. |
| Weights `1 / (1 - p)` and `1 / p` | Inverse probability weighting [8]. Dividing by the sum of the weights is the Hajek form [9]. |
| `n' = (sum w)^2 / sum w^2` | Effective sample size of Kish [10]. |
| Putting two means and variances together | Chan, Golub and LeVeque [11]. |
| Half-life of the sessions, 30 days, 20 sessions, enough cases counted after the age weight | Heuristic. |
| Encryption of a state: AES-256-CBC, then HMAC-SHA256, keys from HKDF-SHA256 | Standard algorithms, in the implementation of .NET. Their specifications were not consulted. |
| Fingerprint of the config | FNV-1a, 64 bits [12]. Not cryptographic. |

## Forecast (`ShortfallEstimator.cs`, `PlaySegmentHistory.cs`) and combat hold (`DDEE.CombatHoldSeconds`)

| Formula | Source |
| --- | --- |
| Shortfall `= 1 - F(what is left)`, with `F` the normal distribution of the losses over time | Hamlet [16]. It warns that it is best for the near future, and less accurate with few samples. |
| Mean `n m` and variance `n v` over `n` seconds | The sum of independent losses, the assumption of [16]. |
| Mean and variance that fade with a half-life, the minimum time observed, 0 for a resource nobody uses | Heuristic. |
| Play segments: in a new one the past ones count `K / (K + n)`, and what is seen now `n / (n + K)` | Credibility theory, Buhlmann [19]. There `K` comes from the data (the variance inside a risk over the variance between risks); setting it by hand, and using it for the variance too, is ours. |
| Play segments: mean and variance of each one; putting them together | Welford [5]; Chan, Golub and LeVeque [11], with weights. |
| Play segments: the weight halved every 3, less weight to the short ones, `K` = 10, 10 segments, 600 seconds before one is closed | Heuristic. |
| Adaptive history: the past counts as `D K` seconds, with `D` between 0 and 1 | Power prior, Ibrahim and Chen [20]: the likelihood of the past data is raised to a power between 0 and 1. |
| Adaptive history: `D = (v/K) / (max(d^2, v/n + v/K) - v/n)` | Empirical Bayes estimate of that power for normal data, Gravestock and Held [21], in the closed form given by [22]. Using it at every second of a fight, with the variance of the history for both, is ours. [22] calls for caution with this method. |
| Adaptive history: `d / 1.5` in place of `d`, the worst second left out when more is lost than in the past, a deviation of at least half the mean | Heuristic. |
| Normal distribution | Abramowitz and Stegun, 26.2.17 [17]. |
| No decay of the intensity while the enemies engage the player | Left 4 Dead [18]. Ending the hold some seconds after the last report is ours. |

## Fuzzy logic (`ConditionBase.Degree`, `StrengthScaler.ScaleByDegree`)

| Formula | Source |
| --- | --- |
| A condition has a degree from 0 to 1, and what the rule does is a number, not a fuzzy set | Takagi and Sugeno [23]. Ours is the simplest form, known as zero-order Sugeno, and only a part of it: **one rule at a time**. Their last step, the mean of what the rules say weighted by their degrees, is **not** done here: each rule moves its value on its own, by its degree. |
| AND = lowest degree, OR = highest | Zadeh [24]. |
| A straight ramp around the threshold, 0.5 at the threshold | A common shape, chosen by hand. |
| Whole numbers rounded to the nearest; bool, string and the like from 0.5 up | Heuristic. |
| Learned strength x degree, with the two kept apart in the learning | Ours. |

## Sources

1. R. Pelanek, *Applications of the Elo rating system in adaptive educational systems*, Computers & Education, 2016. [doi:10.1016/j.compedu.2016.03.017](https://doi.org/10.1016/j.compedu.2016.03.017). **Read** (accepted manuscript): the logistic form, and its close relation to the Rasch model.
2. M. E. Glickman, *The Glicko system*, [glicko.net/glicko/glicko.pdf](http://www.glicko.net/glicko/glicko.pdf). **Read**. The paper behind it: *Parameter estimation in large dynamic paired comparison experiments*, Journal of the Royal Statistical Society C 48(3), 377-394, 1999: **record only**.
3. P. Klasnja et al., *Microrandomized trials: An experimental design for developing just-in-time adaptive interventions*, Health Psychology 34(S), 1220-1228, 2015. [PMC4732571](https://pmc.ncbi.nlm.nih.gov/articles/PMC4732571). **Read** (the passage on randomization).
4. B. L. Welch, *The generalization of "Student's" problem when several different population variances are involved*, Biometrika 34, 28-35, 1947. **Record only**.
5. B. P. Welford, *Note on a method for calculating corrected sums of squares and products*, Technometrics, 1962. **Second hand**: we did not find the article itself, nor confirm its volume and pages.
6. G. L. Steele Jr., D. Lea, C. H. Flood, *Fast splittable pseudorandom number generators*, OOPSLA 2014, 453-472. **Record only**. The constants of our code were not compared with the paper.
7. A. C. Cameron, D. L. Miller, *A practitioner's guide to cluster-robust inference*, Journal of Human Resources 50(2), 317-372, 2015. [doi:10.3368/jhr.50.2.317](https://doi.org/10.3368/jhr.50.2.317). **Read** (sections on the variance, on its correction and on few clusters).
8. D. G. Horvitz, D. J. Thompson, *A generalization of sampling without replacement from a finite universe*, Journal of the American Statistical Association 47(260), 663-685, 1952. **Record only**.
9. J. Hajek, 1958. **Second hand**: known from works that cite it; we could not confirm title and journal.
10. L. Kish, *Survey Sampling*, 1965. **Second hand**: a book we did not consult; works that cite it credit it with the effective sample size of weighted samples.
11. T. F. Chan, G. H. Golub, R. J. LeVeque, *Updating formulae and a pairwise algorithm for computing sample variances*, Stanford report STAN-CS-79-773, 1979. **Record only**.
12. *The FNV Non-Cryptographic Hash Algorithm*, [RFC 9923](https://www.rfc-editor.org/rfc/rfc9923), 2026 (Informational, not endorsed by the IETF). **Record only**; the two constants match those given by several other sources.
13. Wojtasinski, Tuznik, Jankowski, Cudo, *Analyzing skill-challenge interaction and flow state: Insights from response surface analysis among board gamers*, Journal of Happiness Studies 26(3), 2025. [doi:10.1007/s10902-024-00846-4](https://doi.org/10.1007/s10902-024-00846-4). **Abstract only**.
14. G. B. Moneta, M. Csikszentmihalyi, *The effect of perceived challenges and skills on the quality of subjective experience*, Journal of Personality 64, 275-310, 1996. **Abstract only**.
15. ICH, *E9(R1) Addendum on estimands and sensitivity analysis in clinical trials*, [EMA](https://www.ema.europa.eu/documents/scientific-guideline/ich-e9-r1-addendum-estimands-sensitivity-analysis-clinical-trials-guideline-statistical-principles_en.pdf). Known from extracts found by a search; the full text was not read.
16. R. Hunicke, V. Chapman, *AI for Dynamic Difficulty Adjustment in Games*, Northwestern University. [Hamlet.pdf](https://users.cs.northwestern.edu/~hunicke/pubs/Hamlet.pdf). **Read** (the sections on damage, inventory and shortfalls).
17. M. Abramowitz, I. A. Stegun, *Handbook of Mathematical Functions*, 1964. **Second hand**: the book was not consulted. The result was compared with known values of the distribution.
18. M. Booth, *The AI Systems of Left 4 Dead*, Valve, 2009. [Slides](https://cdn.fastly.steamstatic.com/apps/valve/2009/ai_systems_of_l4d_mike_booth.pdf). **Read** (the slides on adaptive dramatic pacing).
19. H. Buhlmann, *Experience rating and credibility*, ASTIN Bulletin 4(3), 199-207, 1967. [Cambridge](https://www.cambridge.org/core/journals/astin-bulletin-journal-of-the-iaa/article/experience-rating-and-credibility/B9A879CE4A73397C653963B474A7F954). **Record only**; the formula is known from other works that describe it.
20. J. G. Ibrahim, M.-H. Chen, *Power prior distributions for regression models*, Statistical Science 15(1), 46-60, 2000. [doi:10.1214/ss/1009212673](https://doi.org/10.1214/ss/1009212673). **Record only**.
21. I. Gravestock, L. Held, *Adaptive power priors with empirical Bayes for clinical trials*, Pharmaceutical Statistics 16(5), 349-360, 2017. [doi:10.1002/pst.1814](https://doi.org/10.1002/pst.1814). **Record only**.
22. *Comparison of Bayesian methods for extrapolation of treatment effects: a simulation study*, 2025. [arXiv:2504.01949](https://arxiv.org/abs/2504.01949). **Second hand**: the formula (appendix A.3) is known from an automatic summary of the page, not from the text itself. We derived it again and found the same.
23. T. Takagi, M. Sugeno, *Fuzzy identification of systems and its applications to modeling and control*, IEEE Transactions on Systems, Man, and Cybernetics SMC-15(1), 116-132, 1985. [doi:10.1109/TSMC.1985.6313399](https://doi.org/10.1109/TSMC.1985.6313399). **Record only**; the method, and the name "zero-order", are known second hand.
24. L. A. Zadeh, *Fuzzy sets*, Information and Control 8(3), 338-353, 1965. [doi:10.1016/S0019-9958(65)90241-X](https://doi.org/10.1016/S0019-9958%2865%2990241-X). **Record only**; the use of minimum and maximum is known second hand.
