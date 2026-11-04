# Design: tokens, UI kit and Phase 1 mockups

Step 1.1 of `build plan (not published)`. Inputs: `docs/design/design-brief.md`, ADR 0001 (front end), ADR 0009 (lock), ADR 0015, N26–N28. Synthetic data only.

## What is here
| Path | What |
|---|---|
| `tokens/tokens.json` | The one token file: colours (light, dark), zones, timers, alerts, site palette, chart colours, type, spacing, density, motion |
| `tokens/generated/` | Generated from `tokens.json` by `npm run tokens`; do not edit. `tokens.css` (CSS variables, spartan/ui names), `tailwind-theme.css` (Tailwind v4 `@theme`), `ag-grid-theme.js` (AG Grid Theming API params), `echarts-theme.js` (light and dark ECharts themes), `tokens.js` (zone labels and icons) |
| `src/board.css` | Direction D board pieces (ADR 0019): wait bar, group header, "Needs doctor now", zone columns, dead marker, Synthetic tag, staff wall board |
| `mockups/js/board.js` | One sort, flag and wait function for every board view (S5 table, S5 columns, wall board) |
| `src/kit.css` | UI kit components: zone badge, timer, status chip, alerts, chips, vitals, keypads, sheet, dialog, skeletons, motion. Button, input, sheet and dialog mirror spartan/ui's helm recipes |
| `mockups/` | Static mockups of S1–S8. `js/manifest.js` lists every screen, device size and state; `js/screens/s1.js`…`s8.js` render them; `js/ui.js` holds the component markup the Angular components will reuse |
| `tests/` | Token checks (contrast, colour-blind separation, reserved zone colours, sizes) and a check that generated files match `tokens.json` |
| `e2e/` | Playwright + axe over every screen × state × theme at its device size |

## Use
```sh
npm ci
npm test              # token checks (node:test)
npm run build         # tokens → CSS/JS, Tailwind, copy mockups to dist/
npm run serve         # http://127.0.0.1:4321/  (gallery; mockups need http, not file://)
npm run test:e2e      # axe clean, no sideways scroll, 48 px targets on touch devices, N28 display size, locked = no patient data
npm run shots -- --set approval --out ../docs/design/screens
```

## How the web app uses it (step 1.7)
- `web/src/styles.css`: `@import "tailwindcss";` then `design/tokens/generated/tokens.css` and `tailwind-theme.css`, then `src/kit.css`. Theme: `class="dark"` on `<html>`; density: `data-density="compact|comfortable|display"`.
- AG Grid: `themeQuartz.withParams(gridParams)`; colours are CSS variables, so one theme follows light and dark.
- ECharts: `registerTheme('triagehub-light', echartsThemes.light)` and the dark one; switch on theme change.

## Decisions taken in this step (within the brief)
- **Zone colours**: Red `#A4161A`, Yellow `#F5B800` (dark text), Green `#007A63` (a bluish green, so Red and Green stay apart for red-green colour blindness: ΔE2000 26 under simulated deuteranopia, against 9 for a classic NHS-style green), Black. Same fills in both themes; edges and text tints change per theme to keep 3:1 shapes and 4.5:1 text. Icons ▲ ● ■ and a neutral ✕ for Black.
- **Alerts and timers avoid zone hues**: timers and critical alerts are violet (ADR 0019 §4); system warnings (offline, stale) stay amber-brown. Errors therefore never look like a Red zone.
- **Action colour**: one petrol blue `#155E75` (direction D, ADR 0019 §1; D's teal was too close to the Green zone), not a zone colour.
- **Timers and urgency** (direction D): one violet family with words; zone colours mean zones only.
- **Type**: IBM Plex Sans (tabular figures) + IBM Plex Mono (tokens, times) + Noto Sans Malayalam, self-hosted.
- **Desk size** 1366×768 (common on government desk PCs); tablet 1280×800 landscape; workstation and display 1920×1080; central laptop 1440×900; phone 390×844 for S8.
- **Display is dark only** (brief: dark background, burn-in); every other screen has light and dark.
- **S6 call-first layout (ADR 0016, step 1.1b)**: "Now calling" banner (2 slots, fixed height, lit for 4 s on a call or re-call, never pages), then Waiting to see a nurse / Yellow waiting / Green waiting panels (white numbers, faint zone tint, coloured top edge, shape + zone word in both languages; 3 rows, pages every 15 s), then one neutral "With doctor" line. No Red panel or count. Display text is held to 7:1 (`tokens.test.mjs`, display tests); `call-flash*` and `display-stale` are display-only colours.
