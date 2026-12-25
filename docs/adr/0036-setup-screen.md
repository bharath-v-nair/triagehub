# 0036: Setup screen: one central admin role, passwords made by the server, every access change ends the shift

**Status:** Accepted, 24 Dec 2026. ADR 0049 changes one point: an admin of one hospital now manages the people of that hospital too.

## Context
Staff, devices and hospital names came from a seed script, and a lost password needed a developer. Whoever manages access can also break every rule that needs a second person, so the limits on the admin matter more than the forms.

## Decision
- **Only the central admin** sees the screen and manages people and hospitals. An admin of one site still makes device codes, pairs screens and revokes devices, for that site only.
- **The server makes the password** (16 characters in groups, no look-alike letters). It is shown once and stored as a hash. It is in no audit row and no log. The admin never chooses one, so there is no weak or reused one to choose.
- **Hospital roles and central roles never mix** in one person. A hospital role needs a hospital; a central role has none.
- **Every access change ends the open shifts** of that person at once, and closes their live connections. A changed role, a new password, a new authenticator key and a block all work this way, so an old right never lives on in an open session.
- **Roles are replaced, not overwritten.** The old rows keep their end time, so who held which role on a given day can always be answered.
- **Nobody is deleted.** A person is blocked. Records keep the name of the person who made them.
- **An admin cannot change their own access,** also not their own password or key, and changes run one at a time while the server checks that the asker is still an admin. A sign-in waits for a change that came first, so an old password never opens a shift after a reset. Two admins can therefore not block each other at the same moment and leave none.
- **Hospital codes, their number and the trial plan are not editable here.** Name and district are.

## Consequences
- **The admin is a trusted role.** An admin can make a second account and so meet a rule that asks for a second person. The software cannot prevent that; the audit log names the admin who made each account. Review of admin actions is an organisational step.
- Central roles also need an authenticator key. The list shows who cannot sign in yet, and why.
- The list of people and devices is itself personal data about staff, so opening it is audited.

## Not built
- A person cannot change their own password; a new one comes from the admin.
- The temperature unit per site (ADR 0019 §9) is still a configuration value (°F unless set); the nurse can switch it on each form.
- The server does not check that the hospital of a new role exists: sites belong to another module. The screen offers only real ones, and an account with an unknown one sees no records.

## Alternatives rejected
- The admin types a first password: people reuse them, and the admin would know it for good.
- A password by email or SMS: hospital roles have no verified address in the system, and it adds a paid service.
- Deleting a person: triage records would lose their author.
