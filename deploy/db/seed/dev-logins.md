# Test logins for the local stack (Development only)

Fake values for the synthetic local stack that `docker compose up` builds; `dev-logins.sql` loads them. They exist in no
other environment, and the dev routes answer only when the API runs as Development (`compose.yaml`).

## Quickest: the Dev sign-in page

No codes, passwords or PIN to choose. In the browser's address bar type the page's address and press Enter:

- on the Mac: `localhost:8080/api/v1/dev`
- on the phone: `https://<Mac address>:8443/api/v1/dev` (the README's phone steps first, for the certificate)

1. **Step 1: use this browser as…** click **Registration desk**, **Tablet / phone** or **Laptop**. Once per browser; again
   after `docker compose down -v`.
2. **Step 2: sign in as…** click **DEO**, **Nurse**, **Doctor**, **Manager**, **Admin (live ops)**, **Coordinator (trial overview)**, **Data analyst** or **Biostatistician**. The app opens, signed in.
3. When the screen locks, the PIN is **`4821`** for everyone signed in this way.

To change person, open the page again and click another Step 2 button. **Admin**, **Coordinator**, **Data analyst** and **Biostatistician** are central roles with
no authenticator code here (Development only): pick **Laptop** in step 1; when the screen locks it asks for the password
`dev-only-pass`, not the PIN. The Coordinator opens on the seven-site overview (S8).

## Real sign-in (to test the sign-in screens themselves)

### Staff (site S01, "Trial site S01 (lead)")

Every account below has the password **`dev-only-pass`**.

| User name | Role | Second step |
|---|---|---|
| `s01.nurse` | Nurse | choose a 4-digit PIN at sign-in (not 1234 or 0000) |
| `s01.doctor` | Doctor | choose a 4-digit PIN |
| `s01.deo` | DEO (registration desk) | choose a 4-digit PIN |
| `s01.manager` | Hospital manager | choose a 4-digit PIN |
| `central.admin` | Admin (central) | 6-digit code from an authenticator app |
| `central.coordinator` | Coordinator (central) | 6-digit code from an authenticator app |
| `central.analyst` | Data analyst (central) | 6-digit code from an authenticator app |
| `central.biostatistician` | Biostatistician (central) | 6-digit code from an authenticator app |

Authenticator for the central roles: in Google Authenticator tap **+** → **Enter a setup key**, account name
`TriageHub dev`, key **`DEVONLYTOTPKEY23`**, type **Time based** → **Add**.

### Device codes (one-time)

A browser must be an enrolled device of the site before anyone can sign in on it. Type or paste this address into the address bar once in each
browser, with one unused code (each code works once; `docker compose down -v` makes them all new again):

`<app address>/api/v1/dev/enrol?code=<code>`, e.g. `localhost:8080/api/v1/dev/enrol?code=dev-laptop-1`

| Codes | Device kind |
|---|---|
| `dev-laptop-1`, `dev-laptop-2`, `dev-laptop-3` | laptop (for the Mac's browsers) |
| `dev-phone-1`, `dev-phone-2`, `dev-phone-3` | tablet (for phones) |

Unused codes expire 30 days after the stack was last started.
