---
status: accepted
date: 2026-12-24
---

# 0042 Patient timeline: one visit in order, with the audit rows of its records

Builds screen S10 of `docs/users-and-screens.md`. Uses the reads of ADR 0039 and the audit log of ADR 0011 and ADR 0038.

## Context
After a complaint or a safety case, the question is "what happened to this patient, in which order, and who changed what?". The patient page shows the state now. The audit log has the answer to the second half, but no role of the application can read it, on purpose.

## Decision
1. **Two lists for one visit.** Events, by clinical time, from the clinical tables. Changes, by server time, from the audit log.
2. **An event that arrived late says so.** A triage written offline stands at its clinical time, with the delay beside it. Then the reader sees what the board could not know at that moment.
3. **The log is read through one database function**, `audit.entity_rows`. It returns the rows of the records it is asked for: time, person, action and the names of the changed fields. It never returns a value. It runs as the owner of the log and checks the site itself. The application roles still have no read right on the log.
4. **Each row is checked against its own hash** and says when it does not match. The chain check (ADR 0038) finds removed rows; this list cannot.
5. **Each role sees what its question needs:**

   | Role | Finds | Readings and notes | Names of staff |
   |---|---|---|---|
   | Doctor | own hospital | yes | yes |
   | System admin | own hospital, or all | no | yes |
   | Clinical architect | all | numbers, codes and the lowering note; no other free text | no, the role only |

   Nobody sees the patient's name here. A visit is found by hospital, day and token.
6. **Opening a timeline is an audit row** on the same visit, so it shows up in the list the next time. A search is a row of its own, also when it finds nothing.
7. **The zone at the top is the board's zone.** A Red lowered without a doctor, or held in a conflict, stays Red.

## Consequences
- Changes to the patient's own record (a UHID linked later) are not in the list, because that record can belong to visits at other hospitals.
- The note that a nurse writes when lowering a zone is free text, and the architect can read it. The form asks for no names.
- The text of an assessment or a treatment is not repeated here. The timeline says that it was written; the patient page has it.
- The list of changes stops at 500 rows and says so.

- A person without a role at the hospital, such as a central admin, shows with the role and no name.

## Considered options
| Option | Why not |
|---|---|
| Give an application role the right to read the log | Every query of the application could then read every site's log. |
| Show the old and new values | The log holds clinical text. The question is who changed what and when; the records themselves have the values. |
| Build the timeline from the audit log alone | It has server times only, so an offline triage would stand in the wrong place. |
