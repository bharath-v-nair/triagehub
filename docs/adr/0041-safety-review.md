---
status: accepted
date: 2026-12-24
---

# 0041 Safety review: cases found by rules, judged by people

Builds screen S13 of `docs/users-and-screens.md` on the reads of ADR 0039. Follows ADR 0023 (lowering a zone) and ADR 0037 (sync conflicts).

## Context
The boards show danger now. Nobody looked at the patterns afterwards: a Red that was lowered, a Green patient who went to intensive care, a Yellow patient who waited two hours. The hazard log needs such cases as evidence that its controls work.

## Decision
1. **A job looks every hour** at the arrivals of the last 12 weeks and adds what is new. A case is one row for each sign and source row, so looking twice adds nothing.
2. **The signs:**

   | Kind | Signs |
   |---|---|
   | Red lowered | the rules on the device said Red, the person gave less |
   | Lowered without a clear reason | no reason, or the note that the reason needs is missing |
   | Possible under-triage | Green, then Red or intensive care; Green or Yellow, then death in the ED; the server's rules more urgent than both the device and the person |
   | Long delay | Red or Yellow, and the doctor came after twice the target, or the patient left unseen |
   | Incident | a zone conflict between two devices, or an event that a reviewer reports with its hazard number |

3. **A sign is a question, not a finding.** The screen says "possible". A person closes the case with one of six findings and a reason.
4. **Cases and notes are never changed.** The database refuses it. The status is the last note that is not a comment. A note names the note before it, so two reviewers cannot overwrite each other.
5. **No names.** A patient is a token and a day; the person who triaged is a role. The facts are codes and minutes. Reading one case is in the audit log.
6. **The trend counts cases for each 100 arrival records**, by week and hospital. A bigger hospital has more cases, and that alone says nothing.
7. The review never changes a triage, a zone or a rule. A finding "the rule needs a change" goes to the rules workbench (ADR 0035) by a person.

## Consequences
- A wait is judged when it is over, or after 24 hours. A patient who waits now is on the board, not here.
- Data that arrives more than 12 weeks after the arrival is not looked at.
- The limits (twice the target, the list of signs) are ours, and provisional until the trial's protocol sets them.
- The reviewer's text is free text. The page asks for no names; nothing checks it.

## Considered options
| Option | Why not |
|---|---|
| Show the signs live from the rows, store nothing | No place for a review, and a case could disappear when data changes. |
| Let a model judge the notes | The review is the check on the rules. It has to be a person's. |
| Show who triaged | Makes the review a list of people to blame, and people stop writing reasons. |
