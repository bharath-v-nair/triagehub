# Phase 2 low-level design: research data (steps 2.6 to 2.8)

24 Dec 2026. Decisions and reasons: ADR 0033. The rest of Phase 2 is added here when it is built.

## 1. The analyst's work, step by step
| Step | Screen | What the system does |
|---|---|---|
| Receive | S14 | Refreshes the reporting copy nightly and on demand; shows its time and rows per site |
| Check | S14 | Runs the check catalogue; counts by site, week and field |
| Query | S14 | Raises a data query on one record and field; the site answers; the analyst closes |
| Clean | S14 | Applies a closed answer to the copy at once, and again after every refresh |
| Freeze | S15 | Writes a locked, dated set of files with SHA-256 |
| Hand over | S15 | CSV files, data dictionary, codebook, manifest; download log |

## 2. Data
| Table | Columns | Who |
|---|---|---|
| `analytics.research_visit` **[site]** | see §3 | system writes; `triagehub_analyst` reads all sites |
| `research.pseudonym` | source_id (PK), kind (visit, person), research_id (unique) | system only |
| `research.refresh_run` | id, reason (nightly, manual), requested_by, started_at, finished_at, rows | system writes |
| `research.data_query` **[site]** | id, research_id, site_id, triage_id, check_code, field, old_value, question, status, raised_by, raised_at, answer, new_value, answered_by, answered_at, closed_by, closed_at | system writes for central roles; the site's app scope answers |
| `research.freeze` | id, number, label, cutoff, criteria jsonb, counts jsonb, open_queries, previous_id, created_by, created_at | insert only |
| `research.freeze_file` | freeze_id, name, rows, bytes, sha256, content | insert only |
| `research.download` | id, freeze_id, file, staff_id, at | insert only |

## 3. `analytics.research_visit`
`research_id, person_id, site_id, day, week_start, arrived_at, period_index, site_mode, mode_of_arrival, sex, age_band, brought_dead, unknown_patient, phone_reason_missing, triaged_at, received_at, respiratory_rate, spo2, heart_rate, systolic_bp, temperature_c, temperature_not_measured, suggested_zone, zone, override_reason_missing, triage_count, first_doctor_at, disposition, disposition_at, retriage_due, retriage_on_time, source, entries_differ`.

`retriage_due` counts the re-triages whose due time came while the patient was in the department, up to the refresh; `retriage_on_time` counts those done by then. The due time is the one stored with each triage (`triage.retriage_due_at`). If one triage of a visit has none (saved before 24 Dec 2026), or the site corrected the time of the first triage, both counts are empty: unknown, never zero.

The triage columns are those of the **first** triage by clinical time, because the trial measures arrival to first triage. `seq` counts in order of receipt, so an offline tablet's first triage can have a higher `seq` than a re-triage. The S8 overview still uses `seq` = 1; the two differ only for such a visit. Training arrivals are left out. A vital that is not a number in the source is null.

**Paper forms (ADR 0045).** A form of the site's paper period gives the same row with `source` = `paper`: the settled entry, else the first. Its day must be in the paper period now, so a recorded switch can take a form out. What the paper does not say is null: `arrived_at` or `triaged_at` when left blank, `retriage_due`, `retriage_on_time`, `override_reason_missing` (the form has no place for a reason) and `phone_reason_missing` (no phone number is keyed in). `received_at` is the time it was keyed in. `triage_count` is 1 when the form shows a zone, a time of examination or any finding. `entries_differ` is true until the form is settled. Each form is a person of its own. No form number and no staff id is in the row.

## 4. Check catalogue
| Code | Kind | Rule |
|---|---|---|
| `temperature_missing` | missing | triaged, no temperature, not marked "not measured" |
| `respiratory_rate_missing`, `spo2_missing`, `heart_rate_missing`, `systolic_bp_missing` | missing | triaged, no value |
| `phone_reason_missing` | missing | no phone and no reason for it |
| `override_reason_missing` | missing | zone lowered with no reason: no code, or a code that needs a note and has none (ADR 0023; raising needs no reason). Never a paper form |
| `arrival_time_missing`, `triage_time_missing` | missing | paper only: no arrival time; a triage without its time |
| `paper_entries_differ` | missing | paper only: the two entries differ and nobody has settled them. Settling the form ends it, an answer does not |
| `spo2_impossible` | impossible | outside 0 to 100 |
| `respiratory_rate_impossible`, `heart_rate_impossible`, `systolic_bp_impossible`, `temperature_impossible` | impossible | outside 0–100 /min, 0–300 /min, 0–300 mmHg, 25–45 °C |
| `triage_before_arrival` | impossible | first triage before arrival |
| `late_entry` | late | received more than 60 minutes after the triage time. Never a paper form |
| `duplicate_registration` | duplicate | same person registered again at the site within 30 minutes |

The checks read values and never the validation flags. A patient who truly comes back within 30 minutes is also found by `duplicate_registration`; the site answers "separate visits" (`confirmed`).

Limits are data-entry limits, not clinical ones. They never touch a zone.

Score on the `study` demo data (default seed, 1 July to 24 October 2026, 6,638 arrivals; `QualityTests`, 24 Dec 2026): **245 errors planted, 245 found, 1 false alarm**, a patient who came back within 30 minutes. This score covers the six checks that have planted errors. The four other missing vitals (178 records) are gaps the generator leaves on purpose for the fail-safe rules; the checks found those too. Nothing is planted for the other eight checks, so `QualityLimitTests` proves each of the 18 checks with hand-written rows just inside and just outside its limit.

The `study` profile (`tools/Synthetic/parameters.yaml`) loads 1 in 20 arrivals of the whole trial at all seven sites, up to yesterday, each stay finished. The live `demo` profile holds 8 hours only, so it has no weeks or periods to check.

## 5. API (`/api/v1/research`)
| Method and path | Roles |
|---|---|
| `GET /copy`, `POST /copy/refresh` | Analyst, Biostatistician |
| `GET /quality`, `GET /quality/findings` | Analyst, Biostatistician |
| `GET /queries`, `POST /queries`, `POST /queries/{id}/close`, `POST /queries/{id}/return` | Analyst, Biostatistician |
| `GET /site-queries`, `POST /site-queries/{id}/answer` | DEO, HospitalManager at the site: they can look a visit up, and clinical staff are not interrupted for research data |
| `GET /freezes`, `POST /freezes`, `GET /freezes/{id}/files/{name}`, `GET /downloads` | Analyst, Biostatistician |
| `GET /results` | PI, Analyst, Biostatistician |

A raised query takes the doubtful value from the copy, not from the browser. A close is refused while a refresh runs, because the refresh would write over the correction. `not_available` for an impossible value empties it in the copy, and the gap is not asked about again. The same answer to `triage_before_arrival` empties the triage time, so the visit leaves the door-to-triage measure. A corrected triage time is checked again.

An answer about a triage belongs to that triage. If an offline tablet later sends an earlier first triage, the answer no longer applies and the new values are checked.

A refresh runs apart from the request: the answer is 200 when it ends within 15 seconds, else 202, and the screen reads the state until `refreshing` is false. Two people who ask at once share one refresh.

`GET /results` gives the two files of `analysis/results/`, which are built into the module; the application computes no statistics. It also names the freeze of this system whose `visits.csv` has the same SHA-256, or null. The flow and the data faults are exact counts of records (analysis plan §9), so the number without a triage time bounds the hidden number who left without being seen. This is accepted: both are totals over all hospitals and periods, and describe no person. New results arrive with a new release, after review, like code.

Any other role gets 403. Without the setting `ConnectionStrings__Analyst` every read of the copy answers 503 `not_available`; the nightly refresh and the rest of the application go on. The analyst and biostatistician get 403 from every patient endpoint, tested both ways.

## 6. Freeze files
| File | Content |
|---|---|
| `visits.csv` | the copy up to the last day, one row per visit, site as its code |
| `data-queries.csv` | each query on those visits: check, old value, answer, new value, whether the copy uses the answer, times; without the question text |
| `data-dictionary.csv` | each column of `visits.csv`: type, unit or codes, meaning |
| `README.txt` | what is included, the counts, open queries, hidden age bands, what the checks still find, how to check a file |
| `manifest.json` | rows, size and SHA-256 of the other files |

- `visits.csv` and the dictionary are built from one list in code (`Dictionary.cs`), and a test compares it with the table and with the codes the database allows.
- The last day must be over when the copy was refreshed. A freeze holds the refresh lock, so every file comes from one state of the copy.
- The visits are compressed and hashed while they are read, one row at a time: the text of a whole trial would not fit in the hosted server's memory.
- The SHA-256 is of the file a person gets; the database keeps it compressed. A download is checked against the hash first. The user sees the hash on the screen and in the manifest.

## 7. Build order
1. Module, copy, pseudonyms, refresh. 2. Checks, the scoring test and the `study` demo profile (a small sample of every trial day). 3. Data queries. 4. S14 for the analyst and the site. 5. Freezes, dictionary, download log. 6. S15, demo sign-in for the analyst.
