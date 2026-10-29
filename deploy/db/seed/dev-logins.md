# Test logins for the local stack (Development only)

Fake values for the synthetic local stack that `docker compose up` builds; `dev-logins.sql` loads them. They exist in no
other environment, and the device-code route answers only when the API runs as Development (`compose.yaml`).

## Staff (site S01, "Trial site S01 (lead)")

Every account below has the password **`dev-only-pass`**.

| User name | Role | Second step |
|---|---|---|
| `s01.nurse` | Nurse | choose a 4-digit PIN at sign-in (not 1234 or 0000) |
| `s01.doctor` | Doctor | choose a 4-digit PIN |
| `s01.deo` | DEO (registration desk) | choose a 4-digit PIN |
| `s01.manager` | Hospital manager | choose a 4-digit PIN |
| `central.admin` | Admin (central) | 6-digit code from an authenticator app |
| `central.coordinator` | Coordinator (central) | 6-digit code from an authenticator app |

Authenticator for the central roles: in Google Authenticator tap **+** → **Enter a setup key**, account name
`TriageHub dev`, key **`DEVONLYTOTPKEY23`**, type **Time based** → **Add**.

## Device codes (one-time)

A browser must be an enrolled device of the site before anyone can sign in on it. Type or paste this address into the address bar once in each
browser, with one unused code (each code works once; `docker compose down -v` makes them all new again):

`<app address>/api/v1/dev/enrol?code=<code>`

| Codes | Device kind |
|---|---|
| `dev-laptop-1`, `dev-laptop-2`, `dev-laptop-3` | laptop (for the Mac's browsers) |
| `dev-phone-1`, `dev-phone-2`, `dev-phone-3` | tablet (for phones) |

Unused codes expire 30 days after the stack was last started.
