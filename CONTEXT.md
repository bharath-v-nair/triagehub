# TriageHub glossary

TriageHub records emergency-department (ED) triage at seven Kerala medical colleges in a stepped-wedge trial. Clinical terms follow Kerala G.O.(Rt) No. 998/2020/H&FWD; trial terms follow common research practice. No implementation details here: decisions live in `docs/adr/`.

## Patient journey

**Arrival**:
One patient's visit to one ED, from registration to disposition. Every timestamp and triage belongs to an arrival. "ED visit" survives only in the fixed phrases *previous ED visits* and *visit summary* (ADR 0017); in code it is still `Arrival`.
_Avoid_: Encounter (except the FHIR resource sent to eHealth), visit, case, episode

**Patient**:
A person who has one or more arrivals. Identified by UHID when known.
_Avoid_: Client, user

**UHID**:
Unique Health ID issued by eHealth Kerala to a patient (statewide; temporary "T…" at walk-in, permanent with Aadhaar). TriageHub never issues one: it finds it by eHealth search or records "UHID pending" and links it later, never blocking care (ADR 0017).
_Avoid_: MRN, patient number

**UHID pending**:
An arrival whose patient has no UHID yet (not found in eHealth, or the directory is down). Care goes on; the UHID is linked later (ADR 0017).

**eHealth Kerala**:
The state system that owns who the patient is (UHID) and their hospital record (labs, imaging, prescriptions, discharge summaries). TriageHub links out to it by UHID ("Open in eHealth") and sends it a visit summary; it never copies or shows the hospital record (ADR 0017).

**Unknown patient**:
A patient registered without name or UHID (unconscious, unidentified), with estimated age, sex and identifying marks. Triaged first; linked to a real identity later (unknown→known, audited) (ADR 0017). Sex may be "Not sure", sent as `other` so the pregnancy question is still asked; the label then leaves sex out ("Unknown ~40").
_Avoid_: John Doe, anonymous

**Registration**:
Recording an arrival at the desk: who, when, how they came, and a token.
_Avoid_: Admission, check-in

**Token**:
The queue number given at registration (offline: a device-prefixed token such as T2-07). The only patient identifier shown on the waiting-room display.
_Avoid_: Ticket, queue ID

**Wristband**:
A pre-printed barcode band linked to an arrival at registration. Not every patient gets one.

**Triage**:
One assessment of an arrival by a nurse or a doctor (ADR 0022), ending in a confirmed zone; it records who and in which role. An arrival has one or more triages.
_Avoid_: Assessment, screening (assessment is the doctor's, below)

**Re-triage**:
Any triage after the first one for the same arrival, due periodically while the patient waits.
_Avoid_: Reassessment, recheck

**Triage Format**:
The G.O. 998/2020 form: for each of Red, Yellow and Green, a physiological list (airway, RR, SpO2, pulse, BP, AVPU/GCS, single breath count), a medical complaint list, injuries identified and mechanism of injury. On screen the complaints sit in three groups, Medical, Trauma (mechanism and burns inside it) and Patient factors (ADR 0017).
_Avoid_: Triage sheet, checklist

**GRBS**:
Glucometer random blood sugar: bedside capillary glucose in mg/dL (R19). Not in the G.O.; optional at triage, prompted for altered sensorium, seizure or a known diabetic; < 54 mg/dL fires the provisional GRBS gap-fill rule (Red; the old 3 mmol/L cut-off); 54–69 mg/dL shows an alert only (ADR 0007 note). Replaces the earlier mmol/L glucose gap fill (ADR 0017).
_Avoid_: Glucose (in mmol/L), CBG

**Gravida / parity**:
Number of pregnancies (gravida) and of births (parity). Optional in the pregnancy block at the top of the triage form, with weeks of gestation, for women 12–50 (ADR 0017).

**Zone**:
The acuity category a triage assigns: Red, Yellow, Green, or Black (dead). There is no Orange.
_Avoid_: Category, level, priority, colour code

**Suggested zone**:
The zone the rule set computes from the Triage Format, with the rule that fired.

**Confirmed zone**:
The zone the nurse accepts. Equal to the suggested zone unless overridden.

**Override**:
A confirmed zone that differs from the suggested zone. Raising (more urgent) needs no reason; lowering (less urgent) always needs a lowering reason, and only a doctor may lower Red (ADR 0023). An incomplete suggestion counts as Yellow for this.
_Avoid_: Correction, manual zone

**Lowering reason**:
Why a triager chose a less urgent zone than the suggested zone, from a fixed list (re-measured, normal for this patient, wrong reading, doctor advised, clinical judgement, other), with a note where the list says so.
_Avoid_: Downgrade reason, override comment

**Lowering rate**:
Lowered triages divided by all triages, for a site and period. A study measure, never shown per named person.

**Disposition**:
The doctor's decision for an arrival, in Kerala words (ADR 0017): admitted (ward / ICU), discharged, referred to higher centre, LAMA / DAMA, absconded, died in ED, brought dead, sent to OP / fast track. Doctor-signed, once. It does not close the arrival: the patient stays on the boards as **decided** until **Left ED** (ADR 0025); absconded is both at once.
_Avoid_: Outcome, discharge status

**Left ED**:
The patient physically left the emergency department (to a ward, home, another hospital, the mortuary). Recorded once by a nurse or a doctor, only after the disposition; it closes the arrival (ADR 0025).
_Avoid_: Discharge (that is one disposition kind), exit time

**Boarding**:
Admitted, waiting for a bed: the time from an admission disposition to Left ED. Shown on the board as "Waiting for bed" with its own clock (ADR 0025).
_Avoid_: Bed wait, holding

**LWBS**:
Left without being seen by a doctor. Not a disposition kind (ADR 0017): a nurse or doctor confirms it after a hall check, once the patient has 3 unanswered calls or has been open over 24 h; it closes the arrival with a Left ED of kind LWBS and no disposition (ADR 0026). Reports count it, plus an absconded arrival with no doctor contact.

**Call**:
Staff calling a waiting patient's token to come in (ADR 0016). Each call is counted; one within 2 minutes of the last counted call is not. "Still here", a triage or a doctor contact sets the count back to 0 (ADR 0026).

**Presumed left**:
3 unanswered calls: the board asks a nurse to check the hall, then "Confirm left" or "Still here". Only a prompt: the patient keeps their zone, place and re-triage timer on every board until a nurse confirms (ADR 0026).
_Avoid_: Absconded (that is a doctor's disposition), no-show

**LAMA / DAMA**:
Left against medical advice / discharged against medical advice, after being seen. One disposition kind.

**Absconded**:
Left the ED without telling staff. A doctor records it as the disposition.

**Open over 24 h**:
An arrival open more than 24 h since arrival with no disposition: "check: still here?" (ADR 0024). The boards set it aside (one line on the staff wall board, its own group at the bottom of the zone board), except a Red or "no signs of life" arrival, which stays in its zone labelled "open N d · check".
_Avoid_: Stale patient, ghost, zombie

**Brought dead**:
Dead on arrival. The DEO may flag "brought dead – awaiting doctor" (no zone); only a doctor's disposition makes it Black. Kept separate from died in ED. On screens, before a doctor's disposition, it reads **"No signs of life · doctor now"** (ADR 0019 §12; the registration desk's F4); "dead" appears only after the disposition.

**MLC**:
Medico-legal case. Nurse or registration may raise **possible MLC** on the arrival; only a doctor confirms or clears it, with time. MLC registers, wound certificates and police intimation stay outside TriageHub (ADR 0017).

## Doctor's work in the ED (ADR 0017)

**Doctor assessment**:
The doctor's examination of one arrival: trauma → primary survey A, B, C, D, E; medical → RS, CVS, CNS, P/A, local examination; each a short text with a one-tap NAD; plus a provisional diagnosis.
_Avoid_: Triage (the nurse's), case sheet

**NAD**:
No abnormality detected; a one-tap entry for one assessment field.

**Provisional diagnosis**:
The doctor's working diagnosis for the arrival, as text. Not coded.

**Treatment entry**:
One time-stamped record of what was given or done in the ED (dose / route as text, time, by whom). Append-only; corrected only by an **amendment** with a reason, which keeps the original.
_Avoid_: Order, prescription (out of scope)

**Previous ED visits**:
Earlier arrivals of the same patient in TriageHub's own data (date, zone, provisional diagnosis, treatment, disposition). Read-only; never pre-fills a new triage.

**Visit summary**:
What TriageHub sends eHealth for an arrival after its disposition: FHIR-shaped Encounter, Observations and Condition, through the eHealth adapter (fake in this project).

## Times

**Door-to-triage**: Minutes from registration to the first confirmed zone.

**Door-to-doctor**: Minutes from registration to first doctor contact.

**Length of stay (LOS)**: Minutes from registration to Left ED (ADR 0025).

**Door-to-decision**: Minutes from registration to the disposition.

**Boarding time**: Minutes from an admission disposition to Left ED.

**Re-triage interval**: The target minutes between triages for a waiting patient in a given zone. Set by the trial's protocol.

**Doctor-wait target**: The minutes a patient of a zone should wait for a doctor (provisional: Red 10, Yellow 30, Green 120, until the trial's protocol sets them). The board's wait bar fills to it; near from 75%, over past it, critical past twice it; measured against the rules' zone when the rules say more urgent (ADR 0019 §2, §5).
_Avoid_: SLA, deadline

## Shift handover (ADR 0044)

**Handover sheet**:
The list of every patient still in the ED, with the recorded facts, the gaps and what is still to do, that one shift gives to the next. A draft until a nurse or a doctor approves it.
_Avoid_: Shift report, summary

**Open item**:
A task that a person wrote on a handover sheet. It comes back on every later sheet until a person closes it.
_Avoid_: Ticket, to-do (that is what code works out from the records)

## Rules

**Rule set**:
The versioned logic that turns a Triage Format into a suggested zone. Every triage records which version it used.
_Avoid_: Algorithm, protocol, engine

**Rule version**:
One published, immutable edition of the rule set, signed off by the clinical systems architect.

**Incomplete suggestion**:
The result when a required measurement is missing, or no form item is ticked, and no Red or Yellow rule fires; the nurse must choose the zone. Choosing a zone here is not an override.

**Gap fill**:
A rule threshold not written in G.O. 998/2020, taken from a cited external source and marked provisional until the clinical owner approves it.

**Single breath count (SBC)**:
How far a patient can count in one breath; used on the form with cervical spine injury (< 15 Red, > 15 Yellow/Green). Asked only when the cervical-spine answer is "Yes, suspected".

**No pulse**:
The nurse's explicit finding: pulse checked, none felt (rule version 2). Red at every age; with unresponsive (P or U on AVPU, or GCS 12 or less) it shows "No pulse on arrival · doctor now". A blank pulse is missing, never "no pulse".
_Avoid_: Pulseless, dead, PR 0

**Cervical-spine answer**:
"Suspected cervical spine injury?" answered No, Yes (suspected) or Not assessed (rule version 2). Required for every patient; "Not assessed" or blank is unknown, so the suggestion cannot be Green.
_Avoid_: C-spine tick box

**Fast track**:
The form's Red medical list (chest pain, altered sensorium, stroke, and others) for patients sent straight to the Red area.

**Discriminator**:
A complaint or finding (e.g. ongoing seizure, active bleeding) that raises the zone regardless of the vital signs.

## Trial

**Site**:
One participating hospital's ED. Seven sites; S01 is the lead site.
_Avoid_: Hospital (when meaning the trial unit), centre, tenant

**Audit chain**:
The hash links over a site's audit rows, in order. They show when a row was changed or removed (ADR 0038).
_Avoid_: Blockchain

**Zone conflict**:
Two triages of one patient, written apart, where the later rule would leave the less urgent zone. The board keeps the more urgent one until a person has seen the patient (ADR 0037).
_Avoid_: Merge conflict

**Rule draft**:
A rule version being written in the rules workbench. No device suggests from it. It becomes a rule version only with every golden case green and the sign-off of a second person.
_Avoid_: Unpublished version

**Golden case**:
One made-up patient with the suggestion and the fired rules that are expected for it. All of them must pass before a rule version is published.
_Avoid_: Test patient, sample

**Site mode**:
Whether a site is currently in the control period (paper triage, keyed in later) or the TriageHub period (live use).
_Avoid_: Arm, phase

**Paper form**:
A triage form that a hospital filled in on paper in its control period and that is keyed in later (ADR 0045). It is not an arrival and never shows on a live screen.
_Avoid_: Retrospective arrival, backlog entry

**Second entry**:
Another person keys the same paper form without seeing the first entry. Drawn by the server for a sample. A difference is **settled** from the paper, with a reason.
_Avoid_: Double check, verification

**Switch date**:
The day a site moves from control to TriageHub. Three dates that are never mixed: the **locked plan** (set by the stepped-wedge schedule, never edited), the **plan now** (after approved moves) and the **actual switch** (the day it happened, recorded by one person and approved by a second).

**Stepped-wedge schedule**:
The plan that moves sites from control to TriageHub one group at a time on fixed switch dates.

**Period**:
One fixed-length step of the stepped-wedge schedule; each site has one planned site mode per period (30 days in the synthetic data).
_Avoid_: Phase, cluster period (in the UI)

**Daily rollup**:
The counts of one closed day at one site (arrivals, door-to-triage minutes, data completeness, re-triage on time) that the seven-site overview reads instead of patient rows.
_Avoid_: Snapshot, cache

**Training mode**:
Made-up patients on the real triage form, for practice; kept in their own table, never an arrival, never counted in trial data.

**Practice patient**:
One of the made-up patients of training mode, with a token P1, P2, …
_Avoid_: Test patient, demo patient, training arrival

**Site readiness**:
The four checks of a hospital before it switches: people, devices, training, network.
_Avoid_: Checklist, go-live status

## Data for research

**Reporting copy**:
The de-identified, read-only copy of the data used for dashboards and analysis.
_Avoid_: Data warehouse, replica

**Data freeze**:
A dated, locked, checksummed snapshot of the reporting copy for analysis.
_Avoid_: Extract, dump

**Data query**:
A question raised on one record by an analyst or field coordinator, answered by correcting or confirming the record at the site.
_Avoid_: Ticket, issue

**Data dictionary**:
The list of every exported field with meaning, type and allowed values.
_Avoid_: Codebook (the codebook is the part listing allowed values)

**Monthly DHS/DME report**:
The consolidated monthly ED triage report each site sends to the Director of Health Services / Director of Medical Education, required by G.O. 998/2020.

**Synthetic data**:
Generated patients and arrivals with no link to real people. The only data TriageHub holds outside a real deployment.
_Avoid_: Test data, dummy data, mock data

## People and devices

**DEO**:
Data entry operator at the registration desk.

**Clinical systems architect**:
The doctor who owns the rule set and clinical safety review.

**Registered device**:
A tablet, desk PC, workstation or display enrolled to one site before anyone can sign in on it.
_Avoid_: Terminal, client

**Unsent command**:
A command (registration, triage, disposition…) saved on a registered device and not yet accepted by the server. Every device reports how many it holds and the age of the oldest on each call; the live ops view alerts when the oldest is 10 minutes old (N33).
_Avoid_: Backlog, unsynced, pending (in UI text)

**Shift sign-in**:
A staff member's full sign-in (username and password) on one registered device at the start of a shift.

**Lock**:
Hiding all patient data on a device after idle time or a Lock / Switch user tap, without ending anyone's shift sign-in.
_Avoid_: Logout, timeout

**Resume**:
Unlocking a locked device by choosing your name and entering your PIN (or passkey).
_Avoid_: Re-login

**Staff wall board**:
A read-only screen at the nurses' station showing tokens per zone with wait, re-triage due and the responsible doctor, never names or complaints (ADR 0019).
_Avoid_: Wall mode, staff TV

**Care area**:
The physical part of the ED where a zone's patients are cared for: triage desk, Red area, Yellow area, Green area. Each tablet and workstation has a care-area setting (ADR 0020); lists open filtered to it, never locked.
_Avoid_: Zone (that is the acuity category), ward, section

**Needs doctor now**:
The panel pinned above the board in both layouts that no filter hides: no signs of life, rules more urgent than the zone given, other triage alerts, Red not seen, unknown zones (ADR 0019 §2).
_Avoid_: Attention list, alerts panel

**Responsible doctor**:
The doctor who has taken an arrival (first `/seen`, including one a nurse records for that doctor (ADR 0020), or assessment author); shown as "With" on the board.
_Avoid_: Owner, assignee

**Waiting-room display**:
A screen in the waiting area showing tokens per zone, never names.
_Avoid_: TV board, kiosk

## AI platform (ADR 0029)

**AI suggestion**:
Fields an AI feature proposes (e.g. heart rate heard in speech). A person accepts, edits or rejects each field; nothing is saved without that. Never a zone; not the same as a **Suggested zone**, which only the rules give.
_Avoid_: AI result, prediction

**Handover line**:
A short line the shift handover agent adds for one patient: a sentence of a record with words left out, shown with that record. Never a fact of its own, never an open item.
_Avoid_: AI summary, AI note

**Agent run**:
One patient, one conversation with the model, with fixed limits: it reads record groups and ends with handover lines or with none.

**AI fallback**:
What a feature returns when the model is off, slow, over budget or gives an invalid answer twice: no fields, and "enter the values by hand".
_Avoid_: default value, best guess

**Suggestion ledger**:
One row per suggested field per call: accepted, edited or rejected, by whom, at which site. The acceptance rate per field comes from it.
_Avoid_: feedback log

**Feature switch**:
The per-site on/off for one AI feature, stored in the database and read on every call, so it works without a restart.
_Avoid_: kill flag, toggle

**AI budget**:
Tokens per day allowed per person and per feature at a site; over it, the feature returns the fallback until the next day.
_Avoid_: quota

**Masking**:
Replacing names, phones, UHIDs and similar with placeholders such as `[NAME_1]` before text leaves the server, and putting them back in the answer.
_Avoid_: anonymisation (masking is reversible), redaction

**Replay**:
Serving recorded model answers, keyed by prompt version and masked input, so CI and the hosted demo need no key.
_Avoid_: mock, cache
