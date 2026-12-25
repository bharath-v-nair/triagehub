# 0050: A public page with totals only: whole weeks, at least 7 days old, rounded before they are added up

**Status:** Accepted, 25 Dec 2026.

## Context
A page that anyone may open shows what the study does: how many patients the hospitals triage. No sign-in protects it, so the figures themselves must be safe. Two things can go wrong. A small count, or the difference between two figures, can point to one person. And a waiting time per hospital or per study phase would publish the result of a trial that is still running.

## Decision
- **One page, `/public`, and one answer, `GET /api/v1/public/figures`.** It takes no input, so nobody can ask for a finer cut. It reads only the daily totals of the hospitals (ADR 0039), a table without any patient, visit or staff field. Training patients are not in it.
- **What it shows:** arrivals per week for the last 12 weeks, for the study and for each hospital, and one waiting time: the median from arrival to triage, for all hospitals together.
- **What it does not show, and says so:** waiting times per hospital, and anything by study phase. The hospitals start TriageHub at different dates, so such a figure is an early result of the trial. The research team owns the moment of publishing it.
- **Whole weeks only, late.** A week runs from Monday to Sunday (IST) and appears when it ended at least 7 days ago. Nothing can be linked to "the person who came in last night".
- **Small counts are hidden, the rest is rounded.** A hospital's week under 10 arrivals gives no figure. The page does not say if it was small or if there was no data. Every other weekly count is rounded to the nearest 10.
- **Totals are sums of the figures shown,** never of the exact ones. So no total minus its parts gives a hidden count, and a late correction of one patient does not show as "one more than yesterday".
- **The waiting time** uses only the weeks that are shown, and needs at least 100 triaged patients.
- **Off by default** (`PublicFigures:Enabled`). When off, the address does not exist. A hospital group must decide to publish. The local stack and the hosted demo switch it on.
- **Cached and limited.** The server computes the answer at most once an hour, and browsers may keep it for that hour. It is the only answer that may be kept; it sets no cookie. Each internet address gets 60 calls a minute, counted apart from sign-in, so readers of the page cannot lock out the nurses behind the same address.
- **"Demo data" is on the page at all times** while any row behind it is generated.

## Consequences
- The figures do not match the internal overview exactly. The page says that they are rounded.
- A very quiet hospital shows no figure for most weeks. That is the purpose.
- The hourly copy is per server. Two servers compute it twice, which costs two small reads.

## Alternatives rejected
- **Hide small counts but show exact totals:** the total minus the other six hospitals gives the hidden count.
- **Random noise (differential privacy):** stronger in theory, but two readers would see figures that do not add up, and rounding is enough for counts of this size with no other cut offered.
- **Waiting times per hospital:** the most interesting figure, and the one that would harm the trial.
- **A file made every night:** one more job to watch, for a read that takes milliseconds.
