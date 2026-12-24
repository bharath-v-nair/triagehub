---
status: accepted
date: 2026-12-24
---

# 0046 Audit search: who did what, over days

Builds the second half of screen S10 of `docs/users-and-screens.md`: the search screen that ADR 0011 asks for. The first half, one visit with its audit rows, is ADR 0042.

## Context
ADR 0042 answers "who touched this visit?". Three questions stay open: "what did this person do last week?", "who opened records on Sunday night?" and "where were sign-ins refused?". They start from a person, a day or a kind of action, not from a visit.

## Decision
1. **One more database function, `audit.search_rows`,** with the rules of `audit.entity_rows`. It checks the site itself and returns time, person, role, device, action and the names of the changed fields. It never returns a value. The application roles still have no read right on the log.
2. **A search always has a first and a last day,** at most 31 days apart, in Indian time. It gives the newest 200 rows, and the next 200 on request.
3. **Two roles:**

   | Role | Searches | By person | Names of staff |
   |---|---|---|---|
   | System admin | own hospital, or all | yes | yes |
   | Clinical architect | all | no, by role only | no |

   Doctors keep the timeline of one visit. They have no question that starts from a colleague.
4. **Every search is an audit row,** also when it finds nothing. The row keeps the filters and the ids of the people found. It does not keep the typed text, because someone can type a patient's name by mistake.
5. **Six kinds of action** to choose from: changed, opened, searched, signed in or out, sign-in refused, set up. A test reads the action names in the code and fails when one belongs to no kind, to two, or has no words on the screen.
6. **A row of a visit leads to its timeline.** The list shows the token and the day, never the patient's name.
7. **The typed name is not in the address of the page.** The other filters are. The way back from a timeline keeps the name too, in the memory of the page. After a reload the page asks for the name again; it never searches for everyone instead.

## Consequences
- A person who left keeps their name in the list as long as their role record exists.
- The hospital's own admin does not see rows without a hospital, such as a central user who opened the overview. A central user's sign-in on a device of the hospital is there, by role.
- A row that was altered says so, as on the timeline. A removed row is found only by the chain check (ADR 0038).
- Two more indexes on the log: by person and time, and by time. Every audited write pays for both. While the migration builds them, audited writes wait.

## Considered options
| Option | Why not |
|---|---|
| Show the old and new values | The log holds clinical text. The question is who and when. |
| Search by the id of a record | Nobody has the id. The token and the day find the visit. |
| An export of the log | Not asked for, and a file leaves the audit behind. |
