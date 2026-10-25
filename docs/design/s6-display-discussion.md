# S6 waiting-room display: open discussion (26 Oct 2026)

Status: **decided 26 Oct → ADR 0016** (Red only in a neutral "With doctor" line; "Now calling" with layout A). Spec for the 1.1 session = ADR 0016 Decision section. Feeds the reply to the step 1.1 session after R17.

## Why S6 is reopened
The 1.1 design review checked the mockups against the design brief (bugs, states, accessibility). It did not test whether patients and relatives understand the screen. S6 is the only public-facing screen, so its concept needs a user-level critique. Staff screens (S1–S5, S7, S8): he reviewed them, no concept problems; no extra critique.

## Patient journey the screen must show
1. Registered at the desk → token printed → **Waiting for triage**.
2. Nurse triages → zone Red / Yellow / Green. Red goes straight into the resuscitation area; Yellow and Green wait for a doctor in their area.
3. Doctor sees the patient (`arrival_state.stage = seen`) → **with a doctor / being treated**.
4. Closed (discharged, admitted, referred, died) → token leaves the screen.
Re-triage can move a token between zones at any time.

## His questions and the current answers
| Question | Answer so far |
|---|---|
| Show Red? | Yes. Relatives of Red patients need to see the token too. Open: how, since Red never "waits". |
| Who is it for? | Patients and relatives in the waiting area. Staff use S5. |
| Both languages or rotate? | Both at once; never rotate (R16 §3). Order: Malayalam vs English first is **his call**; make it a setting. |
| Rows | 3 rows: readable to ~10 m on a 43" 1080p TV (R16 §4 arithmetic checked). |
| Paging | Any overflowing column pages; 15 s per page; big "1 / 3 →" per column (R16 §5). |
| Number colour | White numbers (most legible at distance). Zone colour on the region: tinted panel, coloured top edge, coloured header words + shape. |
| Header words in colour or white? | Colour + shape for the zone name only (identifier, large, few); check contrast with the design package's token tests; Red needs a lighter red on dark. |
| Green shade | Bluish mint so colour-blind viewers separate it from Red (1.1 approval draft). Final value from token contrast tests. |
| "Now calling" | The system has no "called" event (stages: registered, triaged, seen, closed). A "Just went in" strip reports after the fact and confused him: **dropped**. A real "Call token" action on S5 is a possible backlog item, not Phase 1 scope yet. |

## Mistakes in the chat sketch (record)
- Red was left out of the columns and folded into a "Being treated inside" strip; unclear to him, and it hides which zone a treated patient is in.
- "Just went in" had no clear meaning to a viewer.
- Lesson: don't design the public screen in chat; research references, write a spec, then critique against personas.

## R17 findings (26 Oct) and options
- Every real queue board (Qmatic, Wavetec, Indian bank boards, Passport Seva) leads with a large **Now calling** token + destination, usually with voice. Our screen has none because the system has no "called" event.
- R17 rule: no Red queue or Red count on a public board; Red relatives are updated by staff in person (Indian ED proposal: every 15–20 min). Our counter-point (his): relatives want to see the token. Middle option: a neutral **With doctor** list (no zone) shows "still inside" for every zone, Red included, without labelling anyone critical.
- Layout options: A call-first (big call on top, Yellow and Green waiting below), B per-area columns each with its own call, C one call + status rows. **Recommendation: A**, plus a small neutral "With doctor" line.
- "Now calling" needs a new **Call** action on S5 and a `called` stage: a scope addition touching 1.6a, 1.6b and 1.9. Needs a new ADR (0016) and his decision; if declined, S6 keeps waiting columns only.

## Next
1. R17 research (prompt in `internal research notes`).
2. Write the S6 spec here from R17: columns, states, wording, two languages, Red handling.
3. Send spec + other screen notes in one message to the 1.1 session; its design-review agent critiques against three personas (patient, relative of a Red patient, triage nurse) before he approves.
