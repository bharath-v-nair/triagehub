---
status: accepted
date: 2026-10-25
revised: 2026-10-25 (from R7 research, `internal research notes`)
---

# 0009 Sign-in on shared devices: one identity per person, hide-on-idle, name + PIN to resume

## Context
Tablets and desk PCs are shared by several staff per shift, used with gloves, and sometimes offline. Every triage must be attributable to one person (MoHFW EHR Standards 2016: unique user identity). No standard gives a clinical timeout in minutes, but **CERT-In's guideline for government entities, §5.6.1, requires sessions to end after 15 minutes of inactivity and re-authentication to resume** (checked in the PDF). Login friction causes workarounds (staff charting under someone else's login), so re-entry must take seconds, not a typed password. KSDC offers no identity provider, and a yearly VAPT audit runs.

## Decision
**Identity**
- One account per person; no shared ward logins ever. ASP.NET Core Identity, created by the admin per site and role. Central roles (PI, coordinator, clinical architect, biostatistician, analyst, admin) also use TOTP two-factor.
- **Password policy** (configurable; defaults from CERT-In Govt Entities §5.6): at least 8 characters, mixed, changed every 120 days. For site staff the second factor is the registered device (password = something you know, device credential = something you have).
- **Shift start:** username + password once per shift per device (online). Staff then set a 4-digit PIN for that device.

**Lock is "hide", not "log out"**
- After idle time the screen **hides all patient data** and shows a lock screen with the names of staff signed in on that device this shift. Nothing is lost.
- **Resume = tap your name + 4-digit PIN** (about 3 seconds, works with gloves). Optional **passkey** (fingerprint or face through Chrome's WebAuthn) for bare hands when online. A big **Lock / Switch user** button is always visible; tapping it is the normal handover.
- Idle times, configurable per site by the admin, **never above CERT-In's 15 minutes**:

| Device | Hide after | Resume with |
|---|---|---|
| Nurse tablet | 2 min | name + PIN, or passkey |
| Registration desk PC | 5 min | name + PIN |
| Doctor workstation | 5 min | name + PIN, or passkey |
| Central laptop | 5 min | password or passkey, + TOTP at sign-in |
| Waiting-room display | never (no staff session) | device credential only |

- **Server rule (CERT-In):** after 15 minutes without activity the server session needs a fresh PIN/passkey proof before any further call; after 12 hours, a full password sign-in.
- **Drafts:** an unfinished triage is kept on the device, tied to the nurse who started it. If another nurse continues it, both are recorded (author and editor).

**Devices**
- **Registered devices only:** enrolled once by the admin with a one-time code; each holds a device credential for one site. Clinical screens refuse unregistered devices.
- **Offline:** the PIN is checked against a salted hash on the device (WebCrypto PBKDF2), only for staff who signed in online this shift; each offline command is signed with a non-extractable key made at shift sign-in. On sync the server checks the signature and that the user and device were valid at that time, and flags anything else.
- **Display pairing:** the display shows a pairing code; the admin types it on their screen to bind the display to a site, read-only, tokens only.
- **Production device management:** Samsung Knox Manage shared-device mode (persistent mode for shift workers) or similar MDM for remote wipe and kiosk lock-down. Hospital's choice and licence; not needed for the demo.

**Other**
- Same-origin `HttpOnly`, `Secure`, `SameSite=Strict` cookie session; no tokens in browser storage. On the hosted demo a Cloudflare Pages Function proxies `/api/*` to Render to stay same-origin.
- **Demo role switcher** ("try as nurse / doctor / …", no passwords) only when `DEMO_MODE=true`; a test fails the build if it is reachable in a production configuration.
- Every sign-in, PIN failure (5 wrong → that PIN is blocked until a password sign-in), user switch, device enrolment and role change is audited (ADR 0011).

## Considered options
| Option | Why not |
|---|---|
| Shared ward login | No attribution; fails EHR Standards, audit and trial data. |
| Full password on every unlock | 30 s per login in studies; drives staff to use colleagues' sessions. |
| Fingerprint as the main unlock | Doesn't read through nitrile gloves; kept as an option for bare hands. |
| Badge tap (NFC/RFID, Imprivata-style) | Best on fixed PCs, but a browser app can't read hospital badges without extra middleware; a production option if the hospital has badges. |
| Samsung face sign-in (Knox Authentication Manager) | Paid licence, needs network; mask performance unknown. |
| JWT in localStorage | Readable by injected scripts; harder to revoke. |

## Consequences
- The lock screen and switch-user flow are Phase 1 screens, tested at tablet size with large touch targets.
- Offline signing keys and the PIN hash are on the threat model's list; VAPT should test lock expiry, user handover and cache clearing, offline queue replay or tampering, revocation and display data leakage.
- Idle times are starting values; a site pilot may tune them (never above 15 min).

## Defending it (likely drill-downs)
- *Why 2 minutes on tablets?* The tablet moves around the ED, so patient data is hidden fast; resuming costs one tap and four digits, so a short timer doesn't slow nurses down. The server enforces CERT-In's 15-minute rule.
- *How do you know who triaged a patient offline?* PIN checked locally, command signed with a key tied to that nurse's shift sign-in, verified by the server on sync.
- *Lost tablet?* Admin revokes the device; its credential and keys stop working at the next contact; MDM wipes it.

## Revisions
- 25 Oct 2026, from R10 (`internal research notes`):
- ASP.NET Core Identity in .NET 10 has **built-in passkeys** (WebAuthn) and TOTP, so the optional fingerprint/face resume needs no extra library (Identity-scoped; attestation not validated by default).
- 25 Oct 2026: **ADR 0015** (Phase 0 review resolutions) overrides conflicting text here.
