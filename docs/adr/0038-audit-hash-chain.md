# 0038: A hash chain over the audit log, linked after the write

**Status:** Accepted, 24 Dec 2026. Carries out the "tamper evidence" of ADR 0011 the way ADR 0015 (review S8) left it for later: a background chainer per site.

## Context
Every audit row has a SHA-256 of its own content. That shows a changed row, but not a removed one, and someone who can change a row can also compute its hash again. ADR 0011 asked for the previous row's hash in each row. Done inside the writing transaction, that makes every write of a site wait for the one before it, or forks the chain.

## Decision
- **Writers only queue.** A trigger puts each new row's id in `audit.chain_queue`, in the same transaction. Every 30 seconds one job takes the queue in batches and appends links. A row whose transaction commits late is linked late; it is never skipped.
- **The chain is its own table,** `audit.chain_link`: number, the row's hash, the previous link's hash, and the hash of the three. One chain per site, and one for rows without a site. The log itself stays insert only, so the unused `prev_hash` column goes.
- **The rights stay in the database.** Linking and checking are functions that run as the owner role. The API's roles may call them, but still cannot read the log or change a link.
- **A check every night at 02:30 IST** goes through every row and link, and looks for the heads (last links) of the check before. The live-ops screen shows the result. No check for 26 hours shows as a warning, never as fine. A problem stays on the screen until a person closes the case with a note (`audit.close_case`, owner role only, up to the check they looked at), and a bad check never becomes the one that later checks compare with.
- **Witnesses outside the database.** Someone with full rights can remove a row and compute the whole chain again. So the heads also go into each backup's manifest and, every hour, into the application log. `deploy/ops/verify-audit.sh` compares the chain with any earlier manifest, and `restore.sh` does it after each restore.

## Consequences
- The chain shows that something changed. It does not prevent it, and it does not bring the old value back; the backup does.
- A row that is not linked yet is open: a change together with its hash, or a removal together with its place in the queue, is not found. That is 30 seconds while the API runs, and longer while it is stopped or asleep.
- The nightly check runs functions that the owner role can replace. `verify-audit.sh` and `restore.sh` do not trust them: they carry the whole check themselves. So the screen finds a mistake or a change by a lesser role; proof against an owner needs the script and an old manifest.
- Someone with full rights who removes the newest rows and their links is found only if a head was recorded in between: at most an hour in the application log, a day in the nightly check. The nightly check does not read the application log; a person compares it (runbook, section 7).
- Old months of the log must stay attached for now. A detached month would show as removed rows. When the retention period calls for it, a new decision adds an archive boundary.
- The manifests only help when they are kept where the database's administrators cannot write.
- Each audit row costs one more small insert, one link of about 200 bytes, and one delete.
- A check reads the whole log. If that takes too long one day, check month by month and keep the full run for the weekend.

## Alternatives rejected
- The previous hash inside the writing transaction: one lock per site for every clinical write.
- One chain for all sites: a site's log could not be handed over and checked alone.
- Finding new rows by time instead of a queue: a transaction that commits late would be missed.
- A ledger database or a public timestamp service: another system to run, or a cost, for a gain that the manifests mostly give.
