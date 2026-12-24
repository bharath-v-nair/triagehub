---
status: accepted
date: 2026-12-24
---

# 0039 Reporting: figures read across modules with SQL, one set for the dashboard and the reports

Builds screens S9, S16, S13 and S10 of `docs/users-and-screens.md`. Keeps ADR 0002 (modules), ADR 0006 (site isolation), ADR 0024 (stuck patients and targets) and ADR 0026 (LWBS).

## Context
A hospital manager asks "how is my ED right now, and today?". The answer needs arrivals, triages, doctor times, dispositions and exits at once. They belong to two modules. Asking each module through its contract would mean several lists of thousands of ids for one table of numbers, and a second set of definitions when the monthly report needs the same numbers.

## Decision
1. **One module, `Reporting`.** No other module depends on it.
2. **A reporting read may cross modules with SQL, select only.** This is the rule that the research copy already follows (ADR 0033). A write never crosses. Row-level security still limits the role to its own site.
3. **What is true "now" comes from the module that owns it:** who is open, in which zone, with which timer (`IOpenArrivals`). That state has fail-safe rules, and a second copy of them would drift.
4. **One set of figures.** `SiteFigures` holds the definitions; the dashboard and every report use it, so two screens cannot show two answers.
   - The zone is the one of the first triage by clinical time; a Red lowered without a doctor stays Red, as on the board. A wait runs from arrival. A doctor who sees the patient before any triage ends the wait for triage.
   - The target is the one of the most urgent of the zone given and the zone of the rules, on the device and on the server; rules that could not decide count as Yellow at least.
   - A wait is within the target, over it, or not decided yet. A patient who left before being seen counts as over: leaving must not improve the figure.
5. **A typical day** is the mean number of arrivals of the closed days in the last 28 days, spread over the hours as in the last 180 days. With fewer than 7 closed days, or 100 arrivals, the screen says that there is no typical day yet.
6. **The groups are those of the board.** Patients open over 24 hours without a decision are counted apart, because one forgotten record would otherwise be the longest wait for days; a Red never is. "No signs of life" and recorded deaths have their own counts. The top line never says that all is well while a record is open over 24 hours. A wait past the Red target comes first, also when only the rules said Red.

## Consequences
- A change of a clinical table can break a report. The integration tests run the real SQL against the real schema, so CI finds it.
- The targets are written twice, here and in the web board. They move to the rule version when the protocol sets them.
- The typical day needs the daily rollup. A nightly job in the Trial module writes it from the visits (`DailyTotals`, just after midnight and again before the reports at 06:00), with the definitions of the overview. Each day is judged at 06:00 the next morning, never by the clock, so a second count gives the same figures. It catches up after missed nights and counts the last 93 days again for late offline triages, as far back as a report is looked at again. It never replaces generated history. The hosted demo has it off: its feed writes the closed days.
- A day without arrivals gets no row, so a day of outage does not lower the typical day. A part of a day does: nothing records those hours. With fewer than 7 closed days the screen says that there is no typical day.
- Door-to-triage uses the first triage by clinical time here, and the first received on the overview. After a late offline triage the two can differ.
- The typical day does not know weekdays or festivals. The screen calls a difference real only when it is more than twice the spread that chance gives.
- The dashboard writes no audit row: it holds counts of one hospital, for that hospital's manager, and it asks again every minute.

## Considered options
| Option | Why not |
|---|---|
| Only contracts between modules | Many calls and id lists for one table, and definitions spread over modules. |
| The nightly research copy | A day old, de-identified for another purpose, and it mixes research corrections into hospital figures. |
| Counters kept up to date by events | Fast, but a late offline triage or a merged patient makes them wrong, and nobody sees it. |
