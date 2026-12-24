# High-level design (all phases)

25 Oct 2026. C4 views (context, containers, deployment) for Phases 1–5. Decisions are in `docs/adr/`; numbers in `docs/nfr.md`; terms in `CONTEXT.md`.

## 1. System context
```mermaid
flowchart LR
  subgraph Site["Each of 7 sites (ED)"]
    DEO[DEO<br/>desk PC + printer]
    NUR[Triage nurse<br/>rugged tablet]
    DOC[ED doctor<br/>workstation]
    MGR[Hospital manager]
    TV[Waiting-room display]
  end
  subgraph Central["Central trial team"]
    PI[PI / coordinator]
    CSA[Clinical systems architect]
    BIO[Biostatistician / analyst]
    FC[Field coordinators]
    ADM[System admin]
  end
  TH((TriageHub))
  EH[eHealth Kerala<br/>UHID directory<br/><i>fake adapter</i>]
  ABDM[ABDM / FHIR R4<br/><i>export only</i>]
  AI[AI providers<br/>DeepSeek, speech-to-text<br/><i>Phase 4, de-identified only</i>]
  REP[DHS / DME, funder,<br/>ethics committee]
  DEO & NUR & DOC & MGR -->|HTTPS, own site only| TH
  TV -->|tokens only| TH
  PI & CSA & BIO & FC & ADM -->|HTTPS, cross-site by role| TH
  TH -->|UHID lookup, 2 s timeout| EH
  TH -->|FHIR bundles| ABDM
  TH -->|redacted prompts| AI
  TH -->|monthly report PDFs| REP
```
Trust boundaries: the hospital network (site devices), the public internet (central laptops, demo link), and external systems. Identifiable data never crosses to AI providers (ADR 0013).

## 2. Containers
```mermaid
flowchart TB
  subgraph Browser["Angular 22 PWA (one app, role decides screens)"]
    UI[Screens<br/>spartan/ui, AG Grid, ECharts]
    STORE[(IndexedDB via Dexie<br/>open arrivals, rule version,<br/>outbox, snapshot)]
    SW[Service worker<br/>app shell cache]
    RE[JsonLogic evaluator]
    UI --- STORE
    UI --- RE
  end
  subgraph API[".NET 10 modular monolith (one container)"]
    MODS[Modules: Identity & Devices · Registration · Triage · Rules ·<br/>Board · Trial · Research Data · Reporting · Audit · Integration · Ops · AI]
    HUB[SignalR hub]
    BG[Hosted services: outbox dispatcher,<br/>re-triage due checker, nightly reporting copy,<br/>audit hash, report generator]
  end
  DB[(PostgreSQL 18<br/>live DB, schema per module,<br/>RLS per site)]
  RDB[(PostgreSQL<br/>de-identified reporting copy)]
  MB[Metabase<br/>analyst self-service, Phase 2–3]
  OTEL[OpenTelemetry collector<br/>→ ops view, logs, traces]
  UI -->|REST JSON over HTTPS, cookie session,<br/>idempotency keys| MODS
  HUB -->|WebSocket: small changes + version| UI
  MODS --> DB
  BG --> DB
  BG -->|nightly de-identify| RDB
  MB -->|read-only role| RDB
  MODS --> OTEL
```
| Container | Tech | Responsibility | ADR |
|---|---|---|---|
| Web app | Angular 22 PWA | all screens; offline store and outbox; local rule evaluation | 0001, 0005, 0007 |
| API | ASP.NET Core .NET 10 | business rules, auth, RLS scope, outbox, SignalR, background jobs | 0002, 0009, 0010 |
| Live DB | PostgreSQL 18 | operational data, audit, outbox | 0003, 0006, 0011 |
| Reporting copy | PostgreSQL | de-identified views, data freezes | 0003 |
| Metabase | open source | analyst dashboards on the reporting copy | users-and-screens §4 |
| Telemetry | OpenTelemetry → ops view (S7) | metrics, traces, logs; no identifiers | 0002 |

### Module map and phase
| Module | Owns | Phase |
|---|---|---|
| Identity & Devices | staff, roles, devices, PIN/device credentials, display pairing | 1 |
| Registration | patients, arrivals, tokens, wristband links | 1 |
| Triage | triages, overrides, dispositions | 1 |
| Rules | rule sets, versions, golden cases, site rollout | 1 (workbench UI in 2) |
| Board | read models for board, re-triage list, display; change feed | 1 |
| Ops | health, metrics, device last-seen | 1 |
| Trial | sites, site mode, stepped-wedge schedule, switch dates | 1 (overview), 2 (control) |
| Audit | audit log, hash chain, search | 1 (writes), 2 (search UI) |
| Integration | eHealth adapter (fake), FHIR export | 1 (fake lookup; fake FHIR-shaped visit summary to eHealth, ADR 0017), 2 (FHIR export) |
| Research Data | reporting copy, freezes, exports, data dictionary, data queries | 2 |
| Reporting | hospital dashboard, daily/weekly/monthly reports, safety review, patient timeline (ADR 0039) | 2 |
| AI | providers, guardrails, evaluations | 4 |

## 3. Key flows (sequence detail in `docs/lld/phase-1.md`)
1. **Register:** DEO searches UHID (adapter, 2 s timeout) → creates arrival (idempotency key) → token printed → board/display updated via outbox → SignalR.
2. **Triage:** nurse enters Triage Format → device evaluates the rule version → nurse confirms or overrides with reason → saved locally → outbox sends → server re-evaluates, stores inputs + version + fired rules → audit → board update.
3. **Re-triage:** checker marks arrivals due by zone interval → list and board show due/overdue → new triage appended.
4. **Disposition:** doctor records outcome → arrival closed → LOS computed.
5. **Offline sync:** reconnect → outbox drains in order → server dedups by key, verifies offline signatures → conflicts flagged (S19).
6. **Nightly:** reporting copy refreshed (de-identified), audit hash written, reports generated.

## 4. Deployment views
### 4a. Demo: MacBook M4 (live demo + load tests)
```mermaid
flowchart LR
  subgraph Mac["MacBook (Docker Compose)"]
    W[web: nginx + Angular build]
    A[api: .NET container]
    P[(postgres 18<br/>full dataset)]
    R[(reporting copy)]
    O[otel collector]
    K[k6 load runner]
  end
  BR[Browser windows in device frames:<br/>tablet, desk PC, doctor, TV] --> W
  W --> A --> P
  K --> A
  CT[Cloudflare Tunnel<br/>only during a live session] -.-> W
```
### 4b. Shareable link (free, ADR 0004 as revised by ADR 0021)
```mermaid
flowchart LR
  V[Visitor] -->|HTTPS| RN
  subgraph RN["Render Free web service: one container, sleeps after 15 min idle"]
    NG[nginx: Angular app,<br/>/api, /health, /ehealth/] --> API[.NET API]
    NG --> EH[eHealth stand-in]
    LF[Live feed: 7 sites, real time] 
  end
  API --> NE[(Neon Free<br/>roles by SQL, 0.25 CU)]
  LF --> NE
  API --> EH
  CJ[cron-job.org<br/>10-min ping 08:00–21:00 IST] -->|/health/live, no DB| NG
  GH[GitHub main] -->|render.yaml, build on merge| RN
```
### 4c. Production shape: KSDC (designed, not deployed)
```mermaid
flowchart LR
  subgraph HN["Hospital network (KSWAN?)"]
    DEV[Registered site devices]
  end
  subgraph KSDC["Kerala State Data Centre VMs"]
    WAF[WAF / reverse proxy, TLS] --> APP1[API + web container]
    APP1 --> PG[(PostgreSQL primary)]
    PG -->|WAL archiving| BK[(Backups, off-VM)]
    PG --> PGR[(Reporting copy)]
  end
  EDGE[Lead site: Dell R360<br/>backup / edge]
  DEV -->|HTTPS| WAF
  BK -.-> EDGE
  APP1 -.->|later| EH[eHealth Kerala API]
```
### 4d. Azure (IaC only, never run)
Bicep in `deploy/azure`: Azure Container Apps (web public, API inside only) + Azure Database for PostgreSQL Flexible Server on a private network + Key Vault + Container Registry + Log Analytics with alerts. `deploy/azure/check.sh` builds and lints it offline, also in CI. No workflow deploys it. Guide, costs and gaps: `deploy/azure/README.md`.

## 5. Cross-cutting
- **Security:** registered devices, per-person identity, PIN resume, CERT-In 15-min server re-auth, cookie session, RLS, audit hash chain (ADRs 0006, 0009, 0011). Threat model: `docs/security/threat-model.md`.
- **Clinical safety:** rule versions with sign-off, server re-evaluation, override reasons, re-triage reminders, stale-data banner on offline devices. Hazard log: `docs/clinical-safety/hazard-log.md`.
- **Privacy:** identifiers only in the live DB; reporting copy de-identified; no identifiers in logs. Plan: `docs/data-protection.md`.
- **Observability:** OpenTelemetry traces with correlation ids; ops view shows req/s, p95, errors, sync backlog, connected clients, device last-seen.
- **Configuration:** environment variables only; same image everywhere.
- **Time:** stored UTC, shown IST; device and server times both kept (ADR 0005).
