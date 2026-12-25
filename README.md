# TriageHub

**[Open the live demo](https://triagehub-demo.onrender.com)**: one tap, no sign-in, made-up patients. The free server sleeps when nobody uses it and wakes in about a minute.

Emergency-department triage for a seven-site trial at Kerala government medical colleges, built on Kerala G.O.(Rt) 998/2020 (Red / Yellow / Green / Black). Offline-first tablets, live zone board, waiting-room display, trial and research dashboards. All data is synthetic.

Stack: .NET 10 (modular monolith) · Angular 22 PWA · PostgreSQL 18 (row-level security per site).

Start here: `docs/brief.md` → `docs/hld.md` → `docs/adr/`. Build plan: `build plan (not published)`.

## Run it locally
Needs Docker and the .NET 10 SDK.

- Whole stack: `docker compose up --build`, then open http://localhost:8080 (`/health/live`, `/health/ready`). Compose creates the database roles, runs the migration bundles and loads the synthetic seed before the API starts; after changing `deploy/db/init`, reset with `docker compose down -v`. Step by step, phone included: "Run the whole stack" below.
- Azure, as files only and never deployed: `deploy/azure/README.md`. `deploy/azure/check.sh` checks them without an account.
- New migration (per module): `dotnet tool restore`, then `dotnet ef migrations add <Name> --project src/Modules/<Module> --startup-project src/TriageHub.Api --context <Module>DbContext --output-dir Internal/Migrations`; make the class `internal`, and call `EnableSiteIsolation` for every table with a `site_id` (the policy-coverage test fails otherwise). Add a new module context to `deploy/migrate/Dockerfile`.
- Tests: `dotnet test --verbosity quiet` (integration tests start `pgvector/pgvector:pg18` (PostgreSQL 18 + pgvector) with Testcontainers, so Docker must be running).
- Public page, totals only and no sign-in: http://localhost:8080/public (`PublicFigures:Enabled`, off by default, on in Compose; ADR 0050).

## Run with your own keys
The AI features ("Ask the protocol", "Ask the pilot data"; ADR 0029, 0031, 0032) run in one of four modes, set by `Ai:Mode`. Triage works the same in every mode: the AI never sets a zone, and with AI off or down the nurse uses the printed chart. Voice entry of vital signs works on the triage form with demo patients: the nurse speaks or pastes a sentence, code checks each value, and nothing enters the form before the nurse taps it (ADR 0048). Measured on 50 held-out typed sentences: rules in code, with no model, showed no wrong value and left 12 of 109 readings empty for the nurse to type. We wrote the sentences ourselves, so that is an easy test. A model as second reader did not do better and is off by default ([docs/evals/voice-vitals.md](docs/evals/voice-vitals.md)). No speech and no Malayali speaker was tested. Known weak spot: a dose whose medicine is named only after a comma is caught only when the name is on a short word list. A photo of a paper triage form can start a new paper form: the person covers the name, the model proposes values, and the person answers each one before the form can be saved; the written zone is never read (ADR 0051). It takes made-up forms only and is off by default. On 14 drawn forms a model read 127 of 134 values right; the 7 wrong ones came from one blurred form and looked normal ([docs/evals/paper-photo.md](docs/evals/paper-photo.md)).

| Mode | What it does | Key |
|---|---|---|
| `Off` (default) | No AI. The buttons say "off". | none |
| `Replay` | Answers recorded in `src/Modules/Ai/Recordings/` (CI and the hosted demo). An unrecorded question shows "unavailable". | none |
| `Live` | Your provider, your key, your cost. | yes |
| `Record` | `Live`, and each answer is saved to `Ai:RecordingsPath` for replay. Developer machine only. | yes |

The provider is any OpenAI-compatible endpoint: Gemini (default) or an Azure AI Foundry resource. The same key serves chat and embeddings.

1. Get a key. Gemini: open Google AI Studio → **Get API key** → **Create API key**. Foundry: in the Azure portal open your Azure AI Foundry (Azure OpenAI) resource → **Keys and Endpoint**; deploy a chat model and an embedding model that can return 768 numbers (e.g. `text-embedding-3-small`), and use the resource's `https://<name>.openai.azure.com/openai/v1/` address as the endpoint and the deployment names as the models.
2. Give the key to the app in one of these ways. Never put it in a committed file.
   - **docker compose:** `cp .env.example .env`, then in `.env` set `AI_MODE=Live` and `AI_API_KEY=<your key>` (and `AI_ENDPOINT`, `AI_MODEL`, `AI_EMBEDDING_MODEL` for Foundry). Run `docker compose up -d --build --wait`.
   - **`dotnet run` (Development):** `dotnet user-secrets set "Ai:ApiKey" "<your key>" --project src/TriageHub.Api`, and `dotnet user-secrets set "Ai:Mode" "Live" --project src/TriageHub.Api`. The secret is stored in your user profile, outside the repo.
   - **Environment variables:** `Ai__Mode=Live`, `Ai__ApiKey=<your key>`, `Ai__Endpoint=…`, `Ai__Model=…`, `Ai__Embedding__Model=…` (double underscore for `:`).
   - **Azure App Service:** store the key in Key Vault and set the app setting `Ai__ApiKey` to a Key Vault reference, `@Microsoft.KeyVault(SecretUri=https://<vault>.vault.azure.net/secrets/ai-api-key/)`; give the app's managed identity the **Key Vault Secrets User** role.
3. Check: sign in as the **Triage nurse**, click **Ask the protocol**, ask "How often do I re-triage a Yellow patient?". An answer shows a quote and its source. The first question at a site takes a few seconds longer: it builds that site's index (one embedding call for the whole corpus).
4. Limits: each person and each feature has a daily token budget (`Ai:Budget:UserTokensPerDay`, `Ai:Budget:FeatureTokensPerDay`); at the limit the screen says so. A free-tier key is rate-limited (HTTP 429): the screen then says "Protocol help is unavailable. Use the printed chart.", and questions already answered at the site still come from the answer cache.
   Both assistants were measured with a real model: scores, method and limits for [Ask the protocol](docs/evals/protocol-assistant.md) and [Ask the pilot data](docs/evals/data-assistant.md). The app shows the results at `/ai-quality.html`.
5. A site admin switches a feature off for the site with `PUT /api/v1/ai/features/<feature>`; the next question sees it.

### Let your own AI client read the department (off by default)
The API can offer four read-only tools through MCP (Model Context Protocol; [ADR 0044 §9](docs/adr/0044-shift-handover.md)). Use it with demo data only: the records go to the model of your client.
1. Start the API with `Mcp__Enabled=true`.
2. Sign in as a nurse or a doctor. In that session send `POST /api/v1/handover/tool-token` with `{ "tools": ["board", "patient_records", "open_items", "protocol_search"] }`. The answer holds a token for 30 minutes.
3. In the client, add a server of the type "streamable HTTP": address `<API address>/mcp`, header `Authorization: Bearer <token>`.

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

### On a server
One Linux machine with HTTPS, backups, updates and monitoring: [docs/server-guide.md](docs/server-guide.md). Its settings refuse to start without real passwords.

### Demo on one laptop
`deploy/demo/open-ed.sh` opens the desk, nurse, doctor and wall board as four separate devices (one Chrome data folder each), already signed in; `web/e2e/demo-flow.e2e.ts` checks the same story end to end. Click by click: [deploy/demo/README.md](deploy/demo/README.md).

### Sign in on the local stack
The quickest way is the **demo start page**. It exists only on a demo stack (this local stack and the hosted demo); production has no such page. Open `http://localhost:8080` while signed out and it opens by itself (its address is `http://localhost:8080/api/v1/dev`). It has one button per screen. One click makes this browser the right device of site S01, signs in the person who uses that screen and opens it:

| Button | Who uses it | Opens |
|---|---|---|
| **Registration desk** | the data entry operator (DEO) at the desk | Registration |
| **Triage nurse** | the triage nurse, on a tablet | Triage |
| **Doctor** | the ED doctor, on a laptop | Zone board |
| **Staff wall TV** | nurses and doctors at the nurses' station (no sign-in) | Staff wall board |
| **Waiting-room TV** | patients and relatives in the waiting room (no sign-in) | "Now calling" display |
| **Seven-site overview** | the trial coordinator, at the trial office | Seven-site overview |

**One browser window is one device.** If you open another screen in the same window, it replaces the one before. To see the screens side by side, run `deploy/demo/open-ed.sh --all` in the project folder: it opens six windows, each its own device (details in `deploy/demo/README.md`). When a screen locks, unlock it with the PIN **`4821`**: the lock screen shows it ("Demo PIN: 4821") on a demo stack only. The coordinator's laptop asks for the password `dev-only-pass` instead. Several staff can sign in on one device in turn (shared device; the lock screen switches between them).

The real screens still work, for testing them: the start page's last link, **Use the real sign-in screen instead**, opens `/signin?manual=1`. Logins and one-time device codes are in `deploy/db/seed/dev-logins.md` (all passwords `dev-only-pass`). Other roles (Manager, Admin) are under **Other roles and devices, step by step** at the bottom of the start page.

Laptop (Chrome; Firefox works too, Safari does not keep the HTTPS-only cookies on `http://localhost`):
1. Click Chrome's address bar, type `localhost:8080` and press Enter. The start page opens, titled **Open a screen**.
2. Click **Triage nurse**. The triage screen opens, signed in as the nurse.
3. To see another screen, go back to `localhost:8080/api/v1/dev` and click its button. It replaces the nurse in this window.
4. To keep the nurse and add the doctor, open a second Chrome window as a guest (profile icon, top right → **Guest**), type `localhost:8080` and click **Doctor** there. Or run `deploy/demo/open-ed.sh --all` for all six at once.
5. The two TVs (**Staff wall TV**, **Waiting-room TV**) never sign in. Give each its own guest window. Press F11 for full screen.

Phone (Android, Chrome, same Wi-Fi as the Mac). Plain `http://` to the Mac cannot keep a session (the cookies are HTTPS-only and the PIN lock needs a secure page), so the phone uses `https://<Mac address>:8443`. Below, `192.168.1.4` stands for the address in `.env`.
1. Trust the stack's certificate, once per phone (it survives `docker compose down -v`; the CA lives in the git-ignored `.dev-https/` folder):
   1. The phone needs a screen lock (PIN or pattern); Android will not install a certificate without one.
   2. In Chrome open `http://192.168.1.4:8081/triagehub-dev-ca.crt`. It downloads `triagehub-dev-ca.crt` (if Chrome asks, tap **Download**).
   3. Open **Settings**, search for **CA certificate**, tap it (path: Security & privacy → More security & privacy → Encryption & credentials → Install a certificate → CA certificate), tap **Install anyway**, enter the screen lock, and pick `triagehub-dev-ca.crt` from Downloads. "CA certificate installed" appears.
   4. Close Chrome fully (recent apps → swipe it away) and open it again.
   No time for that? Skip it: in step 2 Chrome says "Your connection is not private"; tap **Advanced** → **Proceed to 192.168.1.4 (unsafe)**. Sign-in works; only the offline copy (service worker) does not.
2. Type `https://192.168.1.4:8443` into Chrome's address bar. The start page opens, titled **Open a screen**.
3. Tap **Triage nurse** (or any screen). The app opens, signed in. The PIN is `4821`.
4. If the page does not load at all, allow incoming connections for Docker on the Mac: System Settings → Network → Firewall → Options.

If a button says "Could not set up this browser" or "Could not sign in", check the stack is running (`docker compose ps`), then reload the start page and click again. After `docker compose down -v` every browser is set up again on the next click.

Try a visit (registration is the DEO's screen, triage the nurse's, the board the doctor's):
1. On one device, sign in as the DEO and register a patient (e.g. **Unknown patient**, age 40, Male, phone and address "Not known", **Register**). Note the token, e.g. `001`.
2. As the nurse (another device, or the **Triage nurse** button on the start page of this one), type the token in **Slip token** → **Open**, fill the observations, pick a zone and reason, **Save triage** → **Yes, this patient**.
3. As the doctor, open `/board`.
After switching user on one device the app may stay on the previous person's screen: reload the page on the new person's screen (`/registration`, `/triage` or `/board`), tap your name and enter your PIN.

Remove the certificate from the phone when finished with the project: Settings → search **Trusted credentials** → **User** tab → **Caddy Local Authority - 20xx ECC Root** → **Remove**.
