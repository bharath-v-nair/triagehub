# Run TriageHub on your own server

For the person who runs servers for a hospital. One Linux machine, Docker Compose, no cloud service. About an hour.

**Read this first.** The software has not been approved for the care of patients, and no hospital has run it on this setup. Use made-up patients until your organisation has decided otherwise (`docs/clinical-safety/hazard-log.md`). What was tried and what was not is listed [at the end](#what-was-tried).

## What you get
| Container | Does | Reachable from |
|---|---|---|
| `proxy` (Caddy) | HTTPS | the network, ports 443 and 80 (80 only sends browsers to 443 and refuses API calls) |
| `web` (nginx) | the app's files, passes requests on | the other containers |
| `api` (.NET) | everything else | the other containers |
| `postgres` | the data | the other containers |
| `backup` | copies of the database, all day | nobody |

Below, `th` is `deploy/server/th`: `docker compose` with this server's files and settings. Run the commands in the project folder.

## 1. The machine
- A Linux server that Docker supports, such as Ubuntu 24.04 LTS, with Docker Engine and its Compose plugin: https://docs.docker.com/engine/install/
- To start: 4 processor cores, 8 GB of memory, 100 GB of encrypted disk. This is an estimate, not a measurement.
- The right time from your time server (`timedatectl` must say `System clock synchronized: yes`). Waiting times and sign-in codes depend on it.
- Open ports: 443 and 80 for the hospital's network, SSH for the administrators only. Docker opens the ports it publishes **past `ufw`**, so set the limit in the network's firewall. The database publishes no port.
- A folder on **another machine** for the backups, mounted at `/mnt/triagehub-backup`. The database's user must be able to write there: `sudo chown 999:999 /mnt/triagehub-backup`.

```bash
git clone https://github.com/bharath-v-nair/triagehub.git /opt/triagehub && cd /opt/triagehub
```

## 2. The settings
```bash
deploy/server/new-env.sh triage.example.org
```
This writes `deploy/server/.env` with new random passwords. Put a copy in your password safe. **Without `BACKUP_PASSPHRASE` no backup can be read, and without the passwords a restored database cannot be opened.** Change a database password only together with the role's password in the database.

The containers use the addresses 172.30.0.0/24 among themselves. If your network uses them too, set another range in `INTERNAL_SUBNET`, before the first start.

## 3. The certificate
Tablets need HTTPS: the app does not keep a sign-in without it. Your name server must point the name to this machine. Choose one:

- **A certificate from your organisation** (usual inside a hospital). Put `server.crt` (with the certificates between it and the root) and `server.key` into `deploy/server/certs/`. Every device must trust the organisation's root certificate. To renew, replace the files and run `deploy/server/th restart proxy`.
- **A public name.** Set `TLS=you@example.org` in `.env`. Caddy then gets a certificate from a public authority and renews it. The internet must reach ports 80 and 443 for that.

The proxy accepts TLS 1.2 and 1.3 only. Traffic between the containers is not encrypted; it stays on this machine.

## 4. Start
```bash
deploy/server/th up -d --build --wait --wait-timeout 900
```
The first build takes several minutes. If the command ends with an error, `deploy/server/th logs backup postgres api` says why; a backup folder that user 999 cannot write to is a likely cause. Then `deploy/server/th ps -a` shows `migrate` as `Exited (0)` and the others as running.

**Backups** start by themselves: every change within about a minute, a small backup a day, a full one a week. How to restore, and what to look at every day: [runbook, section 4C](runbook.md#4-we-lost-the-database-or-damaged-the-data). There, `dc` is `deploy/server/th`. Do one restore into a new volume before the first real day. A backup that nobody has restored is only a hope.

## 5. The first hospital and the first administrator
```bash
deploy/server/setup.sh hospital S01 "District Hospital"
deploy/server/setup.sh admin asha.admin "Asha" S01
```
The second command shows a password, an authenticator key and a device code, once. Within 15 minutes:
1. On the administrator's laptop, open `https://triage.example.org`. The page says **Connect this device**. Type the device code.
2. Add the key to an authenticator app by hand (time-based, 6 digits).
3. Choose **Central team** and sign in with the name, the password and the code from the app.
4. Open **Setup**. Make a second administrator, then the staff and a code for each device.

A TV for the staff wall board works the other way round: open `/wall` on the TV, and type the code it shows into Setup.

Lost the only administrator? Run the `admin` command again with another name. Whoever controls this server can always do that, so limit who does. Each run leaves a row in the audit log.

A hospital starts with the newest published triage rules. New hospitals come from this command; Setup changes only their names.

## 6. Updates
Read the changes first. Then, at a quiet hour:
```bash
deploy/server/th exec backup pgbackrest --stanza=triagehub --type=full backup
git rev-parse HEAD          # write this down: it is the way back
git fetch && git checkout <commit>
deploy/server/th build --pull
deploy/server/th up -d --wait
deploy/server/th up -d --wait --force-recreate web proxy    # they read their settings files only at the start
deploy/server/check.sh
```
The database is changed first, then the app starts again. The app is away for about a minute; tablets keep working and send their entries afterwards.

**Back to the old version:** check out the commit you wrote down, `build`, then the same last three commands. The database stays as it is, and the old version works with it ([runbook, section 3](runbook.md#3-migrations-why-a-rollback-never-needs-a-down)).

Every month, also without a new version: the security updates of the operating system, then `deploy/server/th pull --ignore-buildable`, `build --pull` and `up -d --wait` for those of the images. The proxy has a fixed version; a newer one comes with an update of the project. A new major version of PostgreSQL needs its own plan; it is not covered here.

## 7. Monitoring
```bash
deploy/server/check.sh
```
It prints `ok`, or one line per problem and exit code 1. It looks at the app and its database, the containers, the backups, the disks (80% full) and the certificate (the right name, 21 days left). **Let your monitoring run it every 5 minutes and call a person.** Nothing here sends a message by itself.

Also ask from **another** machine whether `https://triage.example.org/health/ready` says `Healthy`, and let that check verify the certificate: a dead server cannot report itself, and a tablet refuses a certificate that `check.sh` on the server accepts.

- What happened: `deploy/server/th logs --since 1h api`. The API's log holds no patient names. The database's own log can show values from a change that failed, so treat it as patient data. The app's four containers keep 200 MB each, then the oldest lines go. Rules that ask for 180 days of logs need a copy on a log server.
- Who did what: the audit log, in the app under **Timeline**.
- Devices that do not send their entries: **Live ops** in the app.
- Traces and figures: set `OTLP_ENDPOINT` to your OpenTelemetry collector.
- Something is broken: [the runbook](runbook.md).

## What is not ready
- **eHealth is not connected.** The search finds three made-up people, and visit summaries wait in a queue. A connection needs `EHEALTH_ADAPTER=Http`, its addresses and `EHEALTH_SENDER=true`; it was tried only with our own stand-in.
- The AI features are off.
- **A TV for the waiting room cannot be connected**: the display has no screen that shows its pairing code yet. The staff wall board has one.
- One machine is one point of failure. If it dies, you restore on another one, and the wards use paper until then.
- The operating system, the network and the physical safety of the machine are yours.

## What was tried
On 24 and 25 December 2026, on one Mac with Docker Desktop, with demo data. **Not on a Linux server.**

| Step | Result |
|---|---|
| 2, settings | A second run refuses to overwrite. A missing password or `TLS` stops the start and names the setting. |
| 3, certificate files | Worked with a certificate from our own test root, also after replacing it. TLS 1.0 and 1.1 and two weak ciphers are refused, 1.2 and 1.3 work. |
| 4, start | First build and start: about 6 minutes. At rest the containers use about 220 MB of memory, without patients in the database. |
| 4, backups | First backup, a full one by hand, and a restore into a new volume (6 seconds, nearly empty database); the app then ran on the restored volume. |
| 5, hospital, administrator | Worked. The device code works once. Sign-in needs the code from the app. A faked client address does not get around the limit on sign-in tries. |
| 6, update and way back | Worked with a change of the database in between; the old version ran on the new database. Builds: 7 and 10 minutes, while the app kept running. Away: 68 seconds and 47 seconds. |
| 7, `check.sh` | Said `ok` when all was well. Reported: missing backup settings, a full disk, a stopped app, a certificate with 10 days left, one for another name. |

**Not tried:** a Linux server and its firewall, a certificate from a public authority or a real organisation, a backup folder on another machine, a monitoring system, an OpenTelemetry collector, real tablets and TVs, load on this setup, and the size of machine in step 1.
