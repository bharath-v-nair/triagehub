# 0037: Sync conflicts: the more urgent zone stays until a person has looked

**Status:** Accepted, 24 Dec 2026. Adds one exception to ADR 0005 ("current zone = the latest confirmed triage by clinical time") and closes the gap named in ADR 0030.

## Context
Two people can triage one patient while one of them has no connection. By ADR 0005 the latest triage by clinical time sets the zone. That is right for a re-triage, whose nurse knew the earlier zone. It is wrong here: a Red written offline at 10:00 and sent at 10:15 disappeared behind a Green written at 10:05 by someone who never saw the Red. Nobody was told. Second dispositions and triages without a patient were already stored as conflicts (ADR 0015 B4, B7), but no screen showed them.

## Decision
- **A zone conflict** is a pair of triages of one patient where the normal rule would leave the **less urgent** zone on the board, and the later-arriving one was written without knowledge of the other. All of these must hold: it was written out of contact (or on a slip with no patient), the other one reached the server after this device's last contact, and it came from another device.
- **The more urgent zone and the earlier re-triage time stay on the board** while the conflict is open, with an alert. Both triages are kept unchanged.
- **Only a look at the patient ends it.** A new triage made after the conflict was recorded ends it and sets the zone as usual. Or a nurse or doctor says "I have seen the patient, keep the zone". There is no button that lowers a zone. After such a look, a triage written before it can still raise the zone, but not lower it. If the patient dies or leaves the ED, the conflict ends with the visit.
- **The device says what it knew.** Each triage carries `dataAsOf`, the time the device last got the board's data. Only a connected live channel counts as "in contact": WiFi with no server behind it does not. Without the field, the server takes the time of the triage itself.
- **A second disposition** is closed by a doctor: the first stands, or the second was right, with a note. The record keeps the first in both cases. A change of a disposition stays a data correction, not a click here.
- **A triage without a patient** is linked by hand to a patient who came in the day before it, by the desk, a nurse or a doctor. Patients whom someone else triaged meanwhile are in the list too: linking them is how the two zones meet. "No such patient" needs a note and a nurse or doctor.
- **The database holds the line:** a conflict is resolved once; what was in conflict cannot be changed or removed.
- **The same screen shows this device's own unsent work,** also without a connection. Refused work can be sent again, under a new command id because the server repeats its answer to the old one, and is never deleted.

## Consequences
- A false alarm costs one look at a patient. A missed one could cost far more, so the rule prefers the alarm.
- `triage.triage` stores the device that sent it. Older rows have none and count as another device.
- Notes are free text by staff. They show on the screen and stay out of the audit log and the logs.
- Two people who triage online in the same minute are not covered: each screen shows the other's zone within seconds. A live channel that breaks is noticed after up to 30 seconds; a triage in that gap counts as in contact.

## Alternatives rejected
- Always the more urgent of all triages: a patient who gets better would stay Red.
- Ask on every offline triage: most have no other triage beside them, and staff would learn to press the button away.
- Let the later one win and only warn: a warning on the wrong zone is still the wrong zone.
