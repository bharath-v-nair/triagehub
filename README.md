# TriageHub

Emergency-department triage for a seven-site trial at Kerala government medical colleges, built on Kerala G.O.(Rt) 998/2020 (Red / Yellow / Green / Black). Offline-first tablets, live zone board, waiting-room display, trial and research dashboards. All data is synthetic.

Stack: .NET 10 (modular monolith) · Angular 22 PWA · PostgreSQL 18 (row-level security per site).

Start here: `docs/brief.md` → `docs/hld.md` → `docs/adr/`. Build plan: `build plan (not published)`.

## Run it locally
Needs Docker and the .NET 10 SDK.

- Whole stack: `docker compose up --build`, then open http://localhost:8080 (`/health/live`, `/health/ready`). Compose creates the database roles, runs the migration bundles and loads the synthetic seed before the API starts; after changing `deploy/db/init`, reset with `docker compose down -v`. Step by step, phone included: "Run the whole stack" below.
- New migration (per module): `dotnet tool restore`, then `dotnet ef migrations add <Name> --project src/Modules/<Module> --startup-project src/TriageHub.Api --context <Module>DbContext --output-dir Internal/Migrations`; make the class `internal`, and call `EnableSiteIsolation` for every table with a `site_id` (the policy-coverage test fails otherwise). Add a new module context to `deploy/migrate/Dockerfile`.
- Tests: `dotnet test --verbosity quiet` (integration tests start `postgres:18` with Testcontainers, so Docker must be running).

## Run the whole stack (laptop and phone)
Works on Intel and Apple-silicon Macs and on Linux: the images build for the machine's own CPU. Needs Docker Desktop running and about 6 GB free disk. Everything below is Development only, with synthetic data.

1. Once: tell the stack the Mac's Wi-Fi address, so its HTTPS certificate covers it. In Terminal, in the repo folder (this replaces any other `LAN_IP` line in `.env` and keeps the rest):
   `(grep -v '^LAN_IP=' .env 2>/dev/null; echo "LAN_IP=$(ipconfig getifaddr en0)") > .env.new && mv .env.new .env`
   (`cat .env` should show e.g. `LAN_IP=192.168.1.4`; if the address is empty, try `en1`. Run it again whenever the Mac gets a new address, then step 3.)
2. From a clean state (deletes the local database): `docker compose down -v`
3. Build and start, waiting until everything is healthy (the first build takes about 8 minutes):
   `docker compose up -d --build --wait`
4. Check: `curl http://localhost:8080/health/ready` prints `Healthy`. `docker compose ps -a` shows `migrate` and `seed` as `Exited (0)`, `api` and `web` as `healthy`, `https` as `Up`.
5. Stop: `docker compose down` (keeps the data) or `docker compose down -v` (deletes it; the device codes and test data start fresh).

Only the web ports listen on the network (8080 plain, 8443 HTTPS, 8081 the CA certificate download); the database stays on `127.0.0.1:5432`. Everything served is synthetic, but anyone on the same Wi-Fi can open it: use a trusted home network and run `docker compose down` when finished.

### Demo on one laptop
`deploy/demo/open-ed.sh` opens the desk, nurse, doctor and wall board as four separate devices (one Chrome data folder each), already signed in; `web/e2e/demo-flow.e2e.ts` checks the same story end to end. Click by click: [deploy/demo/README.md](deploy/demo/README.md).

### Sign in on the local stack
The quickest way is the **Dev sign-in** page, which exists only on this local stack: `http://localhost:8080/api/v1/dev`. It has two rows of buttons. **Step 1** makes this browser a device of site S01 (a registration desk, a tablet/phone or a laptop; once per browser). **Step 2** signs you in as the DEO, Nurse, Doctor or Manager and opens the app. When the screen locks, unlock with the dev PIN **`4821`** (the page shows it). Several staff can sign in on one device in turn (shared device; the lock screen switches between them).

The real screens still work, for testing them: logins and one-time device codes are in `deploy/db/seed/dev-logins.md` (all passwords `dev-only-pass`).

Laptop (Chrome; Firefox works too, Safari does not keep the HTTPS-only cookies on `http://localhost`):
1. Click Chrome's address bar, type `localhost:8080/api/v1/dev` and press Enter. The **Dev sign-in** page opens.
2. Under **Step 1**, click **Laptop** (or **Registration desk** to test the desk). The line under the buttons says "This browser is now a laptop of site S01".
3. Under **Step 2**, click **Nurse**. The app opens, signed in as the nurse.
4. To be someone else, type `localhost:8080/api/v1/dev` again and click another role under Step 2 (no need to repeat Step 1).
5. To be the doctor at the same time, open a second Chrome window as a guest (profile icon, top right → **Guest**) and do steps 1 to 3 there with **Doctor**.
6. For the **staff wall board** (the nurses' station TV), open another guest window, type `localhost:8080/api/v1/dev` and click **Staff wall board**: that window becomes the TV and opens `/wall`. Do not do this in a window you sign in with: it replaces that window's device. Press F11 for full screen.

Phone (Android, Chrome, same Wi-Fi as the Mac). Plain `http://` to the Mac cannot keep a session (the cookies are HTTPS-only and the PIN lock needs a secure page), so the phone uses `https://<Mac address>:8443`. Below, `192.168.1.4` stands for the address in `.env`.
1. Trust the stack's certificate, once per phone (it survives `docker compose down -v`; the CA lives in the git-ignored `.dev-https/` folder):
   1. The phone needs a screen lock (PIN or pattern); Android will not install a certificate without one.
   2. In Chrome open `http://192.168.1.4:8081/triagehub-dev-ca.crt`. It downloads `triagehub-dev-ca.crt` (if Chrome asks, tap **Download**).
   3. Open **Settings**, search for **CA certificate**, tap it (path: Security & privacy → More security & privacy → Encryption & credentials → Install a certificate → CA certificate), tap **Install anyway**, enter the screen lock, and pick `triagehub-dev-ca.crt` from Downloads. "CA certificate installed" appears.
   4. Close Chrome fully (recent apps → swipe it away) and open it again.
   No time for that? Skip it: in step 2 Chrome says "Your connection is not private"; tap **Advanced** → **Proceed to 192.168.1.4 (unsafe)**. Sign-in works; only the offline copy (service worker) does not.
2. Type `https://192.168.1.4:8443/api/v1/dev` into Chrome's address bar. The **Dev sign-in** page opens.
3. Tap **Tablet / phone** under Step 1, then **Nurse** (or any role) under Step 2. The app opens, signed in. The PIN is `4821`.
4. If the page does not load at all, allow incoming connections for Docker on the Mac: System Settings → Network → Firewall → Options.

If a button says "Do step 1 first", this browser is not set up yet (or the database was reset with `docker compose down -v`): click a Step 1 button, then try again.

Try a visit (registration is the DEO's screen, triage the nurse's, the board the doctor's):
1. On one device, sign in as the DEO and register a patient (e.g. **Unknown patient**, age 40, Male, phone and address "Not known", **Register**). Note the token, e.g. `001`.
2. As the nurse (another device, or the **Nurse** button on the Dev sign-in page of this one), type the token in **Slip token** → **Open**, fill the observations, pick a zone and reason, **Save triage** → **Yes, this patient**.
3. As the doctor, open `/board`.
After switching user on one device the app may stay on the previous person's screen: reload the page on the new person's screen (`/registration`, `/triage` or `/board`), tap your name and enter your PIN.

Remove the certificate from the phone when finished with the project: Settings → search **Trusted credentials** → **User** tab → **Caddy Local Authority - 20xx ECC Root** → **Remove**.
