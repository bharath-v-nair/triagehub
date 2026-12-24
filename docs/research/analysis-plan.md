# Statistical analysis plan

Version 1.5, 24 December 2026. Version 1.0 was written before the analysis code and before any result was read; §13 lists what changed since.

> **Demonstration on demo data.** Every visit is generated (ADR 0008). The effect in the data is invented and planted on purpose, so that the method can be checked against a known answer. No hospital and no funder ran this study or found these results.

The content follows the published guidance for analysis plans [1] and the CONSORT extension for stepped-wedge cluster trials [2].

## 1. Question
Does triage with TriageHub, compared with paper triage, shorten the time from arrival to first triage in the emergency departments of seven hospitals?

| Part | Here |
|---|---|
| Population | Every visit to the emergency department of the seven hospitals in the study, all ages |
| Intervention | Triage recorded in TriageHub |
| Comparison | Paper triage, keyed in later (control) |
| Main outcome | Door-to-triage time |
| What is estimated | The ratio of typical (geometric mean) door-to-triage times, TriageHub ÷ control, by the **planned** schedule |

The planned schedule decides the group of a visit, whatever the hospital used that day. This is the intention-to-treat rule: a late switch cannot make the result look better.

## 2. Design
- **Stepped wedge:** all hospitals start on paper. One hospital moves to TriageHub at each step, until all use it.
- 7 hospitals (S01 to S07), 8 periods (0 to 7) of 30 days, 1 July 2026 to 25 February 2027. All are control in period 0, and all are TriageHub in period 7.
- 56 hospital-periods: 28 control and 28 TriageHub.
- A visit belongs to one hospital-period, by its day of arrival.
- **Order of the hospitals:** the demo schedule goes from S01 to S07. It was not drawn at random. A real study must draw the order at random and report how (CONSORT item 8).
- Staff and patients know the group. The outcome is a difference of two recorded times, not an opinion.
- One final analysis. No interim look, so no correction for repeated looks.

## 3. Data
- Input: one data freeze (ADR 0033), never the live database. The program compares every file with the SHA-256 in `manifest.json` first and stops if one differs.
- The demo data keeps 1 in 20 visits. Counts are therefore small; a real study would have about 20 times more.

**Who is counted**

| Step | Rule | Reason |
|---|---|---|
| Leave out | `duplicate_confirmed` = 1 | The hospital confirmed a second registration of one visit |
| Leave out | no `period_index` or `site_mode` | Not in the study schedule |
| Leave out | `brought_dead` = 1 | Not triaged by rule |
| **Study set** | what is left | Base for all outcomes |
| Not in the main outcome | no `arrived_at` | Only a paper form can leave it blank. No time to measure. The flow table has this step only when there is such a visit |
| Not in the main outcome | no `triaged_at` | No time to measure |
| Not in the main outcome | `triaged_at` before `arrived_at` | The time cannot be true |
| **Main outcome set** | what is left | Base for the main result |

The flow table shows the count at each step, by group.

## 4. Outcomes
| Outcome | Definition | Base |
|---|---|---|
| **Main:** door-to-triage | `triaged_at` − `arrived_at`, in minutes. Under half a minute counts as half a minute, because the model uses the logarithm | Main outcome set |
| Completeness | All five vital signs (respiratory rate, SpO2, heart rate, systolic pressure, temperature) recorded and possible for a person | Triaged visits |
| Left without being seen | `disposition` = `absconded` and no `first_doctor_at` | Study set, without paper forms that have no `disposition`: their outcome is not known. `absconded` on paper with no doctor time counts as not seen, because the register is where a contact would be written |
| Zone lowered without a reason | `override_reason_missing` = 1 | Triaged visits recorded in TriageHub. The paper form has no place for a reason, so for a paper row it is **not known**, never "missing". Paper rows are left out of the count and of the comparison. If a group then has no visit, the outcome is not available |
| Re-triage on time | `retriage_on_time` ÷ `retriage_due`. A re-triage is due when its due time came while the patient was in the department. It is on time when the next triage was made by then. Without 5 or more patients behind each count, it is not shown | Re-triages due, of the study set. A visit with a due time that was not stored is left out and counted in the data quality table |

"Possible" uses the limits of the data checks (`docs/lld/phase-2.md` §4).

## 5. Main analysis
A **linear mixed model** on the natural logarithm of the minutes:

`log(minutes) = period + TriageHub + hospital + hospital-in-period + rest`

- `period`: eight fixed steps, so that a change over calendar time is not taken for an effect of TriageHub. In this design calendar time and TriageHub rise together, so a plain before-and-after comparison is not valid [3].
- `TriageHub`: 0 or 1. This is the result. Its exponential is the ratio of times.
- `hospital`: random. Hospitals differ from each other.
- `hospital-in-period`: random. One hospital also differs from month to month. Without this term the interval would be too narrow.
- Fitted by restricted maximum likelihood (REML).
- **Interval:** 95%, from a t distribution with 41 degrees of freedom (56 hospital-periods − 7 hospitals − 7 period steps − 1 effect). Seven hospitals are too few for the normal distribution.
- Two-sided test at 5%. Only this outcome is tested to decide.
- Reported as a ratio, and also as minutes: the typical time in each group, with the hospitals and periods weighted equally.
- The triage zone is **not** in the model. It is set at the triage itself, so it can be changed by TriageHub.

## 6. Secondary outcomes
Yes-or-no outcomes are analysed as the share in each hospital-period. A weighted linear regression (weight = visits; for re-triage on time, re-triages due) has hospital, period and TriageHub as fixed terms. The result is a difference in percentage points with a 95% interval (41 degrees of freedom when every hospital-period has data). These outcomes support the main one. Their intervals are not corrected for the number of outcomes, so none of them alone proves an effect.

If an outcome has fewer than 10 events in total, only the counts are shown, without a model.

## 7. Missing data
- The report shows how many times and vital signs are missing, by group.
- The main analysis uses visits with a valid time. This is right if a missing time does not depend on the time itself. That cannot be proved from the data.
- Limit check: every triaged visit whose time cannot be true, and every untriaged visit that was not brought dead, gets the 95th percentile of its own hospital-period. A paper form without an arrival time is left out: the blank says nothing about the wait. The report shows if the conclusion changes.
- Missing vital signs count as not complete. Nothing is filled in.
- Not known for a paper form, so paper rows are left out of these counts: the reason for a lowered zone, a phone number and its reason, the time of the next triage, and a late entry (every form is keyed in later). A paper form with no outcome is left out of "left without being seen".

## 8. Sensitivity checks
Each one answers "does the result depend on this choice?"

| Check | Change |
|---|---|
| S1 Hospital-period summaries | Mean log time per hospital-period, equal weights, hospital and period as fixed terms |
| S2 Permutation test | Compares the S1 result with all 5,040 possible orders of the seven hospitals. Needs no assumption about the shape of the data [4]. It assumes a random order, which the demo does not have |
| S3 Settling-in time | Leaves out the first 7 days after each switch |
| S4 Suspected duplicates | Also leaves out visits that the duplicate check finds and the hospital has not answered |
| S5 Late entries | Leaves out triages received more than 60 minutes after their time. A paper form stays in: it is always keyed in later |
| S6 Missing times | The limit check of §7 |
| S7 Effect differs by hospital | Adds a random TriageHub effect per hospital. t distribution with 6 degrees of freedom (7 hospitals − 1) |

## 9. Subgroups
The main model is repeated by zone (red, yellow, green), age (under 15, 15 to 59, 60 and over; unknown shown as a count), way of arrival (walk-in, ambulance, other) and time of arrival (08:00 to 19:59, 20:00 to 07:59). Zone is recorded after the switch, so that subgroup can be biased. Subgroups are for ideas only; no one of them is a finding.

In the tables of patient features and outcomes, a count of 1 to 4 people is hidden (ADR 0033), and with it the next smallest one when the total would give it away. The flow table and the counts of data faults are exact: they count records.

## 10. Check of the method
The generator's planted effect is known, so the method can be scored. The rules are fixed here, before the runs:

| Check | How | Accepted when |
|---|---|---|
| Recovery | The analysis of the freeze, compared with the planted ratio 11 ÷ 24 = 0.458 | Shown, no limit: one interval in 20 misses |
| Bias | 200 generated trials with the planted effect | Mean log ratio within 0.01 of the planted one |
| Coverage | The same 200 trials | 92% to 98% of the 95% intervals hold the planted ratio |
| False positives | 200 generated trials with no effect | 2% to 8% are significant at 5% |
| Harder data | Hospital changes that carry over from month to month, which the generator does not plant | Shown with its cost, whatever it is |

## 11. Sample size and power
By simulation from the same model, because the usual formulas assume equal period sizes. It shows the power for several effects and sample shares, and the smallest effect that has 80% power. It is a planning tool. Power is never computed from the effect that was found.

## 12. Limits known before the start
- Seven hospitals are few. The interval depends on the t distribution and on the hospital-in-period term.
- The demo effect does not grow or fade with time since the switch, and does not differ between hospitals. A real one might.
- The data comes from a generator with a shape close to the one the model assumes. Recovery shows that the program is right. It does not show that the model fits a real hospital.
- Re-triage on time (added in version 1.4): one long stay gives many re-triages, and a late one moves the later due times. A patient whose exit was not recorded counts as still there. When two triages conflict, the board keeps the earlier due time and the study counts by the stored times.

## 13. Tools and reproduction
Python with pinned versions, `pandas` and `statsmodels`, in `analysis/`. One command turns a freeze into the same numbers, figures and report each time. Any change to this plan after version 1.0 goes in the table below, with its reason, and in the report.

| Version | Date | Change |
|---|---|---|
| 1.0 | 24 Dec 2026 | First version |
| 1.1 | 24 Dec 2026 | §9: says which tables hide small counts and which are exact. No change to any analysis. Made after the first run of the program |
| 1.2 | 24 Dec 2026 | §8 S7: states the degrees of freedom. §9: one hidden count also hides a second one. The program now fits the main model from the totals of each hospital-period, because the general routine could stop at a wrong optimum in small subgroups; the model is the same. Made after a review that had seen the first results |
| 1.3 | 24 Dec 2026 | §10: a second set of 400 trials with the effect (seeds 1001 to 1400) and the score of check S1 on all trials, to explain a small bias seen in the first set. §10 harder data and §11: the simulations are analysed as check S1, because it takes one step where the main model takes a search. No change to any analysis of the freeze. Made after the results were seen |
| 1.4 | 24 Dec 2026 | **Added after the first results were seen.** §4, §6: re-triage on time is now analysed. Version 1.0 named the outcome, but the freeze did not hold the due times, so its exact definition (what counts as due and as on time) and its analysis were written only now. The application now stores the due time of each triage, and a new freeze replaces the first one: the same generated visits, with their re-triages added. The size of this effect in the demo data was already public in the generator's parameters. No change to the main model or to any other outcome |
| 1.5 | 24 Dec 2026 | **Added after the first results were seen.** Rules for keyed-in paper forms (`source` = `paper`), which the freeze can now hold. §3: a visit without an arrival time. §4, §7: a missing reason for a lowered zone is not known on paper, so paper rows are left out of that count and comparison, and of the counts of late entries and of times of the next triage. A paper form without an outcome is left out of "left without being seen", and one without an arrival time out of check S6. §8 S5: paper forms stay in. The committed freeze holds no paper rows, so none of its results changed. It still carries version 1.4 |

## Sources
1. Gamble C, et al. Guidelines for the content of statistical analysis plans in clinical trials. *JAMA* 2017;318:2337. <https://doi.org/10.1001/jama.2017.18556>
2. Hemming K, et al. Reporting of stepped wedge cluster randomised trials: extension of the CONSORT 2010 statement with explanation and elaboration. *BMJ* 2018;363:k1614. <https://doi.org/10.1136/bmj.k1614>
3. Hussey MA, Hughes JP. Design and analysis of stepped wedge cluster randomized trials. *Contemporary Clinical Trials* 2007;28:182–191. <https://doi.org/10.1016/j.cct.2006.05.007>
4. Thompson JA, et al. Robust analysis of stepped wedge trials using cluster-level summaries within periods. *Statistics in Medicine* 2018;37:2487–2500. <https://doi.org/10.1002/sim.7668>
