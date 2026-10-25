---
status: accepted
date: 2026-10-25
---

# 0001 Front end: Angular 22 + spartan/ui + Tailwind, AG Grid Community, Apache ECharts

## Context
One web app serves every role and device: a rugged nurse tablet (gloves, often offline), a DEO desk PC with a receipt printer, doctor workstations, a waiting-room display, and central laptops for dashboards. Screens are dense (zone board, re-triage list, research tables) and must look like a product, not a generic admin template. The author's target roles are .NET + Angular, and the code must be his to defend.

## Decision
- **Angular 22** (standalone components, signals, new control flow), installed as a PWA so it can run offline (ADR 0005).
- **spartan/ui** (1.0, MIT) for primitives: the shadcn style, owned in the repo, styled with **Tailwind**.
- **AG Grid Community** (MIT) for every data table; CSV export is in Community, so Enterprise is not needed.
- **Apache ECharts** (Apache-2.0) for every chart.
- All three themed from **one set of design tokens** (colours, spacing, type) so tables, charts and forms match.
- **Zone colours are reserved for zones.** Charts use a separate site palette. Status is never colour alone: always text + icon as well (colour-blind users, glare on tablets).
- **Motion is functional only**: arrival, zone change, overdue pulse, chart transitions, skeleton loaders; `prefers-reduced-motion` honoured.

## Considered options
| Option | Why not |
|---|---|
| React + shadcn/ui | AI tools produce better first-try React, but no benchmark proves better final apps; the grid and charts are framework-neutral, so the gap is ~5–10% of effort. Wrong signal for .NET + Angular roles. |
| PrimeNG | README says no active development, security fixes only (work moved to PrimeUI). Too risky for a multi-year trial. |
| Angular Material | Stable, but plain and weak for dense grids. |
| NG-ZORRO / Ant / MUI | Recognisable "generic admin" look. |
| Taiga UI | Good and active: kept as the **backup**. |
| AG Grid Enterprise | Paid; row grouping and Excel export not needed. |

## Consequences
- spartan/ui has no data grid; AG Grid fills that gap, so we theme two systems from one token file.
- **Fallback trigger:** if the first screens are not excellent after one polish pass and one design review, revisit (Taiga UI first).
- Design references: NHS frontend (clinical clarity), IBM Carbon data-viz rules (charts), ED tracker patterns (Epic, FirstNet, OpenMRS O3) in `internal research notes`.

## Defending it (likely drill-downs)
- *Why not React?* Positioning and team fit; the expensive parts (grid, charts, offline store) are framework-neutral.
- *Why own components (spartan) instead of a full kit?* We control markup and accessibility; no vendor end-of-life like PrimeNG.
- *How do you keep 80 rows of a live board fast?* AG Grid row virtualisation, signals with `OnPush`-style change detection, delta updates instead of full reloads (ADR 0010).
