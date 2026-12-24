# 0043: Training mode keeps practice out of the clinical tables; a hospital is ready when four facts say so

**Status:** Accepted, 24 Dec 2026

## Context
Staff must practise triage before their hospital switches. Practice patients must never reach the board, the counts, the reports or the research copy: one made-up Red in the trial data is a wrong result, and one on the board pulls a doctor from a real patient (hazard H17).

ADR 0015 S16 gave `registration.arrival` an `is_training` column for this. Nothing sets it. The reports, the hospital dashboard, the closed-day figures, the research copy and the data-assistant views filter it. The board, the re-triage list, the waiting-room display, the wall board, the sign-in pulse, the re-triage checker, token numbers, patient search, previous visits, the eHealth summary, the change feed and the live operations figures do not. A flagged row would be safe only while every query, today's and next year's, remembers the filter.

## Decision
- **A practice patient is never an arrival.** The cases are a fixed list in the code. A practice triage is saved as one row in `trial.practice_attempt`: who, where, which case, the zone chosen, the zone the rules give, and what was entered differently. It raises no event, takes no token and creates no patient.
- **The real triage form, a different save.** The training screen shows the same form component with the same rules. In that screen the form gets a save that posts to the practice endpoint; it has no path to the device's store or its queue of unsent work.
- **Never mistaken for real work.** Training is its own screen with its own address, "Practice: not a real patient" stays in view, and tokens read P1, P2.
- **The expected zone is computed** by the rule version in effect at the hospital, not written in the case, so the practice follows the rules when they change.
- **A case is passed** when the zone is the expected one and the case's readings and findings were entered as given. A person is trained when every case is passed once. Attempts are append-only.
- **`is_training` stays as a second barrier.** Nothing writes it, and the queries that filter it keep doing so.
- **Proof:** one test per place reads it before and after a practice triage and asks for the same answer, and one test compares the row counts of every table in the database.

**Readiness (S17)** is computed at each reading from four facts, never typed in:
- *People*: an active registration operator, nurse, doctor and manager.
- *Devices*: a registration desk, a triage tablet, a doctor's workstation and a waiting-room screen, each seen in the last 24 hours.
- *Training*: every active nurse and doctor is trained.
- *Network*: each desk, tablet and workstation passed the connection check in the last 7 days. The check runs on the device itself, because a laptop at the central office says nothing about the hospital's network.

The field coordinator or the project coordinator then records "ready", or "not ready", in their name. Recording "ready" with a fact still open needs a note, and the open facts are stored with it. It informs the switch (ADR 0034) and does not block it.

## Consequences
- Practice covers triage, where the zone is decided. It does not practise registration, the board or working offline.
- The numbers above (one of each, 24 hours, 7 days) are starting values chosen here, not taken from a guideline.
- Practice needs the network; an attempt that cannot be sent is not kept.

## Alternatives rejected
- Practice arrivals flagged `is_training` in the clinical tables: closest to real work, but safe only if no query is ever forgotten, and it would also need its own tokens, feed and device store.
- A separate training server: a second system to run and update, and devices would be moved between the two.
- Practice only on the device, saving nothing: nobody could see who is trained.
