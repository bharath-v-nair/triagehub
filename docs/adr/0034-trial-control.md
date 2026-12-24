# 0034: Trial control: a locked plan, and changes with a reason and a second person

**Status:** Accepted, 24 Dec 2026

## Context
In a stepped-wedge trial the switch dates are the treatment assignment. The analysis needs the plan the study started with and the day each site really switched, kept apart. A date that one person can quietly edit makes both worthless.

## Decision
- **Three dates per site, never mixed:** the locked plan (`trial.site_mode_period`), the plan now (locked plan plus the newest approved move) and the actual switch day.
- **The locked plan has no edit.** No screen or endpoint changes it. It is locked from the day it is loaded.
- **Every change is a request** (`trial.schedule_change`): a new planned date (after today) or an actual switch (today or earlier), with a reason code. "Other" needs a note. It counts only after a second person approves it.
- **Second person:** the PI or the coordinator, but never the one who asked. The person who asked can only withdraw. The database checks this too, not only the API.
- **Nothing is overwritten.** A decided change cannot be edited or deleted (trigger and grants). A correction is a new request.
- **A planned day that passed with no recorded switch shows as "due", never as switched.** The screen does not guess.
- **A site that switched has a closed plan:** only its actual date can be corrected.
- **Writes:** a central role reads all sites and writes none (ADR 0006), so a request runs in its own short transaction as the system role, after the role check. Both steps are audited with codes; the note is left out because it is free text.

## Consequences
- Recording a switch does not change what a site's devices do. In this version the mode is a study fact, not a feature switch.
- The overview (S8) and the research copy (ADR 0033) still use the planned periods. Analysis by actual exposure reads the approved actual dates from here.
- Two approvers must exist. If one is away, a change waits; that is the price of the rule.

## Alternatives rejected
- Editing the period rows with an audit trail: the plan is then only recoverable from a log.
- One approver by role (PI only): the PI's own requests would have no second person.
