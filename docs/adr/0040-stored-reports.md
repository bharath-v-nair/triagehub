---
status: accepted
date: 2026-12-24
---

# 0040 Reports: made by a job, stored with a hash, revised and never changed

Builds screen S16 of `docs/users-and-screens.md` on the figures of ADR 0039. Keeps ADR 0006 (site isolation) and ADR 0011 (audit).

## Context
G.O. 998/2020 asks each hospital for a consolidated report every month, sent to the Director of Health Services or of Medical Education. Managers also want the day and the week, and a study funder wants progress. A report that is worked out again each time it is opened can show other numbers than the paper that was sent, because an offline tablet can deliver a triage days later.

## Decision
1. **A job makes the reports** each morning after 06:00 IST: the day before, the week from Monday to Sunday, and the calendar month. It looks every five minutes, so a server that slept catches up.
2. **A report is stored as data and never changed.** The database refuses a change or a removal. Each has a SHA-256 of its content, checked each time it is opened. A report that does not match is not shown.
3. **Late data makes a new revision.** The job looks again at the last 14 days, 4 weeks and 2 months. The same content makes nothing new. A report shows the visits as they stood at 06:00 after the period, never at the clock; otherwise normal care after 06:00 would change the content. The page lists the revisions and says when an earlier one was forwarded.
4. **Totals are the larger of the daily rollup and the arrivals.** An arrival can come in after the rollup. Zones, waits and outcomes come from the arrivals. Where there are fewer arrival records than arrivals, the report says "detail from N of M arrivals".
5. **TriageHub sends nothing.** A person prints the report or saves it as PDF, sends it, and records to whom. Opened and forwarded are rows of their own, once for each person, and go into the audit log. The progress report goes to the funder only, and a hospital's report never does.
6. **The funder report shows progress only:** arrivals, complete records, and switches against the plan. It does not compare the two study periods. That belongs to the analysis plan.

## Consequences
- The order gives no layout for the monthly report. The layout is ours, and a hospital may have to copy the numbers into another form.
- A daily report cannot say who stayed over 24 hours, because that is not known at 06:00. The weekly and monthly reports say it as known at 06:00 after the period.
- A switch that is approved after the month ended is in the next progress report, not in that one.
- Data that arrives later than the look-back does not reach a report. The dashboard and the research copy have it.
- A change of a definition gives new revisions inside the look-back, and leaves older reports as they were sent.
- A hash in the same database shows a mistake or a change by someone who does not know it. It does not stop a person with full rights, who can compute it again.

## Considered options
| Option | Why not |
|---|---|
| Work the report out on opening | The numbers can differ from what was sent. |
| Store PDF files | Large, hard to compare, and a PDF library to keep. The print view gives the same page. |
| Send by e-mail | Needs a mail service, and a wrong address sends hospital figures outside. |
