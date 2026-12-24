# 0035: Rules workbench: edits through fields, golden cases as the gate, a second person to publish

**Status:** Accepted, 24 Dec 2026

## Context
ADR 0007 keeps triage rules as versioned data, but a new version still needed a developer and a migration. A clinician must be able to change a limit. A wrong limit can make a sick patient look less urgent, so the way to change one matters more than the editor.

## Decision
- **A draft is not a rule version.** It lives in `rules.draft`; no device can suggest from it. One draft is open at a time and starts from the newest published version.
- **Edits go through fields, never raw JSON:** a numeric limit, the zone of a zone rule, and the label, each with a reason. The rest of a condition (age bands, comparisons, null checks) stays, so an edit cannot change a rule's logic. New rules still come with the software.
- **The label must follow the limit.** The nurse reads the label, so the server refuses a label whose numbers are not the limits as they are now.
- **One author per draft.** Only the person who started a draft changes it; a second editor could otherwise sign off their own edit. Any architect may discard it.
- **Golden cases are the gate.** All 393 run in the browser after each change, with the evaluator the tablets use, and once more on the server before it publishes. The browser's result is for speed; only the server's counts.
- **A case may change on purpose, one at a time and with a reason.** The server computes the new expected result. The signer sees each one, and the ones that became less urgent come first and are marked.
- **A second person signs off:** a clinical architect or the PI, never the author. The draft is locked while it waits. The signer publishes it or returns it with a note. The sign-off names the draft revision that was read; a draft that changed since is refused.
- **The database holds the line.** The app role cannot write `rules.rule_version`. `rules.publish_draft` is the only way in; it takes a submitted draft and a signer who is not the author.
- **Publishing reaches no site.** A rollout stays a separate deployment step (ADR 0007).

## Consequences
- The server trusts itself, not the browser, for the cases. The evaluator got `evaluateAll`, which lints a version once for many cases.
- **Green is not the same as tested.** Moving a limit that no golden case touches turns nothing red. The screen marks each such change "No golden case tests this change", for the author and the signer. It does not block: a signer decides.
- The golden cases match version 2 and later. Version 1 lacks some of their inputs, so the screen shows none for it.
- A published version stays marked provisional: the sign-off here is a demo step, not a clinical approval.
- Two limits sit inside a formula (systolic pressure by age). The workbench does not show them as fields.

## Alternatives rejected
- A JSON editor with validation: the lint finds a broken rule, not a wrong one.
- Letting failing cases through with one overall comment: nobody would read which patients moved.
- Sign-off by role only: an architect could then approve their own change.
