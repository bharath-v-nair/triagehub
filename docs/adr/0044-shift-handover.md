---
status: accepted
date: 2026-12-24
---

# 0044 Shift handover: code writes the checklist, an agent adds lines from the notes, a person approves

Builds on the AI gateway (ADR 0029), the verified quotes of ADR 0031 and the boundaries of ADR 0013, and changes none of them.

## Context
At the end of a shift the nurse tells the next nurse about every patient who is still in the department. Two mistakes matter most: a patient who is not named, and a task that is not passed on. The facts are in TriageHub already, but on many screens, and part of them is free text.

## Decision
1. **Code decides who is on the sheet and which facts are shown.** The list of patients is the board's (`IOpenArrivals`), for the chosen care areas. Each patient has the same four parts (SBAR): situation, background, assessment, and what is still to do. Code fills them from the records. A fact that is missing is shown as "not recorded". No model can remove a patient, a fact or a gap.
2. **An agent adds a few lines from the free text, one run for each patient.** The useful facts differ: a patient who waits for a bed needs the treatments and the doctor's notes, a patient who is not seen yet needs neither. One prompt would send every record of every patient each time. The agent asks for what it needs, with read-only tools, for this one patient only.
   - One run for one patient means that text hidden in one patient's note cannot reach another patient's lines, and one failed run costs the lines of one patient.
3. **What the agent may not do.** It has no tool that writes. It never sets, changes or suggests a zone, a treatment or a diagnosis. It never sees a name, a phone number, a UHID or a token; the gateway masks the free text. The patient is fixed by the server for the whole run: no tool takes a patient id.
4. **Every line names its source, and code checks it.** The source must be one that this run has read. The quote must be in it, word for word. Every number of the line must be in the quote. A negation on one side only ("no chest pain" and "chest pain") fails. A line that fails is removed, and the screen says that a line was removed.
5. **Limits of one run:** steps, tokens and time, plus the switch and the daily budget of the gateway. A run that reaches a limit gives no lines. Each step is a trace span with tool, time, tokens and error, never the content.
6. **Nothing is saved before a person approves.** The draft lives in the browser. At approval the server reads the facts again and compares a fingerprint: when a record changed after the draft was made, it refuses and the person looks again. The stored sheet is append-only and holds the server's facts, not the facts that the browser sent. The approver and the edits are audited, without the text.
7. **The only memory is the list of open items.** An item of an approved handover comes back on every later sheet until a person closes it. When the patient has left, the item is still shown, marked "patient has left": it is never dropped in silence. No text of a model is ever carried into a later run.
8. **AI off is a complete feature, not an error.** The same sheet, without the added lines. So the hosted demo and a hospital without a model use the same screen.
9. **The same read tools are offered through MCP** (Model Context Protocol, a standard way to offer tools to an AI client), off by default, with a short-lived token for one person, one hospital and a fixed list of tools.

## Considered options
| Option | Why not |
|---|---|
| One prompt with all records of the area | Too much patient data in one call, and one hidden instruction could change every patient's lines. |
| The agent writes the whole sheet | A model that forgets a patient is the worst handover mistake, and nobody sees it. |
| The agent proposes tasks as open items | A task made by a model looks like an order. A person writes the items. |
| Save drafts on the server | A draft that nobody approved would look like a record. |
| Fail the approval only when a zone changed | Any new record can matter; reading the sheet again takes less time than a wrong handover. |

## Consequences
- The checklist reads other modules with SQL, select only (the rule of ADR 0039).
- A busy department changes often, so an approval can be refused. The person's own text stays on the screen, and the new facts are loaded beside it.
- The check of a line proves where the words come from, not that the line is the most important one. The person who approves stays responsible.
