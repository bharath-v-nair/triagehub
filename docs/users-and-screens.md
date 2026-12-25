# TriageHub users, screens, dashboards and data pipelines

Input to the HLD and the data model. Roles are the usual ones of a multi-hospital trial, plus the hospital staff named in G.O. 998/2020. Anything marked *(ask)* depends on the hospital. One web app: each login sees only its own screens.

## 1. User types (12) and outside recipients

| # | User type | Where | Device | Main job in TriageHub |
|---|---|---|---|---|
| 1 | Data entry operator (DEO) | each site, registration desk | desk PC + 80 mm printer | Register arrivals in seconds, print token/wristband; may raise possible MLC (ADR 0017); in control (paper) periods, key in the paper triage forms |
| 2 | Triage nurse | each site | rugged tablet (gloves, offline) | Triage-trained staff nurse (G.O. 998/2020): triages every patient and informs the doctor; vitals → suggested zone → confirm; re-triage when due; may raise possible MLC (ADR 0017); also uses the zone board and patient page, where doctor-only actions are read-only (ADR 0022) |
| 3 | ED doctor / casualty medical officer | each site | workstation | See who is waiting and how long; confirm or override zones with a reason; open the full patient view: assessment and provisional diagnosis, treatment in the ED, previous ED visits, MLC confirm / clear, disposition (ADR 0017); often triages and re-triages too, on a tablet or a workstation (ADR 0022) |
| 4 | ED in-charge / nodal officer / superintendent ("hospital manager") | each site | laptop / workstation | Run today's ED: crowding, delays, staffing pressure; receive daily report |
| 5 | Waiting-room display (not a person) | each site | 43" TV *(ask: smart TV? else Android TV stick or HDMI from the desk PC)* | Token numbers and zone queue only, no names |
| 6 | Principal Investigator | central | laptop / phone | Is the trial on track at all 7 sites? Any safety signal? |
| 7 | Project coordinator | central | laptop | Runs the trial day to day: site modes, switch dates, milestones, reports to the funder and the ethics committee |
| 8 | Clinical systems architect (a doctor) | central | laptop | Owns the triage rules and clinical safety: rule versions, overrides, mis-triage review, training content |
| 9 | Biostatistician / research associate | central | laptop | Gets analysis-ready, de-identified data; checks completeness; runs the trial analysis in R/Stata |
| 10 | Data analyst | central | laptop | Cleans data, builds reports, chases data queries with sites |
| 11 | Field coordinator | travelling between sites | laptop / phone | Site readiness, training, data completeness, device health on the ground |
| 12 | System admin | central | laptop | Users, devices, sites, releases, system health, audit search |

Outside recipients (no login; receive reports): DHS / DME (monthly triage report required by the G.O.), research funder (progress reports), institutional ethics committee / safety board (safety reports). *(ask: exact recipients, format, frequency)*

## 2. Screens by user type (about 20 in total)

| Screen | Users | Phase |
|---|---|---|
| S1 Sign-in, hospital + role, PIN re-login on shared devices | all | 1 |
| S2 Registration desk: eHealth search by UHID / phone / name or "UHID pending", new arrival, token print, unknown-patient mode, possible MLC (detail in §2a, ADR 0017) | DEO | 1 |
| S3 Triage form: pregnancy block, vitals, complaints in three groups, auto-suggested zone with the rule that fired, confirm/override with reason, possible MLC (detail in §2a, ADR 0017) | nurse, doctor (ADR 0022) | 1 |
| S4 Re-triage list: who is due/overdue, by zone, and who triaged ("Triaged by Dr X / Nurse Y") | nurse, doctor (ADR 0022) | 1 |
| S5 Zone board + full patient view: live board (filter "my zone"), elapsed timers (target / overdue / critical, text + colour); patient view with triage, assessment, treatment in ED, previous ED visits, MLC, disposition (detail in §2a, ADR 0017) | doctor, nurse (ADR 0022: assessment, diagnosis, disposition, death and MLC confirm / clear stay doctor-only) | 1 |
| S6 Waiting-room display: tokens per zone queue; "waiting to see a nurse" panel grey, never black (ADR 0017) | TV | 1 |
| S7 Live ops view: health, requests, p95, errors, unsent commands on devices (N33 alert), device last seen | you; hospital manager (own site's devices, step 1.11) | 1 |
| S8 Seven-site overview: per-site mode, today's volume, key times, completeness, stepped-wedge heatmap | PI, coordinator | 1 |
| Ask the pilot data (`/data`, ADR 0032): a question becomes SQL that the person reads and approves before it runs on de-identified views; weekly pilot report | doctor, admin (own site) | 1 |
| S9 Hospital ED dashboard (`/hospital`, ADR 0039): live census by zone, waits vs targets, arrivals by hour vs typical, LWBS, dispositions | hospital manager | 2 |
| S10 Patient timeline + audit trail (`/timeline`, ADR 0042) | doctor, admin, clinical architect | 2 |
| S10 Audit search: who did what, by days, person, role and kind of action (`/timeline/log`, ADR 0046) | admin, clinical architect | 2 |
| S11 Trial control: site mode (control / TriageHub), locked switch dates, schedule | coordinator | 2 |
| S12 Rules workbench: versioned rule sets, test cases, publish with sign-off | clinical architect | 2 |
| S13 Safety review (`/safety`, ADR 0041): overrides, possible under-triage, critical delays, hazard events | clinical architect, PI | 2 |
| S14 Data checks: missing, impossible, late and duplicate values by site and week; data queries raised, answered and closed | analyst, biostatistician; sites answer (registration desk, hospital manager) | 2 |
| S15 Data freezes: locked de-identified files with a hash for each, data dictionary, download log | biostatistician, analyst | 2 |
| S16 Reports: scheduled daily / weekly / monthly (DHS/DME) PDFs, sent-reports inbox | coordinator, manager, PI | 2 |
| S17 Site readiness (`/readiness`, ADR 0043): per hospital the people, devices, training and network checks, computed at each reading, and who recorded it as ready | field coordinator, coordinator; PI reads | 2 |
| S17 Training mode (`/training`, ADR 0043): made-up patients on the real triage form, scored by the rules, kept out of every patient table; the device's connection check | nurse, doctor; registration desk (connection check only) | 2 |
| S18 Setup (`/setup`, ADR 0036, 0049): people, devices and hospitals; a hospital admin sees the people and devices of the own hospital only | central admin, hospital admin | 2 |
| S19 Offline sync status + conflict resolution | nurse, admin | 3 |
| S20 Self-service analytics: covered by the data assistant, which answers questions in plain words from read-only views (ADR 0032). No Metabase or Superset | analyst | 2–3 |
| S22 Paper forms of the control period: key in, second entry, settle a difference (ADR 0045); a new form can start from a photo of a made-up form (ADR 0051) | DEO, hospital manager | 2 |
| S23 Shift handover (`/handover`, ADR 0044): every open patient of the areas with facts, gaps and open points; sentences that the assistant points at and a person ticks; approve; the last approved sheet | nurse, doctor | 2 |
| S24 Public figures (`/public`, ADR 0050): weekly visits per hospital and for the study; no waiting times; rounded, small counts hidden, at least 7 days old; off unless switched on | anyone, no sign-in | 2 |
| S21 Study results: what the analysis of a data freeze found. The main result, its checks, by hospital and period, other outcomes, data completeness, how good the method is, limits. Download of the study report | PI, biostatistician, analyst | 2 |

## 2a. S2, S3 and S5 in detail (ADR 0017)
The mockups are not redone; build steps 1.8 and 1.9 implement these screens from this list and ADR 0017.

**S2 Registration (DEO)**
- Name, age, sex required; or **Unknown patient** (estimated age, sex, identifying marks) for an unconscious or unidentified patient, linked to a real identity later (unknown→known, audited).
- Phone and address asked every time; skipping needs a reason: no phone, unconscious, refused, not known.
- Brought by (name, relation) and brought dead (awaiting doctor) stay.
- UHID: search eHealth by UHID / phone / name; found → prefill identity; not found → "UHID pending", never blocking care. TriageHub never issues a UHID. Aadhaar is never asked for or required.
- Possible MLC can be raised here.

**S3 Triage form (nurse or doctor, ADR 0022)**: G.O. 998/2020 wording and order; nothing invented.
- Top: pregnancy block for women 12–50: pregnant yes / no / not sure; if yes, weeks of gestation, gravida and parity (optional).
- Vitals: RR, SpO2, pulse, BP, AVPU or GCS; temperature required ("could not measure" allowed for an unstable Red patient); pain score optional (labelled "not in G.O."); GRBS in mg/dL optional, prompted for altered sensorium, seizure or known diabetic, Red < 54 mg/dL, alert < 70 mg/dL.
- Airway: the G.O. observation only ("Noisy breathing / stridor" vs "Patent airway"); no airway-assessment language. The doctor assesses and manages the airway.
- Disability: AVPU / GCS and suspected spine injury; single breath count appears only when cervical-spine injury is ticked.
- Complaints in three groups: **Medical**, **Trauma** (mechanism of injury and burns inside it), **Patient factors**. Items are tapped (they drive the zone rules); tapped items show as chips at the top; a free-text "Other complaint" box drives no rule. Drug allergy stays where it is. The G.O. form (R12) has no section called "Patient factors": which form field ids go in that group is an open question for the clinical owner (build step 1.8 proposes it, the reviewer checks no item changes zone).
- Possible MLC: nurse may raise it; the doctor confirms or clears it.

**S5 Doctor's workspace (doctor)**: the board stays; opening a patient opens a **full patient view** (not a side sheet), sized for 1536×864 and 1280×720 browser viewports (R17).
- Header: name, age, sex, UHID or pending, zone, time waiting, flags (pregnant, allergy, possible MLC, unknown patient).
- Triage: every nurse finding and vital, and the re-triage timeline, read-only.
- Assessment: trauma → primary survey A, B, C, D, E; medical → RS, CVS, CNS, P/A, local examination; each a short text with one-tap "NAD"; provisional diagnosis (text).
- Treatment in ED: time-stamped entries (what was given or done, dose / route as text, time, by whom); append-only, corrected by an amendment with a reason.
- Previous ED visits (TriageHub's own data): date, zone, provisional diagnosis, treatment, disposition; plus "Open in eHealth" (link out by UHID). A new triage never pre-fills old vitals.
- MLC: confirm or clear (doctor only), with time.
- Disposition: admitted (ward / ICU), discharged, referred to higher centre, LAMA / DAMA, absconded, died in ED, brought dead, sent to OP / fast track. Doctor-signed, once.
- Board filter "my zone"; no doctor grade is tied to a zone.
- Out of scope: orders and prescriptions, lab and imaging, the full case sheet, discharge summaries, wound certificates, police intimation forms.

Open questions (ADR 0017 was validated publicly, not with a site): the exact eHealth fields and APIs, the trial protocol's data items, and each hospital's casualty documentation.

## 3. Dashboards (all synthetic data, "synthetic" banner, a "data sources" page)
- **Hospital ED (S9)** answers "how is my ED right now and today?"
- **Seven-site overview (S8)** answers "is the trial on track?" The stepped-wedge heatmap shows sites × periods, coloured control / TriageHub, with counts and median door-to-triage.
- **Trial progress (in S8/S11)**: enrolment per site per period, protocol adherence (re-triage on time %), data completeness, open queries.
- **Safety (S13)**: overrides by type, under/over-triage flags, delays beyond target, by site and over time.
- **Data quality (S14)**: missingness and errors, which catch the planted errors in the demo.
- **Ops (S7)**: system health and load, used live during the load demo.
Chart rules: zone colours only for zones; site palette elsewhere; text + icon, never colour alone; Carbon data-viz guidance.

## 4. Data pipelines to the research team
1. Operational database (PostgreSQL, per-hospital row-level security) holds live data.
2. Nightly (and on demand) a **reporting copy** is refreshed: de-identified views, no names/UHID/phone, ages banded, exact dates only in the access-controlled trial release, small cells suppressed.
3. **Data freezes**: dated, locked, checksummed snapshots for the analysis (trial periods mapped to site mode).
4. **Exports**: CSV (+ Stata/R-friendly), with an auto-generated data dictionary and codebook; every download logged.
5. **Data queries**: analyst raises a query on a record → site staff correct it → audit trail keeps old and new values.
6. Analyst self-service: Metabase/Superset on the reporting copy (adopt open source rather than build).
No inferential statistics in the app; the analysis plan is theirs. S21 shows the result files that `analysis/` made outside the app.

## 5. Questions for each hospital
Exact roles at each site (who is the ED nodal officer?); devices per site and whether the TV is smart; report recipients/format/frequency; target re-triage times per zone; preferred export format (CSV, Stata, REDCap?); whether they already use REDCap or another research database.
