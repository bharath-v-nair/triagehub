# Data model (all phases)

25 Oct 2026. Full columns for Phase 1; entity level for later phases. Legend: **[PII]** = identifying (never in the reporting copy, logs or AI calls); **[site]** = has `site_id` and an RLS policy (ADR 0006). Every table also has `created_at`, `created_by`, `updated_at` (where updatable); all keys are UUIDv7 made in .NET (ADR 0003); all times `timestamptz` (UTC).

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
  RULE_VERSION ||--o{ TRIAGE : "used by"
  RULE_SET ||--o{ RULE_VERSION : versions
  RULE_VERSION ||--o{ GOLDEN_CASE : "tested by"
  SITE ||--o{ SITE_RULE_ROLLOUT : runs
  RULE_VERSION ||--o{ SITE_RULE_ROLLOUT : "rolled out"
  SITE ||--o{ SITE_MODE_PERIOD : schedules
  ARRIVAL ||--o{ WRISTBAND_LINK : tagged
  COMMAND_RECEIPT }o--|| DEVICE : "sent from"
```

## Phase 1 tables
### identity (module Identity & Devices)
| Table | Columns | Notes |
|---|---|---|
| `staff` | id, user_name, display_name **[PII]**, phone **[PII]**, password_hash, totp_secret (central roles), is_active | ASP.NET Core Identity tables underneath |
| `staff_role` | staff_id, role, site_id (null for central roles), valid_from, valid_to | role ∈ DEO, Nurse, Doctor, HospitalManager, PI, Coordinator, ClinicalArchitect, Biostatistician, Analyst, FieldCoordinator, Admin |
| `device` **[site]** | id, site_id, kind (tablet, desk, workstation, display, laptop), label, credential_hash, enrolled_at, revoked_at, last_seen_at | |
| `device_session` **[site]** | id, device_id, staff_id, shift_started_at, expires_at, pin_hash, offline_public_key, last_activity_at, ended_at | one per staff per device per shift (ADR 0009) |
| `display_pairing` **[site]** | device_id, code_hash, paired_by, paired_at | |

### registration
| Table | Columns | Notes |
|---|---|---|
| `patient` | id, uhid **[PII]** (nullable, unique), name **[PII]**, sex, birth_date **[PII]** or age_estimate_years, phone **[PII]**, address **[PII]**, is_unknown, linked_at | one person across sites. RLS: INSERT allowed for site roles (the arrival that links the site follows in the same transaction); SELECT/UPDATE only for patients with an arrival at the user's site; exact UHID/phone lookup through one audited security-definer function (fixed `search_path`, non-superuser owner, masked fields only) (ADR 0015 B9) |
| `arrival` **[site]** | id (client UUIDv7), site_id, patient_id, token (text: server daily number, or device-prefixed offline token), arrived_at (device), received_at (server), mode_of_arrival (walk-in, ambulance, referral, police), is_mlc, brought_dead_flag (awaiting doctor), pregnancy_status (n/a, not pregnant, pregnant, unknown), gestation_weeks, guardian_name **[PII]**, guardian_relation (children), site_mode (derived from clinical time + schedule), is_synthetic, is_training, stub_of (token-linked stub merged on sync), version (user-edited fields only) | registration data only; clinical state lives in `triage.arrival_state` (ADR 0015 B8) |
| `arrival_provenance` **[site]** | arrival_id, source_system (live, paper), entry_mode (live, retrospective_paper), paper_form_id, source_form_date, source_form_locator (restricted), entered_by, entered_at, double_entry_status | control-period paper forms keyed in later never overwrite clinical times (R13) |
| `arrival_eligibility` **[site]** | arrival_id, eligible, exclusion_reason, consent_basis (individual, waiver, cluster, not_applicable), consent_status, consent_version, recorded_by, recorded_at | consent model decided by the IEC; fields exist from Phase 1 |
| `wristband_link` **[site]** | arrival_id, barcode, linked_at | pre-printed bands |
| `token_counter` **[site]** | site_id, day, last_no | daily token sequence |

### triage
| Table | Columns | Notes |
|---|---|---|
| `triage` **[site]** | id, arrival_id, site_id, seq (1 = first, 2+ = re-triage), performed_at (device), received_at, nurse_id, editor_id (if a draft was continued), rule_version_id, inputs jsonb (Triage Format answers), suggested_zone (red, yellow, green, incomplete; never black), fired_rules jsonb, missing_inputs jsonb, confirmed_zone, override_reason, server_zone (re-evaluation), mismatch_flag, offline, signature | append-only; never updated (ADR 0005) |
| `arrival_state` **[site]** | arrival_id, site_id, current_zone (latest triage, or black after a death disposition), current_zone_at, next_retriage_due_at, stage (registered, triaged, seen, closed), status (waiting, in_treatment, awaiting_death_confirmation, closed) | Triage-owned derived state (ADR 0015 B8, B10) |
| `disposition` **[site]** | arrival_id, site_id, kind (admitted, discharged, referred, LAMA, LWBS, died, brought dead; Black is set only here, by a doctor), at, doctor_id, first_doctor_at, note | `first_doctor_at` gives door-to-doctor |

### rules
| Table | Columns | Notes |
|---|---|---|
| `rule_set` | id, name, basis (e.g. "G.O. 998/2020") | |
| `rule_version` | id, rule_set_id, version_no, status (draft, published, retired), definition jsonb (JsonLogic rules), retriage_minutes jsonb (per zone), published_by, published_at, signoff_note | immutable after publish (ADR 0007) |
| `golden_case` | id, rule_version_id, name, inputs jsonb, expected_zone, source_clause | |
| `site_rule_rollout` | site_id, rule_version_id, effective_from | |

### trial
| Table | Columns | Notes |
|---|---|---|
| `site` | id, code, name, district, is_lead, beds, op_volume_2023, timezone | public facts only |
| `trial_schedule` | id, version, randomisation_method, sequence_count, period_length_days, locked_at, locked_by | one locked schedule version at a time (R13) |
| `site_mode_period` | site_id, schedule_id, sequence_id, period_index, planned_mode (control, transition, triagehub, training), planned_starts_on, planned_ends_on, planned_switch_at, actual_switch_at, actual_mode, locked | planned vs actual exposure kept separately (R13, CONSORT stepped-wedge) |
| `fidelity_event` **[site]** | site_id, at, kind (contamination, downtime, training, cross-cover), detail, recorded_by | contamination and fidelity log |

### platform
| Table | Columns | Notes |
|---|---|---|
| `command_receipt` **[site]** | idempotency_key (PK), request_hash, device_id, staff_id, command_type, received_at, result jsonb (kept 30 days) | dedup for offline resends (ADR 0005) |
| `sync_conflict` **[site]** | id, site_id, arrival_id, kind (second_disposition, uhid_clash, stub_merge), first_ref, second_ref, payload jsonb, status, resolved_by | Phase 1 storage; resolution screen S19 in Phase 3 (ADR 0015 B7) |
| `outbox` | id, type, payload jsonb, occurred_at, dispatched_at, attempts | events after commit (ADR 0002) |
| `change_feed` **[site]** | site_id, version (bigint, per site), entity, entity_id, change jsonb, at | SignalR catch-up (ADR 0010) |
| `audit.audit_log` | id, at, actor_id, role, site_id, device_id, action, entity, entity_id, before jsonb, after jsonb, row_hash (SHA-256), prev_hash (nullable until the Phase 3 chainer) | append-only, monthly partitions; identifiers stored as references (ADR 0011) |

## Later phases (entity level)
| Phase | Entities |
|---|---|
| 2 Trial & research | `data_query` (record, raised_by, status, answer); `data_freeze` (id, cutoff, criteria, schema/dictionary/SAP versions, row counts, manifest with SHA-256 per file, query status, locked_by, previous_freeze_id, unlock reason); `export_log`; `data_dictionary_field`; `report_run` (kind, period, file, sent_to); `training_case`; `site_readiness_item`; `safety_review_item` (override / under-triage / delay flags); reporting-copy views: `rpt.arrival`, `rpt.triage`, `rpt.disposition`, `rpt.site_period`, `rpt.consent` (pseudonymous ids, banded age; exact dates kept in the access-controlled trial release because shifting dates can move a record into the wrong period, R13) |
| 3 Resilience | conflict resolution screen on the Phase 1 `sync_conflict` table; `backup_run`; `incident` |
| 4 AI | `ai_call_log` (feature, provider, tokens, cost, latency, redaction_count; no prompt text with identifiers); `eval_run`, `eval_case`; `kb_document`, `kb_chunk` (embeddings, pgvector) for the help assistant; `voice_intake` (audio ref, transcript, WER sample flag) |
| 5 Story | none (content only) |

## Identifying columns and where they may go
| Column | Live DB | Reporting copy | Logs / traces | AI calls |
|---|---|---|---|---|
| patient name, phone, address, UHID, birth date | yes | no (pseudonymous id, age band) | no | no |
| staff display name, phone | yes | staff pseudonym | staff id only | no |
| arrival times | yes | exact, in the access-controlled trial release only (data-protection §5) | yes (no patient link) | synthetic only |
| free-text notes, override reason | yes | redacted text or excluded | no | redacted only |

## Indexes (Phase 1 hot paths)
`arrival_state (site_id, status, current_zone)`, `arrival_state (site_id, next_retriage_due_at) where status <> 'closed'`, `triage (arrival_id, seq)`, `change_feed (site_id, version)`, `patient (uhid) unique where uhid is not null`, `command_receipt (idempotency_key)`. Verified with the volume test (N6).

## Synthetic data rules (R13)
Names: a hand-curated list of fictional common Malayali given and family names (not copied from any real register); no religion label. Phones: never valid-looking numbers; synthetic phones start with 0 (`+91 0xxxx xxxxx`), which no Indian mobile number does, and are flagged synthetic. Districts, taluks and PIN codes from official open data (India Post PIN directory via data.gov.in, NDSAP licence; attribution kept).
