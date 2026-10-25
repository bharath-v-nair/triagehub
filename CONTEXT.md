# TriageHub glossary

TriageHub records emergency-department (ED) triage at seven Kerala government medical colleges for an ICMR stepped-wedge trial. Clinical terms follow Kerala G.O.(Rt) No. 998/2020/H&FWD; trial terms follow the funded posts. No implementation details here: decisions live in `docs/adr/`.

## Patient journey

**Arrival**:
One patient's visit to one ED, from registration to disposition. Every timestamp and triage belongs to an arrival.
_Avoid_: Encounter, visit, case, episode

**Patient**:
A person who has one or more arrivals. Identified by UHID when known.
_Avoid_: Client, user

**UHID**:
Unique Health ID issued by eHealth Kerala to a patient. Optional at registration; linked later if unknown.
_Avoid_: MRN, patient number

**Unknown patient**:
A patient registered without name or UHID (unconscious, unaccompanied). Triaged first, identified later.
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
One assessment of an arrival by a nurse, ending in a confirmed zone. An arrival has one or more triages.
_Avoid_: Assessment, screening

**Re-triage**:
Any triage after the first one for the same arrival, due periodically while the patient waits.
_Avoid_: Reassessment, recheck

**Triage Format**:
The G.O. 998/2020 form: for each of Red, Yellow and Green, a physiological list (airway, RR, SpO2, pulse, BP, AVPU/GCS, single breath count), a medical complaint list, injuries identified and mechanism of injury.
_Avoid_: Triage sheet, checklist

**Zone**:
The acuity category a triage assigns: Red, Yellow, Green, or Black (dead). There is no Orange.
_Avoid_: Category, level, priority, colour code

**Suggested zone**:
The zone the rule set computes from the Triage Format, with the rule that fired.

**Confirmed zone**:
The zone the nurse accepts. Equal to the suggested zone unless overridden.

**Override**:
A confirmed zone that differs from the suggested zone, always with a reason. Over-triage moves up in acuity, under-triage moves down.
_Avoid_: Correction, manual zone

**Disposition**:
How an arrival ends: admitted, discharged, referred, LAMA, LWBS, died, brought dead.
_Avoid_: Outcome, discharge status

**LWBS**:
Left without being seen by a doctor.

**LAMA**:
Left against medical advice, after being seen.

**Brought dead**:
Dead on arrival. The DEO may flag "brought dead – awaiting doctor" (no zone); only a doctor's disposition makes it Black.

## Times

**Door-to-triage**: Minutes from registration to the first confirmed zone.

**Door-to-doctor**: Minutes from registration to first doctor contact.

**Length of stay (LOS)**: Minutes from registration to disposition.

**Re-triage interval**: The target minutes between triages for a waiting patient in a given zone. Set by the trial's protocol.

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
How far a patient can count in one breath; used on the form with cervical spine injury (< 15 Red, > 15 Yellow/Green).

**Fast track**:
The form's Red medical list (chest pain, altered sensorium, stroke, and others) for patients sent straight to the Red area.

**Discriminator**:
A complaint or finding (e.g. ongoing seizure, active bleeding) that raises the zone regardless of the vital signs.

## Trial

**Site**:
One participating hospital's ED. Seven sites; the lead site is GMC Thiruvananthapuram.
_Avoid_: Hospital (when meaning the trial unit), centre, tenant

**Site mode**:
Whether a site is currently in the control period (paper triage, keyed in later) or the TriageHub period (live use).
_Avoid_: Arm, phase

**Switch date**:
The locked date a site moves from control to TriageHub, set by the stepped-wedge schedule.

**Stepped-wedge schedule**:
The plan that moves sites from control to TriageHub one group at a time on fixed switch dates.

**Training mode**:
A sandbox at a site with fake patients for practice; never counted in trial data.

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

**Shift sign-in**:
A staff member's full sign-in (username and password) on one registered device at the start of a shift.

**Lock**:
Hiding all patient data on a device after idle time or a Lock / Switch user tap, without ending anyone's shift sign-in.
_Avoid_: Logout, timeout

**Resume**:
Unlocking a locked device by choosing your name and entering your PIN (or passkey).
_Avoid_: Re-login

**Waiting-room display**:
A screen in the waiting area showing tokens per zone, never names.
_Avoid_: TV board, kiosk
