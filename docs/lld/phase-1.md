# Low-level design: Phase 1 (core journey)

25 Oct 2026. **ADR 0015 (Phase 0 review resolutions) overrides any conflicting text below.** ADR 0017 (Kerala practice, doctor's workspace, eHealth boundary) applied 26 Oct 2026: §4.1, §4.2, §4.4, §4.8, §4.9, §8. ADR 0020 (care areas, doctor seen from the area tablet) applied 5 Nov 2026: §4.3, §4.10, §8. Follows `docs/hld.md`, `docs/data-model.md`, ADRs 0001–0014. API contract: `docs/api/openapi-phase-1.yaml`. Device specifics (printer, scanner, TV) sit behind interfaces and are settled by R11 (`internal research notes`).

## 1. Code layout
```
src/
  TriageHub.Api/                 host: Program.cs, auth, middleware, endpoint registration, SignalR hub
  Modules/
    Identity/        Contracts/ (public) + Internal/ (handlers, EF config, schema "identity")
    Registration/    schema "registration"
    Triage/          schema "triage"; also the doctor's ED records: assessment, treatment entries, MLC events (ADR 0017)
    Rules/           schema "rules"; IRuleEvaluator (Jint + json-logic-js, ADR 0007)
    Board/           read models + change feed, schema "board"
    Trial/           schema "trial"
    Audit/           schema "audit"
    Integration/     IPatientDirectory (fake eHealth search), IEhealthVisitSummary (fake FHIR sink), schema "integration" (ADR 0012, 0017)
    Ops/             health (/health/live: no checks, no DB; /health/ready: live DB), metrics, device last-seen
  BuildingBlocks/                outbox, idempotency, site scope, problem details, clock, ids
tools/Generator/                 synthetic data + replay (ADR 0008)
web/                             Angular 22 workspace
  src/app/core/                  auth, device, lock, api client, sync worker, outbox, store (Dexie), rule evaluator
  src/app/features/              signin, registration, triage, retriage, board, display, ops, overview
  src/app/ui/                    spartan components, tokens, AG Grid + ECharts themes
rules/                           rule versions (JSON) + golden cases, shared by web and API tests
tests/                           Unit, Integration (Testcontainers), Architecture (NetArchTest), Contract, E2E (Playwright), Load (k6)
```
Module rule: other modules see only `Contracts/` (interfaces, DTOs, events). NetArchTest enforces it.
Registration (review N13): each module exposes one public static class `<Name>Module` with `Add<Name>Module(IServiceCollection, IConfiguration)` and `Map<Name>Module(IEndpointRouteBuilder)` (given the `/api/v1` group). The host calls them only from `TriageHub.Api/ModuleRegistration.cs`; all Phase 1 modules exist from step 1.2a, so module work never edits `Program.cs` or `TriageHub.slnx`.
Containers: `deploy/api/Dockerfile` (chiseled, non-root), `deploy/web/Dockerfile` (nginx; forwards `/api` and `/health` to the API; placeholder page until step 1.7), `compose.yaml` (postgres:18, api, web on http://localhost:8080). Tests run on Microsoft.Testing.Platform (xUnit v3, opted in by `global.json`).

## 2. Request pipeline (server)
```
HTTPS → per-IP rate limit (sign-in, resume, enrolment only) → cookie auth (device session container) → CSRF header check (writes)
      → open request transaction (one NpgsqlConnection shared by module DbContexts) → system-scope device check
      → idle check (15 min, reset only by X-User-Activity: 1; signed commands checked against the author's device_session)
      → site scope (SET LOCAL) → per-device/staff rate limit → idempotency (key + request hash) → handler
      → SaveChanges (+ audit rows + outbox rows, same transaction) → commit
      → outbox dispatcher → change feed + SignalR
```
- **Sign-in pipeline (step 1.3a).** Three cookies, all `__Host-` (Secure, Path=/, no Domain): `__Host-th_device` (HttpOnly, SameSite=Strict, 1 year: the enrolled device's credential; the database keeps its SHA-256), `__Host-th_session` (HttpOnly, SameSite=Strict, browser session: the open `device_session`'s token, replaced at each resume) and `__Host-th_xsrf` (script-readable double-submit token, set on the first API response). Every `/api/v1` endpoint needs a session unless it is marked `DeviceOnly` (sign-in, resume, demo switcher) or `WithoutSession` (device enrolment, display pairing); every write needs `X-XSRF-TOKEN` equal to the cookie and a JSON body. The session middleware runs after the request transaction opens: it checks the device and then the session in a **system-role transaction of its own** (no site scope exists yet, and the app role sees no `device` rows unscoped), reads the user, active flag and roles valid now, refuses a revoked device, deactivated user, ended role, shift over 12 h (`session_expired`) or idle over 15 min (`session_idle`), and only then applies the site scope (central roles: all sites, read only) and `RequestActor` to the request transaction. Nothing is cached, so revocation takes effect on the next call. Only `X-User-Activity: 1` moves `last_activity_at`. Rate limits (N41): per IP (sign-in, resume, enrolment, pairing; forwarded headers trusted only from `Proxies:KnownProxies` / `Proxies:KnownNetworks`), then per device and per staff member (writes 120, reads 600 a minute). Central roles sign in with password + TOTP and no PIN, and resume with the password; an admin enrols the TOTP secret (`POST /admin/staff/{id}/totp`); a central role with no secret enrolled cannot sign in. A PIN reset is a new password sign-in on the device. The demo switcher route is mapped only when `Demo:Mode` is true.
- **The live hub** (`/api/v1/hubs/live`) is mapped outside the transactional group: a connection lasts hours and must not hold a pooled connection or an open transaction. The session middleware still checks the device and shift when the connection starts; site staff join `site:{siteId}`. Pushes and LISTEN/NOTIFY come with the Board step.
- **Writes** carry `Idempotency-Key` (the client's UUIDv7 command id), the author's `staffId` and a signature. First result stored in `command_receipt` with a request hash; a resend returns it with `Idempotent-Replayed: true`; same key with a different payload → 422; a concurrent duplicate waits for the first and returns its result. Built in step 1.2c: the `/api/v1` group carries `RequireIdempotency()` (every non-GET endpoint; sign-in style writes opt out with `AllowWithoutIdempotencyKey()`); `UseIdempotency()` hashes method + path + body before binding; the receipt is inserted (`on conflict do nothing`) before the handler and completed with the response before commit, so it commits or rolls back with the change.
- **Building blocks (step 1.2c):** `TimeProvider` is the clock and `IIdGenerator` (UUIDv7 from that clock) makes ids, both replaceable in tests; `Outbox.EnqueueAsync` writes in the request transaction; the audit interceptor on every module context writes one `audit.audit_log` row per changed row in the same transaction (`AuditWriter` for access audit); `RequestActor` carries staff, role and device ids for audit rows (set by sign-in, step 1.3a); `UsePlatformErrors()` gives problem details with `traceId` for exceptions and empty error responses.
- **Optimistic concurrency** on `arrival` user-edited fields only (`If-Match`); derived clinical state is in `triage.arrival_state` and never bumps the version. A second disposition gets 409 and a `sync_conflict` row. Triages are inserts, so they never conflict.
- **Errors** are RFC 9457 problem details (`type`, `title`, `status`, `detail`, `errors`), never stack traces. A lost database connection is a 503 `database_unavailable` with `Retry-After`; a 500 is something to fix (the program, a slow query, a lock, a setting).
- **Times:** `performedAt` in the body; `X-Device-Time` = device clock at send time; skew over 2 min → server-corrected ordering + flag. Commands are signed with the author's device-session key; accepted after idle expiry within the 12 h shift validity; quarantined if received after device revocation.
- API versioned under `/api/v1`. The API accepts the previous contract version for one release (offline tablets may run old builds).

## 3. Client architecture
- **Store:** Dexie tables `arrivals`, `triages`, `ruleVersions`, `outbox`, `meta` (feed version per site, last sync, snapshot flag). Angular signals expose read models to screens.
- **Write path:** screen → `CommandService.send(cmd)` → saved to `outbox` + applied optimistically to the local store → `SyncWorker` posts in order → on success marks done; 401/403 → re-authenticate prompt then automatic retry; 409 → shown as a conflict (stored on the server); clinical commands are never rejected for content (stored with flags); network error → retry with backoff (1, 2, 5, 15 s, then every 15 s). **Any clinical command unsynced for 60 s raises a persistent on-device alarm.**
- **Read path:** first load fetches lists; then SignalR deltas; on reconnect `GET /changes?since=v`; if `410 Gone` (too far behind) reload lists.
- **Rule evaluation:** `RuleEvaluatorService` loads the active version from the store and runs `json-logic-js` (same file the server runs in Jint).
- **Lock:** `LockService` hides patient data after the device's idle time, on the Lock button, or on `visibilitychange`; resume via name + PIN (local hash check offline, server proof online).
- **Status chip:** Live / Connecting / Offline (with data age) / Updates every 10 s (polling fallback).
- **Device adapters (R11, `internal research notes`):** `TokenPrinter` = HTML slip + `window.print()` with `@page` 80 mm through the vendor Windows driver (print dialog at first; IT may later launch Chrome with `--kiosk-printing` for silent printing); no WebUSB/serial; Malayalam printed via the driver, never the printer's character ROM. `BarcodeScanner` = camera with `BarcodeDetector` after checking `getSupportedFormats()` for `qr_code`/`code_128`, fallback `html5-qrcode` (Apache-2.0), plus manual entry; a Bluetooth keyboard-wedge scanner works as a plain focused input. `DisplayMode` = full-screen token page for Chrome kiosk on a mini PC or a managed Android TV player; reconnect with backoff + periodic full snapshot; dark background, layout shifts every few minutes against burn-in. Tablet keeps the screen on with the Wake Lock API while a form is open; device lock-down (Android Enterprise lock task / Knox) is a production MDM job.

## 4. Flows
### 4.1 Register an arrival (DEO, online)
```mermaid
sequenceDiagram
  actor DEO
  participant UI as Web app
  participant API
  participant DIR as IPatientDirectory (fake eHealth)
  participant DB
  DEO->>UI: search UHID / name / phone
  UI->>API: POST /patients/search {q}
  API->>DIR: lookup (2 s timeout, circuit breaker)
  DIR-->>API: matches (or timeout → local matches only)
  API-->>UI: candidates
  DEO->>UI: pick patient or "new" / "unknown"
  UI->>UI: command id = UUIDv7, save to outbox
  UI->>API: POST /arrivals (Idempotency-Key)
  API->>DB: insert patient? + arrival + token (server daily counter, or the device's offline token) + audit + outbox (one transaction)
  API-->>UI: 201 arrival + token
  UI->>UI: print token slip
  API-->>UI: SignalR: arrival created (board, display)
```
Offline: the command carries a client UUIDv7 `arrivalId` (and `patientId` for a new patient) and a device-prefixed token (`T2-07`) printed at once. An offline tablet that meets an unknown slip creates a token-linked stub arrival; the server merges it into the desk's arrival (same site + day + token) on sync. A UHID clash links to the existing patient and is flagged, never rejected.

Unknown patient: no search; `is_unknown = true`, estimated age, sex and identifying marks, temporary label "Unknown male ~40"; linked to a real identity later via `POST /arrivals/{id}/link-patient` (unknown→known: a `patient_identity_link` row, audited; ADR 0017).

Built in step 1.5: `POST /arrivals` (DEO, nurse), `POST /patients/search`, `POST /arrivals/{id}/link-patient` and `…/unlink-patient`, `GET /arrivals/{id}/slip`; fake `IPatientDirectory` in Integration (`Directory:TimeoutMs` 2000, no circuit breaker yet). A retry is safe at two levels: the `Idempotency-Key` receipt, and the client `arrivalId` (an existing arrival is returned with 200, no second patient or arrival, no token used). Every handler asks `ICommandAuthor` who wrote the command; today that is the signed-in session, and step 1.3b swaps in the signed-command check (`X-Staff-Id`, `X-Command-Signature`) without touching handlers. Search never crosses sites: a partial query sees only this site's patients through row-level security; another site's patient comes back only on an exact UHID or exact full phone (last 10 digits), masked, through `registration.find_patient_exact`, and attaching such a patient needs the same proof (`exactLookup`, else 422). Each search writes one `patient.search` audit row and each exact lookup a `patient.exact_lookup` row, none with the query text. The slip is server-rendered HTML with `@page { size: 80mm 90mm }` and the token and time only; `tests/slip` prints the served page to PDF with Playwright.

Identity rules (ADR 0017): name, age and sex are required unless unknown; phone and address are asked every time and a blank one needs a skip reason (no phone, unconscious, refused, not known). The search goes to eHealth by UHID / phone / name; a match prefills identity; no match or a directory timeout → "UHID pending", registration goes on. TriageHub never issues a UHID and never asks for Aadhaar. Brought by (name, relation) is kept for any patient. The DEO may tick "possible MLC" (an `mlc_event` raised, same transaction).

Desk (S2, rebuilt in direction D, step U2b, 5 Nov 2026): keys `/` search, ↑ ↓ + Enter pick a match, F2 new, F3 unknown, F4 no signs of life, Esc clears (a filled form needs a second Esc). F4 is a short dialog: age (required), sex (starts at "Not sure"), name if known, arrived by; it sends `broughtDeadAwaitingDoctor = true` with phone and address skip reasons `not_known`. An unknown patient's "Not sure" sex is sent as `other` (the pregnancy question is still asked). The slip is previewed and printed from a frame of `GET /arrivals/{id}/slip` once the token is issued (nginx allows only that path to be framed by the site: `frame-ancestors 'self'`). "Registered today" lists this device's own `arrivals` store for the IST day; no server list (ADR 0018). No main complaint at registration: the nurse records it at triage.

### 4.2 Triage (nurse, online or offline)
```mermaid
sequenceDiagram
  actor N as Nurse
  participant UI as Tablet app
  participant RE as json-logic-js
  participant API
  participant RS as Rules (Jint, same code)
  participant DB
  N->>UI: open arrival, enter Triage Format (pregnancy block, vitals, complaints in three groups)
  UI->>RE: evaluate(active version, inputs)
  RE-->>UI: suggested zone or "incomplete" + fired rules + missing inputs
  N->>UI: confirm, or override with reason
  UI->>N: confirm patient: token, name, age, sex (or scan the wristband)
  N->>UI: yes, this patient
  UI->>UI: save triage locally (command id), update board locally
  UI->>UI: sign command with the author's device-session key (always, online or offline)
  alt online
    UI->>API: POST /arrivals/{id}/triages (Idempotency-Key, X-Staff-Id, X-Command-Signature)
  else offline
    Note over UI: queued; sent on reconnect with the same headers + X-Device-Time
  end
  API->>RS: re-evaluate with the device's version and the version in effect at performedAt
  RS-->>API: server zone (the more urgent of the two)
  API->>DB: insert triage (mismatch_flag if zones differ), update triage.arrival_state (zone, next re-triage due, stage), audit, outbox (+ TriageAlert)
  API-->>UI: 201
  API-->>UI: SignalR: zone changed (board, display, re-triage list)
```
Form rules (ADR 0017): G.O. wording and order. Rule version 2 (step R1): a "No pulse felt" tick beside the pulse (an explicit finding; it clears and locks the pulse field) and "Suspected cervical spine injury" answered No / Yes, suspected / Not assessed, with no default (ADR 0007 revision, 9 Nov). Pregnancy block at the top for women 12–50 (yes / no / not sure; if yes, weeks, gravida and parity, optional). Temperature is required (confirm stays disabled until a value or "could not measure"; "could not measure" is offered only when the suggested zone is Red); the server never rejects a triage for it but stores a validation flag (ADR 0015 B6). Pain score optional, "not in G.O.". GRBS in mg/dL optional; the form prompts for it when altered sensorium or seizure is tapped or the patient is a known diabetic; < 54 mg/dL fires the GRBS gap-fill rule (Red); 54–69 mg/dL shows an alert only (ADR 0007 note). Airway shows only the G.O. observation: "Noisy breathing / stridor" → `stridor = true`; "Patent airway" → `airway = patent` (ADR 0015 B3 inputs). `threatened` / `obstructed` stay valid `airway` values and still fire Red (ADR 0015 B3), but the nurse screen offers no airway-assessment choice for them (ADR 0017); they come only from paper key-in or a later decision. SBC appears only when cervical-spine injury is ticked (otherwise sent as null); `required_inputs` (ADR 0015 B1) may name an input as required only when another is true, here `singleBreathCount` when `cervicalSpineInjury === true`. Tapped complaint items show as chips at the top; "Other complaint" text and drug allergy drive no rule. A new triage or re-triage never pre-fills vitals from an earlier one. The nurse may raise possible MLC.

Server re-evaluation (step 1.6a; ADR 0007; review S3, S11). The clinical time is `performedAt`, corrected by the skew (`X-Device-Time` − server time) when it is over 2 minutes (flag `clock_skew`); a clinical time more than 2 minutes in the future becomes the receipt time (flag `performed_at_in_future`); a `performedAt` more than 2 minutes old with no readable `X-Device-Time` cannot be checked and is flagged `device_time_missing` (the client always sends the header on queued commands). The server evaluates the inputs with the device's `ruleVersionId` and with the version rolled out to the site with the latest `effective_from` at or before the clinical time, and stores the more urgent result as `server_zone`, with the version it came from as `server_rule_version_id` (urgency: red > yellow > incomplete > green; a failed evaluation never counts as agreement). Flags: `unknown_rule_version`, `stale_rule_version` (the device's version is not the one in effect), `no_rule_version_in_effect`, `server_evaluation_failed`, `temperature_missing`, `override_reason_missing`, `after_disposition`, `stub_unmatched`; the triage is stored whatever they say (ADR 0015 B6). `mismatch_flag` = server zone ≠ suggested zone. **The server never changes the confirmed zone.** A `TriageAlert` outbox event goes to the board at once with its reasons: `mismatch`, `more_urgent` (server zone Red or Yellow and above the confirmed zone, also after a nurse's override) and the version, stub and `after_disposition` flags above. A more urgent server zone brings the next re-triage forward to that zone's interval; intervals are the shorter of the versions that ran, and the shortest of all zones when no evaluation ran. `arrival_state` follows the latest triage by clinical time, so an older offline triage synced late is stored but changes neither the zone nor the due time. Triages are append-only: the runtime roles have no update or delete grant on `triage.triage` or `triage.disposition`. Commands for one arrival are serialised with a transaction-scoped advisory lock (sequence numbers, the one-time disposition).

Confirm-patient step (hazard H8, review S23): before a triage is saved, a dialog shows the token, name, age and sex of the arrival being saved, with the zone; the nurse checks the slip or scans the wristband, then confirms. "No, wrong patient" returns to the form without saving. Design: `design/` mockup S3, state `confirm-patient`.

### 4.3 Re-triage due
**Status state machine (review S12; step 1.6a).** `arrival_state` is made by the first triage, `/seen` or a disposition. First triage → `waiting` (or `awaiting_death_confirmation` when the desk flagged brought dead); `POST /arrivals/{id}/seen` (doctor, or a nurse for a named doctor (§4.10); first doctor contact at the optional `performedAt`, skew-corrected; also set by a non-absconded disposition) → `in_treatment`, stage `seen`; disposition (doctor) → `closed`, stage `closed`, no due time. Nothing else changes the status. Re-triage reminders cover **every open status with a due time**: `waiting`, `in_treatment`, and a triaged arrival still `awaiting_death_confirmation` (a living patient wrongly flagged brought dead must not drop off the list), by zone (G.O. item 7: re-triage in the areas too); a later step adds the area.

`GET /board/retriage` (step 1.6a, N31) lists the site's open (not `closed`) arrivals with `next_retriage_due_at` within 5 minutes or past, computed from the clock at each call, with `timerState` from one pure function of the due time and now: `on_time` until 5 minutes before, `due_soon`, `overdue` from the due time, `critical` 15 minutes after it. The client uses the same rule on `nextRetriageDueAt`, so timers keep working offline. Step 1.6b adds the 30 s hosted checker that emits `RetriageDue` (once per due time) → change feed → re-triage list and board. It runs as the system role across sites; `triage.retriage_notice (arrival_id, due_at)` makes "once" hold across runs and instances. Fail safe: no due time → due from the latest triage; a due time later than 60 minutes (the longest G.O. interval) after the latest triage is pulled in to it; any status but `closed` counts as open. `GET /board/retriage` uses the same due time (`RetriageTimer.EffectiveDue`). Intervals come from the rule version in effect (`retriage_minutes`; 15 minutes for every zone if no version is known). A new triage resets `next_retriage_due_at`.

### 4.4 Disposition (doctor)
`POST /arrivals/{id}/disposition` (one-time append; a second one → 409 + a `sync_conflict` row (`second_disposition`, the losing command in `payload`), committed with the 409, so a resend with the same key replays the 409 and adds no second row). Optional `performedAt`, corrected for skew as in §4.2; its flags are stored in `disposition.validation_flags`. Bumps `arrival.version` (ADR 0015 B7). Kinds (ADR 0017): admitted ward, admitted ICU, discharged, referred to higher centre, LAMA / DAMA, absconded, died in ED, brought dead, sent to OP / fast track (was admitted, discharged, referred, LAMA, LWBS, died, brought dead). Records `first_doctor_at` if not yet set (also settable by `POST /arrivals/{id}/seen`, or by the first assessment or treatment entry), **except an `absconded` disposition, which never sets it**, so an arrival that absconded before doctor contact keeps a null `first_doctor_at` and counts as LWBS (ADR 0017; the LWBS definition is an open question for the trial team). `died_in_ed` and `brought_dead` replace the earlier `died` / `brought dead` kinds named in ADR 0015 B10. Closes the arrival; LOS = disposition time − arrival time. Death (died in ED / brought dead) is the only way to Black, entered by a doctor; the DEO can only flag "brought dead – awaiting doctor" (no zone).

### 4.5 Offline sync and conflicts
```mermaid
sequenceDiagram
  participant SW as SyncWorker
  participant API
  participant DB
  SW->>API: POST command 1 (key k1)
  API->>DB: command_receipt k1 exists?
  alt new
    API->>DB: apply + store receipt
    API-->>SW: 201
  else already applied
    API-->>SW: 200 stored result (Idempotent-Replayed)
  end
  SW->>API: POST command 2 (a second disposition for the same arrival)
  API->>DB: keep the first; store a sync_conflict row
  API-->>SW: 409 + conflict id
  SW->>SW: show "conflict recorded"; never auto-merge
  SW->>API: GET /changes?since=last
  API-->>SW: missed changes → local store updated
```
Ordering: commands for the same arrival are sent in creation order; different arrivals in parallel (max 4).

**Token-linked stub (ADR 0015 B4; step 1.6a).** A tablet that does not know the arrival triages under its own stub id and sends `stubToken` (the slip's token) in `RecordTriage`. If no arrival has the path id, the server looks up the site's arrival with that token on the IST day of the clinical time and stores the triage against it with `stub_arrival_id` = the stub id (both ids in the triage's audit row; `StubMerged` outbox event). No match: the triage is stored under the stub id, flagged `stub_unmatched`, a `sync_conflict` row (`stub_merge`) is written and a `TriageAlert` goes to the board, so a Red stub triage is never invisible. When the desk's arrival syncs later, an outbox handler on `ArrivalRegistered` (system scope) finds the site's open `stub_merge` conflicts with the same token and IST day, appends a linked copy of each stub triage to the arrival (`stub_arrival_id` = the stub id, flag `stub_merged_late`), applies it to `arrival_state` as any late triage, resolves the conflict and emits `StubMerged`; the stub's own row stays as it was (append-only). The merge lags registration by one dispatcher cycle (about 1 s). The stub is never a server arrival, so `arrival.stub_of` stays unused. A stub id that is another site's arrival id is stored at the caller's site (the sequence index is per site).

### 4.6 Lock and resume (ADR 0009)
Idle timer (device setting) → `LockService` blanks patient views, keeps drafts in Dexie tagged with author → lock screen lists staff signed in on this device → tap name + PIN → online: `POST /session/resume` (PIN proof, resets the 15-min server idle) / offline: local PBKDF2 check → views restored. 5 wrong PINs → that staff member needs a full sign-in.

### 4.7 Display
Paired display opens `/display` with a device credential; subscribes to `site:{id}:display`; shows tokens per zone queue only. Payload type `DisplayTokenChanged` has token number, zone, state; never names.
Step 1.6b (review S4, hazard H18): the display has no staff session; `GET /display`, `GET /display/changes` and the hub accept its device credential alone (`AllowDisplay`), read-only, scoped to its site; staff get 403 from the display endpoints and the display gets 401 from staff ones. One exception (demo start page step): `GET /session` answers a paired screen (display or wall board) 200 with only `{roles: [], siteId, deviceKind, idleHideSeconds: 0, demo, careAreas: []}`, no staff id or name, so the web app knows which screen to open; it still grants nothing, and sign-in, resume and dev sign-in still refuse both screen kinds. Registration, triage, `/seen`, disposition and the stub merge each queue a `DisplayTokenChanged` in their transaction. Its place comes from one function of status and zone (ADR 0016): waiting for triage (zone null), Yellow or Green waiting, `with_doctor` (in treatment, and every Red token: no public Red queue), `removed` (closed, or awaiting death confirmation); an unknown value shows as waiting for triage. The display reads `GET /display` (feed version read first, then tokens; a registered arrival not triaged within 24 h drops off), then `GET /display/changes?since=v` after every reconnect: display rows only, `{version, token, zone, state}`, versions skipping staff rows; 410 → reload. Staff read `GET /changes` (typed `Change` per `type`, no display rows).

### 4.7a Staff wall board (ADR 0019 §10, step U5)
A TV at the nurses' station opens `/wall`. It pairs like the display: unpaired (`GET /wall-board` answers 401) it asks `POST /display/pairing {kind: "wall_board"}` and shows the six-digit code; an admin binds it (`POST /admin/display-pairings`); its next poll collects a device credential of kind `wall_board`. A browser that answers 403 (a staff session, the waiting-room display) is never paired from that screen. Like the display it has no staff session and can never host one (sign-in, resume, demo and dev sign-in refuse both screen kinds); it reads only `GET /wall-board` (`AllowDisplay`, 403 for every other caller, including the display; the display endpoints answer it 403, staff endpoints 401; `GET /session` gives it the screen answer of §4.7). The web app's shell opens no hub for a wall board: the screen opens its own once it has read its board. `GET /wall-board` is a display-safe projection of the board's open arrivals (`IOpenArrivals`, the same as `GET /board`): token, zone, arrivedAt, waiting minutes, re-triage timer and due time, stage, status, "With" (the doctor's own display name through `IStaffDirectory.DisplayNamesAsync`, "Doctor" when the site cannot name them) and the rules' zone when more urgent than the zone given. Never a patient's name, age, sex, complaint, alert reasons or ids; an integration test pins the exact field list and checks the body for the patient's name and complaint. Live: the hub puts a wall board in `site:{id}:wall`, and after each dispatched batch sends that group one `wallChanged {version}` per site, no payload; the TV reads `GET /wall-board` again (one read at a time, one more if a nudge came during it), and every 30 s for the timers (10 s while not live). The web reuses the board's row, sort, wait and "Needs doctor now" functions (`board.ts`) on the projection; laid out at 1920×1080 and scaled to the screen; it gets denser as the census grows, and quiet tiles beyond three rows per group (two when dense) go behind "+N more on the board": Red and every tile that needs action are never hidden. Not live (a failed read, or no fresh data for 20 s while the hub is down) greys the board and says since when.

### 4.8 Doctor's workspace (ADR 0017, build step 1.6c)
The full patient view (S5) reads `GET /arrivals/{id}` (header, flags, every triage and the re-triage timeline, latest assessment, treatment entries with amendments, MLC status, disposition, `ehealthLink`) and `GET /arrivals/{id}/previous-visits`. Every write below is a signed, idempotent command like a triage (§2), audited (ADR 0011), site-scoped by RLS (ADR 0006) and covered by the isolation tests; the server checks the author holds the Doctor role at this site (MLC raise also allows DEO and Nurse). A triage or re-triage (§2) is recorded by a Nurse or a Doctor, stored with `triaged_by` and `triaged_by_role`; the board item and the patient view name the latest / every triage's author (ADR 0022). The role never changes the rules' result.
- **Assessment:** `POST /arrivals/{id}/assessments` with `kind` trauma (A, B, C, D, E) or medical (RS, CVS, CNS, P/A, local), each `{text, nad}`, and a provisional diagnosis. Append-only: a correction is a new assessment with `supersedesId` and a reason; the view shows the latest and "amended" with the history one tap away.
- Like triages, these clinical commands are never rejected for content (ADR 0015 B6): a missing amendment reason is stored with a validation flag and shown as "reason missing"; 400 only for a malformed request.
- **Treatment in ED:** `POST /arrivals/{id}/treatments` (what, dose / route text, given at, given by). `POST /arrivals/{id}/treatments/{entryId}/amendments` adds an amendment with a required reason; the original row is never updated or deleted, and both show with the amendment marked.
- **Previous ED visits:** `GET /arrivals/{id}/previous-visits`: the same patient's earlier closed arrivals (matched by patient, which carries the UHID; linked unknown→known patients included), **at this site only** (ADR 0006, ADR 0015 B9); the UHID never goes in a URL or a log. Each item: date, zone, provisional diagnosis, treatment, disposition. Labelled with its date and "previous visit"; never pre-fills a triage. "Open in eHealth" is a link out by UHID (absent while UHID pending); TriageHub fetches nothing from eHealth.
- **MLC:** `POST /arrivals/{id}/mlc` with action `raised` (DEO, nurse, doctor), `confirmed` or `cleared` (doctor only, else 403); each an `mlc_event`; `arrival_state.mlc_status` = latest. Registers and certificates are out of scope.
- **Board filter:** `GET /board?zone=` serves "my zone"; nothing ties a doctor grade to a zone.

### 4.9 eHealth visit summary (ADR 0017, ADR 0012)
After a disposition commits, an outbox event makes Integration build a FHIR-shaped bundle (Encounter, triage vitals as Observations, the provisional diagnosis as Condition) and send it through `IEhealthVisitSummary` (fake; 2 s timeout, retry with backoff). No UHID yet → status `uhid_pending`, sent when the patient is linked. Built in step 1.6c part 2: Triage's `VisitSummaryHandler` (on `DispositionRecorded`, and on `ArrivalPatientLinked` for the patient's closed visits) hands Integration the visit's facts (`VisitSummaryFacts`: times, disposition, final zone, the latest triage's numeric inputs, the provisional diagnosis) through `IEhealthVisitSummaries`; Integration maps them to the FHIR bundle and queues it in `integration.ehealth_visit_summary` (row locked, so a summary already sent is never re-sent). The `EhealthSummarySender` (every 5 s, system role) claims due rows in a short transaction (`skip locked`, a 1-minute claim), calls the adapter outside any transaction (the summary id is the idempotency key), then records the outcomes, so an eHealth outage never holds a lock the outbox dispatcher waits on. A failed send keeps its attempt count and retries 1 s doubling to 5 min; after 10 it is `failed` (logged as an error), kept and shown until re-queued (`POST` resets the attempts; 409 unless failed). Only the Encounter (times, disposition), Observations (final zone; known vitals as LOINC, category vital-signs) and the provisional diagnosis (Condition) are sent, each naming the patient by UHID only: no name, phone, address, findings, treatment or MLC. `GET /arrivals/{id}/ehealth-summary` shows status and payload (doctor and admin; audited record view); `POST /arrivals/{id}/ehealth-summary` re-queues a failed one (doctor or admin). A real eHealth API would replace only the adapter.

### 4.10 Care areas and "doctor seen" from the area tablet (ADR 0020, build step U6a)
- **Care-area setting.** `identity.device.care_areas` (`text[]`), chosen on the enrolment code (`careAreas` on `POST /admin/enrolment-codes`, copied to the device) and changed with `PUT /admin/devices/{id}/care-areas` (Admin of the device's site, or central; audited `device.care_areas_changed`). Values `triage_desk`, `red`, `yellow`, `green`, `all`. A tablet holds exactly one area; a workstation or laptop one or more, or `[all]`; desk and display none (400 `invalid_care_areas`). Null = not set = `[all]` (fail safe: nothing hidden). The session (`GET`/`POST /session`, resume) returns `careAreas`; the client opens its lists filtered to them and **resets the filter at every sign-in** (U6b). Nobody is locked: the client filters locally from `GET /board`, whose cards carry `careArea` (from the zone; null before triage, which is in every filter, as ADR 0018).
- **Cross-area attention (H26).** `GET /board/attention?areas=` (default: the session's care areas) lists open arrivals of the site whose area is not shown and that are Red with no doctor contact (`red_not_seen`, `first_doctor_at` null) or whose re-triage timer is `critical` (`retriage_critical`); `count` drives the banner "2 need attention in other areas" on every device, whatever the filter. Tokens and zones only. The client re-reads it on each board change.
- **Doctor seen, entered by a nurse (H27, H28).** `POST /arrivals/{id}/seen` takes `doctorId` (required from a nurse; a doctor defaults to themself), `performedAt` (default now) and `enteredAt` (device time of entry; an offline device sends it; default receipt). Each call stores a `triage.doctor_contact` row (append-only, site-isolated, audited) with who entered it and both times. Checks, each a flag that keeps the row from being **applied** (the arrival stays "not seen", fail safe; never a 400, ADR 0015 B6): `performed_at_in_future` (after skew correction), `performed_over_60_min_before_entry` (`enteredAt − performedAt`), `doctor_not_on_shift`. **On shift** = active, Doctor role valid at the site, and a shift sign-in (`device_session`) at the site open (started, not ended, not expired) at `performedAt` or at `enteredAt`; there is no roster, so the sign-in is the only signal (open question for the sites: do doctors sign in at the start of a shift?). `GET /staff/doctors-on-shift` is the pick list (now). An applied row sets `arrival_state.responsible_doctor_id` ("With") and `first_doctor_at` = the earliest of its `performedAt` and any assessment or treatment time, status `waiting → in_treatment`, stage `seen`, and emits `ArrivalSeen`. A second `/seen` once one is applied, or after the disposition, is a no-op (204). With no contact, the first assessment's author becomes the responsible doctor.
- **Corrections.** `POST /arrivals/{id}/doctor-contacts/{contactId}/amendments` (`doctorId`, `performedAt` default to the original's; `reason`) adds a row with `amends_id`; the original is never touched. A doctor may correct without a reason (flagged `amend_reason_missing`); a nurse's correction without one is stored but not applied. The same checks apply except the 60-minute window (a correction may come later); after the disposition it is stored with `after_disposition` and not applied. An applied amendment becomes the arrival's contact (responsible doctor; `first_doctor_at` recomputed as above). `GET /arrivals/{id}/doctor-contacts` lists every row oldest first with `applied`, flags and `amendedBy`. The trial export (Phase 2) reads `performed_at` and `entered_at` to report entry lag (H28).
- **Re-triage remark.** `RecordTriage.remark` (optional, plain text, ≤ 280 characters; longer kept whole and flagged `remark_too_long`); stored in `triage.remark` (kept out of the audit log as identifying), never in `inputs`, so it drives no rule; returned in each `Triage` of `GET /arrivals/{id}` (the re-triage timeline).

## 5. Background services
| Service | Interval | Job |
|---|---|---|
| OutboxDispatcher | continuous (LISTEN/NOTIFY on a direct connection + 1 s poll; poll only on the hosted demo) | single instance via a lease row; assigns per-site feed versions; publishes to change feed + SignalR; retry with backoff; dead-letter after 10. Step 1.2c builds the lease, feed and retries with the 1 s poll; step 1.6b adds the SignalR push after commit (staff rows as `change` to `site:{id}:board`, display rows as `displayChanged` to `site:{id}:display`; a failed push is retried before the next batch, in version order (later batches wait behind it), up to 10 times, then logged as an error, and screens catch up from the feed; a retry may resend changes a screen already has, which it drops by version). Each outbox insert also raises `NOTIFY triagehub_outbox`, which PostgreSQL delivers only on commit; `OutboxListener` on every instance hears it and wakes its dispatcher, because only the lease holder can dispatch and the commit may come from another instance. The 1 s poll (`Outbox__PollSeconds`) stays for lost wake-ups and due retries; `Outbox__Listen=false` leaves the poll alone. The live push still reaches only screens connected to the dispatching instance (no backplane, ADR 0010). Also prunes hourly: receipts after 30 days, feed and dispatched outbox rows after 7 |
| RetriageDueChecker | 30 s | emit due/overdue events |
| EhealthSummarySender | on outbox event + retry with backoff | send visit summaries through the fake adapter (§4.9) |
| DeviceHeartbeat | on each request (the web app also calls `GET /session` every 60 s and when its outbox empties) | update `device.last_seen_at` (throttled to 1/min) and the device's report: `X-Sync-Backlog` (unsent commands), `X-Sync-Oldest-Age` (seconds; stored as server time), `X-Storage-Persisted`; written before the session check, so an idled-out tablet still reports. The ops view (S7, step 1.11) alerts when a device's oldest unsent command is 10 min old (N33, ADR 0015 B6); a backlog with no readable age counts from its first report |
| AuditChainService | every 30 s; check at 02:30 IST | links new audit rows into one chain per site and checks the chains nightly (ADR 0038) |
| ReportingCopy | nightly 03:00 IST (Phase 2) | refresh de-identified copy |

## 6. Configuration (environment variables only)
`ConnectionStrings__Live` (app role), `ConnectionStrings__System` (system role for pre-scope lookups and jobs), `ConnectionStrings__Owner` (owner role; the migration image only, never the API), `Database__MaxPoolSize=20` (cap on each pool; `/health/ready` has its own one-connection pool with 2 s timeouts), `ConnectionStrings__Listen` (direct, non-pooled, for LISTEN/NOTIFY), `Auth__IdleMinutes=15`, `Demo__Mode`, `Demo__Banner`, `Rules__Path`, `Telemetry__OtlpEndpoint`, `Cors__Origins` (none in same-origin setups). Secrets from the host (Render env vars, Docker secrets on KSDC); never in the repo.
Database (step 1.2b): roles `triagehub_owner`, `triagehub_app`, `triagehub_system` from `deploy/db/init/10-roles.sh`; one EF migration bundle per module context, built and run in order by `deploy/migrate` as the owner; every table with `site_id` gets forced RLS with the `site_read` / `site_write` policies from `SiteIsolationMigrations` (fail-closed when `app.scope` or `app.site_id` is unset, empty or unknown); development seed `deploy/db/seed/dev-seed.sql` (7 placeholder sites, staff by role, 4 devices per site) runs as the system role.

## 7. Observability
Every request: trace id returned in `traceparent` and in problem details. Metrics: `http.server.request.duration` (p95 per route), `triage.saved` (by zone, offline flag), `sync.backlog.oldest_seconds` (from device heartbeats), `signalr.connections`, `rules.mismatch` (server vs device). Phase 1 (step 1.11) serves these as figures in `GET /ops/summary` (the S7 screen) rather than OpenTelemetry instruments; exporting them as gauges comes with a metrics backend (BACKLOG). Logs carry ids, never names/UHIDs (N23).

## 8. Phase 1 screens → endpoints
| Screen | Main calls |
|---|---|
| S1 Sign-in / lock | `POST /session`, `POST /session/resume`, `POST /session/lock`, `DELETE /session` |
| S2 Registration | `POST /patients/search`, `POST /arrivals`, `POST /arrivals/{id}/link-patient`, `POST /arrivals/{id}/mlc` (raise) |
| S3 Triage | `GET /rules/active`, `POST /arrivals/{id}/triages`, `POST /arrivals/{id}/mlc` (raise) |
| S4 Re-triage list | `GET /board/retriage`, `GET /board/attention` (U6b banner) |
| S5 Board + full patient view | `GET /board`, `GET /board/attention`, `GET /staff/doctors-on-shift`, `GET /arrivals/{id}/doctor-contacts`, `POST /arrivals/{id}/doctor-contacts/{contactId}/amendments`, `GET /arrivals/{id}`, `GET /arrivals/{id}/previous-visits`, `POST /arrivals/{id}/seen`, `POST /arrivals/{id}/assessments`, `POST /arrivals/{id}/treatments`, `POST /arrivals/{id}/treatments/{entryId}/amendments`, `POST /arrivals/{id}/mlc`, `POST /arrivals/{id}/disposition`, `GET`/`POST /arrivals/{id}/ehealth-summary` (ADR 0017) |
| S6 Display | `GET /display`, SignalR |
| S7 Live ops | `GET /ops/summary`, `GET /ops/devices` (Admin; a hospital manager or site admin sees their own site's devices, alerts and request counts; latency and error figures are system-wide, this instance's last hour in memory) |
| S8 Seven-site overview | `GET /overview/sites` |
| all | `GET /changes?since=`, SignalR `/api/v1/hubs/live` |

## 9. Done-when checks for Phase 1 build steps
Each step in `build plan (not published)` cites the NFR ids it must meet; at minimum: N8, N10–N13, N18–N19, N26–N27, N30–N32.
