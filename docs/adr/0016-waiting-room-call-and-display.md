---
status: accepted
date: 2026-10-26
---

# 0016 Waiting-room display: "Now calling" and no Red queue

## Context
The S6 mockup showed four token columns (waiting for triage, Red, Yellow, Green). Viewers could not tell what the columns meant, and it had no "Now calling" token, which every real queue board leads with (R17: Qmatic, Wavetec, Indian bank boards, Passport Seva). Red patients never wait, and published advice is not to show a Red queue or count publicly; relatives of Red patients are updated by staff in person (R16 §2, R17 §2). Studies show public ED displays are easily misread (R17 §4: 4 of 18 read one correctly). Discussion: `docs/design/s6-display-discussion.md`.

## Decision
- **Call action:** staff in the Yellow or Green area tap **Call** on a waiting token on S5. New arrival stage `called` between `triaged` and `seen`; `seen` still records the doctor's first contact. A call writes an audit row and a change-feed event.
- **S6 layout "call-first" (R17 option A):** a large **Now calling · ഇപ്പോൾ വിളിക്കുന്നു** banner (token + area) on top; below it, **Waiting for triage**, **Yellow waiting** and **Green waiting** panels (white numbers, zone-tinted panels, coloured header word + shape); one neutral **With doctor** line (all zones, Red included, no colour); one bilingual safety line.
- **Red** has no column or count. A Red token appears only in **With doctor**.
- **Missed call (defaults, check with the trial team):** a call stays on the banner for 2 minutes; staff can re-call; after 2 re-calls the token returns to waiting with a "please check with staff" note on S5 only.
- Both languages at once; language order is a site setting. Paging (15 s) never applies to the call banner.
- No audio in Phase 1 (the TV is a browser; voice/PA is a trial-team question).

## Considered options
- Keep four zone columns: rejected (unclear; Red never waits; public Red labelling).
- Hide Red entirely: rejected (relatives get no sign the patient is inside).
- Call banner per area (R17 option B) or status rows (option C): B splits attention; C needs more reading at 5–10 m.
- No call feature: rejected; without it the screen answers "am I still waiting" but not "is it my turn".

## Consequences
- Steps 1.6a (stage + call endpoint + audit), 1.6b (feed event to the display audience), 1.9 (S5 Call button, S6 layout) grow slightly; step 1.1 mockups change for S5 (Call button) and S6.
- `docs/data-model.md` (`arrival_state.stage`), the OpenAPI contract and the hazard log need updating in those steps (new hazard: wrong token called).
- Defaults for call timeout and re-calls are assumptions until the trial team confirms how the ED calls patients today.
