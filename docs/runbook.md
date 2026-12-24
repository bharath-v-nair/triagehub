# Runbook: when something breaks

Who this is for: whoever is on call (today: one engineer). Each section is a checklist. Scope: the hosted demo (Render free + Neon free,
ADR 0021, 0028) and, where it differs, what a real hospital deployment would do. The demo holds synthetic data only.

On your own server ([server-guide.md](server-guide.md)): start with `deploy/server/check.sh`, then `deploy/server/th logs --since 1h api`.

Terms. **RPO** (recovery point objective): how much recent data we may lose. **RTO** (recovery time objective): how long we may be down.
**Expand/contract**: a way to change the database in two safe steps (see § 3).

## 1. The site is down (the "3 AM" list)

1. Open `https://triagehub-demo.onrender.com/health/live`. It never touches the database.
   - No answer or 5xx: the container is down or still waking (free Render sleeps after 15 min idle; a cold start takes about a minute). Go to step 3.
   - `Healthy`: the web server and API process are up. Go to step 2.
2. Open `/health/ready`. It needs the database.
   - `Unhealthy` with `/health/live` healthy: the API cannot reach Neon. Open the Neon status page (https://neonstatus.com) and the Neon console: is the project suspended (free hours used up) or the compute starting? If Neon is fine, check the connection string in Render → service → Environment (`DATABASE_URL`).
3. Render dashboard → `triagehub-demo` → **Logs**. Look for the last lines before the stop. `deploy/hosted/start.sh` stops the whole container if any of its four processes (stand-in, API, live feed, nginx) exits, and Render restarts it. A restart loop means one process fails on start: read its error.
4. Did it start failing right after a deploy? Do § 2.
5. Is the data damaged or gone? Do § 4.
6. Nurses on a real deployment: the tablets keep working offline and queue saves (outbox). Paper triage is the fallback; nothing is lost while the outbox stays on the tablet. After recovery, check Ops → devices for stuck backlogs.

What a short database stop looks like (practice, 24 Dec 2026): `57P01` in the API log, a second of failed requests, `/health/ready` unhealthy, then all of it back without help. Since 25 Dec these requests get a 503 and one warning each, `Request answered 503: no database connection (<reason>)`. The reason `pool_exhausted` is another case: the database is up, but slow queries or a leak hold every connection. If it is not back after a minute, it is not this case. Write-up: `docs/incidents/2026-12-24-database-restart.md`.

**Who tells you.** `deploy/ops/watch-ready.sh` asks `/health/ready`, which needs the web server, the API and the database. It sends one message when it stops answering for a minute, one every hour while it is down, and one when it is back.
- **Hosted demo:** `.github/workflows/watch-demo.yml` runs it hourly from 08:47 to 19:47 IST. A failed run is the alert, and GitHub mails it. GitHub can start a scheduled run late or skip it, and stops the schedule of a public repository after 60 days without activity.
- **A real deployment:** run it every 2 minutes from **another** machine, because a dead server cannot report itself. Send the messages to the chat of the person on call. In the crontab, the webhook gets its own line: on a job line cron would cut it at a `%`.
  ```
  ALERT_URL=https://<chat webhook>
  */2 * * * * /opt/triagehub/watch-ready.sh https://<address>
  ```
- **Test the alert, not only the script:** when you set it up, stop the API for three minutes and check that the message reaches a person. For the demo, check once that GitHub's mail about a failed run arrives: it goes to one account, by that account's notification settings.
- **What it does not see:** an app that is slow but answers within 10 seconds, a full disk, a failed backup, and its own death. If the watching machine stops, nobody is told.

## 2. A bad release

Symptom: it worked before the last merge to `main`; Render redeployed on merge (`autoDeploy: true`).

1. Render dashboard → `triagehub-demo` → **Events** (or **Deploys**) → find the last good deploy → **Rollback**. Render redeploys that image without a rebuild.
   - Free-tier limit: Render keeps only a short history of deploys for rollback on a free service (about the last two, unverified: the Deploys list shows what is offered). If the good one is older, roll forward: `git revert <merge commit>` on `main`, merge, let it deploy.
   - Rollback may turn auto-deploy off for the service (unverified: check the service settings after a rollback and turn it back on once the fix lands).
2. The database does not roll back with the code. That is safe only if every migration follows § 3.
3. Afterwards: write the cause and the prevention in the PR that fixes it ("Problems hit").

## 3. Migrations: why a rollback never needs a "down"

Rule (expand/contract): a migration may only **add** things (a nullable column, a new table, an index) in the release that needs them. The code of the release before it must still run on the changed database. Only a later release, after the old code is gone for good, may **remove** things (the "contract" step).

Why: a code rollback leaves the database at the new version. If the new schema only added things, the old code ignores them and works. So we roll back code, never the database. A down-migration run on production data would delete columns that already hold data.

Consequences:
- A rename is three releases: add the new column and write to both; move reads and backfill; drop the old column.
- A release that both drops a column and ships code that stops using it cannot be rolled back. Review rejects it.
- The test `MigrationTests` proves migrations apply and revert on an empty database. That protects development; it is **not** the production rollback plan.
- If a destructive step is unavoidable: take a dump first (`deploy/ops/backup.sh`), and treat the restore in § 4 as the way back.

## 4. We lost the database (or damaged the data)

Pick the smallest recovery that works.

**A. Damage in the last 6 hours (a bad delete, a bad migration), Neon.** Neon's instant restore can rewind a branch to a point in its history. On the **Free plan the history window is 6 hours, capped at 1 GB of changes**, and Free allows **1 manual snapshot** and no scheduled backups. Source: Neon, *Plans*, https://neon.com/docs/introduction/plans, "Plan overview" and "Plan features" (checked 11 Dec 2026). Steps: Neon console → project → the branch's **Restore** (instant restore) page → choose a time before the damage → restore. Neon keeps the pre-restore state as a backup branch.
   Not a backup in the sense of a copy you hold: it vanishes with the project and ends after 6 hours.

**B. Older than 6 hours, or the project is gone: restore our own dump.**
1. Get the newest dump file (`triagehub-<UTC time>-<version>.dump` + `.manifest`). Where dumps are kept is a decision for the deployment; for the demo, run `backup.sh` before risky changes and keep the file on the laptop (never in git).
2. Create a new empty Neon project (Postgres 18) and a database. Create the three roles with `deploy/hosted/roles.sql` (the dump holds data, not roles).
3. Restore, as the admin role:
   ```bash
   DATABASE_URL='<admin url of the empty database>' deploy/ops/restore.sh path/to/triagehub-<time>-<version>.dump
   ```
   It refuses a database that is not empty, then checks row counts per table, migration version per module, that row-level security is still forced, that the audit log matches its chain, and that the chain holds the heads in the manifest. Any `FAIL` line means do not go live.
4. Put the new connection string into Render (`DATABASE_URL`) and redeploy. Check `/health/ready`.

**Taking a dump** (before a risky change, or on a schedule once one exists):
```bash
DATABASE_URL='<admin url, direct not pooled>' APP_VERSION=<commit SHA> deploy/ops/backup.sh
```
Run it on a quiet database (no writes during the dump), or the manifest counts will not match. It must be the admin role: the app roles are filtered by row-level security and would produce an incomplete dump. Free-tier note: a dump counts toward Neon's monthly data transfer.

**C. A deployment on our own servers: restore to any minute of the last 14 days** (ADR 0047; not the hosted demo, which uses A and B). PostgreSQL writes every change to a log file first (the WAL). With `deploy/backup/compose.yaml` those files go to the backup folder, encrypted, at least every 60 seconds while there is work, beside one full backup a week and one small one a day.

Below, `dc` stands for `docker compose -f compose.yaml -f deploy/backup/compose.yaml`, with `BACKUP_PASSPHRASE` and `BACKUP_PATH` set as in the deployment.

1. **Mistake (a bad delete, a bad release):** stop the writes first: `dc stop web api`. Find the time just before the mistake, in the audit log or the API log. If it was only a moment ago, wait two minutes: the last log file must be sent first.
   **Machine lost:** go to a new machine that can read the backup folder. You need the passphrase and the deployment's settings file: the restored database keeps its old passwords. Use `latest` as the time.
2. Restore into a new volume. The running database is not touched. Write the time with its offset (`+05:30`):
   ```bash
   RESTORE_VOLUME=triagehub_restored dc run --rm restore '2026-12-24 10:42:00+05:30'
   ```
   It refuses a volume that holds data and a time without an offset. It checks that row-level security is forced and that the audit log matches its chain. Any `FAIL` line means do not go live. A time that the log files do not reach is an error, not a silent earlier state. After a failed try, use a new volume name.
3. Go live: set `POSTGRES_VOLUME=triagehub_restored` in the deployment's settings, then `dc up -d`. **After a bad release, check out the version before it first:** `up` runs the migrations of the version you have. Keep the old volume until somebody has looked at what was entered after the chosen time: those rows are only there.
4. Check: `dc exec backup /opt/backup/status.sh` prints `ok`, and `/health/ready` is `Healthy`. Then make a new full backup: `dc exec backup pgbackrest --stanza=triagehub --type=full backup`.

**Before the first use on a stack that already has data:** `docker volume ls` must show the volume named in `POSTGRES_VOLUME` (default `triagehub_postgres-data`). Another name would start an empty database beside the old one.

**Every day:** the `backup` service must be healthy (`dc ps`). It turns unhealthy when the newest backup is older than 26 hours, or a log file waits more than 5 minutes. Nothing sends a message by itself: connect this to the hospital's monitoring. Do not ignore the second one: PostgreSQL keeps the files it cannot send, so the disk fills and the database stops.

## 5. Incident clock (a real deployment, not the demo)

If the incident may involve personal data or a security breach: CERT-In Directions 2022 require reporting within **6 hours** of noticing. Order: contain → report to CERT-In (incident@cert-in.org.in) within 6 h → assess personal-data impact → from May 2027 inform the Data Protection Board and the affected people, details within 72 hours → write it all down. Contacts and the full flow: `docs/data-protection.md` § incident. Keep security and audit logs at least 180 days (CERT-In), one year (DPDP Rule 6).

## 6. RPO and RTO: claimed vs measured

| | Claimed (`docs/nfr.md` N17) | Measured / true today |
|---|---|---|
| Production RPO | 15 min (WAL archiving) | Built (ADR 0047), for a deployment on our own servers. Drill: **41 to 43 s** lost when the machine is gone |
| Production RTO | 1 h | Restore steps measured below; the rest (VM, DNS, people) not measured |
| Demo RPO | 24 h | In practice: 6 h of Neon history, otherwise the last manual dump (none scheduled). Honest answer: demo data is synthetic and regenerates, so RPO is not needed |
| Demo RTO | n/a | Rollback in Render: minutes; empty-database rebuild: one redeploy (`start.sh` migrates and seeds) |

Restore drill (runs in CI on every build: `RestoreDrillTests`, postgres:18 container, synthetic data; the job summary shows the numbers). First measurement, 11 Dec 2026, on a laptop: 72 synthetic arrivals plus the seed, **backup 0.2 s, restore 0.3 s**. That is a tiny database. The number shows the procedure works; it does not predict the time for a year of real data.

Second measurement, 24 Dec 2026, on a MacBook Air M4 (16 GB, PostgreSQL 18 in Docker), demo data of 120 days × 7 sites: 137,680 arrivals, 399 MB, 11,100 audit chain links.

| Step | Time |
|---|---|
| `backup.sh` (dump of 48 MB and its manifest) | 6.5 s |
| `restore.sh` into an empty database, all five checks passed | 9.7 s |

The Mac was still busy from the load test before it (load average 17 on 10 cores), so a quiet machine should not be slower. Both databases were on one disk: copying the dump to another machine, making the server and changing the address are not in these times. They show that the restore step is a small part of the 1 h RTO at this size. They do not prove the RTO.

**Restore to a chosen time** (`deploy/backup/drill.sh`, in CI on every build; the job summary shows the numbers). The drill writes a mark every second, deletes all devices "by mistake", goes on writing for 90 seconds, kills the database and deletes its volume. Then it restores. Measured on 24 Dec 2026 on the same MacBook Air, both volumes on one disk:

| Database | Lost with the machine | Restore to a time | Restore to the newest state |
|---|---|---|---|
| 14 MB | 43 s | 6 s | 10 s |
| 462 MB, first run | 42 s | 3 s | 4 s |
| 462 MB, second run | 41 s | 4 s | 4 s |

What this does not show: a backup folder on another machine over a network, a database under full load, and the time that people need to decide. The drill's backup folder is a volume on the same machine; a real deployment must set `BACKUP_PATH` to another machine, or a lost disk takes both.

## 7. The audit log was changed
You are here because live ops says "The audit log was changed", or `verify-audit.sh` or a restore printed FAIL for the audit log.

1. **Repair nothing, delete nothing.** The database as it is now is the evidence. Take a dump of it (§ 4) and store it apart from the normal backups.
2. **Find out what does not fit.** Use the admin role, and give the manifests of earlier backups from the place where the database's administrators cannot write:
   ```bash
   DATABASE_URL='<admin url>' deploy/ops/verify-audit.sh path/to/triagehub-*.manifest
   ```
   | It says | It means |
   |---|---|
   | `row_changed`, `row_removed` | a log row was edited or deleted after it was written |
   | `row_unlinked` | a row was put in without the trigger |
   | `link_missing`, `link_changed` | the chain itself was edited |
   | "rewritten or cut" | the chain is shorter than, or different from, the one an earlier backup saw |
3. **Bound the time.** It depends on what step 2 said.
   - "Rewritten or cut": the manifests that do **not** fit saw the old chain, so they are from before the change. The newest of them is the last backup with the true log. Later manifests fit because they already saw the false chain. The application log has the heads for every hour ("Audit chain head") and narrows it down in the same way.
   - A row or link problem: every manifest may fit, so they give no time. Restore older dumps into a separate database and compare the row there.
4. **Treat it as a security incident:** § 5 has the clock. Only an owner or admin connection can do this; the API's roles have no right to. Change those passwords and look at who used them.
5. **Get the old rows** from the dump found in step 3, restored into a separate database. Compare; do not copy them back over the evidence.
6. The screen shows the result of the last check. After the case is closed and written down, the system owner decides whether to go on with the database or with the restored one. Then end the alarm, as the owner role: `select audit.close_case(<id of the check you looked at, from audit.chain_check>, 'what was found, who decided, where it is written down');`. If rows are still changed or missing, the next nightly check raises it again: that is right while the log is not whole.

A correct restore of an older dump does not raise this alarm: it brings its own check history with it.
