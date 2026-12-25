# 0050: A public page with totals only: whole weeks, at least 7 days old, rounded before they are added up

**Status:** Accepted, 25 Dec 2026.

## Context
A page that anyone may open shows what the study does: how many patients the hospitals triage. No sign-in protects it, so the figures themselves must be safe. Three things can go wrong. A small count, or the difference between two figures, can point to one person. A waiting time can publish the result of a trial that is still running. And readers can take the database from the staff.

## Decision
- **One page, `/public`, and one answer, `GET /api/v1/public/figures`.** It takes no input, so nobody can ask for a finer cut. It reads only the daily totals of the hospitals (ADR 0039), a table without any patient, visit or staff field. Training patients are not in it.
- **What it shows:** arrivals per week for the last 12 weeks, for the study and for each hospital. Nothing else.
- **What it does not show, and says so:** any waiting time, and anything by study phase. The hospitals start TriageHub at different dates. Even one waiting time for all hospitals together would show the result early: before the first start it is a pure "before" figure, after the last start a pure "after" figure, and anyone can save both. The research team owns the moment of publishing it.
- **Whole weeks only, late.** A week runs from Monday to Sunday (IST) and appears when it ended at least 7 days ago. Nothing can be linked to "the person who came in last night".
- **Small counts are hidden, the rest is rounded.** A hospital's week under 10 arrivals gives no figure. The page does not say if it was small or if there was no data. Every other weekly count is rounded to the nearest 10.
- **Totals are sums of the figures shown,** never of the exact ones. So no total minus its parts gives a hidden count.
- **Off by default** (`PublicFigures:Enabled`). When off, the address does not exist. A hospital group must decide to publish. The local stack and the hosted demo switch it on.
- **Cached.** The server computes the answer at most once an hour, and browsers may keep it for that hour. It is the only answer that may be kept; it sets no cookie.
- **Apart from the staff's work.** The address stands outside the API group, so a call takes no connection from the pool of the clinical screens. One computation runs at a time, for 5 seconds at most. When it fails, readers get the last answer, up to a day old, and the next try is 30 seconds later. Each internet address gets 60 calls a minute, counted apart from sign-in, so readers cannot lock out the nurses behind the same address.
- **"Demo data" is on the page at all times** while any row behind it is generated.

## Consequences
- **A late correction can change a shown figure.** The daily totals of the last 93 days are counted again (ADR 0039). Somebody who saves the page every day and sees 10 become 20 knows that the exact count crossed 15. They learn a hospital's weekly count, not who came. We accept this.
- The figures do not match the internal overview exactly. The page says that they are rounded.
- A very quiet hospital shows no figure for most weeks. That is the purpose.
- The hourly copy is per server. Two servers compute it twice, which costs two small reads.

## Alternatives rejected
- **Hide small counts but show exact totals:** the total minus the other six hospitals gives the hidden count.
- **Random noise (differential privacy):** stronger in theory, but two readers would see figures that do not add up, and rounding is enough for counts of this size with no other cut offered.
- **A median waiting time for all hospitals together:** it was in the first version. A review showed that two readings, months apart, give the trial's before-and-after result.
- **A file made every night:** one more job to watch, for a read that takes milliseconds.
