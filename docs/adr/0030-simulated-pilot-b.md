---
status: accepted
date: 2026-12-13
---

# 0030 Simulated pilot B: a seeded dataset of a 13-week trial run at one ED

Adds a dataset; re-decides nothing. ADR 0008 (seeded synthetic data, labelled parameters) and the Trial module's periods stand unchanged. Every row is synthetic (`is_synthetic`), and everything this ADR adds is labelled **simulated pilot**.

## Context
TriageHub needs a history that reads like a real trial run, so the pilot review screen, the data assistant and the protocol assistant have something true to the story to show. The story is a quality-improvement trial run at the lead site's ED (S01, the Thiruvananthapuram site), Mon 3 Aug – Fri 30 Oct 2026, with a paper baseline and a staged app roll-out. Its numbers come from published studies where they exist and are labelled assumptions where they do not. None of it is a finding.

## Decision
- **One mode, `pilot-b`, in `tools/Synthetic`** (`dotnet run --project tools/Synthetic -- pilot-b`). Same seed → the same rows. Parameters live under `pilotB` in `parameters.yaml`; every label starts with "simulated pilot".
- **Weeks run from Monday 3 Aug.** 1–2 discovery, 3–4 setup (Onam dip), 5–8 paper baseline = Trial **control** period, 9–13 app = Trial **TriageHub** period. Week 13 holds Mon–Fri only.
- **Shifts:** day 08–14, evening 14–20, night 20–08 (the doctors' shifts). Live: week 9 day; weeks 10–11 day + evening; weeks 12–13 all 24 h. A shift belongs to the week it starts in, so the night of Sun 18 Oct is not live.
- **Rows:**
  - Every `Arrival` is in the data (350–500 a day, the hourly curve of `hourWeights`). An arrival that was not triaged in the app comes from the casualty register and carries `register_import`.
  - Paper weeks 5–8: a sample of forms is keyed in later (`paper_keyed`, received 2–9 days after). The zone is as written. Blank vitals stay blank (respiratory rate most often). A written zone below the suggestion ("incomplete" counts as Yellow) is stored as ADR 0023 stores a lowering with no reason: code `other`, flagged `override_reason_missing` (and `red_lowered_without_doctor` for a Red), so the control period's lowering counts show the paper gap. Times are written to the minute, some to 5 minutes, some not at all (`triage_time_missing`).
  - App weeks 9–13: `Triage` rows in live shifts at the coverage of the week. A vital not measured follows the fail-safe rules: never Green when RR, SpO2, HR or systolic BP is missing (temperature drives no zone rule). A corrected out-of-range vital carries `range_warning`; the stored value is the corrected one.
  - Duplicates: a second `Arrival` for a person already registered, flagged `possible_duplicate`. Most were "Unknown" until named; the rest are a name spelt another way.
  - Late entries carry `late_entry` and a reason in `remark`; from 22 Oct the "Triaged at" time is set back (`clinical_at` < `performed_at`). Records queued in an outage are `offline`, received when the network returned. A late entry's disposition follows its clinical time, so it can come before the row was entered (`performed_at`), as on a real backfill.
- **Measures (the weekly report computes them this way):**
  - arrivals = arrivals without `possible_duplicate`;
  - coverage = app-triaged ÷ arrivals in live shifts (also for nights alone);
  - completeness = triages with all 5 vitals as numbers ÷ triages (RR, SpO2, HR, systolic BP, temperature; "not measured" counts as missing);
  - median triage time = median of arrival → `clinical_at`, leaving out `late_entry` and `triage_time_missing`;
  - duplicates = `possible_duplicate` arrivals ÷ app-triaged arrivals;
  - range warnings = triages with `range_warning`;
  - outages = Wi-Fi or power incidents starting in the week.
- **Weekly counts are allocated exactly; timing is scaled to the week's median.** So the dashboard reads the story's numbers, not numbers near them. A test holds each week 9–12 number, the paper baseline and week 12's night coverage within ±10% of the story.
- **Incidents on their dates** are rows where the data model can show them, and are listed with their arrival ids: shared PIN (28 Sep), Wi-Fi outage with 23 queued records and 1 sync conflict (1 Oct), unknown-patient duplicate (6 Oct), SpO2 typed 9 (9 Oct), night backfill of 31 records (21 Oct), power cut 14 min (22 Oct). Those without rows (the double-entry complaint, the print button, the AI refusal and rate limit) are listed only; AI ledger rows come with the protocol assistant.
- **The sync conflict** is two `Triage` rows of one arrival: the desk's (seq 1) and the tablet's, queued offline (seq 2), both flagged `sync_conflict`. The later row holds the more urgent zone, as the fail-safe rule says. `platform.sync_conflict` has no kind for a zone conflict, so none is written there (a gap for the resolution screen).
- **Nurses:** ten synthetic triage nurses at S01 (three by day and evening, two at night), so a shared PIN shows in the data.

## Deviations from the story, on purpose
- The story's dashboard counts outages 0/1/1/1 for weeks 9–12, but dates the Wi-Fi outage Thu 1 Oct, which is in week 9. The dates win: one outage in each of weeks 9–12. Weeks 10 and 11 get short Wi-Fi drops (7 Oct, 18 min; 13 Oct, 11 min), which are assumptions. The story page should read 1/1/1/1.
- The story places the unknown patient "at night" on 6 Oct, when nights were not live. It is at 19:00–19:40 (evening shift).
- The night backfill needs 31 patients between 02:00 and 06:00, more than the hourly curve gives. That night has a rush of 31 within the day's count.

## Consequences
- Load it only into its own database (a separate Compose project): its trial schedule uses the same S01 period numbers as the stepped-wedge demo data.
- Sources: `research/2026-12-12-simulated-pilot-{cc,claude,gemini}.md` (outside the repository). Week-by-week shapes, the shift roll-out, duplicate causes and incident dates are assumptions.
