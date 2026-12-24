# OWASP ASVS 5.0, Level 2: checklist

Checked on 24 Dec 2026 against `main`, by reading the code, the settings and the names of the tests. It is a self-check by the author, not an audit. The requirements are those of OWASP ASVS 5.0.0, Levels 1 and 2 (253 of 345); read their full text at https://github.com/OWASP/ASVS/tree/v5.0.0/5.0 (CC BY-SA 4.0).

| Answer | Meaning | How many |
|---|---|---|
| Test | A test or a CI step fails when it breaks | 57 |
| Setting | A setting in this repository | 12 |
| Design | Seen in the code or a document; no test guards it | 47 |
| Not used | The product does not have this technique | 77 |
| **Gap** | Missing, against the requirement, or nobody has shown it | 60 |

**The product does not meet Level 2 today.** A gap is not always a weakness: many are "not written down" or "not tested".

## Fix first

1. 14.3.3: encrypt the offline records on the tablet, or write down why the lock and the short life of the records are enough.
2. 12.3.x: encrypt the traffic between the containers, or write down why one machine is enough.


## V1 Encoding and Sanitization

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 1.1.1 | Design | JSON is decoded once, by the framework, before any check |
| 1.1.2 | Design | Angular templates, EF Core and Npgsql encode at the point of use |
| 1.2.1 | Design | Angular templates encode; no `innerHTML` in `web/src/app` |
| 1.2.2 | Test | `EhealthContractTests` (the record link escapes the UHID) |
| 1.2.3 | Design | JSON comes from the serializer only |
| 1.2.4 | Design | EF Core and Npgsql parameters; the data assistant's SQL passes its own guard (ADR 0032) |
| 1.2.5 | Design | One process start, a developer's replay tool, with an argument list and no shell |
| 1.2.6 | Not used | No LDAP |
| 1.2.7 | Not used | No XPath |
| 1.2.8 | Not used | No LaTeX |
| 1.2.9 | Design | Patterns are fixed in the code; none is built from input |
| 1.3.1 | Not used | No HTML input |
| 1.3.2 | Design | No `eval` in the web app; the page policy has no `unsafe-eval` |
| 1.3.3 | **Gap** | Not reviewed for every context |
| 1.3.4 | Not used | No SVG from users |
| 1.3.5 | Not used | No Markdown or templates from users |
| 1.3.6 | Design | Server addresses come from settings, never from a request |
| 1.3.7 | Not used | No server templates |
| 1.3.8 | Not used | No JNDI |
| 1.3.9 | Not used | No memcache |
| 1.3.10 | Design | Fixed format strings in the logs |
| 1.3.11 | Not used | No e-mail |
| 1.4.1 | Design | Managed code |
| 1.4.2 | **Gap** | Not reviewed |
| 1.4.3 | Design | Managed code |
| 1.5.1 | Not used | No XML |
| 1.5.2 | Design | `System.Text.Json` into fixed types |

## V2 Validation and Business Logic

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 2.1.1 | Design | `docs/api/openapi-phase-1.yaml` |
| 2.1.2 | Design | Triage rules and their flags (ADR 0007) |
| 2.1.3 | **Gap** | Limits exist but are not in one document |
| 2.2.1 | Test | `RegistrationTests`, `TriageTests` |
| 2.2.2 | Design | The server repeats every check |
| 2.2.3 | Test | `TriageTests` |
| 2.3.1 | Test | `DecisionAndLeftEdTests` |
| 2.3.2 | Test | `DemoAndRateLimitTests` |
| 2.3.3 | Test | `RequestTransactionTests` |
| 2.3.4 | Test | `IdempotencyTests`, `SyncConflictTests` |
| 2.4.1 | Test | `DemoAndRateLimitTests` (per address, device and person) |

## V3 Web Frontend Security

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 3.2.1 | Setting | `nosniff` and `frame-ancestors` in `deploy/web/nginx.conf` |
| 3.2.2 | Design | Angular text binding |
| 3.3.1 | Test | `SessionTests` (hardened cookies) |
| 3.3.2 | Test | `SessionTests` |
| 3.3.3 | Test | `SessionTests` |
| 3.3.4 | Test | `SessionTests`; the XSRF cookie is readable on purpose |
| 3.4.1 | Test | CI job `compose`, header check |
| 3.4.2 | Design | No cross-origin access is switched on |
| 3.4.3 | **Gap** | The full policy is a tag in the page; only `frame-ancestors` is a header (`web/docs/csp.md`) |
| 3.4.4 | Setting | `deploy/web/nginx.conf` |
| 3.4.5 | Setting | `deploy/web/nginx.conf` |
| 3.4.6 | Test | CI job `compose`, header check |
| 3.5.1 | Test | `SessionTests` (every write needs the XSRF header) |
| 3.5.2 | Test | `SessionTests` (only JSON writes) |
| 3.5.3 | **Gap** | Reads are GET, but no test proves that no GET changes data |
| 3.5.4 | Setting | One application on one host name |
| 3.5.5 | **Gap** | Not reviewed |
| 3.7.1 | Design | No plug-ins |
| 3.7.2 | **Gap** | Not reviewed |

## V4 API and Web Service

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 4.1.1 | **Gap** | No test over all responses |
| 4.1.2 | Setting | `deploy/server/Caddyfile`: a page is sent to HTTPS, an API call without HTTPS gets 403 |
| 4.1.3 | Test | `DemoAndRateLimitTests` (a false forwarded address changes nothing) |
| 4.2.1 | **Gap** | Not tested |
| 4.3.1 | Not used | No GraphQL |
| 4.3.2 | Not used | No GraphQL |
| 4.4.1 | Setting | The page policy allows its own origin only; TLS is the proxy's |
| 4.4.2 | **Gap** | The hub needs the XSRF header (`SessionTests`), but `Origin` is not checked |
| 4.4.3 | Not used | The hub uses the normal session |
| 4.4.4 | Not used | The hub uses the normal session |

## V5 File Handling

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 5.1.1 | Not used | No uploads |
| 5.2.1 | Not used | No uploads |
| 5.2.2 | Not used | No uploads |
| 5.2.3 | Not used | No uploads |
| 5.3.1 | Not used | No uploads |
| 5.3.2 | Design | File names are made by the server |
| 5.4.1 | Design | File names are made by the server |
| 5.4.2 | Design | File names are made by the server |
| 5.4.3 | Not used | No files from outside |

## V6 Authentication

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 6.1.1 | Design | ADR 0009 |
| 6.1.2 | **Gap** | No list of forbidden words |
| 6.1.3 | Design | ADR 0009, ADR 0028 |
| 6.2.1 | Design | The server makes the passwords: 19 characters |
| 6.2.2 | **Gap** | A person cannot change their own password; only the admin gives a new one |
| 6.2.3 | **Gap** | As 6.2.2 |
| 6.2.4 | Design | Nobody chooses a password |
| 6.2.5 | **Gap** | ADR 0009 plans a rule for mixed characters, against this requirement |
| 6.2.6 | Design | Sign-in form |
| 6.2.7 | **Gap** | Not tested |
| 6.2.8 | Design | Hashed as received |
| 6.2.9 | **Gap** | Not tested |
| 6.2.10 | **Gap** | ADR 0009 plans a change every 120 days (CERT-In), against this requirement |
| 6.2.11 | Design | Nobody chooses a password |
| 6.2.12 | Design | Nobody chooses a password |
| 6.3.1 | Test | `DemoAndRateLimitTests`, `SessionTests` (five wrong PINs) |
| 6.3.2 | Setting | Test accounts are only in `dev-logins.sql`, which a deployment must not load |
| 6.3.3 | Test | `SessionTests` (central roles: one-time code; hospital staff: registered device) |
| 6.3.4 | Test | `DemoAndRateLimitTests` (no demo route by default) |
| 6.4.1 | **Gap** | Random and shown once, but the first password never expires |
| 6.4.2 | Design | None |
| 6.4.3 | Test | `SetupTests` (the admin resets; the second factor stays) |
| 6.4.4 | **Gap** | The check of the person's identity is not written down |
| 6.5.1 | Test | `SessionTests` (one code, five sign-ins at the same moment: one passes) |
| 6.5.2 | **Gap** | How device codes are stored was not reviewed |
| 6.5.3 | Design | `Secrets.cs`, system random source |
| 6.5.4 | **Gap** | Not reviewed |
| 6.5.5 | Test | `DeviceEnrolmentTests` (15 minutes); one-time codes: 30 s and one step each way |
| 6.6.1 | Not used | No SMS or calls |
| 6.6.2 | Not used | No out-of-band sign-in |
| 6.6.3 | Not used | No out-of-band sign-in |
| 6.8.1 | Not used | No outside identity provider |
| 6.8.2 | Not used | No outside identity provider |
| 6.8.3 | Not used | No outside identity provider |
| 6.8.4 | Not used | No outside identity provider |

## V7 Session Management

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 7.1.1 | Design | ADR 0009 |
| 7.1.2 | **Gap** | The number of sessions per person is not written down |
| 7.1.3 | Not used | No single sign-on |
| 7.2.1 | Test | `SessionTests` |
| 7.2.2 | Test | `SessionTests` |
| 7.2.3 | Design | `Secrets.NewToken`, 256 random bits |
| 7.2.4 | **Gap** | Unlocking with the PIN: not shown that the token changes |
| 7.3.1 | Test | `SessionTests` (15 minutes) |
| 7.3.2 | Test | `SessionTests` (12 hours) |
| 7.4.1 | Test | `SessionTests` (a copied cookie stops working) |
| 7.4.2 | Test | `SessionTests`, `SetupTests` |
| 7.4.3 | Test | `SetupTests` (always ends them) |
| 7.4.4 | Design | Lock and sign out on every screen |
| 7.4.5 | Test | `SetupTests`, by blocking or resetting a person |
| 7.5.1 | Not used | People cannot change their own account |
| 7.5.2 | **Gap** | A person cannot see their own open sessions |
| 7.6.1 | Not used | No single sign-on |
| 7.6.2 | Not used | No single sign-on |

## V8 Authorization

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 8.1.1 | Design | `docs/users-and-screens.md`, ADR 0006 |
| 8.1.2 | **Gap** | Only partly written down (display fields) |
| 8.2.1 | Test | `RolePermissionTests`, `SafetyReviewTests` and others; no single list of every route and role |
| 8.2.2 | Test | `SiteIsolationTests`, `PatientIsolationTests` |
| 8.2.3 | Test | `LiveUpdateTests`, `WallBoardTests` |
| 8.3.1 | Test | `SiteIsolationTests` (enforced in the database) |
| 8.4.1 | Test | `SiteIsolationTests` |

## V9 Self-contained Tokens

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 9.1.1 | Not used | No self-contained tokens; sessions are looked up in the database |
| 9.1.2 | Not used | No self-contained tokens; sessions are looked up in the database |
| 9.1.3 | Not used | No self-contained tokens; sessions are looked up in the database |
| 9.2.1 | Not used | No self-contained tokens; sessions are looked up in the database |
| 9.2.2 | Not used | No self-contained tokens; sessions are looked up in the database |
| 9.2.3 | Not used | No self-contained tokens; sessions are looked up in the database |
| 9.2.4 | Not used | No self-contained tokens; sessions are looked up in the database |

## V10 OAuth and OIDC

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 10.1.1 | Not used | No OAuth or OpenID Connect |
| 10.1.2 | Not used | No OAuth or OpenID Connect |
| 10.2.1 | Not used | No OAuth or OpenID Connect |
| 10.2.2 | Not used | No OAuth or OpenID Connect |
| 10.3.1 | Not used | No OAuth or OpenID Connect |
| 10.3.2 | Not used | No OAuth or OpenID Connect |
| 10.3.3 | Not used | No OAuth or OpenID Connect |
| 10.3.4 | Not used | No OAuth or OpenID Connect |
| 10.4.1 | Not used | No OAuth or OpenID Connect |
| 10.4.2 | Not used | No OAuth or OpenID Connect |
| 10.4.3 | Not used | No OAuth or OpenID Connect |
| 10.4.4 | Not used | No OAuth or OpenID Connect |
| 10.4.5 | Not used | No OAuth or OpenID Connect |
| 10.4.6 | Not used | No OAuth or OpenID Connect |
| 10.4.7 | Not used | No OAuth or OpenID Connect |
| 10.4.8 | Not used | No OAuth or OpenID Connect |
| 10.4.9 | Not used | No OAuth or OpenID Connect |
| 10.4.10 | Not used | No OAuth or OpenID Connect |
| 10.4.11 | Not used | No OAuth or OpenID Connect |
| 10.5.1 | Not used | No OAuth or OpenID Connect |
| 10.5.2 | Not used | No OAuth or OpenID Connect |
| 10.5.3 | Not used | No OAuth or OpenID Connect |
| 10.5.4 | Not used | No OAuth or OpenID Connect |
| 10.5.5 | Not used | No OAuth or OpenID Connect |
| 10.6.1 | Not used | No OAuth or OpenID Connect |
| 10.6.2 | Not used | No OAuth or OpenID Connect |
| 10.7.1 | Not used | No OAuth or OpenID Connect |
| 10.7.2 | Not used | No OAuth or OpenID Connect |
| 10.7.3 | Not used | No OAuth or OpenID Connect |

## V11 Cryptography

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 11.1.1 | **Gap** | No key policy |
| 11.1.2 | **Gap** | No list of keys and algorithms |
| 11.2.1 | Design | .NET and browser cryptography only |
| 11.2.2 | **Gap** | No plan for changing an algorithm |
| 11.2.3 | **Gap** | Not reviewed for every use |
| 11.3.1 | Design | None used |
| 11.3.2 | Design | The application encrypts nothing itself |
| 11.3.3 | Not used | The application encrypts nothing itself |
| 11.4.1 | **Gap** | One-time codes use HMAC-SHA1, as RFC 6238 and the phone apps do |
| 11.4.2 | Test | `SessionTests` (PBKDF2 with HMAC-SHA-512, 210,000 rounds as in appendix C; an older hash is stored again at sign-in) |
| 11.4.3 | Test | `AuditChainTests` (SHA-256) |
| 11.4.4 | Design | The PIN check on the tablet uses PBKDF2 with HMAC-SHA-256 and 600,000 rounds, as in appendix C (`pin-hash.ts`) |
| 11.5.1 | Design | `Secrets.cs`, system random source |
| 11.6.1 | **Gap** | The tablet's signing keys were not reviewed |

## V12 Secure Communication

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 12.1.1 | Setting | `deploy/server/Caddyfile`: TLS 1.2 and 1.3; 1.0 and 1.1 were refused in a trial (`docs/server-guide.md`) |
| 12.1.2 | Setting | Caddy's own list at the fixed version in `deploy/server/compose.yaml`; two weak suites were refused in the trial |
| 12.1.3 | Not used | No client certificates |
| 12.2.1 | Setting | `deploy/server/compose.yaml`: only the proxy publishes ports; HSTS is sent |
| 12.2.2 | **Gap** | Depends on the installation: the guide allows a public certificate and one of the organisation; the public one was not tried |
| 12.3.1 | **Gap** | Database and API connections inside the Compose network are not encrypted |
| 12.3.2 | **Gap** | Certificate checks for eHealth and the AI provider are the framework's; not tested |
| 12.3.3 | **Gap** | nginx speaks plain HTTP to the API |
| 12.3.4 | **Gap** | As 12.3.3 |

## V13 Configuration

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 13.1.1 | Design | `docs/hld.md` |
| 13.2.1 | Design | Four database roles, each with its own password |
| 13.2.2 | Test | `SiteIsolationTests` (no role is a superuser or skips row security) |
| 13.2.3 | Test | `DefaultPasswordTests` (a Production start refuses the passwords of `compose.yaml`; the open demo is left alone) |
| 13.2.4 | **Gap** | No list of allowed outside addresses |
| 13.2.5 | **Gap** | As 13.2.4 |
| 13.3.1 | **Gap** | Environment variables, no vault |
| 13.3.2 | **Gap** | Not written down |
| 13.4.1 | Setting | `.dockerignore` leaves out `.git` |
| 13.4.2 | Test | `PlatformBasicsTests` (no exception text), `DevSignInTests` |
| 13.4.3 | Setting | nginx default, not switched on |
| 13.4.4 | **Gap** | Not tested |
| 13.4.5 | **Gap** | Not tested |

## V14 Data Protection

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 14.1.1 | Design | `docs/data-protection.md` |
| 14.1.2 | **Gap** | Rules per kind of data exist; protection levels do not |
| 14.2.1 | Test | `PatientSearchTests`; the browser tests of registration (the text is in the body) |
| 14.2.2 | Test | `SessionTests` (`no-store` on every answer) |
| 14.2.3 | Design | No trackers; text is masked before it goes to the AI provider |
| 14.2.4 | **Gap** | Encryption at rest is a duty of the deployment, not checked |
| 14.3.1 | **Gap** | Lock hides patient data; no test that it leaves the page after sign-out |
| 14.3.2 | Test | `SessionTests` (`no-store` on good, missing and refused answers) |
| 14.3.3 | **Gap** | **The tablet keeps offline records in IndexedDB without encryption** |

## V15 Secure Coding and Architecture

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 15.1.1 | **Gap** | No time limits for fixing a known hole |
| 15.1.2 | Test | CI job `sbom` |
| 15.1.3 | **Gap** | Not in one place |
| 15.2.1 | **Gap** | Needs 15.1.1; CI stops on high-severity packages |
| 15.2.2 | Test | `DemoAndRateLimitTests`, `RequestTransactionTests` |
| 15.2.3 | Test | `DemoAndRateLimitTests` (no demo route by default) |
| 15.3.1 | Test | `LiveUpdateTests` (no identifying fields in changes) |
| 15.3.2 | Test | `OutgoingCallTests` (a redirect is a failed call) |
| 15.3.3 | Design | Each request has its own fixed type; no entity is bound |
| 15.3.4 | Test | `DemoAndRateLimitTests` |
| 15.3.5 | Design | C# and strict TypeScript |
| 15.3.6 | **Gap** | Not reviewed |
| 15.3.7 | **Gap** | Not tested |

## V16 Security Logging and Error Handling

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 16.1.1 | **Gap** | No list of logs |
| 16.2.1 | Test | `AuditTests`, `TelemetryTests` |
| 16.2.2 | **Gap** | Times are UTC; clock synchronisation is not written down |
| 16.2.3 | **Gap** | Needs 16.1.1 |
| 16.2.4 | **Gap** | Plain console text, unless telemetry export is on |
| 16.2.5 | Test | `SessionTests` (no PIN, password, code or cookie in the logs) |
| 16.3.1 | Test | `SessionTests` |
| 16.3.2 | **Gap** | Refused requests are not all recorded |
| 16.3.3 | **Gap** | As 16.3.2 |
| 16.3.4 | **Gap** | Errors are logged; TLS failures were not tried |
| 16.4.1 | **Gap** | Not tested |
| 16.4.2 | Test | `AuditChainTests`, for the audit log only |
| 16.4.3 | **Gap** | Export of logs is possible, not set up |
| 16.5.1 | Test | `PlatformBasicsTests` |
| 16.5.2 | Test | `EhealthContractTests` (circuit breaker) |
| 16.5.3 | Test | `SiteIsolationTests` (no scope means no rows) |

## V17 WebRTC

| Requirement | Answer | Where, or what is missing |
|---|---|---|
| 17.1.1 | Not used | No WebRTC |
| 17.2.1 | Not used | No WebRTC |
| 17.2.2 | Not used | No WebRTC |
| 17.2.3 | Not used | No WebRTC |
| 17.2.4 | Not used | No WebRTC |
| 17.3.1 | Not used | No WebRTC |
| 17.3.2 | Not used | No WebRTC |
