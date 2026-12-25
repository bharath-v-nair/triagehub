# Threat model (STRIDE)

25 Oct 2026. Scope: all phases, deepest for Phase 1. Method: STRIDE per element and trust boundary (Microsoft). Verification target: **OWASP ASVS 5.0.0 Level 2** (requirement ids `v5.0.0-x.y.z`); awareness list: OWASP Top 10:2025. Sources: `internal research notes`.

## 1. Assets and data classes
| Asset | Class | Why it matters |
|---|---|---|
| Patient identifiers (name, phone, address, UHID, birth date, guardian) | Personal data (DPDP) | Disclosure harms patients; DPDP breach duties |
| Triage records (vitals, zones, overrides) | Health data + trial data | Integrity drives clinical safety and the trial result |
| Audit log | Evidence | Repudiation defence, medico-legal use |
| Rule versions | Safety logic | Tampering changes every patient's suggested zone |
| Staff accounts, PINs, device credentials, offline signing keys | Credentials | Spoofing a nurse or doctor |
| Research exports, data freezes, linkage key | De-identified / pseudonymous data | Re-identification risk |
| Backups and logs | Copies of all the above | Often the weakest copy |

## 2. Trust boundaries
```mermaid
flowchart LR
  subgraph B1["Site devices (shared, physical access by public)"]
    T[Tablet] & D[Desk PC] & W[Workstation] & TV[Display]
  end
  subgraph B2["Network (hospital Wi-Fi / KSWAN / internet)"]
  end
  subgraph B3["KSDC (app + DB VMs, KSDC operators)"]
    API[API] --> DB[(Live DB)]
    DB --> RC[(Reporting copy)]
    DB --> BK[(Backups, logs)]
  end
  subgraph B4["Central users (laptops, home networks)"]
    L[PI, coordinator, analyst, admin]
  end
  subgraph B5["External"]
    EH[eHealth adapter] & AI[AI providers, Phase 4] & BIO[Biostatistician transfer]
  end
  B1 --> B2 --> API
  L --> B2
  API --> EH
  API --> AI
  RC --> BIO
```

## 3. Threats and controls
Likelihood (L) and impact (I) 1–5; risk = L × I before controls. Status: P1 = built in Phase 1, P2+ = later phase, Ops = operational procedure.

| # | Element / flow | STRIDE | Scenario | L×I | Controls | Verified by | Status |
|---|---|---|---|---|---|---|---|
| T1 | Tablet sign-in | S | Nurse B charts under nurse A's unlocked session | 4×4 | Hide-on-idle (2 min), Lock/Switch button, name + PIN resume, author recorded per triage (ADR 0009) | E2E lock tests; audit shows author | P1 |
| T2 | PIN | S | Shoulder-surfed or guessed PIN | 3×3 | PIN only valid on that device for that shift; 5 tries then full sign-in; PIN never sent in clear; rate limit | integration tests | P1 |
| T3 | Lost/stolen tablet | I, S | Thief reads cached patients or uses offline keys | 3×4 | Synced data pruned after 12 h; keys non-extractable (WebCrypto); device revocation; MDM wipe (production); Android device encryption | revocation test; threat review | P1 + Ops |
| T4 | Session cookie | S | Cookie theft via XSS | 2×5 | HttpOnly, Secure, SameSite=Strict, `__Host-` prefix; CSP without inline scripts; Angular auto-escaping; no tokens in storage | ZAP baseline; CSP test | P1 |
| T5 | Write APIs | T | CSRF from another site | 2×4 | SameSite=Strict + anti-forgery token on state-changing calls; JSON-only content type | integration test | P1 |
| T6 | Site isolation | I, E | Site A staff read site B patients (IDOR, missing filter) | 3×5 | RLS with FORCE; non-owner app role (not Neon console role: BYPASSRLS); `SET LOCAL` per transaction; EF filters; policy-coverage test | isolation tests every endpoint (N19) | P1 |
| T7 | Role checks | E | DEO records a disposition; nurse publishes rules | 3×4 | Policy per endpoint; deny by default; permission tests per endpoint | permission test matrix | P1 |
| T8 | Offline commands | T, S | Forged or replayed offline triage | 2×5 | Signed with device-session key; idempotency key; server checks user/device validity at device time; clock-skew flag | sync chaos + signature tests | P1 |
| T9 | Rule versions | T | Malicious or wrong rule published | 2×5 | Immutable versions; publish needs clinical architect sign-off + all golden cases; restricted JsonLogic operators linted; audit; server re-evaluation | publish tests; hazard H1 | P1 (P2 workbench) |
| T10 | Audit log | R, T | Admin deletes evidence; user denies an action | 2×4 | Insert-only grants; SHA-256 hash chain; nightly anchor; every action attributed (ADR 0011) | chain verification job | P1 |
| T11 | Injection | T, I | SQL injection in search; JSON injection in rules | 2×5 | EF parameterised queries; raw SQL reviewed + parameterised; input validation; Jint sandbox (no CLR access, time and memory limits) | ZAP; unit tests; code review | P1 |
| T12 | Waiting-room display | I | Display shows names; someone browses from the TV; the pairing code on the TV is public | 3×3 | Tokens-only payload type; a pairing code works once, for 15 minutes, only when an admin types it and names the hospital, and only for the screen that asked (secret of the poll); display credential scoped read-only; kiosk browser | contract test on display payload | P1 |
| T12a | Staff wall board (ADR 0019 §10) | I, E | Wall board shows names or complaints to relatives at the nurses' station; the waiting-room TV reads staff data; a wall board hosts a staff sign-in | 3×3 | Display-safe projection with a fixed field list; device kind `wall_board` read-only, own endpoint and hub group (version-only nudge); display and wall board each 403 on the other's endpoint; the admin states the kind when binding a code and a mismatch is refused (`kind_mismatch`), so a wall board is never paired as the waiting-room TV; screens never sign in | integration test on the payload's fields and text; access matrix test | P1 |
| T13 | Logs and traces | I | Names/UHIDs leak into logs or telemetry | 3×4 | Structured logging with ids only; redaction filter; log scanner test (N23) | log scan after E2E | P1 |
| T14 | Availability | D | Request flood at one site; slow queries starve others | 3×4 | Rate limits per device and IP; query timeouts; indexes; spike test (N4); WAF at KSDC | k6 spike | P1 + Ops |
| T15 | Supply chain | T | Compromised npm/NuGet package | 3×5 | Lock files; dependency + container scans; Dependabot; pinned versions; few dependencies | CI gates (N20) | P1 |
| T16 | Secrets | I | Connection string committed to the repo | 3×5 | Env vars only; gitleaks in CI; `private/` git-ignored | CI | P1 |
| T17 | Backups | I | Unencrypted backup copied off KSDC | 2×5 | Continuous backups encrypted with AES-256 (ADR 0047), passphrase kept apart from them; **a hand-made dump of `backup.sh` is not encrypted**; access logged; restore drill | drill in CI, also with a wrong passphrase | P3 + Ops |
| T18 | Research export | I | Re-identification from rare combinations | 3×4 | De-identified views; age bands; date shifting; small-cell suppression; linkage key held separately; export log; IEC-approved field list | de-identification tests (N24) | P2 |
| T19 | Text-to-SQL / AI | I, E | Prompt injection makes the model query identifiers or write data | 3×4 | Read-only role on allow-listed de-identified views; row limits; PII redaction before calls; output validation; no clinical decisions (ADR 0013) | AI eval + red-team set | P4 |
| T20 | KSDC operators | I, T | Insider with VM access reads the DB | 2×5 | Least privilege; DB access audited; encryption at rest; separate admin accounts; contract terms | Ops review | Ops |
| T21 | Hosted demo | I | Real data uploaded to the public demo | 2×4 | Synthetic-only banner; no import feature in demo mode; generator-only data | config test | P1 |
| T22 | Demo role switcher | E | Switcher left on in production | 2×5 | Only with `DEMO_MODE=true`; build test fails if reachable in production config | CI test | P1 |
| T23 | Shift handover (ADR 0044) | T, I, R | An old or changed sheet is approved; the browser sends its own facts; a sheet shows another hospital's patients; an approved sheet is changed later | 3×4 | The server reads the facts again at approval and compares a fingerprint; the browser sends only notes and item ids, checked against the sheet; RLS; tables insert-only with a trigger; each patient shown is audited as an opened record | `HandoverTests` | Done |
| T24 | Shift handover agent (ADR 0044) | T, I | An instruction hidden in a note steers the agent: it shows a false line, reads another patient, or brings out a name or the prompt | 3×4 | One run for one patient, fixed by the server; three read tools without arguments, none that writes; notes masked and framed as data; code shows only whole sentences taken from the record itself, and checks them again at approval; limits on steps, tokens, time and one run per person | `LineCheckTests`, `AgentLoopTests`, `HandoverLinesTests`, attack set of `HandoverEvalTests` | Done. Left: a false note that reads like a colleague's can be shown, with its source |
| T25 | Voice entry of vital signs (ADR 0048) | I, T | The browser sends audio with a patient's voice or name to its maker; words said near the microphone steer the model | 3×4 | Microphone off by default and for demo data only; TriageHub never receives audio; no model reads the text by default, and it is masked where one does; text that talks to a program gives no value; code checks each value; a nurse confirms it; the microphone stops on lock, in the background and on a change of patient; switched off gives no value, also when the database fails | `VitalsCheckTests`, `VoiceAnswerTests`, `VoiceReadTests`, `s3-voice.e2e.ts` | Done; measured on typed sentences, not on speech |
| T26 | Read tools for an AI client, `/mcp` (ADR 0044 §9; OWASP Agentic 2026: ASI01 goal hijack, ASI02 tool misuse, ASI03 identity and privilege abuse) | S, I, E | A stolen token reads patients; a client calls a tool it was not given; a web page calls the address; a hidden instruction in a record steers the client | 3×4 | Off by default; opaque token of one session, at most 30 minutes, ended by sign-out, a locked screen, idle time or a removed role, stored as a hash; the tool list is checked at the list and at each call; no tool writes; `Origin` refused, no cookie accepted; 60 calls a minute, apart from the person's own limit; names masked; records that talk to a program held back; each read audited; message logging of the library closed by default | `HandoverMcpTests` | Done. Left: a name that no record field holds can remain in a free text; the client's own model and storage are outside TriageHub, so the hospital must agree to the client first |
| T27 | Hospital admin (ADR 0049) | E, S, I | An admin of one hospital makes themselves a central admin, takes over a person of another hospital, reads the staff of another hospital, or signs in as a nurse whose password they set | 3×4 | Server checks the hospital of each person and device; the same change runs in that hospital's database scope, where policies and a trigger refuse other hospitals, the role Admin and people who also work elsewhere; another hospital's rows read as not found; no change of the own access; each change ends the shifts and is audited | `HospitalAdminTests`, also against the database alone | Done. Left: an admin can misuse a password they set or an account they invent; the audit row names them, and somebody else must review these rows. "User name taken" shows that a name is in use at some hospital. A waiting TV belongs to no hospital yet: no list shows it and only its six-digit code finds it, for 15 minutes. After 10 wrong codes in 15 minutes a person waits; the count is in the server's memory, so a restart clears it. An admin who types or guesses the code of another hospital's TV gets that TV, and it then shows the wrong board; the audit row names the admin |
| T28 | Public figures without sign-in (ADR 0050) | I | A small count, a total minus its parts, or two readings on two days point to one patient; a waiting time publishes the trial's result early | 3×4 | Reads only the daily totals, which hold no patient field; no input, so no finer cut; whole weeks, at least 7 days old; under 10 hidden without a reason; rounded to 10 before adding up; no waiting time and no study phase; off by default | `PublicFiguresTests` | Done. Left: a late correction at a rounding edge gives away a hospital's exact weekly count, not a person |
| T29 | Public figures without sign-in (ADR 0050) | D | A flood of calls takes the database connections of the clinical screens, or uses up the sign-in limit of a hospital's shared address; a shared cache keeps an answer with somebody's cookie | 3×3 | Outside the API group, so a call takes no connection of the staff's pool; one computation at a time, 5 s at most, 30 s pause after a failure; 60 calls a minute per address (per /64 for IPv6), in a bucket of its own; the only answer with a cache header, and it sets no cookie | `PublicFiguresTests` | Done. Left: a flood from many addresses needs a filter in front of the server |
| T30 | Photo of a paper form (ADR 0051) | I, T | A name in the picture reaches the model's provider; an instruction written on the form steers the model; a wrong value that looks right enters the study | 3×4 | Off by default and for made-up forms only; the person covers the name and sees the exact picture that is sent; a new JPEG without the camera's data; the server refuses a JPEG with Exif, a comment, a profile or a second small picture in its header; nothing of the photo is stored or logged; the answer has only closed fields, no free text and no zone; code checks each value; each proposal is answered before the form is saved; no photo for the second entry | `PaperPhotoTests`, `PaperFormTests`, `GatewayTests`, `s22-photo.e2e.ts` | Done, evaluation open. Left: code cannot tell whether the cover is in the right place |

## 4. ASVS 5.0 Level 2 coverage plan
| Chapter | Where handled |
|---|---|
| V1 Encoding and Sanitization, V2 Validation and Business Logic | T11; FluentValidation-style validators per command; rule linter |
| V3 Web Frontend Security | CSP, Trusted Types where supported, `__Host-` cookies |
| V4 API and Web Service | OpenAPI contract tests; problem details; rate limits |
| V5 File Handling | Phase 2 exports only (generated server-side, download logged) |
| V6 Authentication, V7 Session Management | ADR 0009 (CERT-In 15-min re-auth, PIN rules, TOTP, passkeys) |
| V8 Authorization | T6, T7 |
| V9 Self-contained Tokens, V10 OAuth/OIDC | Not used in Phase 1 (cookie sessions); revisit if SSO is added |
| V11 Cryptography | Platform crypto only; PBKDF2 for PINs; SHA-256 chain; TLS 1.2+ |
| V12 Secure Communication | HSTS, TLS everywhere (N22) |
| V13 Configuration | Env-var config; hardened containers; no debug in production |
| V14 Data Protection | `docs/data-protection.md`; no identifiers in logs |
| V15 Secure Coding and Architecture | Module boundaries; dependency scanning |
| V16 Security Logging and Error Handling | Audit log, OpenTelemetry, problem details without stack traces; logs kept ≥ 1 year (N36) |
| V17 WebRTC | Not used |
Every Level 2 requirement with its test, setting or gap: [asvs-5.0-level-2.md](asvs-5.0-level-2.md). The product does not meet Level 2 today; the list says what comes first.

## 5. VAPT scope (yearly and after major changes, CERT-In Govt Entities §6.1.9)
Authenticated tests per role, all APIs, site and role boundaries, patient search and exports, session and lock handling, offline queue replay and tampering, display data leakage, dependency and configuration review, KSDC network boundary, backups. Rules of engagement: staging with synthetic data only, KSDC written permission, no destructive DoS, retest of fixes. The certificate format follows KSDC's current procedure (no single national "safe to host" template found).

## 6. Incident response (summary; runbook in Phase 3)
Detect → contain (revoke devices/sessions, block IPs) → **report to CERT-In within 6 hours** → assess personal-data impact → from May 2027: tell the Data Protection Board and affected people without delay, details within **72 hours** → fix → blameless review. Clocks synced to NIC/NPL NTP (N37).

## 7. Review
Re-run this model at the start of each phase and after any change to a trust boundary. Owner: system admin (the author); clinical items cross-referenced to `docs/clinical-safety/hazard-log.md`.
