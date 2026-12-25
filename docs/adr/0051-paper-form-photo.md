# 0051: A photo of a paper form becomes a draft, and a person confirms every field

**Status:** Accepted, 25 Dec 2026. Builds on ADR 0045 (paper forms), ADR 0029 (AI gateway) and ADR 0013 (AI boundaries).

## Context
Paper forms of the control period are keyed in by hand: up to 22 fields and 76 boxes each. A model that can see may read a photo of the form. Four things can go wrong:
- A wrong value that looks right enters the "before" data of the trial.
- The form shows a name, and code cannot mask a name in a picture as it does in text (ADR 0029).
- The boxes stand in colour bands, so reading ticks is close to reading a zone.
- The second entry exists to find mistakes of the first one. Two entries helped by the same model make the same mistake twice.

## Decision
- **A draft, never an entry.** The answer goes to the paper-form screen as proposals beside the photo. Nothing is stored until a person saves.
- **Every proposal is confirmed one by one.** The person says "it is right", types another value, or clears it. The form cannot be saved while a proposal is open. There is no "confirm all", and pressing Enter again and again does not confirm the next one. An answer can be changed, and its value then leaves the form.
- **Unreadable stays empty and is marked.** The model lists the fields it cannot read. A field it does not mention is also empty, and the screen says "not read". Nothing becomes a zero or "not ticked".
- **A blurred photo is not sent.** Added on 25 December 2026, after the evaluation: on one strongly blurred form the model made up seven normal-looking values and marked none. The browser measures how sharp the photo is and asks for a new one below a limit; the form can always be keyed in by hand. The limit was chosen on the 14 drawn forms (0.11 for that form, 0.23 for the slightly blurred one that was read right, 0.39 or more for the others; refused below 0.20). **It is not tested on real photos.** It does not see a photo that is blurred in one part only, nor writing that is sharp and unclear.
- **Never the zone.** The answer has no field for it, and the prompt does not ask. The person reads the written zone from the paper. The screen says so. The colour band of a ticked box is not in the answer either.
- **Only closed answers.** Numbers in a range, a date, a time, and choices from fixed lists. There is no free text, so a name or an instruction written on the paper has no place to go. The person types the form number.
- **The name is covered before the photo leaves the browser.** The person draws black covers over the name and anything else that names the patient, checks the exact picture that will be sent, and then sends it. There is no ready-made cover: a box at a guessed place would look like a covered name. The browser draws a new, smaller JPEG, so the cover is part of the picture, and the camera's data (place, time, device) is gone. Code cannot prove that the cover is in the right place.
- **Made-up forms only.** The feature has its own setting, off by default, beside the switch per hospital. The screen says "made-up forms only". Real forms need a provider that the hospital has approved (ADR 0029).
- **The photo is not kept.** Not in the database, not in logs or traces. At most 700 KB of JPEG is accepted, and the web server in front may hold the request in a temporary file while it passes it on. A photo that still holds the camera's data is refused.
- **Not for the second entry, nor for settling a difference.** Those screens have no photo reader. The first entry stores that it began with a photo, also when the photo was removed or every reading was wrong, so the mistakes of both ways can be compared. The server checks that the photo was read by this person and belongs to no other form.
- **Same gateway:** switch, budget, schema check with one repair try, call log, suggestion ledger. A picture adds one new input to the gateway, and only a feature that is listed for pictures may send one. A photo has longer time limits and a circuit breaker of its own, so slow photos do not stop the other features.
- **When it fails** (off, over budget, no answer) the empty form is there, as today.

## Considered options
| Option | Why not |
|---|---|
| Free text recognition on our server (Tesseract) | It needs no provider and leaks nothing. It reads print, and it is weak at handwriting and at ticks. |
| Fill the form and let the person correct it | People trust a filled field. One look at a full form misses one wrong number. |
| Detect and cover the name by itself | A wrong detection sends a name, and nobody notices. |
| Read the written zone too | It would be a transcription, but the project's rule is simple and has no exception: AI has nothing to do with the zone. |
| Use it for the second entry | The two entries would no longer be independent. |

## Consequences
- Confirming takes time. The evaluation measures what the model gets right, not whether the person is faster. That needs a test with people.
- A person can still confirm without looking. The random second entry finds a part of that.
- Before real use: an attempt that times out does not count in the token budget, and several photos sent at once all pass the budget check. A photo costs more than a sentence, so this matters more here.
- The hosted demo shows made-up example forms with recorded answers. They show the flow and prove nothing about quality.

## Evaluation
[docs/evals/paper-photo.md](../evals/paper-photo.md): 14 made-up forms, drawn by a script and called demo data, read once by one model on 25 December 2026. 127 of 134 values were right. The 7 wrong ones came from one strongly blurred form, look normal and carry no mark, so a person must answer every reading. The set was planned in two halves; it is one, because the prompt was not changed after a result. Drawn handwriting is easier than real handwriting.
