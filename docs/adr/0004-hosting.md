---
status: accepted
date: 2026-10-25
---

# 0004 Hosting: Mac for demo and load tests, free cloud link on demand, KSDC shape for production, Azure as code only

## Context
Hard rule: **zero spend**, no card on any new service. Three needs: (1) a full-power live demo and load tests; (2) a link anyone can click from a resume or WhatsApp; (3) a credible production story for KSDC (Kerala State Data Centre: plain VMs, no managed cloud; one Dell R360 edge server at the lead site). Oracle Always Free was dropped after sign-up failed; Hugging Face Spaces was ruled out (Docker needs a paid plan, port 5432 blocked); Cloud Run and Azure Container Apps need a billing card (R6, `internal research notes`).

## Decision
**1. Live demo and load tests: the MacBook (M4, 16 GB).** The full stack runs in containers (Docker Compose on Docker Desktop or OrbStack, both free for personal use) with the full synthetic dataset (2 years × 7 sites). k6 runs the load profiles there. Device views (tablet, desk PC, doctor, TV) are browser windows. Cloudflare Tunnel (free) gives a public URL only during a live session. No dependence on venue internet.

**2. Shareable link: Cloudflare Pages + Render Free + Neon Free**, warmed only when the link is circulating.
- Angular app on Cloudflare Pages (static, never sleeps).
- .NET API on Render Free (0.1 CPU / 512 MB; sleeps after 15 min idle, ~1 min wake; 750 hours/month). Only this one service runs on Render.
- PostgreSQL on Neon Free (1 GB per project; scales to zero after 5 min, wakes in ~1 s; hitting a limit suspends, never bills). The hosted copy carries a **trimmed dataset under 800 MB** (3–6 months × 7 sites).
- **Cold-start plan:** the app ships a static synthetic snapshot and renders from it at once; a status chip shows "Connecting to live server…", then switches to live data without a reload. To the app a cold start is "offline for a minute" (ADR 0005). After ~5 s one honest line explains free hosting.
- **Keep-warm:** cron-job.org pings `GET /health/live` (no database access) every 10 min, 08:00–23:00 IST, only while the link is circulating (~450 of 750 hours); also started 2 h before a demo. Neon is never pinged.
- **Never load-test the free tier.** Load results shown on the link are reports from Mac runs.

**3. Production shape: KSDC VMs.** The same containers on Linux VMs (app + PostgreSQL + reverse proxy), the lead-site R360 as backup/edge. Written up in `docs/hld.md` (deployment view); not deployed.

**4. Azure as code, not run.** Bicep for Azure Container Apps + Azure Database for PostgreSQL Flexible Server validated offline (`bicep build`, lint) by `deploy/azure/check.sh`, also in CI. Guide: `deploy/azure/README.md`. No Azure account is charged.

## Considered options
| Option | Why not |
|---|---|
| Oracle Always Free VM | Best free VM, but sign-up failed twice; dropped. |
| Hugging Face Docker Space | Docker Spaces need a paid plan; outbound 5432 to Neon blocked. |
| Google Cloud Run, Azure Container Apps | Free grants, but a billing card is required. |
| Koyeb, Northflank, Fly.io | Card required. |
| Railway | Trial credit, then paid. |
| Supabase | Pauses after ~a week idle and is a whole backend kit; we only need Postgres. |
| A cheap VPS | Costs money. |

## Consequences
- The always-on link is slow for the first second (Neon) or minute (Render) after sleep; the cold-start plan hides it.
- Two datasets: full on the Mac, trimmed on Neon; the generator (ADR 0008) must produce both.
- Configuration is by environment variables only, so the same image runs on the Mac, Render, KSDC or Azure.
- The Azure story is "IaC written and validated, live demo kept at ₹0"; drill-down answers go into InterviewPrep cards.

## Defending it (likely drill-downs)
- *Why not deploy to Azure if you wrote the Bicep?* Cost rule for a portfolio project; the IaC is validated and the image is cloud-neutral.
- *How do you handle cold starts?* Stale-while-revalidate from a static snapshot plus the offline-first store; a scheduled ping that avoids the database.
- *What does production at KSDC look like?* Containers on VMs behind the hospital network, nightly backups, restore drill, the R360 as edge/backup at the lead site.

## Revisions
- 25 Oct 2026, from R10 (`internal research notes`):
- Cloudflare Pages `_redirects` cannot proxy to another domain; a hand-written **Pages Function** can proxy HTTP (100,000 Function requests/day free; static files stay unlimited). WebSocket proxying through a Function is not documented: a build-step spike tests it, else the hosted demo uses 10 s polling (ADR 0010).
- Render Free accepts WebSockets; inbound messages on an open WebSocket count as traffic, so a viewer with the app open keeps the API awake.
- Neon Free offers PostgreSQL 18.
- 25 Dec 2026, the Azure files are written (`deploy/azure`), never deployed:
- **No deploy workflow.** A workflow that can deploy can also spend money by mistake. A person runs each step by hand from the guide.
- The API uses TCP inside Container Apps. The HTTP entry picks an app by the `Host` header, and our nginx keeps the public name there.
- One API copy, because live updates have no backplane (ADR 0010).
- Azure's own backup (any second of the last 35 days) stands in for pgBackRest (ADR 0047).
- No Application Insights: its built-in OpenTelemetry agent for Container Apps is a preview. Logs go to Log Analytics; traces go nowhere yet.
