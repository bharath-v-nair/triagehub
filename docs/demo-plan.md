# Demo plan

25 Oct 2026. What gets shown, to whom, with which evidence. Grows each phase; the Phase 1 version is what can be shown first. Setup: `docs/hld.md` §4a (Mac) and §4b (shareable link). All data synthetic, banner always on.

## 1. Audiences and what each must see
| Audience | Their question | Show |
|---|---|---|
| ED nurses / doctors | "Does it make my shift easier?" | Tablet triage in under 60 s, re-triage reminders, zone board, offline that just works |
| Hospital manager / PI (DME) | "Is the ED and the trial under control?" | Seven-site overview, stepped-wedge view, door-to-triage numbers, monthly DHS/DME report (Phase 2) |
| Clinical systems architect | "Is the logic safe and explainable?" | Rule versions with sources and gap-fill labels, golden cases passing, fired-rule display, override reasons, hazard log |
| Biostatistician / analyst | "Can I trust and get the data?" | Data dictionary, de-identified export, data freeze, planted errors caught (Phase 2) |
| Technical reviewers | "Can he build and run this?" | Architecture page, k6 reports, offline chaos, site isolation test, audit hash chain, CI, threat model |

## 2. The 20-minute live demo (Mac, four device windows side by side)
| Min | Step | What happens on screen | Proves |
|---|---|---|---|
| 0–2 | Their problem | One slide: G.O. 998/2020 on paper → what gets missed (re-triage, waits, monthly report by hand) | We start from their order |
| 2–7 | One patient end to end | DEO registers (token prints) → nurse triages on the tablet (suggested zone + the rule that fired) → doctor's board updates in about 1 s → TV shows the token → doctor records disposition | The core journey, N8, N26 |
| 7–9 | Re-triage | A Yellow patient turns "due" → "overdue" (text + colour) → nurse re-triages → zone changes everywhere | H5 control |
| 9–11 | Offline | Wi-Fi off on the tablet; two triages; Wi-Fi on; both appear, no duplicates | N11–N13 |
| 11–13 | Peak day | Replay switches to a Sunday at 500 arrivals plus a surge at one site; ops view shows req/s, p95, sync backlog live | Realistic load, N1–N2 |
| 13–15 | Safety and trust | Override with reason; a child case using child thresholds; "incomplete" when a vital is missing; audit trail for that patient | Hazards H1–H3, ADR 0011 |
| 15–17 | Trial view | Seven-site overview, sites by period (control / TriageHub) | Trial fit |
| 17–19 | Engineering (technical audience only) | Architecture page, k6 stress report (where it broke and why), CI run, site-isolation test | Senior-level evidence |
| 19–20 | Honest limits and asks | Rule v1 provisional; real numbers needed; their protocol decides the rest | Credibility |

Backup: a recorded video of the same run, in case the laptop or room fails. No dependence on venue internet (local hotspot for any tablet).

## 3. Evidence pack ("Quality & performance" page)
Generated from CI and Mac runs, dated, never typed by hand:
- k6: average, peak (25 req/s), stress (from 250 req/s up to the breaking point, with cause), spike, soak (2 h), volume, scalability (7 → 14 → 28 sites), resilience (API kill, DB restart).
- Offline chaos results; site-isolation and permission test counts; golden-case results for both evaluators.
- Lighthouse scores per screen; axe accessibility results; security scan summary (dependencies, container, ZAP baseline).
- Restore-drill time (RPO/RTO); audit hash-chain verification.
- Test counts by layer and CI duration.

## 4. Load scenarios (k6 on the Mac, full stack in Docker)
| Profile | Shape | Pass |
|---|---|---|
| Average | 3,500 arrivals/day replayed at real speed | N1–N2 at average load |
| Peak | 25 req/s for 30 min + 60 SignalR clients | N1, N2, N8 |
| Stress | ramp from 250 req/s until p95 > 1 s or errors > 1% | record breaking point and the bottleneck |
| Spike | one site 5× for 1 h (Pooram-style, 752 patients/day) | N4 |
| Soak | 2 h at peak | N5 |
| Volume | full 2-year dataset; dashboards and board | N6 |
| Scalability | 7, 14, 28 sites | N7 |
| Resilience | kill API mid-run; restart Postgres | N15–N16 |

## 5. Shareable link package (for people who can't attend)
URL (Cloudflare Pages + Render + Neon, warmed before sending) · role switcher (no passwords) · guided tour · live replay running · 2–3 min walkthrough video · one-page "what to look at" · Quality & performance page · architecture page. Remote viewers see load tests as reports; live load runs only in a meeting.

## 6. Before any demo (checklist)
Start keep-warm 2 h before (link) · run the replay once · reset demo data · check the synthetic banner · charge laptop, test hotspot · open the four device windows · have the backup video offline · know the three honest limits.

## 7. Questions to ask them in the room
Daily ED census and peak hours per site · real zone split · re-triage minutes per zone · devices per site and whether the TV is smart · network (KSWAN?) · report recipients and formats · consent model for the trial · who signs off the rules.
