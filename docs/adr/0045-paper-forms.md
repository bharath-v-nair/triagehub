# 0045: Paper forms of the control period: their own tables, and a second entry for a sample

**Status:** Accepted, 24 Dec 2026

## Context
In the study each hospital first triages on paper, then switches to TriageHub. The paper forms are the "before" data. They are keyed in days later, by a person who did not see the patient. The data model planned an `arrival_provenance` row beside a normal arrival. Every live reader (board, waiting-room display, counts, alarms, live updates, eHealth) would then need a filter, and one forgotten filter puts an old patient on a live board.

## Decision
- **Own module and tables** (`paper.form`, `paper.entry`), not arrivals with a mark. A paper form cannot reach a live screen, because no live reader knows these tables. This replaces `arrival_provenance`.
- **Only in the paper period.** The server asks trial control: the day is on or after the start of the control period and before the switch. The switch is the approved actual day, or the plan now while none is recorded (ADR 0034).
- **The written zone is kept.** The rules' zone is stored beside it, with its rule version, and never replaces it. The version is the one in effect at the examination, or the one in effect at entry when the hospital had none yet. Later entries of the form use the same version.
- **Ticks without a number.** The G.O. form has boxes such as "RR < 10 or > 24". A ticked box counts as it stands on the form: a Red one makes the rules' zone Red, with or without a number. No number is made up.
- **Blank stays blank**, the arrival time, the examination time and the zone included. A blank never becomes a zero or a guess.
- **Two kinds of time.** Clinical times come from the paper. Who keyed it and when is stored apart.
- **No name, phone or free text is keyed.** The number written on the form leads back to the paper. Less identifying data is stored, and none can leak.
- **One form, one entry.** The form number is unique per hospital. A form with the same content under another number is refused until the person confirms that it is another patient.
- **Second entry for a sample.** The server draws it: the first 10 forms of each hospital, then 1 in 10 at random. Another person keys the form without seeing the first entry. Differences are settled field by field from the paper, with a reason, by someone other than the first person.
- **Append-only.** The first, second and settled entries are rows of their own. The settled entry counts, else the first. A later correction is a data query (ADR 0033).
- **Research copy:** the same row as an app visit, with `source` = `paper`. A form whose entries differ is found by a data check until it is settled; an answer to a data query does not end that. A site is not asked about a form that still waits for its second entry, because the question would show the first one. While the entries differ, the only question is to settle them, so no answer about the first entry can override the settled one. A corrected time must belong to the date of the form.
- **Who:** the data entry operator and the hospital manager of the site. A central role writes nothing at a site (ADR 0006).

## Consequences
- A second reading may show a day outside the paper period, and a recorded switch may move the period later. The form is kept and marked; the research copy leaves it out.
- Rule version 2 asks about the cervical spine, and the paper has no box for "no". A calm form is then "incomplete", not Green. The same holds for a woman of childbearing age in every version: the paper has no box for "not pregnant". The missing answers are stored, so an analysis can tell.
- The check for equal content can tell that a hidden first entry has the same values. It does not name the waiting form, and each refusal is in the audit log.
- Visits of one person on paper cannot be linked: each form is its own person. The number of people in a freeze is then too high, and the rule that hides small groups can count one patient more than once.
- The G.O. form has one examination, so re-triage on time is unknown on paper, not zero.
- The form has no place for the reason of a lowered zone. In the research copy a missing reason is then **not known**, never "missing": paper rows are in no count or comparison of missing reasons (analysis plan 1.5). The same holds for a missing phone number.
- Arrival time, first doctor and outcome are not on the G.O. form. They come from the hospital's register when it has them.
- The late-entry check skips paper forms: they are all entered later.

## Alternatives rejected
- Arrivals with a provenance row: one missed filter is a safety problem.
- Second entry of every form: twice the work. A sample shows the error rate, and the first 10 catch a misunderstanding early.
