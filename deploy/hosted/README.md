# Hosted demo (step 1.14, ADR 0021)

One free Render web service runs everything in one container (`Dockerfile`): nginx serves the app and forwards `/api`,
`/health` and `/ehealth/`; the API; the eHealth stand-in; the live feed that keeps synthetic patients arriving at all seven
sites. The database is a free Neon project. Every merge to `main` that touches code rebuilds and redeploys it (`render.yaml`).
Synthetic data only.

| Piece | Free limit | What we use |
|---|---|---|
| Render web service | 750 h/month per workspace, 512 MB, 0.1 CPU, sleeps after 15 min idle | ~13 h/day with the pinger (~400 h/month), plus visits outside it |
| Neon project | 100 CU-hours/month, 1 GB | awake while Render is (the API polls it): 13 h × 0.25 CU = 3.25 CU-h/day, ~98 in a 30-day month: just inside, so the pinger window stays 08:00–21:00 |
| Render builds | build minutes per month | only merges that touch code (`buildFilter`) |
| cron-job.org | free | one job, every 10 min, 08:00–20:50 IST |

## One-time setup (him; about 20 minutes)

Never paste a password or connection string into a chat: it goes only into the provider's dashboard.

### 1. Neon: a new project
1. Open https://console.neon.tech and sign in.
2. Click **New project**. Name: `triagehub-demo`. Postgres version: **18**. Region: **AWS Asia Pacific (Singapore)**. Click **Create**.
3. On the project page click **Connect** (top right). In the box that opens: Branch `main`, Database `neondb`, Role
   `neondb_owner`, and switch **Connection pooling** **off**. Click **Copy snippet** next to the connection string
   (it starts `postgresql://neondb_owner:` and ends `sslmode=require...`). Keep it on the clipboard for step 2.6.
4. Limit the compute so the free hours last: left menu **Branches** → **main** → in **Computes**, click **Edit** on the
   primary compute → set the size to **0.25 CU** (both ends of the slider if it shows a range) → keep **Scale to zero** on →
   **Save**.

### 2. Render: the blueprint
1. Open https://dashboard.render.com and sign in.
2. Top right **+ New** → **Blueprint**.
3. Under **Connect a repository**, find `bharath-v-nair/triagehub`. If it isn't listed (the repo is private): click
   **Configure account** under GitHub → on GitHub choose **Only select repositories** → add `triagehub` → **Save** → back on Render.
4. Click **Connect** next to `triagehub`. Blueprint name: `triagehub-demo`. Branch: `main`.
5. Render reads `render.yaml` and lists one service, `triagehub-demo` (Free, Singapore).
6. It asks for **DATABASE_URL**: paste the Neon string from step 1.3. The three passwords are generated for you.
7. Click **Deploy Blueprint**. The first build takes ~15–20 minutes (it builds the app and the API).
8. When the service shows **Live**, click it; its address is at the top, e.g. `https://triagehub-demo.onrender.com`
   (Render adds letters if the name is taken). Send that address to the build session, not the password.
9. Open the address: the demo start screen, one tap per role. There is no password and no PIN: every patient is made up. (To shut the site behind one shared password again, add the variable `DEMO_GATE_PASSWORD` under **Environment**; user name `demo`.)
10. Check the free hours: workspace menu (top left) → **Billing** → the **Free instance hours** line. If his other free
   service (AIPhysioTracker) is kept awake by its own pinger, both share the 750 hours: pause that pinger until December.

### 3. cron-job.org: keep it awake 08:00–21:00 IST
1. Open https://console.cron-job.org and sign in (or **Sign up**, free; confirm the email).
2. **Settings** (left) → **Time zone**: **Asia/Kolkata** → **Save**.
3. **Cronjobs** → **Create cronjob**.
4. Title `triagehub keep-warm`. URL: the Render address + `/health/live`, e.g. `https://triagehub-demo.onrender.com/health/live`.
5. Execution schedule: **Custom** → Minutes: every **10** (0, 10, 20, 30, 40, 50); Hours: **8 to 20**; every day, every month.
   (Wider hours run Neon's free compute out before the month ends: see the table above.)
6. Turn on **Notify me when it fails** (email). Click **Create**.
7. On a demo morning it starts pinging at 08:00, so the service is warm by 10:00. For an earlier demo, open the address yourself an hour before.

### 4. A new setting on a service that already runs
A variable added to `render.yaml` may not reach a service that already runs. Before the merge, add it by hand: `triagehub-demo` →
**Environment** → **Add Environment Variable** (**Generate** for a password) → **Save**. An optional feature's setting must also be
safe to miss: `start.sh` logs `Feature off: …`, the feature's screen says it is not available, and everything else starts.
Today that is `TRIAGEHUB_ANALYST_PASSWORD` (Pilot data). Only the settings triage needs stop the start.

## Cold-start smoke (after a forced sleep)

Force a cold start: Render → `triagehub-demo` → **Manual Deploy** → **Restart service** (or leave it unpinged for 20 minutes). Then:

```bash
deploy/hosted/smoke.sh https://triagehub-demo.onrender.com
```

It waits for the wake-up, then checks the app shell and headers, the eHealth stand-in, the demo start screen, a doctor sign-in through its routes and that the S01 board has a patient who arrived in the last 90 minutes. It prints counts and times only.

## How it starts (`start.sh`)
1. Creates or updates the roles `triagehub_owner`, `triagehub_app`, `triagehub_system` with SQL (`roles.sql`; ADR 0006: none bypasses RLS).
2. On a new commit only: the migration bundles (as owner), then `dev-seed.sql` (as system; `dev-logins.sql`, with its known passwords and device codes, is not loaded).
3. Starts the stand-in, the API, the live feed (low priority) and nginx; if one stops, the container stops and Render restarts it.

The live feed (`tools/Synthetic live`) starts 12 hours before the last arrival it wrote (12 hours before now on an empty
database, at most 48), so a morning wake-up shows a full ED;
each hour is generated from the seed and the hour, and every write skips rows already there, so restarts add nothing twice.
After a sleep longer than 48 hours it cannot play the open stays on, and nobody closes a patient that a visitor registered. So
with `--close-old true` (only this image passes it) the feed closes every visit open for more than 24 hours, at the start and
then once an hour. It must never run on real data: there a person checks who has left (ADR 0024).

With the analyst password set, two loads follow in the background, once per database, with a limited number of tries: the pilot's 13 weeks
([ADR 0030](../../docs/adr/0030-simulated-pilot-b.md)) into a second database, `<database>_pilot`, then the study's rows. The
pilot has its own database because its weeks would clash with the study's at the same hospital. Its file is generated with the
image and streamed in, because generating it here would need too much memory. A new version migrates that database too. The
database gets its name when it is complete; until then the Pilot data screen says the data is not ready.

Measured with the cold-start test on 24 December 2026, on a laptop: the pilot's database is 74 MB, both databases together
225 MB with 12 hours of the live feed (the free limit is 1 GB; the live feed adds rows every day). The container used at most about 205 MB of its 512 MB
(sampled every second, without the file cache), and the memory limit stopped no process.

## Run it locally (the same image)

```bash
docker build -f deploy/hosted/Dockerfile -t th-hosted .
docker run --rm -p 10000:10000 -e DB_SSL_MODE=Disable -e DATABASE_URL=postgresql://admin:admin@host.docker.internal:5433/demo \
  -e TRIAGEHUB_OWNER_PASSWORD=o -e TRIAGEHUB_APP_PASSWORD=a -e TRIAGEHUB_SYSTEM_PASSWORD=s -e TRIAGEHUB_ANALYST_PASSWORD=n th-hosted
# then http://localhost:10000 (no gate unless DEMO_GATE_PASSWORD is set)
```

`DATABASE_URL` must be a role that can create roles and owns the database (Neon's `neondb_owner` is one), not a superuser.

## Demo sign-in and what is switched on
The container runs as **Production** with `Demo__Enabled=true` (`start.sh`). That one setting maps four routes:
`/api/v1/try`, `/api/v1/try/info`, `/api/v1/try/device` and `/api/v1/try/session` (`HostedDemoEndpoints.cs`). The app's start
screen uses the last two: one tap signs a visitor in as Desk, Nurse, Doctor, Coordinator or Analyst, or registers a TV (staff
board, waiting room). Nobody types the PIN, and the screens never lock (ADR 0052). Admin and the hospital manager are not offered.
The start screen and the role bar are in the web app only when the page carries the mark `triagehub-demo`. This Dockerfile writes
it before the web build, and `web/scripts/check-no-demo.mjs` fails any other build that has it. **A browser that is stuck** on
an old copy: open the address + `/api/v1/try`. It empties what the browser kept and goes to the start screen. The setting is off by default, so any other deployment answers 404 on all four. The dev
routes (`/api/v1/dev…`) stay Development-only and are absent here, and the test logins file is not loaded, so no password or
device code of the repo works on the live link. `HostedDemoSignInTests` proves each of these.

## Check after the first deploy
- Render's proxy must put the visitor's address last in `X-Forwarded-For` (nginx `real_ip`): open the app, then in Render →
  **Logs** the `/api/` lines should start with your own public address, not a `10.x` one. If not, every visitor shares one
  rate-limit bucket (60 a minute); tell the build session.
- Memory: Render → **Metrics** → memory stays under ~450 MB after the first backfill.

## Cold-start test (CI)
`deploy/hosted/cold-start-test.sh` builds the image, starts it cold against a fresh Postgres 18 whose admin role is like
Neon's (creates roles, owns the database, not a superuser), runs the smoke with the gate, restarts it and checks that the
second start skips migrations and writes no arrival twice.
