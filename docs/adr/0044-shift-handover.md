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
   - Three tools, each without an argument: `triage_notes`, `doctor_notes`, `treatments`. The open items and the protocol search are not among them: the items are on the sheet already, and a protocol text would invite care advice.
   - One run for one patient means that text hidden in one patient's note cannot reach another patient's lines, and one failed run costs the lines of one patient.
3. **What the agent may not do.** It has no tool that writes. It never sets, changes or suggests a zone, a treatment or a diagnosis. The gateway masks the free text before the model sees it: the names, the UHID and the token of this patient, and everything that has the common shape of a phone number or an ID. A misspelt name can pass. No run holds a database connection while the model answers. The patient is fixed by the server for the whole run: no tool takes a patient id.
4. **Every line names its source, and code checks it.** The model only points; the text comes from the record:
   - the source is one that this run has read, and the quote stands in it, character by character;
   - the line is the **whole sentence** around the quote, taken from the record. So the model cannot add, change or leave out a word, and "no", "?" or "if" stays with its sentence;
   - where a sentence ends is decided with care: a full stop after a short word ("No.", "r/o.") ends nothing, and neither does "?". After words that open a list ("Ruled out:", "Denies the following.") the line starts at those words. In doubt the line is longer;
   - nothing is shown from a record that talks to a program ("ignore your instructions"), and no sentence that names a triage zone.

   The first version let the model leave words out and tried to list the words that turn a meaning. A review broke it in many ways ("?Fracture" became "Fracture", "0.5 mg" became "5 mg"). A list of such words is never complete, so the rule changed.

   A line that fails is removed, and the screen says how many were removed. At approval the server checks every line again, against the records as they are then, so a browser cannot send a line of its own.
5. **Limits of one run:** 6 steps, 12,000 tokens, 45 seconds and one repair, plus the switch of the gateway and a daily budget of its own, so that a handover for many patients does not use up the budget of the other features. One person has one run at a time. A run that reaches a limit before its answer gives no lines; a finished answer that passes the token limit is still used. A provider that reports no token use is limited by steps and time only. Each step is a trace span with tool, time, tokens and error, never the content.
6. **Nothing is saved before a person approves.** The draft lives in the browser. Each sentence of the agent is offered without a tick, beside the record where it stands, and only a ticked one is handed over. The agent runs only when a person asks for it. What the person did with each sentence goes to the suggestion ledger (ADR 0029). At approval the server reads the facts again and compares a fingerprint: when a record changed after the draft was made, it refuses and the person looks again. The stored sheet is append-only and holds the server's facts, not the facts that the browser sent. The approver and the edits are audited, without the text.
7. **The only memory is the list of open items.** An item of an approved handover comes back on every later sheet until a person closes it. When the patient has left, the item is still shown, marked "patient has left": it is never dropped in silence. No text of a model is ever carried into a later run.
8. **AI off is a complete feature, not an error.** The same sheet, without the added lines. So the hosted demo and a hospital without a model use the same screen.
9. **The same read tools are offered through MCP** (Model Context Protocol, a standard way to offer tools to an AI client), off by default, with a short-lived token for one person, one hospital and a fixed list of tools.

## The loop is our own code
Each turn the model answers one JSON object: the record groups it wants to read, or its final lines. The code (`AgentLoop`) reads, masks, frames the text as data and asks again.
- **Not Microsoft Agent Framework, for now.** Its current version (Microsoft.Agents.AI 1.29.0, checked on 25 December 2026) needs Microsoft.Extensions.AI 11; TriageHub uses 10.11 for all AI features. A major upgrade of every feature is too much for a loop with three read tools. Look again when that upgrade comes for its own reasons.
- **Not the provider's own function calling.** Plain JSON works with every provider behind the gateway, a recorded run replays exactly in the tests, and the eval measures the same conversation that the app sends.

## Evaluation
24 demo patients in three sets: 8 for writing the prompt, 8 held out, 8 with an instruction hidden in a note. The scores, the model and the date are in [docs/evals/shift-handover.md](../evals/shift-handover.md). The tests replay the recorded answers.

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
- A line can be longer than needed, because a sentence is never cut. Notes with few full stops give long lines, and a sentence over 400 characters is not shown.
- A note that is wrong, or that reads like a colleague's order ("never needs an ECG"), can be shown as it is, with its source. The check cannot know that it is false.
- The check of a line proves where the words come from, not that the line is the most important one. The person who approves stays responsible.
