# Data model (all phases)

25 Oct 2026; ADR 0017 applied 26 Oct 2026 (patient identity, pregnancy, temperature / GRBS, MLC, doctor assessment, treatment entries, disposition kinds). Full columns for Phase 1; entity level for later phases. Legend: **[PII]** = identifying (never in the reporting copy, logs or AI calls); **[site]** = has `site_id` and an RLS policy (ADR 0006). Every table also has `created_at`, `created_by`, `updated_at` (where updatable); all keys are UUIDv7 made in .NET (ADR 0003); all times `timestamptz` (UTC).

## Phase 1 ERD
```mermaid
erDiagram
  SITE ||--o{ DEVICE : enrols
  SITE ||--o{ STAFF_ROLE : grants
  STAFF ||--o{ STAFF_ROLE : has
  SITE ||--o{ ARRIVAL : receives
  PATIENT ||--o{ ARRIVAL : makes
  ARRIVAL ||--o{ TRIAGE : "has 1..n"
  ARRIVAL ||--|| ARRIVAL_STATE : "derived state"
  ARRIVAL ||--o| DISPOSITION : ends
  ARRIVAL ||--o{ DOCTOR_ASSESSMENT : "assessed in"
  ARRIVAL ||--o{ TREATMENT_ENTRY : "treated in"
  TREATMENT_ENTRY ||--o{ TREATMENT_ENTRY : "amended by"
  ARRIVAL ||--o{ MLC_EVENT : "MLC flag"
  PATIENT ||--o| PATIENT_IDENTITY_LINK : "unknown to known"
  ARRIVAL ||--o{ EHEALTH_VISIT_SUMMARY : "sent to eHealth"
  RULE_VERSION ||--o{ TRIAGE : "used by"
  RULE_SET ||--o{ RULE_VERSION : versions
  RULE_VERSION ||--o{ GOLDEN_CASE : "tested by"
  SITE ||--o{ SITE_RULE_ROLLOUT : runs
  RULE_VERSION ||--o{ SITE_RULE_ROLLOUT : "rolled out"
  SITE ||--o{ SITE_MODE_PERIOD : schedules
  SITE ||--o{ SITE_DAY_SUMMARY : "rolled up daily"
  ARRIVAL ||--o{ WRISTBAND_LINK : tagged
  COMMAND_RECEIPT }o--|| DEVICE : "sent from"
```

## Phase 1 tables
### identity (module Identity & Devices)
| Table | Columns | Notes |
|---|---|---|
| `staff` | id, user_name, display_name **[PII]**, phone **[PII]**, password_hash, totp_secret (central roles), totp_step (last one-time code used), is_active | password hashed with ASP.NET Core Identity's PBKDF2 hasher (HMAC-SHA-512, 210,000 rounds; an older hash is stored again at the next sign-in); written only by the system role (step 1.3a); both secret columns are `[identifying]` in audit rows |
| `staff_role` | staff_id, role, site_id (null for central roles), valid_from, valid_to | role ∈ DEO, Nurse, Doctor, HospitalManager, PI, Coordinator, ClinicalArchitect, Biostatistician, Analyst, FieldCoordinator, Admin. Admin with a site is the hospital admin (ADR 0049); in a site's scope no Admin row can be written |
| `device` **[site]** | id, site_id, kind (tablet, desk, workstation, display, laptop, wall_board: a staff wall board TV, ADR 0019 §10), label, credential_hash, enrolled_at, revoked_at, last_seen_at, sync_backlog, sync_oldest_at, sync_reported_at, storage_persisted (what the device last reported on `X-Sync-Backlog`, `X-Sync-Oldest-Age`, `X-Storage-Persisted`; ops view S7, N33; step 1.11), care_areas text[] (ADR 0020: tablet one of triage_desk / red / yellow / green; workstation or laptop one or more, or `all`; null = not set, shows everything; LLD §4.10) | credential_hash = SHA-256 of the 256-bit credential in the `__Host-th_device` cookie; unique |
| `device_session` **[site]** | id, site_id, device_id, staff_id, shift_started_at, expires_at (start + 12 h), token_hash, pin_hash (null for central roles and demo), pin_failures, pin_blocked_at (5 wrong → blocked until a password sign-in), offline_public_key, last_activity_at (reset only by `X-User-Activity: 1`), tool_token_hash, tool_token_expires_at, tool_names (the read token for an AI client, ADR 0044 §9), ended_at | one open row per staff per device (unique where `ended_at is null`); token_hash = SHA-256 of the session cookie, replaced at each resume; token, PIN and key columns are `[identifying]` in audit rows (ADR 0009, ADR 0015 B5) |
| `device_enrolment` **[site]** | id, site_id (null until an admin binds a display), kind, label, code_hash, secret_hash (display and wall-board pairing only), expires_at (15 min), used_at, device_id, created_by, care_areas (copied to the device) | one-time device enrolment codes and display pairing requests; only hashes; system role only (the app role has no grant) |
| `display_pairing` **[site]** | device_id, code_hash, paired_by, paired_at | |

### registration
| Table | Columns | Notes |
|---|---|---|
| `patient` | id, uhid **[PII]** (nullable, unique; null = "UHID pending"), uhid_source (ehealth_search, linked_later), name **[PII]** (required unless is_unknown), sex (required; estimated if unknown), birth_date **[PII]** or age_estimate_years (required; estimated if unknown), phone **[PII]**, address **[PII]**, is_unknown, identifying_marks **[PII]** (unknown patient), linked_at | ADR 0017: phone and address asked every time (skip reasons are per arrival); TriageHub never issues a UHID; no Aadhaar column. One person across sites. RLS (step 1.5; `patient` has no `site_id`, so the policy-coverage test does not list it and `PatientIsolationTests` covers it): INSERT allowed under a site or system scope (the arrival that links the site follows in the same transaction; the table has no store-generated column so the insert needs no RETURNING); SELECT only for patients with an arrival at the user's site (the arrival's own policy filters the subquery; all-sites scope reads, never writes; no scope sees nothing); UPDATE the same under a writable scope; no DELETE policy; exact UHID/phone lookup through one security-definer function `registration.find_patient_exact(uhid, phone10)` (fixed `search_path`, non-superuser owner, needs a site scope, returns id, initials, sex, age, is_unknown, has_phone, has_address only; the API writes the audit row, ADR 0015 B9) |
| `patient_identity_link` | id, unknown_patient_id, known_patient_id, arrival_ids (the arrivals that moved), linked_by, linked_at, reason, signature (null until step 1.3b), reversed_at, reversed_by, reverse_reason | unknown→known: the unknown patient's arrivals move to the known patient; both ids kept; audited (ADR 0017); reversible once (`POST /arrivals/{id}/unlink-patient` moves `arrival_ids` back). Step 1.5 RLS: visible through the same arrivals (`arrival_ids`), written only under a site or system scope |
| `arrival` **[site]** | id (client UUIDv7), site_id, patient_id, token (text: server daily number, or device-prefixed offline token), token_day (IST date of registration; unique with site_id + token), arrived_at (device time if sent and not in the future, else server), received_at (server), mode_of_arrival (walk-in, ambulance, referral, police), brought_dead_flag (awaiting doctor), phone_skip_reason, address_skip_reason (no_phone, unconscious, refused, not_known; asked at every arrival, ADR 0017), brought_by_name **[PII]**, brought_by_relation (any patient, ADR 0017), guardian_name **[PII]**, guardian_relation (children), validation_flags text[] (e.g. `phone_skip_reason_missing` on an offline registration, `uhid_clash`; ADR 0015 B6, B4), site_mode (derived from clinical time + schedule; not built in 1.5), is_synthetic, is_training, stub_of (unused: step 1.6a records the stub on the triage, `triage.stub_arrival_id`, LLD §4.5), version (user-edited fields only), created_by | registration data only; clinical state lives in `triage.arrival_state` (ADR 0015 B8). `is_mlc` and the pregnancy columns moved to Triage (`mlc_event`, triage inputs) (ADR 0017) |
| `arrival_eligibility` **[site]** | arrival_id, eligible, exclusion_reason, consent_basis (individual, waiver, cluster, not_applicable), consent_status, consent_version, recorded_by, recorded_at | consent model decided by the IEC; fields exist from Phase 1 |
| `wristband_link` **[site]** | arrival_id, barcode, linked_at | pre-printed bands |
| `token_counter` **[site]** | site_id, day (IST), last_no | daily token sequence: one atomic upsert per online arrival, rolled back with the request |

### triage
| Table | Columns | Notes |
|---|---|---|
| `triage` **[site]** | id, arrival_id, site_id, seq (1 = first, 2+ = re-triage, in receipt order), performed_at (device), clinical_at (performed_at corrected for skew over 2 min, or receipt time if in the future; orders triages, review S3), received_at, triaged_by (the nurse or doctor who triaged; was `nurse_id` before step R1, ADR 0022), triaged_by_role (`Nurse` / `Doctor`; rows before R1 are `Nurse`; a person who holds both roles at the site is recorded as `Doctor`, as `doctor_contact.entered_by_role` is; reporting only, never an input to the rules), editor_id (if a draft was continued), rule_version_id, inputs jsonb (Triage Format answers; ADR 0017 adds the pregnancy block: pregnancy yes / no / not sure for women 12–50, gestation_weeks, gravida, parity; temperature required or `temperature_not_measured` for an unstable Red patient; GRBS mg/dL optional (replaces glucose mmol/L); SBC only when cervical-spine injury is ticked; other_complaint text and drug_allergy text, which drive no rule. A new triage never copies an earlier triage's vitals), validation_flags text[] (e.g. `temperature_missing`, `stale_rule_version`, `clock_skew`; LLD §4.2; ADR 0015 B6), suggested_zone (red, yellow, green, incomplete; never black), fired_rules jsonb, missing_inputs jsonb, confirmed_zone, override_reason (joined text before ADR 0023; read-only history), override_reason_code + override_note (ADR 0023: set only when the zone was lowered; the board zone stays red when a nurse lowered red, flag `red_lowered_without_doctor`), server_zone (the more urgent of the device's version and the version in effect at clinical_at), server_rule_version_id (the version in effect), server_result jsonb (evaluator output per version run), mismatch_flag, offline, retriage_due_at (when this triage asked for the next one; empty before 24 Dec 2026), stub_arrival_id (token-linked stub, ADR 0015 B4), remark (re-triage remark, ADR 0020 §5: plain text, drives no rule, flagged `remark_too_long` over 280; identifying, kept out of the audit log), signature | append-only: no update or delete grant for the runtime roles (ADR 0005; step 1.6a) |
| `arrival_state` **[site]** | arrival_id, site_id, current_zone (latest triage, or black after a death disposition), current_zone_at, next_retriage_due_at, stage (registered, triaged, seen, closed), status (waiting, in_treatment, awaiting_death_confirmation, closed), mlc_status (none, possible, confirmed, cleared; latest `mlc_event`), is_pregnant, has_drug_allergy (latest triage; header flags, ADR 0017), first_doctor_at (`/seen` or the disposition), responsible_doctor_id (applied `doctor_contact`, else first assessment author; ADR 0020), latest_triage_id | Triage-owned derived state (ADR 0015 B8, B10); status state machine in LLD §4.3 |
| `arrival_without_state` **[site]** | arrival_id, site_id: the arrivals that have no `arrival_state` row yet. Kept by triggers on `arrival` and `arrival_state`, in the writer's transaction; no code writes it. It lets the board find open patients by index (ADR 0018, change of 24 Dec 2026) |
| `disposition` **[site]** | arrival_id (PK: one per arrival), site_id, kind (admitted_ward, admitted_icu, discharged, referred_higher_centre, lama_dama, absconded, died_in_ed, brought_dead, sent_to_op_fast_track; Black is set only here, by a doctor, from died_in_ed or brought_dead), at (device, skew-corrected), received_at, doctor_id, first_doctor_at, note, validation_flags text[] (e.g. `clock_skew`), signature | ADR 0017 kinds (was admitted, discharged, referred, LAMA, LWBS, died, brought dead); `first_doctor_at` gives door-to-doctor (an absconded disposition never sets it); LWBS in reports = absconded with no `first_doctor_at` (open question for the trial team); `died_in_ed` replaces `died` in ADR 0015 B10; insert only for the runtime roles; a second one is a `sync_conflict` row |
| `doctor_assessment` **[site]** | id, arrival_id, site_id, kind (trauma, medical), findings jsonb (trauma: a, b, c, d, e; medical: rs, cvs, cns, pa, local; each `{text, nad}`), provisional_diagnosis (text), performed_at (device), received_at, doctor_id, supersedes_id (an amendment), amend_reason (a reason without supersedes_id is kept and flagged `supersedes_missing`), validation_flags, signature | append-only; a change is a new row with `supersedes_id` and a reason, the original kept (ADR 0017) |
| `treatment_entry` **[site]** | id, arrival_id, site_id, what (text: given or done), dose_route (text), given_at, given_by (staff_id), recorded_by, recorded_at, amends_id (nullable), amend_reason (required with amends_id), validation_flags (e.g. `given_by_unknown`: given_by holds no role at the site), signature | append-only; never updated or deleted; an amendment is a new row pointing at the original, both shown (ADR 0017) |
| `mlc_event` **[site]** | id, arrival_id, site_id, action (raised, confirmed, cleared), by_staff_id, role, at, note, signature | raise: DEO or nurse (or doctor); confirm / clear: doctor only; append-only (ADR 0017) |
| `doctor_contact` **[site]** | id, arrival_id, site_id, doctor_id (the doctor seen), performed_at (skew-corrected), entered_at (device time of entry, skew-corrected; receipt when not sent), received_at, entered_by, entered_by_role (Nurse, Doctor), amends_id, amend_reason, applied, validation_flags text[] (`performed_at_in_future`, `performed_over_60_min_before_entry`, `doctor_not_on_shift`, `amend_reason_missing`, `after_disposition`), signature | ADR 0020 §3 (step U6a, LLD §4.10): first doctor contact by the doctor or a nurse for a named doctor on shift; every entry kept, only an `applied` one changes `arrival_state` (a flagged one leaves it "not seen"); append-only, a correction is a new row; both times kept for entry-lag analysis (H28) |

### integration
| Table | Columns | Notes |
|---|---|---|
| `ehealth_visit_summary` **[site]** | id, arrival_id (unique), site_id, uhid **[PII]**, payload jsonb **[PII]** (FHIR Encounter + Observations + Condition), status (queued, sent, failed, uhid_pending), attempts, queued_at, next_attempt_at, last_error (exception type only), sent_at, adapter_ref | outbox-driven, through the ADR 0012 adapter (fake); queued with status uhid_pending until a UHID is linked (ADR 0017); retried with backoff, `failed` after 10 attempts until re-queued; the runtime roles have no delete grant (never dropped) |

### rules
| Table | Columns | Notes |
|---|---|---|
| `rule_set` | id, name, basis (e.g. "G.O. 998/2020") | |
| `rule_version` | id, rule_set (text until `rule_set` is built), version_no, status (draft, published, retired), definition jsonb (JsonLogic rules), retriage_minutes jsonb (per zone), published_by, published_at, signoff_note | immutable after publish (ADR 0007): read only for the runtime roles; v1 (id `01930000-0010-7000-8000-000000000001`) inserted by the Rules migration from `rules/v1/rule-set.json` (step 1.6a builds `rule_version` and `site_rule_rollout` only) |
| `golden_case` | id, rule_version_id, name, inputs jsonb, expected_zone, source_clause | |
| `site_rule_rollout` **[site]** | site_id, rule_version_id, effective_from | the version in effect at time t = the latest effective_from ≤ t (ADR 0007); the dev seed rolls v1 out to every site from 1 Jan 2026; the app role only reads it |

### trial
| Table | Columns | Notes |
|---|---|---|
| `site` | id, code, name, district, is_lead, beds, op_volume_2023, timezone | public facts only |
| `trial_schedule` | id, version, randomisation_method, sequence_count, period_length_days, locked_at, locked_by | one locked schedule version at a time (R13) |
| `site_mode_period` **[site]** | site_id, schedule_id, sequence_id, period_index, planned_mode (control, transition, triagehub, training), planned_starts_on, planned_ends_on, planned_switch_at, actual_switch_at, actual_mode, locked, is_synthetic | planned vs actual exposure kept separately (R13, CONSORT stepped-wedge). Step 1.11 builds site_id, period_index (key with site_id), the planned columns and is_synthetic; the schedule, sequence, switch and lock columns come with S11. Read only for the app role |
| `site_day_summary` **[site]** | site_id, day (IST; key with site_id), site_mode, arrivals, triaged, complete (the five vital signs at the first triage; a brought-dead patient needs none), retriage_due, retriage_on_time, door_to_triage_minutes int[] (count per whole minute, last bucket = 240 min or more), is_synthetic, is_counted, created_at | daily rollup of one closed day for the S8 overview (step 1.11): medians combine exactly across days; no patient rows. The overview reads closed days from here and today from the live rows. Written by the system role: the job `DailyTotals` (ADR 0039) counts the closed days from the visits every night, fills missing days and counts the last 93 again (`is_counted`); generated history is never replaced; a day without arrivals has no row; site_mode is empty when no period of the plan covers the day. Read only for the app role |
| `practice_attempt` **[site]** | site_id, staff_id, case_id, at, rule_version_id, expected_zone, chosen_zone, wrong_fields, passed | training mode (ADR 0043): one practice triage of a made-up patient; append-only, points at no arrival |
| `network_check` **[site]** | site_id, device_id, staff_id, at, sent, failed, p95_ms, passed | connection check run on the device itself; append-only |
| `readiness_decision` **[site]** | site_id, ready, open_facts, note, decided_by, decided_by_name, decided_at | who recorded a hospital as ready; the newest counts, none is edited |
| `fidelity_event` **[site]** | site_id, at, kind (contamination, downtime, training, cross-cover), detail, recorded_by | contamination and fidelity log |

### platform
Schema `platform`, owned by BuildingBlocks (`PlatformDbContext`, migration bundle `05-platform`; review N6). Built in step 1.2c.

| Table | Columns | Notes |
|---|---|---|
| `command_receipt` **[site]** | idempotency_key (PK), site_id, request_hash (SHA-256 of method, path and body), command_type (route), device_id, staff_id, received_at, expires_at (received + 30 days), response_status, response_headers jsonb, response_body bytea | dedup for offline resends (ADR 0005, review S9): written in the request transaction with the change; same key + different request, or a key used at another site → 422; a concurrent duplicate waits on the first one's row and gets its result; a 5xx stores nothing; pruned after 30 days (longer than any offline period) |
| `sync_conflict` **[site]** | id, site_id, arrival_id, kind (second_disposition, uhid_clash, stub_merge, zone_conflict), first_ref, second_ref, payload jsonb (the losing command; ids and clinical fields, never names), status (open, resolved), created_at, resolved_by, resolved_at, outcome, note (staff free text) | the app role inserts and reads its site's rows; the system role also resolves a `stub_merge` when the desk arrival arrives (LLD §4.5). a person resolves the rest on S19, once (ADR 0015 B7, ADR 0037) |
| `outbox` **[site]** | seq (identity, dispatch order), id, site_id, type, entity, entity_id, payload jsonb, occurred_at, attempts, next_attempt_at, last_error (exception type only), dispatched_at, dead_lettered_at | events written in the request transaction (ADR 0002); app role insert only; dispatched rows kept 7 days; dead-lettered after 10 attempts and kept |
| `feed_version` **[site]** | site_id (PK), version | last feed version per site; never pruned, so versions keep rising |
| `change_feed` **[site]** | site_id, version (bigint, per site; PK with site_id), outbox_id (unique), type, entity, entity_id, change jsonb, at (dispatch time, rises with version) | SignalR catch-up (ADR 0010); one feed per site, two audiences: `type = 'DisplayTokenChanged'` rows go only to the display (`GET /display/changes`), all others only to staff (`GET /changes`, review S4); the app role reads its site's rows and `feed_version`; kept 7 days (review N6): `GET /changes?since=v` with v older than the site's oldest kept version − 1 → 410, and the client reloads its open arrivals |
| `retriage_notice` **[site]** (schema `triage`) | arrival_id, due_at (PK together), site_id, notified_at | the re-triage checker's record of each due time it announced, so `RetriageDue` goes out once (step 1.6b); system role only |
| `dispatcher_lease` | name (PK), holder, expires_at (database clock) | one outbox dispatcher at a time (ADR 0015 S6); a batch keeps the row locked until it commits, so batches never overlap |
| `audit.audit_log` | id, at, actor_id, role, site_id, device_id, action, entity, entity_id, before jsonb, after jsonb, row_hash (SHA-256) | Audit module schema; insert only for the runtime roles (own `audit_insert` policy, ADR 0015 S7); monthly partitions Oct 2026 – Dec 2028 + default; `row_hash` set by trigger from the stored columns (`audit.row_hash(...)` recomputes it); one row per changed row (insert: new row, update: changed columns before/after, delete: old row); identifying columns stored as `[identifying]`, the row referenced by entity + id (ADR 0011); the app role reads it only through two functions, which check the site and give who, when, action and changed field names, never values: `audit.entity_rows(...)` for named records (ADR 0042) and `audit.search_rows(...)` for days, a person, a role or a kind of action (ADR 0046) |
| `audit.chain_link` | chain (the site; zeros for none), seq, audit_id, audit_at, row_hash, prev_hash, link_hash | one chain per site over the audit log (ADR 0038); written only by `audit.link_rows` |
| `audit.chain_queue` | audit_id, audit_at | rows not linked yet; filled by trigger |
| `audit.chain_check` | id, at, links, problems, first_problem, heads jsonb, closed_at, closed_note | one row per nightly check |

### ai
Schema `ai`, owned by the Ai module (`AiDbContext`, migration bundle `29-ai`; ADR 0029). Built in AI0. No prompt or answer text is stored.

| Table | Columns | Notes |
|---|---|---|
| `call` **[site]** | id, site_id, staff_id, feature, prompt_version, model, outcome (suggested, fallback, off, over_budget), attempts, input_tokens, output_tokens, estimated_cost_usd, started_at, duration_ms, fields text[] (names of the suggested fields, never values) | one row per gateway call, written in its own short transaction (so it survives a feature that fails afterwards, and a cancelled call is still counted), whatever the outcome; the daily token budget (per person and per feature, IST day) is summed from here; append-only for the runtime roles |
| `suggestion_review` **[site]** | id, site_id, call_id (FK), feature, field, decision (accepted, edited, rejected), staff_id, reviewed_at; unique (call_id, field) | the suggestion ledger: what the person who asked did with each field the call suggested (`call.fields`); acceptance rate = accepted ÷ reviewed; append-only |
| `feature_switch` **[site]** | site_id, feature (PK together), enabled, reason (code: incident, cost, evaluation, maintenance, other), changed_by, changed_at | per-site kill switch; no row = `Ai:FeaturesOnByDefault` (default false: a site opts in); history in the audit log; read on every call (no cache), so a change applies to the next call |

### research (ADR 0033)
Schema `research`, owned by the Research module (`ResearchDbContext`, migration bundle `29-research`); the copy itself is in schema `analytics`. Columns: `docs/lld/phase-2.md` §2 and §3.

| Table | Columns | Notes |
|---|---|---|
| `analytics.research_visit` **[site]** | one de-identified row per arrival and per paper form of the paper period (`source` = app or paper), all sites | rebuilt nightly and on demand by the system role; read only by `triagehub_analyst` under the all-sites scope; no grant for the app role |
| `research.pseudonym` | source_id (PK), kind (visit, person), research_id (random, unique) | the linkage key: system role only; never updated or deleted |
| `research.refresh_run` | id, reason (nightly, manual), requested_by, started_at, finished_at, row_count | append-only |
| `research.data_query` **[site]** | research_id, triage_id, check_code, field, old_value, question, status (open, answered, closed), answer, new_value, who and when for each step | one unfinished query per record and check; the site answers under its own scope; the system role raises, returns and closes for the analyst; never deleted |
| `research.freeze` | number, label, cutoff (last day), criteria, counts, open_queries, previous_id, created_by, created_at | insert only, for the system role; a trigger refuses a change by anyone |
| `research.freeze_file` | freeze_id, name, rows, bytes, sha256, content (compressed) | insert only, same trigger |
| `research.download` | freeze_id, file, staff_id, at | insert only, same trigger |

### handover (ADR 0044)
Schema `handover`, owned by the Handover module (`HandoverDbContext`, migration bundle `29-handover`). A draft is never stored.

| Table | Columns | Notes |
|---|---|---|
| `handover.sheet` **[site]** | id, areas, prepared_at, approved_at, approved_by, approver_name, content (jsonb) | an approved handover: the facts that the server read at approval, and the person's notes; no patient name; insert only, a trigger refuses a change |
| `handover.open_item` **[site]** | id, sheet_id, arrival_id, body (≤ 200), opened_at | a task that a person wrote; it is on every later sheet until it is closed; insert only |
| `handover.item_closed` **[site]** | item_id (key), sheet_id, closed_at, closed_by | the closing of an item, once; insert only |

### paper (ADR 0045)
The paper triage forms of the control period. Apart from arrivals, so none reaches a live screen. Replaces the planned `arrival_provenance`.

| Table | Columns | Notes |
|---|---|---|
| `form` **[site]** | id, site_id, form_no (written on the paper; unique per site), second_entry_due, created_at | append-only |
| `entry` **[site]** | form_id, kind (first, second, settled), site_id, day, content jsonb (what the paper says; blanks left out; no name, phone or free text), content_hash, rule_zone, rule_version_id, rule_missing text[] (what the rules lacked), differs text[], reason (settled only), entered_by, entered_by_name, entered_at, photo_call_id (the AI call when a first entry began with a photo, ADR 0051; the photo itself is never stored) | append-only; one row per form and kind |
| `current_form` (view) | the settled entry, else the first, with status entered, waiting, matched, differs or settled | the reader's row-level security applies |

### reporting (ADR 0039, ADR 0040)
Schema `reporting`, owned by the Reporting module (`ReportingDbContext`, migration bundle `29-reporting`). The hospital dashboard has no tables; it reads.

| Table | Columns | Notes |
|---|---|---|
| `reporting.report` **[site]** | id, kind (daily, weekly, monthly, funder), site_id (null for the funder report), period_from, period_to, revision, content (jsonb), sha256, created_at; unique (kind, site_id, period_from, revision) | insert only, for the system role; a trigger refuses a change by anyone; late data makes a new revision |
| `reporting.report_event` **[site]** | report_id, site_id, kind (opened, forwarded), recipient (dhs, dme, institution, funder), staff_id, staff_name, at | insert only, same trigger; once per person and recipient |
| `reporting.run` | finished_at, made | one row per finished look; system role only |
| `reporting.safety_case` **[site]** (ADR 0041) | id, kind, sign, source_id, arrival_id (null for a reported incident), occurred_at, found_at, facts (jsonb: codes and minutes); unique (sign, source_id) | insert only, for the system role; a trigger refuses a change by anyone |
| `reporting.safety_note` **[site]** | case_id, site_id, kind (comment, reviewing, closed, reopened), finding, body, staff_id, staff_name, at | insert only, same rule; the last one that is not a comment gives the status |

## Later phases (entity level)
| Phase | Entities |
|---|---|
| 2 Trial & research | reporting copy, data queries and freezes: built, see research above |
| 3 Resilience | conflict resolution screen on the Phase 1 `sync_conflict` table; `backup_run`; `incident` |
| 4 AI | (`ai.call`, `ai.suggestion_review`, `ai.feature_switch` built in AI0, above); `eval_run`, `eval_case`; `kb_document`, `kb_chunk` (embeddings, pgvector) for the help assistant; no table for voice entry: audio and transcript are never stored (ADR 0048) |
| 5 Story | none (content only) |

## Identifying columns and where they may go
| Column | Live DB | Reporting copy | Logs / traces | AI calls |
|---|---|---|---|---|
| patient name, phone, address, UHID, birth date, identifying marks, brought-by and guardian names, eHealth visit-summary payload | yes | no (pseudonymous id, age band) | no | no |
| staff display name, phone | yes | staff pseudonym | staff id only | no |
| arrival times | yes | exact, in the access-controlled trial release only (data-protection §5) | yes (no patient link) | synthetic only |
| free-text notes, override reason, assessment text, provisional diagnosis, treatment entries, other complaint, drug allergy, MLC note, identity-link reason | yes | redacted text or excluded | no | redacted only |

## Indexes (Phase 1 hot paths)
`arrival_state (site_id, status, current_zone)`, `arrival_state (site_id, next_retriage_due_at) where status <> 'closed'`, `triage (site_id, arrival_id, seq)` unique, `triage (site_id, clinical_at)` (the overview's lowering rate, ADR 0023 §6), `triage (site_id, stub_arrival_id) where stub_arrival_id is not null` (a stub's merged copy), `doctor_assessment (arrival_id, performed_at)`, `treatment_entry (arrival_id, given_at)`, `arrival (patient_id, arrived_at)` (previous ED visits), `change_feed (site_id, version)`, `patient (uhid) unique where uhid is not null`, `command_receipt (idempotency_key)`. Verified with the volume test (N6).

## Synthetic data rules (R13)
Names: a hand-curated list of fictional common Malayali given and family names (not copied from any real register); no religion label. Phones: never valid-looking numbers; synthetic phones start with 0 (`+91 0xxxx xxxxx`), which no Indian mobile number does, and are flagged synthetic. Districts, taluks and PIN codes from official open data (India Post PIN directory via data.gov.in, NDSAP licence; attribution kept).
