# Data protection plan (DPIA)

25 Oct 2026. This is design documentation, not legal advice. Sources and clause references: `internal research notes`, assessed in `internal research notes`. The demo holds synthetic data only; this plan describes a real deployment.

## 1. Legal timeline
- DPDP Act 2023 sections 18–26 etc. are in force since 13 Nov 2025; the core duties (sections 3–17: notice, consent, legitimate uses, security, breach, children, erasure, research exemption) and Rules 3, 5–16 apply from **13 May 2027** (G.S.R. 843(E), 846(E)). The trial runs 4 years, so TriageHub is designed for them now.
- Already applicable: CERT-In Directions 2022 (6-hour incident reporting, 180-day logs, NTP sync) and CERT-In Guidelines for Government Entities 2023; MoHFW EHR Standards 2016; ICMR National Ethical Guidelines 2017.

## 2. Roles
| Role | Who (to confirm) |
|---|---|
| Data Fiduciary (care data) | Each hospital (GMC) under DME Kerala |
| Data Fiduciary (research data) | Trial sponsor / PI's institution, per the ICMR agreement |
| Data Processors | KSDC (hosting), the software team, any AI or speech provider (Phase 4, de-identified data only) |
| Approvals | Institutional Ethics Committee (IEC) for consent, export fields and sharing |
Significant Data Fiduciary status is decided by government notification; none assumed.

## 3. Data inventory
| Data | Purpose | Lawful basis (from May 2027) | Who sees it | Retention |
|---|---|---|---|---|
| Patient identifiers (name, phone, address, UHID, birth date) | Identify the patient for care | Care: consent at registration or s.7(f) only in a genuine medical emergency; legal duties of the hospital | Site staff by role; central roles only when needed, audited | Hospital record rules; trial records ≥ 3 years after study end (ICMR §4.13; 5 if treated as a regulated trial) |
| Guardian name / relation (children) | Child care; research consent | Verifiable guardian consent (s.9); health-care exception only for care itself | Site staff | As above |
| Vitals, complaints, zones, overrides, dispositions, times | Care and trial outcomes | Care; research consent per IEC protocol | Site staff; de-identified copy for research | As above |
| De-identified reporting copy, freezes, exports | Trial analysis, monthly DHS/DME report | Research exemption only if Second Schedule standards met (Rule 16); else consent | Biostatistician, analyst, PI, coordinator | Freeze kept per protocol; exports logged |
| Linkage key (pseudonym ↔ patient) | Re-contact or data queries | Same as identifiers | System admin + named data custodian only | Destroyed at the end of the retention period |
| Staff accounts, device sessions | Security, attribution | Employment / legal duty | Admin | Account life + 1 year |
| Audit and security logs | Accountability, security | Legal obligation (Rule 6, CERT-In) | Admin, clinical architect (search audited) | ≥ 1 year (Rule 6), CERT-In ≥ 180 days; trial audit with trial records |
| AI call logs (Phase 4) | Cost, quality | Legitimate operation; no identifiers inside | Admin | 1 year |

## 4. Principles applied in the design
- **Minimum data:** registration asks only what triage and identification need; address optional.
- **Separate purposes:** care data in the live DB; research data only in the de-identified copy; the two are documented with separate legal bases.
- **Access control:** per-person accounts, roles, site isolation by RLS (ADR 0006), cross-site reads audited.
- **Visibility:** every record view and change audited (EHR Standards 2016; ADR 0011).
- **Security (Rule 6 minimums):** TLS everywhere; encryption at rest for DB and backups; masking in screens where full values aren't needed (phone shown as last 4 digits on the board); logs with monitoring and review; backups and restore drill; processor contracts.
- **No identifiers outside the live DB:** not in logs, traces, the reporting copy, AI calls or the demo.

## 5. De-identification for research
Pseudonymous ids (random, not derived from UHID); ages in 5-year bands (exact months for under-5s only if the IEC approves); exact event dates kept only in the access-controlled trial release, because date shifting can move a record into the wrong stepped-wedge period (R13); for any wider release, period and time variables are derived first and dates are then shifted per person; free text removed or redacted; small cells (< 5) suppressed in published tables; rare combinations reviewed before each freeze. The field list is approved by the IEC. A pseudonymised dataset is still personal data if the linkage key exists; the key is held separately. Release layout (R13): `release_<freeze_id>/` with README, manifest.json (SHA-256 per file), data_dictionary.csv, site_period.csv, arrival.csv, triage.csv, disposition.csv, consent.csv, an R import/validation script and optional Stata files; CSV is canonical.

## 6. Notice and consent (to design with the IEC)
- Care: a short registration notice (Malayalam and English) on what is recorded and why, displayed at the desk and printed on the token slip footer.
- Research: participant information and consent per the trial protocol; stepped-wedge trials often use a waiver or cluster-level consent approved by the IEC. TriageHub records the consent status per arrival as the protocol decides.
- Withdrawal: marks the record "withdrawn from research"; excluded from future freezes; care record kept as the law requires.
- Children: guardian consent recorded for research; care proceeds under the health-care exception.

## 7. Rights handling (from May 2027)
Access and correction requests go through the hospital's grievance officer; corrections happen as audited data queries (old and new values kept). Erasure: research data excluded on withdrawal; clinical records kept where law requires.

## 8. Breach response
Within the incident runbook: contain → **CERT-In report within 6 hours** → assess personal-data impact → from May 2027 notify the Data Protection Board and affected people without delay, with details within **72 hours** → document. Contacts: hospital CISO, KSDC, PI, DME office (to confirm).

## 9. Risks and residual risk
| Risk | Control | Residual |
|---|---|---|
| Re-identification from the research export | Section 5 + IEC review | Low–medium; reviewed each freeze |
| Insider browsing | Audit of every view; periodic access review | Low |
| Lost device | ADR 0009 + MDM wipe | Low |
| Processor misuse (KSDC, AI) | Contracts; no identifiers to AI | Low |
| Consent model unclear | IEC decision before go-live | **Open** |

## 10. Open items for the trial team
Who is Fiduciary for research data; the consent model (individual, waiver or cluster); retention period (3 or 5 years); export field list; DHS/DME report recipients; the hospital grievance officer; the KSDC data-processing terms.
