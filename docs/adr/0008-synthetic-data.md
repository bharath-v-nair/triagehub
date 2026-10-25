---
status: accepted
date: 2026-10-25
---

# 0008 Synthetic data: a seeded, parameter-driven generator with replay mode

## Context
TriageHub holds no real patient data. Demos, dashboards, load tests and data-quality screens need realistic volume and shape for seven sites over two years, and the numbers must be honest: real where a source exists, labelled examples where not. Kerala ED census, zone split and LWBS are not public (three research rounds found nothing).

## Decision
- **A .NET console generator** in the repo, **seeded and deterministic** (same seed + parameters → same data), using Bogus (MIT) for names and addresses from Kerala name lists.
- **One parameter file** (YAML) holds every number with its source label:
  - site size scaled from 2023-24 GMC OP volumes (Kerala Economic Review); ED volume anchored on Kannur (~107/day, Sunday +45.6%, morning peak) → TVM ≈ 260/day: *"scaled from hospital OP volume"*;
  - complaint mix from the NITI/AIIMS ED assessment: *"national analogue"*;
  - zone split 55/34/11 (Green/Yellow/Red) from a Kerala paediatric study: *"Kerala study, private college"*;
  - length of stay by zone (Red 90, Yellow 200, Green 60 min medians): *"national analogue"*;
  - everything else: *"example"*.
- **Vitals are rule-consistent:** for each arrival the generator picks a target zone, draws plausible vitals, and keeps them only if the real rule set (ADR 0007) gives that zone. Planted mis-triage and overrides at known rates.
- **Planted data-quality errors** (missing, impossible, late values) at known rates, with a manifest, so the data-quality screen (S14) can be scored.
- **Trial structure:** stepped-wedge schedule, control periods (paper, keyed in late) and TriageHub periods, and a **labelled synthetic trial effect** (e.g. shorter door-to-triage after the switch), clearly marked as invented.
- **Two outputs:** full (2 years × 7 sites, Mac) and trimmed (< 800 MB, hosted Neon, ADR 0004); plus a static JSON snapshot for the cold-start screens.
- **Replay mode:** streams arrivals into the live API in real time or accelerated (e.g. 10×), driving the live demo and realistic k6 scenarios, including a Pooram-style surge (752 patients in a day at one site).
- **Every record is flagged synthetic**; the app shows a "synthetic data" banner and a "data sources" page generated from the parameter file.

## Considered options
| Option | Why not |
|---|---|
| Synthea | Java, US care pathways, no G.O. zones or Kerala trial structure; would need heavy rework. |
| Hand-written fixtures | Fine for unit tests (still used there), useless for volume, dashboards or load. |
| Real de-identified data | Not available; would need ethics approval and data-sharing agreements. |

## Consequences
- The generator depends on the rule set, so it is built after the rules module.
- Real numbers from the clinical team replace parameters later without code changes.
- Labels must flow to every dashboard via the data sources page; no unlabelled number on screen.

## Defending it (likely drill-downs)
- *Are these numbers real?* Each one has a label: scaled from a source, national analogue, or example.
- *Why deterministic?* Reproducible demos, tests and bug reports; the same seed rebuilds the same dataset.
- *How do you know the data-quality checks work?* The planted errors and their manifest give the expected answer.
