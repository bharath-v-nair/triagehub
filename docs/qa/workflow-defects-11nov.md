# Workflow defects, 11 Nov 2026

Found by running the full workflow end to end on a fresh local stack (`web/e2e/demo-flow.e2e.ts`, one browser context
per device): desk registration → nurse triage (tablet) → doctor re-triage → board ("With", "Triaged by") → patient page →
disposition → wall board → seven-site overview. Synthetic data only; demo data loaded with
`dotnet run --project tools/Synthetic -- load --profile demo`.

Re-run: start the stack, load the demo data, then `cd web && npx playwright test -c playwright.demo.config.ts`
(screenshots of every step in `web/test-results/demo-flow/`).

## Open (clinical safety first)

### D1. FIXED (P2): Wall board hides patients at a normal load, and its warning contradicts its own tiles (clinical safety)
- **Owner:** `web/src/app/features/wall-board`
- **Severity:** High. The staff wall board is how the nurses' station sees who needs action; a cut-off row or an unclear
  "not shown" message can hide a patient from the people who should act.
- **Steps:** fresh stack; load the demo data; open the staff wall board at 1920×1080 (S01 has ~28 patients in the
  department).
- **Expected:** every zone row fits, or the overflow tile says exactly who is hidden and whether any of them is late or
  needs a doctor; the footer legend stays visible.
- **Actual:** the Green row is cut off at the bottom of the screen and the legend is gone. The orange banner says "some who
  need action are not shown", while both "+N more" tiles say "none late". A tile reads "Re-triage 0 min late" (should read
  as due now).
- **Screenshot:** `private/demo-defects/wall-overflow-1920.png` (local only).

### D2. FIXED (P2): Seeded patients are never re-triaged after the demo load (data realism, not clinical logic)
- **Owner:** `tools/Synthetic`
- **Severity:** Medium (demo and testing only; synthetic data).
- **Steps:** load the demo data; wait 30–60 minutes; open the board or the wall board.
- **Expected:** a working department: only the odd patient overdue for re-triage.
- **Actual:** after the load nobody re-triages the loaded patients, so the share showing "Re-triage … late" grows with time.
  (Not checked: whether `replay` re-triages the loaded patients; it streams new arrivals.)
- **Workaround:** load shortly before use, or `docker compose down -v` and load again.
- **Fix (P2):** the local demo now runs `live` (the hosted demo's feed: backfills 12 h, then plays every stay to its end in real time, re-triages included); `DemoRealismTests` holds it to 0.2–2 overdue per site. `deploy/demo/README.md` step 4.

### D3. FIXED (P2): "Storage not protected" warning on every screen in a fresh browser
- **Owner:** app frame, `web/src/app/core`
- **Severity:** Low (UX).
- **Steps:** open any staff screen in a new Chrome profile.
- **Expected:** a calm, explained notice (it matters only while unsent work is queued).
- **Actual:** an orange ⚠ in the top bar on every screen, with no unsent work. Accurate (the browser has not granted
  persistent storage), but reads as an error.
- **Fix (P2):** the warning shows only while work is waiting to send (`storageAtRisk`); the device-health view still shows the protection state.

## Fixed in PR #66
- **"Triaged by Nurse Nurse S01" / "Dr Doctor S01"** on the confirm dialog, board and patient page (staff named by role and
  site got the role twice). Fixed in `web/src/app/core/session/roles.ts`, test in `roles.spec.ts`.
- **Every open patient "Re-triage 200–437 min late" right after the demo load:** the load gave stays still open at load time
  no re-triages. Fixed in `tools/Synthetic/Replay.cs` (re-triages up to the load time), test in `DemoRealismTests`. Overdue
  right after a load went from most open patients to about 1 in 10, none over 30 minutes.

## Checked and working
Registration and token slip; the tablet's waiting list picking up the desk's arrival by itself; nurse triage with the rule
suggestion and the confirm-patient dialog; the tablet's queue sending the triage; doctor re-triage to Red; board Red filter,
"by …" and "With"; "I'm taking this patient"; patient page (rules fired, abnormal readings, With); disposition recorded
once; the patient leaving the board and the wall board live; seven-site overview counts and stepped wedge.
