# Design brief

25 Oct 2026. Input to the Phase 1 design step (frontend-design skill + a separate design-review agent before any screen is called done). Stack: spartan/ui + Tailwind, AG Grid Community, ECharts (ADR 0001).

## Direction
**"Clinical instrument, not admin template."** Calm, dense, fast to scan under stress, like a well-made ED tracker board (Epic, FirstNet, OpenMRS O3 patterns) with NHS-level clarity. Every screen answers one question in under 3 seconds: *who needs attention next, and why?* Avoid: gradient hero cards, generic dashboard tiles, purple-blue SaaS palettes, decorative icons, Inter-everywhere.

## References (`internal research notes`)
- ED tracker rows: patient/token, complaint, zone, arrival and elapsed time, stage, pending items; elapsed timer with target / overdue / critical states shown by text + colour.
- NHS frontend (MIT): form clarity, error messages, large touch targets.
- IBM Carbon data-viz guidance: chart choice, palettes, accessibility.
- G.O. 998/2020 Triage Format: the triage form follows its order (airway, breathing, circulation, disability, complaints, trauma, mechanism) so nurses recognise it.

## Tokens (one file feeds Tailwind, spartan, AG Grid and ECharts)
| Group | Rule |
|---|---|
| Zone colours | Red, Yellow, Green, Black, **reserved for zones only**. Each pairs with a label and an icon (e.g. ▲ Red, ● Yellow, ■ Green, ✝ Black or a neutral cross). Yellow uses dark text. Checked for contrast ≥ 4.5:1 text, ≥ 3:1 shapes, and colour-blind simulation. |
| Timer states | On time (neutral), Due soon (amber outline + "due in 4 min"), Overdue (filled + "overdue 12 min"), Critical (filled + pulse once + "critical"). Text always present. |
| Neutrals | Cool grey scale for surfaces and rules; one accent for actions (not a zone colour). Light theme default (bright ED lighting); dark theme for the display and night shifts. |
| Site palette | 7 distinct, colour-blind-safe hues for charts comparing sites; never reused as zones. |
| Type | A humanist sans with clear numerals and tabular figures (candidates: Public Sans, IBM Plex Sans; Malayalam: Noto Sans Malayalam or Manjari, self-hosted with the app (R11)). Tokens and timers in tabular numerals. Minimum 16 px body on tablets. |
| Spacing | 4 px base; dense mode for workstations, comfortable mode for tablets (touch targets ≥ 48 px, N27). |
| Motion | Functional only: arrival slide-in, zone change flash, single overdue pulse, chart transitions, skeleton loaders; ≤ 200 ms; `prefers-reduced-motion` honoured. |

## Device layouts
| Device | Layout |
|---|---|
| Nurse tablet (landscape, gloves) | Two panes: re-triage list (left), triage form (right). Big steppers and chips instead of typing; numeric keypad for vitals; suggested zone shown with the rule that fired; one-tap Lock / Switch user. Offline badge with "data from 3 min ago". |
| DEO desk PC | Keyboard-first: search box focused, Enter to register, auto-print token; unknown-patient button. Token slip: 80 mm, token number dominant, bilingual labels, QR or Code 128 with quiet zone. |
| Doctor workstation | Zone board as columns or one dense grid (AG Grid) with elapsed timers; patient view as a side sheet; disposition in two clicks. |
| Waiting-room display (43", 5 m) | Tokens only, grouped by zone queue; huge numerals (N28); bilingual labels (Malayalam + English), number dominant; dark background, no fixed bright bars, layout shifts every few minutes (burn-in); no names, no clinical detail; slow, calm updates. |
| Central laptops | Dashboards: seven-site overview with stepped-wedge heatmap (sites × periods), live ops view. |

## Charts (ECharts)
Bar/column for comparisons, line for time, heatmap for the stepped-wedge grid; no pies beyond 3 slices, no 3D, no dual axes. Direct labels over legends. Every chart has a text summary and a data table toggle. Synthetic banner and a "data sources" link on every dashboard.

## States every screen must design
Loading (skeletons) · empty · offline (cached data with age) · cold start ("Connecting to live server…" chip, ADR 0004) · error with a next step · locked (patient data hidden, ADR 0009) · permission denied.

## Done when
Each Phase 1 screen exists at its device size in light and dark, passes axe, meets N26–N28, and the design-review agent's blocking findings are fixed.
