# DESIGN.md: the UI contract

Read this before touching any screen. ADR 0019 (direction D) and the design brief still decide colour meaning, zones and fail-safe rules; this page fixes the literal values and the layout every screen uses. Live specimen of everything below: `/kit` in the running app (no sign-in needed, no patient data).

## Who, where, what they must do fast
| Role | Device, distance | Primary task | Rapid-use rule |
|---|---|---|---|
| DEO | Desk PC, keyboard, 1366×768 | Register an arrival, print the slip | Keyboard only: search focused on open, `Enter` registers, every action shows its shortcut (`kbd`) |
| Triage nurse | Tablet 1280×800, gloves, one hand | Triage to a zone | 48 px targets, 8 px apart; steppers for vitals; actions in the bottom-right thumb zone; ≤ 3 taps from the list to a zone |
| ED doctor | Workstation 1536×864 / 1280×720, glances from 2 m | Who needs me next, and why | Board rows ≥ 18 px on the TV; wait in Plex Mono; zone = bar + tint + shape + word |
| Admin, coordinators | Laptop 1440×900, phone for S8 | Is anything broken; how is the trial doing | Denser, chart-first; still 16 px body |
| Wall board, waiting-room TV | 43" at 2–5 m | Read tokens and waits | Kiosk: no chrome; numerals ≥ 7:1 contrast |

## Minimalism: only what the task needs
Each screen shows only what its user needs for the task in front of them. No explanatory subtext, helper paragraphs or "nice to know" lines. Where a visual signal does the job (zone bar, status dot, count badge, icon, timer), it replaces the sentence.
- **Never colour or icon alone for clinical meaning:** zone and status keep a short word ("▲ Red", "Overdue 4 min") (WCAG 1.4.1, ADR 0019).
- **Icons that are not universally known** keep a one-word label or a tooltip plus an accessible name.
- **Safety text stays:** the Synthetic tag, fail-safe warnings (unsent work, rules say more urgent, no signs of life), error messages and what to do next.
- **Review question for every screen:** "can anything here be removed?" The design-review agent asks it on every pass.

## Type (IBM Plex Sans, Plex Mono for numbers)
`html` font size is the density body, so every `rem` (and Tailwind `text-*`) scales with it, from a 13" laptop to a 24" workstation, with no layout change.
| Token | Desk / laptop (`compact`) | Tablet (`comfortable`) | Use |
|---|---|---|---|
| `--density-body` | `clamp(16px, 12.5px + 0.24vw, 17px)` | 18px | Body, inputs, table cells |
| `--density-small` | `clamp(14px, 11px + 0.2vw, 15px)` | 16px | Labels, meta, chips (never below 14 px on a laptop) |
| `--text-section` | 1.125rem | 1.125rem | Panel and group titles, 600 |
| `--text-page` | 1.375rem | 1.375rem | The one `h1` per screen, 600, −0.01em |
| `--text-kpi` | `clamp(40px, 3.2vw, 56px)` | same | KPI numerals, Plex Mono, tabular |
Weights: 400 body, 600 titles and labels, 700 tokens and zone words only. Sentence case everywhere; no all-caps labels except the 2-letter site codes.

## Space, size, shape
- 8-pt grid (Tailwind `--spacing` is 4 px: use even steps: 2, 4, 6, 8, 12…). Page gutter 24 px laptop, 16 px tablet.
- Controls: `--density-control` 40 px desk / 48 px tablet; table rows `--density-row` 44 px / 64 px. `.btn-sm` never on tablets.
- Radius: 4 px chips and inputs' inner parts, 6 px buttons, inputs and panels, 8 px dialogs. No pill shapes except the status chip.
- Elevation: borders, not shadows. One shadow only, for overlays (dialogs, sheets, menus).
- Widths: forms are left-aligned, max 640 px per column; reading text max 72 ch.

## Shell
```
┌──────────────────────────────────────────────────────────────────────────────┐
│ mark TriageHub [Synthetic] │ Page title      ⚠ ● 10:42 shift ends 20:00 │ AR Asha R      [Lock] │
│                                                         Nurse · Red area tablet │
├──────┬───────────────────────────────────────────────────────────────────────┤
│ icon │                                                                       │
│ label│                     screen                                            │
│ …    │                                                                       │
└──────┴───────────────────────────────────────────────────────────────────────┘
```
- **Top bar** (full width) 56 px desk / 64 px tablet: product mark + name + Synthetic tag, `h1` page title; right side: storage warning (icon only, amber, tooltip), connection status, clock + "shift ends HH:MM" (clinical devices only), person (initials + name over "Role · Device"), and `Lock` (outlined, the word stays on tablets). Under 960 px: initials only and no product name; the title keeps its room.
- **Connection status:** live with nothing to send = a quiet petrol dot (filled circle, a slow halo that stops under reduced motion); its sentence is the accessible name and the tooltip. Any other state keeps its words on screen beside its shape (fail safe; never hover-only): ○ "Not live · connecting…", ◐ "Not live · every 10 s" (neutral grey, not petrol), ▲ "Offline · data from N min ago" (amber), ■ unsent alarm (critical), plus "N to send".
- **Tooltips** in the frame are the app's own (top-layer popover on hover, focus or tap; Escape or a tap elsewhere closes), never the browser's `title`.
- **Left rail** 80 px, only for a role with more than one screen (Nurse: Triage, Board, Handover; Doctor: Triage, Board, Handover, Pilot data; Admin: Live ops, Overview, Pilot data; desk: Register, Data queries; manager: Live ops, Data queries; coordinator and field coordinator: Overview, Trial control; PI: Overview, Trial control, Rules, Study results; analyst: Overview, Data checks, Data freezes, Study results; biostatistician: Overview, Trial control, Data checks, Data freezes, Study results). A one-screen role gets none. The desk asks before it leaves a half-filled registration. Icon (20 px) over label (14 px), the role's own screens only (ADR 0019 §6). Active = petrol tint + 3 px accent bar on the left edge, `aria-current="page"`. Its icons line up under the product mark.
- Kiosk screens (S6 display, wall board) have no rail or bar.

## Colour (literal values in `design/tokens/tokens.json`)
- Canvas `#F5F4F0`, work surface `#FFFFFF`, text `#1C1F23`, secondary text `#565A61`, hairline `#E3DFD8`, input border `#858077`.
- **One accent**: petrol `#155E75` (dark theme `#7FB8D6`) for primary actions, focus, selection and the active rail item. Nothing else is blue.
- **Zones mean zones only** (Red `#A4161A`, Yellow `#F5B800` with dark text, Green `#007A63`, Black). In lists: a 4 px zone bar on the row's left edge + the zone tint + the shape + the word. Never colour alone.
- **Timers and urgency**: the violet family, always with words ("4 min over target").
- System warnings (offline, stale, field errors): amber-brown with an icon and words.

## Icons
Lucide (ISC, `lucide` package), 20 px, stroke 1.75, `currentColor`, through the kit's `<svg thIcon="…">`. Zone shapes (▲ ● ■ ✕) stay the kit's own filled shapes. An icon never replaces a word for a clinical state. Clinical set: `stethoscope` (doctor, board), `clipboard-plus` (registration), `activity` (triage, vitals), `heart-pulse` (pulse), `timer` (waits), `bed` (beds), `monitor` (wall board), `gauge` (live ops), `chart-column` (overview), `lock` (lock), `wifi-off` (offline).

## Motion
- 150–200 ms, `cubic-bezier(0.2, 0, 0, 1)` (ease-out). Only `transform` and `opacity`.
- A new arrival slides in 8 px and holds a 2 s petrol highlight; a zone change cross-fades the bar and tint; buttons press to `scale(0.97)`.
- No motion on keyboard-driven actions; nothing bounces; `prefers-reduced-motion` turns animation off.
- One exception: the ED pulse's live dot breathes slowly (2.4 s opacity) to show the counts are live; it is off under reduced motion.

## Accessibility (WCAG 2.2 AA, plus clinical use)
Text 4.5:1, shapes and focus 3:1 (tested in `design/tests`). Focus ring 3 px petrol, 2 px offset, always visible on keyboard focus. Targets ≥ 24 px everywhere (2.5.8), 48 px on tablets. No hover-only information: every tooltip's content is also on the screen or in an accessible name.

## Sign-in (S1)
Split layout: left 40 % a petrol-ink panel with the product mark, the site and device line, and the **ED pulse** (per-zone counts: shape + word + number, a soft breathing dot showing it is live; counts only, never a name or token; without live counts the panel shows the mark alone, never a legend or made-up numbers); right 60 % the form, left-aligned, 400 px column. On touch screens the PIN pad keys are 72 px. Under 900 px wide the panel becomes a 120 px band on top.

## Banned
Gradient text, purple-blue "AI" gradients, glassmorphism, emoji, stock illustrations, centred forms, paragraphs of subtext, a second accent, card soup (cards only to group), all-caps eyebrows, decorative motion.
