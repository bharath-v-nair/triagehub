# TriageHub users, screens, dashboards and data pipelines

Draft 25 Oct 2026 (chat "Main: TriageHub ADRs"). Input to the HLD, the data model and `build plan (not published)`. Roles come from the funded posts (`private/01-grant-and-role-facts.md`, explainer §"Who they are") plus hospital staff named in G.O. 998/2020. Anything marked *(ask)* is a meeting question. One web app: each login has a role and a hospital, and the role decides which screens appear.

## 1. User types (12) and outside recipients

| # | User type | Where | Device | Main job in TriageHub |
|---|---|---|---|---|
| 1 | Data entry operator (DEO) | each site, registration desk | desk PC + 80 mm printer | Register arrivals in seconds, print token/wristband; in control (paper) periods, key in the paper triage forms |
| 2 | Triage nurse | each site | rugged tablet (gloves, offline) | Vitals → suggested zone → confirm; re-triage when due |
| 3 | ED doctor / casualty medical officer | each site | workstation | See who is waiting and how long; confirm or override zones with a reason; record disposition |
| 4 | ED in-charge / nodal officer / superintendent ("hospital manager") | each site | laptop / workstation | Run today's ED: crowding, delays, staffing pressure; receive daily report |
| 5 | Waiting-room display (not a person) | each site | 43" TV *(ask: smart TV? else Android TV stick or HDMI from the desk PC)* | Token numbers and zone queue only, no names |
| 6 | Principal Investigator (the DME) | central | laptop / phone | Is the trial on track at all 7 sites? Any safety signal? |
| 7 | Project coordinator | central | laptop | Runs the trial day to day: site modes, switch dates, milestones, reports to ICMR and the ethics committee |
| 8 | Clinical systems architect (a doctor) | central | laptop | Owns the triage rules and clinical safety: rule versions, overrides, mis-triage review, training content |
| 9 | Biostatistician / research associate | central, from month 7 | laptop | Gets analysis-ready, de-identified data; checks completeness; runs the trial analysis in R/Stata |
| 10 | Data analyst | central, from month 7 | laptop | Cleans data, builds reports, chases data queries with sites |
| 11 | Field coordinator (4, from year 2) | travelling between sites | laptop / phone | Site readiness, training, data completeness, device health on the ground |
| 12 | System admin (you, Senior Software Engineer) | central | laptop | Users, devices, sites, releases, system health, audit search |

Outside recipients (no login; receive reports): DHS / DME (monthly triage report required by the G.O.), ICMR (progress reports), institutional ethics committee / safety board (safety reports). *(ask: exact recipients, format, frequency)*

## 2. Screens by user type (about 20 in total)

| Screen | Users | Phase |
|---|---|---|
| S1 Sign-in, hospital + role, PIN re-login on shared devices | all | 1 |
| S2 Registration desk: quick search/UHID, new arrival, token print, unknown-patient mode | DEO | 1 |
| S3 Triage form: vitals, auto-suggested zone with the rule that fired, confirm/override with reason | nurse | 1 |
| S4 Re-triage list: who is due/overdue, by zone | nurse | 1 |
| S5 Zone board + patient view: live board, elapsed timers (target / overdue / critical, text + colour), disposition | doctor | 1 |
| S6 Waiting-room display: tokens per zone queue | TV | 1 |
| S7 Live ops view: health, req/s, p95, errors, sync backlog, device last-seen | you | 1 |
| S8 Seven-site overview: per-site mode, today's volume, key times, completeness, stepped-wedge heatmap | PI, coordinator | 1 |
| S9 Hospital ED dashboard: live census by zone, waits vs targets, arrivals by hour vs typical, LWBS, dispositions | hospital manager | 2 |
| S10 Patient timeline + audit trail | doctor, admin, clinical architect | 2 |
| S11 Trial control: site mode (control / TriageHub), locked switch dates, schedule | coordinator | 2 |
| S12 Rules workbench: versioned rule sets, test cases, publish with sign-off | clinical architect | 2 |
| S13 Safety review: overrides, possible under-triage, critical delays, hazard events | clinical architect, PI | 2 |
| S14 Data quality: missing/impossible/late values by site and user; data queries raised and resolved | analyst, biostatistician, field coordinator, sites | 2 |
| S15 Research export: data freezes, de-identified datasets, data dictionary, download log | biostatistician, analyst | 2 |
| S16 Reports: scheduled daily / weekly / monthly (DHS/DME) PDFs, sent-reports inbox | coordinator, manager, PI | 2 |
| S17 Site readiness + training mode (sandbox with fake patients) | field coordinator, coordinator | 2 |
| S18 Users, devices, sites setup | you | 2 |
| S19 Offline sync status + conflict resolution | nurse, admin | 3 |
| S20 Self-service analytics (Metabase or Superset, open source, on the read-only reporting copy) | analyst | 2–3 |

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
No inferential statistics in the app; the analysis plan is theirs.

## 5. Meeting questions this adds
Exact roles at each site (who is the ED nodal officer?); devices per site and whether the TV is smart; report recipients/format/frequency; target re-triage times per zone; preferred export format (CSV, Stata, REDCap?); whether they already use REDCap or another research database.
