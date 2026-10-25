# Design approval: Phase 1 (step 1.1)

**Status: APPROVED with conditions (see Sign-off).** This file is the approval artefact named in `build plan (not published)` steps 1.1 and 1.1b and review item S20. Step 1.1b applied ADR 0016 (waiting-room call and display) to S5 and S6. Steps 1.7–1.11 build the screens from what is approved here.

## What is being approved
| Item | Where |
|---|---|
| Design tokens (colours, zones, timers, alerts, site palette, type, spacing, density, motion) | `design/tokens/tokens.json` |
| UI kit themes for Tailwind/spartan, AG Grid and ECharts (generated) | `design/tokens/generated/` |
| UI kit components | `design/src/kit.css`, `design/mockups/js/ui.js`; kit page `design/dist/kit.html` |
| Mockups of S1–S8 at device size, light and dark, every state (204 views) | `design/mockups/`; run `cd design && npm ci && npm run build && npm run serve`, then open http://127.0.0.1:4321/ |
| Approval screenshots (47: each screen's default in both themes, plus lock, unsent alarm, confirm-patient, death confirm, slip, and the S5/S6 call states) | `docs/design/screens/` |

Commit approved: the squash-merge commit of PR #4 on `main`.

## Screens and states
Each state opens at its device size from the gallery. The common states are loading, empty, offline, cold start, error, locked and permission denied.

| Screen | Device | Screen-specific states |
|---|---|---|
| S1 Sign-in and lock | tablet 1280×800, desk 1366×768 | shift sign-in, wrong password, set PIN, lock screen, **lock screen with the unsent alarm (H19)**, PIN entry, wrong PIN, PIN blocked, offline (resume only), unregistered device |
| S2 Registration desk | desk 1366×768 | ready, partial search, exact UHID at another site (masked, B9), new patient, registered with slip preview, unknown patient, brought dead flag (B10), 80 mm token slip, offline device tokens (B4), eHealth timeout |
| S3 Triage form | tablet | blank, keypad entry, suggested zone with the rules that fired, incomplete suggestion, override down with reason, **confirm patient (H8, S23)**, saved offline, not sent for 60 s alarm, token-linked stub |
| S4 Re-triage list | tablet | by zone with due and overdue first, due-only filter, offline reminders |
| S5 Zone board and patient view | workstation 1920×1080 (also desk; superseded by ADR 0017: build at 1536×864 and 1280×720 with a full patient view instead of the side sheet, `docs/design/design-brief.md`) | "Needs doctor now" band and board, **Call / Called / Re-call (n of 2) / queued (display full) on waiting Yellow and Green tokens, "Please check with staff" after 2 unanswered re-calls (ADR 0016)**, patient side sheet, disposition, rules more urgent than confirmed zone (S11), disposition conflict (409, B7), **brought dead: doctor confirms death (sets Black)** |
| S6 Waiting-room display | display 1920×1080, dark only | **call-first layout (ADR 0016)**: no call on; call active (banner lit for 4 s); re-call ("Again"); Malayalam-first setting; busy (two calls, panels and With doctor page "1 / 3 →", offline desk tokens); layout drift (burn-in); nobody waiting (banner and With doctor stay); not live (last list dimmed, calls paused, clock hidden); not paired (pairing code) |
| S7 Live ops | laptop 1440×900 | device backlog alert (N33), charts as tables |
| S8 Seven-site overview | laptop, phone 390×844 | stepped-wedge heatmap, charts as tables, trial not started |

## Checks behind this approval
| Check | Result |
|---|---|
| Token contrast: text ≥ 4.5:1, zone and timer shapes ≥ 3:1, both themes (`npm test`) | pass |
| Display tokens on the dark display background (ADR 0016): token numbers, Yellow/Green header words and area words ≥ 7:1 on the background, the call banner and each panel tint; lit-banner text ≥ 7:1; not-live tokens ≥ 3:1 yet clearly dimmer than white; panel tints apart from the background (ΔE ≥ 8) and Yellow vs Green apart (ΔE ≥ 10) under protanopia, deuteranopia, tritanopia | pass after one change: dark Green tint `#0B2D26` → `#0E3830` (it was ΔE 5.4 from the background under deuteranopia). All zone text values already passed 7:1 |
| Zones distinguishable under protanopia, deuteranopia, tritanopia (ΔE2000 ≥ 10) | pass |
| axe (WCAG 2.2 AA tags) on every screen × state × theme at device size, plus the UI kit (`npm run test:e2e`, 211 checks) | pass |
| S6 per ADR 0016: no Red panel, count or word; at most 3 token rows (6 tokens) per panel page; the call banner never pages | pass |
| Touch targets ≥ 48 px on tablet and phone screens (N27) | pass |
| Display token text ≥ 8% of screen height (panels 11%, call 19%, With doctor 8.5%), no names on the display (N28) | pass |
| Locked state shows no patient names (ADR 0009) | pass |
| Token slip 80 mm wide with the token as the dominant text; critical pulse plays once and stops under reduced motion | pass |
| Independent design review | 3 blocking found (lock screen hid the unsent alarm; board did not pin the most urgent patients; death recordable in two clicks), all fixed and re-checked as closed; should-fix items fixed except those listed below |
| S6 persona review (step 1.1b: patient with a token, relative of a Red patient, triage nurse) | 3 blocking found (empty state hid With doctor; a call gave no cue visible at 10 m; offline looked live and was English only), all fixed; re-check found 1 new blocking (a third call waiting for a banner slot vanished from its panel), fixed: a token leaves its panel only when it is on the banner. Should-fix items done: all patient-facing text bilingual, larger safety line and headers, fixed banner height, bigger call token, plain "Waiting to see a nurse" |

## Open points for the clinical team (not blocking this approval)
- **Call defaults (ADR 0016)**: a call stays on the display 2 minutes, up to 2 re-calls, then "Please check with staff" on S5 only. The banner has 2 slots (newest left); a further call is queued and its 2 minutes start when it appears. All to confirm with how the ED calls patients today.
- **Red tokens in "With doctor"** from triage on (Red goes straight into the resuscitation area); Yellow and Green join it when a doctor has seen them.
- **No sound** with a call (ADR 0016); the banner lights for 4 s instead. Voice or PA is a trial-team question.
- **"Called by need, not by number"**: the reviewer suggested a note on S6, since tokens are listed in number order but called by urgency; left for the trial team.
- **Language order** on S6 is a site setting (English first by default); never rotates.
- **Malayalam strings** on the display and token slip are drafts; a native speaker should check them (new on S6: ഇപ്പോൾ വിളിക്കുന്നു, ഡോക്ടറുടെ അടുത്ത്, നഴ്സിനെ കാണാൻ, കാത്തിരിപ്പ്, വിഭാഗം, വീണ്ടും, ലൈവ് അല്ല).
- **Re-triage and door-to-triage thresholds** shown in the timers are ADR 0007's provisional values.
- **Zone Black icon** is a neutral ✕ rather than a religious cross (brief allowed either).
- **Green zone shade** is a bluish green (`#007A63`) so it stays distinct from Red for colour-blind staff; its dark-theme tint is `#0E3830` so the S6 Green panel stays visible under deuteranopia.
- **Doctor-wait targets** on the board (Red 10, Yellow 30, Green 120 min) are placeholders for the trial protocol to set.
- **Confirm patient on opening** a patient from the list (not only at save) was suggested by the design review; left for the N26 usability drill to decide, since it adds a step to every triage.
- **Burn-in drift** on the display moves the whole layout a few percent every few minutes; the drift interval is a site setting to agree.

## Sign-off
I have reviewed the mockups and the UI kit above and approve them as the Phase 1 design.

Name: Bharath Nair Role: product owner and engineer

Date: 25 Oct 2026 Commit: squash-merge of PR #4

Approved with these conditions (none blocks the merge):

- S6 visual polish deferred (spacing, lighter panel tints, smaller "With doctor" row, crowded two-call banner): `BACKLOG.md`, done in step 1.9.
- S5 doctor side may change before step 1.9: the doctor-findings, patient-history and eHealth questions (R16–R18) are decided in a new ADR first.
- Workstation size: S5 is checked again at the real browser size of a 21.5" Full HD screen at 125% and 150% Windows scaling (1536×864, 1280×720), not only 1920×1080 (R17).
