# Synthetic data and replay

Seeded generator for TriageHub's synthetic data (ADR 0008). Every row is fictional and flagged `is_synthetic`.
Every number comes from `parameters.yaml`, and each one is labelled with its source.

## Load demo data into the local stack

With `docker compose up` running (Postgres on `127.0.0.1:5432`), from the repository root:

```bash
dotnet run --project tools/Synthetic -- load --profile demo
dotnet run --project tools/Synthetic -- load --profile study   # rows for the research data screens: the whole trial, 1 in 20 arrivals
```

This loads the last 8 hours at all 7 sites, ending now: arrivals, triages, doctor-seen state and dispositions, together
with the change-feed events the boards and displays read. It also writes the stepped-wedge schedule
(`trial.site_mode_period`) and a daily rollup for each closed trial day before today (`trial.site_day_summary`), which the
seven-site overview (S8) reads; in production a nightly job writes those rollups from the visits, and leaves the generated ones as they are. It runs as `triagehub_system` with the Compose default password.
For another database, pass `--connection "<Npgsql connection string>"` or set `TRIAGEHUB_SYSTEM_CONNECTION`. Re-running
with the same `--seed` and `--now` adds nothing new.

## Generate files

```bash
dotnet run --project tools/Synthetic -- generate --profile full|trimmed|demo|snapshot [--seed N] [--now 2026-10-29T12:00:00+05:30] [--out dir]
```

Writes to `tools/Synthetic/out/<profile>/` (git-ignored):

| File | What |
|---|---|
| `data.sql` | Rows for the system role (`psql -v ON_ERROR_STOP=1 -f data.sql`); tokens come from the site's real token counter |
| `manifest.json` | Every planted data-quality error: kind, arrival, triage, detail |
| `summary.json` | Counts per zone, status and input path; median door-to-triage per trial period; every parameter label |
| `snapshot.json` | Only for `snapshot`: the read-only tour data before sign-in (review S22), in the web `SnapshotData` shape |

Profiles: `full` (2 years × 7 sites, for the Mac), `trimmed` (120 days, for the hosted database, under 800 MB), `demo`
(the last 8 hours, with change-feed events) and `snapshot` (one site, the last 4 hours). The same seed, parameters and
`--now` always give byte-identical files.

## Replay one visitor session

```bash
dotnet run --project tools/Synthetic -- replay --site 1 --speed 10 --minutes 20
```

Replay streams newly generated arrivals for one site into the live database, 10× faster than real time (`--speed` 1–60). Each
registration, triage, doctor-seen step and disposition goes in at its moment, with its outbox events, so boards and
displays update live. Replay stops after `--minutes` (at most 120) or on Ctrl+C. It never runs around the clock, so a
hosted database can sleep between sessions (review S22). Each session gets a fresh seed unless you pass `--seed`.

## Live feed (the hosted demo)

```bash
dotnet run --project tools/Synthetic -- live [--connection "..."] [--close-old true]
```

Runs until stopped (SIGTERM or Ctrl+C): patients keep arriving at all seven sites at the real hourly pattern, each stay played
to its end in real time, with the outbox events the boards and displays read, and the seeded devices keep reporting (S7).
Each start backfills the last 12 hours. `--close-old true` also closes every visit open for more than a day; only the hosted
demo uses it, never real data. Every IST hour comes from the seed and the hour alone, and every write skips rows
already there, so a restart (a hosted container waking up) fills in what it missed and writes nothing twice. The hosted
container runs it (`deploy/hosted/`, ADR 0021); it stops when the container sleeps, so the database sleeps too.

## What the data contains

- **Rule-consistent vitals:** a triage's inputs are kept only when the real evaluator gives the intended zone under rule
  version 1. Re-evaluating any stored triage gives the stored result.
- **Every zone:** Red, Yellow, Green, "incomplete" suggestions (always confirmed Yellow, with a reason), and Black
  (brought dead, died in ED).
- **Fail-safe paths:** a missing vital, an unexpected airway value or an impossible SpO2. None of them ever produces Green.
- **Planted errors**, each listed in the manifest: `temperature_missing`, `impossible_vital`, `late_entry` (synced
  2–6 h late, offline), `phone_skip_reason_missing`, `override_reason_missing`. The last one is a Yellow lowered to Green with no reason (raising needs none, ADR 0023); Red is never lowered.
- **Lowered zones (ADR 0023):** a nurse sometimes lowers a Yellow suggestion to Green with a reason code
  (`remeasured_normal`, `normal_for_patient`, …; a note with `clinical_judgement` and `other`), so the overview's lowering
  rate is not zero. Never a Red suggestion (only a doctor may lower Red) and never on a fail-safe path.
- **Trial effect:** stepped wedge, where site n switches to TriageHub on `trialStart + n × periodDays` (1 Jul 2026 and
  30 days: in November 2026 S01–S04 are on TriageHub, S05–S07 still control). Door-to-triage is shorter, and data
  completeness and re-triage on time are higher, after the switch. These effects are invented and labelled as such.
- **Identifiers that are obviously synthetic:** names such as `K. Anu (syn)`, phones `+91 0xxxx xxxxx` (no Indian mobile
  number starts with 0), UHIDs `SYN` plus 16 hex digits (unique, from the patient id), and addresses on "Synthetic Lane".

## Many trials, to check the study analysis

```bash
dotnet run -c Release --project tools/Synthetic -- trials [--count 200] [--seed 1] [--app-minutes 24] [--out dir]
```

Writes one small CSV for each seed: hospital, period, group, arrival and triage time of every counted visit of a whole trial
(the `study` profile). `--app-minutes` changes the planted TriageHub median; 24, the control median, means no effect.
Used by `analysis/` ([method check](../../docs/research/method-check.md)).

## Simulated pilot B

```bash
dotnet run --project tools/Synthetic -- pilot-b [--seed N] [--connection "..."] [--out dir]
```

A 13-week trial run at S01 (Mon 3 Aug – Fri 30 Oct 2026), labelled **simulated pilot** (ADR 0030): every arrival, a
keyed-in sample of paper forms (weeks 5–8), app triages in the live shifts (weeks 9–13), duplicates, late entries,
range warnings, outages with offline queues and one sync conflict, the Trial schedule and daily rollups. It prints the
weekly measures. Load it into **its own** database (another Compose project), never next to the demo data: both use
the S01 trial schedule. It needs the sites, so start that project with `up -d postgres migrate seed` first. `--out` writes `data.sql`, `incidents.json`, `weekly.json` and `protocol.json` (the protocol assistant, weeks 10-12) instead.
