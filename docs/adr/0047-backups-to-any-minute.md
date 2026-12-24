---
status: accepted
date: 2026-12-24
---

# 0047 Backups to any minute, with pgBackRest

Changes the backup line of ADR 0003 for a deployment on our own servers. The hosted demo keeps its dumps: it runs on a managed database.

## Context
`docs/nfr.md` N17 allows 15 minutes of lost data. A dump a night loses up to a day. The answer is known: keep every log file (WAL) that PostgreSQL writes, and replay them up to the wanted second. It was designed, not built.

## Decision
1. **pgBackRest, not our own scripts.** It sends the log files, makes full and small backups, encrypts, removes old ones and restores to a time. It is maintained (2.60.2, 21 Dec 2026) and comes from the PostgreSQL project's package source, which our image already uses.
2. **An extra Compose file,** `deploy/backup/compose.yaml`. The local stack stays as it was. A deployment adds the file.
3. **A log file is sent at least every 60 seconds** while there are writes. That is far under 15 minutes. An almost empty file compresses to very little.
4. **Encrypted with AES-256.** The passphrase is a required setting; the stack does not start without it. Whoever loses it loses every backup, so a copy is kept away from the machine and from the backups.
5. **14 days,** one full backup a week and a small one a day.
6. **A restore always goes into a new volume** and is checked before anyone uses it: row-level security and the audit chain. The copy sends no log files while it is checked, so it cannot mix with the live ones. It queues them, and sends them when it goes live: they start a new history (a timeline), which every later restore must follow.
7. **The time must carry its offset.** The server works in UTC and people here in +05:30. A time without an offset would silently restore a state 5½ hours away.
8. **The backup service's health is the alarm:** no good backup for 26 hours, or a log file that waits more than 5 minutes. It shows red; nobody gets a message until a deployment connects it to its monitoring.
9. **The drill runs in CI on every build** and is part of the required checks. A backup that nobody has restored is a hope.

## Rejected
| Option | Why not |
|---|---|
| Own `archive_command` with `cp`, plus `pg_basebackup` | Encryption, clean-up, half-written files and the choice of the right backup would all be our code |
| WAL-G | Made for cloud storage; not in the package source we use |
| Barman | Wants a server of its own, and Python on it |
| A standby server | Protects against a lost machine, not against a mistake: it copies the delete in the same second. Useful later, for the time to recover |

## Consequences
- By default the backup folder is a volume on the same machine. That covers mistakes, not a lost disk. A deployment must set `BACKUP_PATH` to another machine; no script can check that.
- If the backup folder is full or away, the database goes on, but its own disk fills with waiting files. Decision 8 gives the warning.
- Restoring to a time before a mistake also removes the correct work done after it. The runbook keeps the old volume for that.
- A person who can read the settings file can read the passphrase.
- The health check reads the list of backups, not every file in them. Only a restore proves a backup, so the drill also belongs on a copy of the real one, every month.
- If a remote folder is not mounted, backups can land on the local disk under it, and the health check stays green.
- Not tried: a backup folder over a network.
