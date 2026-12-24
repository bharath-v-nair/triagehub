# Check of the study analysis on generated trials

Measured on 24 December 2026 by the rules of the [analysis plan](analysis-plan.md) §10 and §11, version 1.3. All numbers are in [`analysis/results/method.json`](../../analysis/results/method.json).

> **Demonstration on demo data.** Every trial here is generated and its effect is planted. This page says how well the method works. It says nothing about TriageHub in a real hospital.

## 1. Why
The demo data has a known answer: the typical door-to-triage time is 24 minutes on paper and 11 minutes with TriageHub, a ratio of 11 ÷ 24 = 0.458. A real study never knows its answer. Here the analysis can be scored: run it on many trials and count how often it is right.

## 2. Result
The limits were fixed before the runs. Each trial is a whole study of seven hospitals, eight periods and about 13,700 visits. The 200 trials with no effect are the same 200 trials with the effect taken out, not new ones, so the two sets of rows support each other less than two separate sets would.

| Check | Limit | Measured | |
|---|---|---|---|
| Recovery: the freeze of the final analysis | none | 0.435 (95% interval 0.405 to 0.468). It holds 0.458 | Shown |
| Bias: 200 trials, seeds 1 to 200 | within 0.01 on the log scale | −0.0061 (standard error 0.0026). Mean ratio 0.456 | Met |
| Coverage: the same trials | 92% to 98% | 95.0% (91.0 to 97.3) | Met |
| False positives: 200 trials with no effect, seeds 1 to 200 | 2% to 8% | 4.5% (2.4 to 8.3) | Met |

The numbers in brackets for a share are its own 95% interval: 200 trials can only say so much.

## 3. A small bias that is real
The bias in the first set is inside the limit, but it is more than twice its standard error. So the check was repeated on 400 trials with fresh seeds. **This second set was not in the plan. It was added after the first result was seen.** Check S1 of the plan was then scored on the same trials.

| Trials with the planted effect | Main model: bias | Main model: coverage | Check S1: bias | Check S1: coverage |
|---|---|---|---|---|
| Seeds 1 to 200 | −0.0061 (0.0026) | 95.0% | 0.0011 (0.0027) | 95.0% |
| Seeds 1001 to 1400 | −0.0091 (0.0017) | 96.8% | −0.0019 (0.0018) | 96.8% |

The number in brackets is the standard error. The bias is real, and it makes the effect look about 1% stronger than it is (a ratio of 0.454 in place of 0.458). The estimate is inside the limit of 0.01, but close to it: the 95% interval of the second set is −0.012 to −0.006, so a bias a little over the limit is possible.

**Cause.** The main model treats the hospitals as a random draw, so a part of its answer comes from comparing one hospital with another. That is fair when the order of switching is drawn at random. The demo hospitals always switch in the same order, S01 to S07, and each has a fixed speed of its own. The same small error therefore comes back in every trial and does not average out. This can be calculated without any trial: with the seven planted hospital speeds and the spreads measured on the freeze, the order S01 to S07 gives a bias of −0.0097. Over all 5,040 possible orders it is between −0.028 and 0.028, and exactly 0 on average (`test_the_small_bias_comes_from_the_fixed_order_of_the_hospitals`). Check S1 gives each hospital its own fixed level, so the fixed differences between hospitals do not enter its answer, and it does not have this bias.

**What this means for the result.** The main model stays the main model: it was chosen before any result was read. The S1 figure is shown beside it, and here it is the safer of the two:

| On the data freeze | Ratio | 95% interval |
|---|---|---|
| Main model | 0.435 | 0.405 to 0.468 |
| Check S1 | 0.440 | 0.408 to 0.474 |

Both give the same conclusion. A real study must draw the order at random (CONSORT item 8). If it cannot, its plan should name the S1 model as the main one from the start.

## 4. Harder data
The generator gives each month its own change. In a real hospital a good or bad month often carries over to the next one, which the model does not know. This part uses 4,000 quick simulations for each row, analysed as check S1.

| How much of a month's change stays the next month | Coverage of the 95% interval |
|---|---|
| None | 95.2% |
| 30% | 92.9% |
| 60% | 92.2% |
| 90% | 93.0% |

The interval is then a little too narrow: it misses about 1 time in 13, not 1 in 20.

## 5. Sample size and power
Power is the chance that the study finds an effect that is really there. Each value is the share of 4,000 simulated studies with a significant result, analysed as check S1. "Spread" is how much one hospital differs from month to month, on the log scale. The demo data has about 0.07.

| Spread | Visits used | Ratio 0.95 | 0.92 | 0.90 | 0.85 | 0.80 | Smallest effect with 80% power |
|---|---|---|---|---|---|---|---|
| 0.07 | 1 in 20 | 26% | 57% | 78% | 99% | 100% | 0.90 |
| 0.07 | Every visit | 33% | 70% | 86% | 100% | 100% | 0.91 |
| 0.14 | 1 in 20 | 12% | 22% | 32% | 63% | 88% | 0.82 |
| 0.14 | Every visit | 12% | 25% | 34% | 68% | 91% | 0.83 |

- **The design has about 80% power for a time that is 10% shorter**, if the months of a hospital differ as little as in the demo data. If they differ twice as much, the time must be about 17% to 18% shorter.
- **Twenty times more visits hardly help.** The number of hospitals and periods sets the limit, not the number of visits.

## 6. Limits
- The generator has nearly the shape that the model assumes. This check shows that the program is right. It does not show that the model fits a real hospital.
- The planted effect is the same in every hospital and does not change with time.
- The power figures use the 1 in 20 sample and the full number of visits of the demo. A real study needs its own numbers.

## 7. Do it again
The commands are in [`analysis/README.md`](../../analysis/README.md#check-of-the-method). The quick simulations run again in every CI build and must give the same numbers. The 800 whole trials are too many for CI.
