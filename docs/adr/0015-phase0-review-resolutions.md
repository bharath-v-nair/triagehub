---
status: accepted
date: 2026-10-25
---

# 0015 Phase 0 review resolutions (blocking items B1–B10 and the cheap should-fixes)

## Context
The independent Phase 0 review (`docs/review/phase0-signoff.md`) found 10 blocking items. This ADR records one decision per item. Where it conflicts with ADRs 0002, 0005, 0007, 0009, 0010, 0011, the LLD, the OpenAPI or the data model, **this ADR wins**; those files carry a pointer and their direct contradictions are corrected.

## Decisions
**B1 Missing values never fire a rule.**
- The evaluator wrapper always passes every input key; absent values are explicit `null`.
- Allowed operators: `and`, `or`, `!`, `===`, `!==`, `<`, `<=`, `>`, `>=`, `in`, `+`, `*`, `var` (loose `==` removed).
- **Linter rule:** every numeric comparison on `var X` must sit inside an `and` that first checks `{"!==": [{"var": "X"}, null]}`. Unguarded comparisons fail publish.
- Each rule version lists `required_inputs` per age branch. The wrapper computes `missing_inputs` before evaluation; if any are missing and no Red/Yellow rule fires, the result is "incomplete".
- Golden fixtures for every numeric rule with the key absent, explicit `null`, and `0`.
- Inputs reach Jint as a JSON string parsed inside the engine (same null semantics as the browser). CI checks the json-logic-js bundle and the .NET embedded copy are byte-identical (SHA-256).

**B2 Rule v1 = the form.** Build step 1.4 writes one rule per R12 form item plus the ADR 0007 gap fills; R9's K-01…K-20 are not used. Coverage: every rule has a firing case; every numeric boundary is tested on both sides; every child and pregnancy gap fill has a case; R15's independent cases are compared.

**B3 Boundaries and inputs.**
- Unassigned values resolve upward: SpO2 95, SBP 90, **GCS 12 → Red**, SBC 15, fall from exactly 5 stairs or 3× height → Red; **burn exactly 10% → Yellow**, exactly 20% → Red.
- New numeric inputs: `burnBsaPercent`, `fallStairs`, `fallHeightMultiple`; new boolean `stridor` (form "Noisy Breathing / Stridor", Red). `airway` stays (patent / threatened / obstructed); threatened or obstructed → Red.

**B4 Offline registration.**
- Commands carry client UUIDv7 `arrivalId` and (new patient) `patientId`.
- **Tokens:** online = server daily counter per site (IST date; a number is never reused while an arrival with it is open). Offline = device-prefixed token (e.g. `T2-07`), printed and shown as is, kept after sync.
- **Token-linked stub:** an offline tablet that meets a patient it doesn't know creates a stub arrival from the slip's token (or a nurse quick-register for walk-ups) and triages it. On sync the server merges the stub into the desk's arrival with the same site + day + token, keeping both ids in the audit.
- **UHID clash on sync:** link to the existing patient, flag for review; never reject.

**B5 Shared-device sessions.**
- The cookie identifies the **device session container**. Each staff shift sign-in on that device is a `device_session` inside it; resume switches the active one.
- **Every command (online and offline) carries the author's `staffId` and a signature**; the server authorises it against that author's `device_session` as it stood at creation time, whoever is active when it is sent.
- **Only user-initiated requests reset the 15-min idle timer** (`X-User-Activity: 1`); the sync worker's calls don't.
- Signed commands are accepted after idle expiry if created within the shift validity (12 h) and not after device revocation. A command received after revocation is quarantined for manual review; device times outside the shift window are rejected.

**B6 Sync error handling.**
- 401/403 → re-authenticate prompt, then retry automatically.
- 409 → a conflict, stored on the server (B7).
- **Clinical commands are never rejected for content:** the server stores them with validation flags; 400 is only for malformed requests (a bug).
- A clinical command unsynced for more than 60 s shows a persistent on-device alarm; the ops view alerts when a device had backlog > 0 at last contact and hasn't been seen for 10 min. New hazard H19.

**B7 Conflicts.**
- A disposition is a one-time append: the first wins; a second gets 409 **and** a row in `sync_conflict` (now a Phase 1 table; S19's resolution screen stays Phase 3).
- `arrival.version` bumps only on user-edited fields (demographics, patient link, disposition), never on derived clinical state.

**B8 Module boundary and transactions.**
- One request transaction on one `NpgsqlConnection`, shared by all module DbContexts (`UseTransaction`). `SET LOCAL`, the audit interceptor and the outbox all live in it. Reads run in the same transaction (S7).
- Derived clinical state (current zone, next re-triage due, stage, status) moves to the Triage-owned table `triage.arrival_state`. Registration keeps arrivals and demographics only. The Board reads through Triage and Registration contracts.

**B9 Patient search.**
- A partial name/phone search returns only patients with an arrival at the user's site.
- A cross-site match comes back only on an **exact UHID or exact full phone**, masked (initials, sex, age band) until the user selects it.
- Every search is audited; `/patients/search` is in the isolation tests. RLS on `patient` allows rows linked to the user's site; the exact-match lookup goes through one audited security-definer function.

**B10 Black.** The DEO may flag "brought dead – awaiting doctor" (`arrival_state.status = awaiting_death_confirmation`, no zone). Only a doctor's `brought_dead` or `died` disposition sets Black. Current zone = the latest triage, unless a death disposition exists (then Black).

## Cheap should-fixes adopted now
- **S1 CSRF:** Angular's XSRF cookie + `X-XSRF-TOKEN` header on every POST/DELETE, including `POST /session`; non-JSON writes rejected.
- **S3 Times:** `performedAt` goes in the body; the `X-Device-Time` header is the device clock at send time. Skew = header − server time; over 2 min → order and compute due times on server-corrected time, and flag.
- **S6 Dispatcher:** a single dispatcher holds a lease row with an expiry; it assigns per-site feed versions. LISTEN/NOTIFY uses a direct (non-pooled) connection; the hosted demo polls every 1 s.
- **S7 RLS:** policies fail closed when the setting is unset (`coalesce(current_setting('app.site_id', true), '') = ''` denies), with a test. A `system` role and connection string for pre-scope lookups and background jobs. `audit_log` has its own policy: insert for the app role, select for admin and clinical architect.
- **S16:** `is_synthetic` and `is_training` columns on arrivals; both excluded from reporting views.
- **S17:** dates follow data-protection §5 everywhere (exact dates only in the controlled trial release); N24 is rewritten to match.
- **S25:** no `Auth__CookieDomain` (`__Host-` cookies can't have a Domain); the hub moves to `/api/v1/hubs/live` so the hosted proxy forwards it.

## Deferred (over-engineering for Phase 1, review N1)
Passkeys → Phase 3. The audit **hash chain** → Phase 3: Phase 1 keeps same-transaction, insert-only audit rows with a per-row SHA-256; Phase 3 adds a background chainer per site (fixes S8 without a global lock). Soak, volume and scalability k6 profiles → Phase 3. Lighthouse CI runs nightly until step 1.9, then per PR.

## Remaining should-fixes
S2, S4, S5, S9–S15, S20–S24 are **conditions on the build steps** listed in `build plan (not published)` ("Review conditions" column). Each is fixed in the step that builds the affected part.
