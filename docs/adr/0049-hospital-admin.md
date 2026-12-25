# 0049: Hospital admin: people and devices of one hospital, held to it by the database too

**Status:** Accepted, 25 Dec 2026. Changes ADR 0036 on one point: the central admin is no longer the only one who manages people.

## Context
A nurse who forgets a password at 2 a.m. waits for the one central admin. A new TV waits for the same person. The role Admin with one hospital already existed for devices, but nobody could be given it on the screen, and it could not help a person.

## Decision
- **A hospital admin is the role `Admin` with a hospital.** Only the central admin gives or takes it. It stands alone: a hospital admin has no second role, because whoever manages access must not also treat, register or report.
- **For their own hospital they may:** add a person with a hospital role (registration, nurse, doctor, manager), change these roles, make a new password, block and unblock, make device codes, pair TVs and revoke devices.
- **They may not:** see or touch a person or a device of another hospital, give the role Admin, change another admin, change a person who also works elsewhere, move a person to another hospital, make authenticator keys, or rename a hospital. The central admin does these.
- **Another hospital's person or device reads as "not found",** so the answer does not say that it exists. One exception: user names are unique across all hospitals, so "this user name is taken" can show that a name is in use somewhere. It names no hospital and no person.
- **The database refuses it too.** Changes of access run as the system role, which normally sees all hospitals. For a hospital admin the same work now runs in the scope of that one hospital (ADR 0006), so the row-level policies hide every other row. Two rules are new, because a person has no hospital of their own: in a hospital's scope no `Admin` role can be written or ended, and a person can be changed only if every open role they hold is at that hospital.
- **All limits of ADR 0036 stay:** nobody changes their own access, a change ends the open shifts, passwords are shown once, nobody is deleted, each change is audited with the hospital.

## Consequences
- **The hospital admin is a trusted role.** They can set a nurse's password and then sign in as that nurse. The nurse notices, because the old password stops working. Nobody notices an account they make for a person who does not exist, or a manager's account they reset to sign off as the manager. The audit log holds each of these acts and who did it (never the password itself), so somebody else must review the rows for new accounts and new passwords. That review is an organisational step.
- A hospital admin signs in with a password on a registered device of the hospital, without an authenticator key, like the rest of the hospital's staff.
- The owner role of the database may read who holds which role, because the check needs it. It holds no patient data.

## Alternatives rejected
- **Check in the server only:** one forgotten condition would open all hospitals, which ADR 0006 exists to prevent.
- **A separate database role for hospital admins:** one more login and one more pool for the same result.
- **Let the hospital manager do it:** the manager signs off reports and queries; the person who makes accounts should not also be the second person of a check. This keeps the duties apart; it does not stop an admin who takes over the manager's account (see above).
