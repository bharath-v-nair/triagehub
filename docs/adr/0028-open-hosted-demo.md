---
status: accepted
date: 2026-12-11
---

# 0028 The hosted demo is open: no shared password, a one-tap page, guarded input

**Changed by [ADR 0052](0052-one-tap-demo.md) (25 Dec 2026):** the page is now the app's own start screen, and no PIN is asked.

Changes ADR 0021 §"demo gate": the nginx password (`DEMO_GATE_PASSWORD`) is no longer set by `render.yaml`. The gate code stays and turns on if the variable is set.

## Context
The link goes on a resume and to interviewers, who will not ask for a password. Every patient and staff member is synthetic. The old container ran as Development with the dev sign-in and the test logins (known password `dev-only-pass`, a TOTP secret and one-time device codes, all printed in the repo). Behind a password that was tolerable; on an open link it would hand out an Admin sign-in.

## Decision
1. **Open, synthetic only.** No password on the site. Nothing real can be in it: the data is generated, and no feature takes a real patient.
2. **One setting turns the demo page on: `Demo:Enabled`** (default false; `start.sh` sets it). It maps `/api/v1/try` (the page: banner "Demo · synthetic patients", seven buttons), `/try/info`, `/try/device`, `/try/session`. Off: those routes do not exist (404). It is separate from `Demo:Mode` (ADR 0009, a role switcher that offers Admin), which stays off.
3. **Offered roles: Desk, Nurse, Doctor, Coordinator, wall board, waiting-room TV.** Site S01 only for staff devices. No Admin, no hospital manager. One PIN for all synthetic staff. The Coordinator (a central role) has no PIN; when it locks, tap Coordinator again.
4. **The hosted container runs as Production.** The `/api/v1/dev` routes (Development only) are absent. `dev-logins.sql` is not loaded, and `scrub.sql` removes anything an older image loaded.
5. **Input guard (`Demo:Enabled` only).** Anyone can type, and text shows on boards and the waiting-room TV. A written JSON request is refused (422) if any string is over 120 characters or holds `<`, `>` or a control character, and (413) above 16 KB. Not a profanity filter: short rude words pass. A patient leaves the boards after 24 hours (ADR 0024).
6. **Not built, on purpose:** a nightly data reset. The live feed refills the ED, and a reset would race the feed. Correction (25 Dec 2026): the 24-hour rule of ADR 0024 groups old visits, it does not close them, and a Red one stays in its zone. After two sleeps longer than the feed's 48-hour look-back, old visits led the lists ("waiting 300 h"). So in the hosted demo only, the live feed closes every visit open for more than 24 hours (`--close-old true`, `deploy/hosted/start.sh`). The rule for real hospitals is unchanged. These endings are invented (an unseen patient counts as left without being seen), so the decision and exit carry the flag `demo_auto_closed`; practice patients are left alone. If an offensive row gets through, the purge is one SQL line (runbook, P4a piece 4). Revisit if it happens.
7. **Study data limits** (24 Dec 2026, ADR 0033): a data freeze can never be deleted, so the demo keeps five, named by the server; it gives out 60 frozen files an hour and refreshes the study data at most every 10 minutes. To empty them, the owner role disables the triggers `locked` on the three tables, deletes, and enables them again.

## Costs and what does not hold
- Neon free compute (100 CU-hours a month) is spent while the container is awake, and any request wakes it: bots can keep it awake past the 08:00–21:00 pinger window. Not solved here. Piece 2's per-IP rate limiting slows bots; piece 4 alerts on Neon hours. If the hours run out the demo shows errors until the month turns.
- Each tap adds device and session rows (up to 60 a minute per IP). Piece 2 tightens this; piece 4's runbook purges `/try` devices.

## Why (interview answer)
- *Why leave it open?* A reviewer who must ask for a password often gives up; synthetic data makes the risk small. The effort went into what an open link must never offer: no Admin, no known passwords, no markup, no dev routes.
- *Why a setting and not "Development"?* Development turns on many things at once (dev routes, detailed errors). One named switch can be tested on and off, and nothing else changes.
